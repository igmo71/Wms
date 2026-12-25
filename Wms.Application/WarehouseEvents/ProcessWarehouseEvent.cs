using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseEvents;

public sealed class ProcessWarehouseEvent(CommandExecutor executor, IWarehouseEventStore store,
    IEnumerable<IWarehouseEventHandler> handlers, WarehouseEventOptions options, TimeProvider clock)
{
    public const string Actor = "warehouse-event-worker";

    private readonly Dictionary<string, IWarehouseEventHandler> _handlers =
        handlers.ToDictionary(x => x.Key, StringComparer.Ordinal);

    public static string CommandTypeFor(string handlerKey) => $"warehouse.event.{handlerKey}";

    public async Task<OperationResult<bool>> ExecuteAsync(CancellationToken ct)
    {
        var next = await store.FindNextAsync(clock.GetUtcNow(), ct);
        if (next is null)
            return false;

        if (!_handlers.TryGetValue(next.HandlerKey, out var handler))
        {
            var error = OperationError.Failure($"Обработчик складского события '{next.HandlerKey}' не зарегистрирован.");
            await DeferAsync(next, error.Message, ct);
            return error;
        }

        var commandType = CommandTypeFor(handler.Key);
        var skipped = false;
        OperationResult<Guid> result;
        try
        {
            result = await executor.ExecuteAsync(commandType, next.WarehouseEventId,
                CommandExecutor.ComputeHash($"{next.WarehouseEventId:N}:{next.HandlerKey}"),
                Actor, async (session, token) =>
                {
                    var lockResult = await store.LockDeliveryAsync(session, next.WarehouseEventId, next.HandlerKey, token);
                    if (!lockResult.IsSuccess) return lockResult.Error!;

                    var scope = await handler.LockScopeAsync(session, next.WarehouseEvent, token);
                    if (!scope.IsSuccess) return scope.Error!;

                    var processing = await store.LoadDeliveryAsync(session, next.WarehouseEventId, next.HandlerKey, token);
                    var now = clock.GetUtcNow();
                    if (processing is null || processing.ProcessedAtUtc is not null || processing.AvailableAtUtc > now)
                    {
                        skipped = true;
                        return OperationError.Conflict("Обработка складского события уже недоступна.");
                    }

                    var entry = processing.WarehouseEvent;
                    var processed = await handler.ExecuteAsync(session, entry, Actor, now, token);
                    if (!processed.IsSuccess) return processed.Error!;
                    processing.Complete(clock.GetUtcNow());

                    var audit = WarehouseAuditEvent.Create(commandType, now, null, Actor, null, null,
                        entry.StockKeepingUnitId, null, null, JsonSerializer.Serialize(new
                        {
                            entry.WarehouseId, WarehouseEventId = entry.Id, processing.HandlerKey, entry.EventType,
                            entry.ResourceId, entry.SourceRequestId, entry.SourceCommandType, entry.SourceUserId
                        }), commandUserId: Actor, commandType: commandType, requestId: entry.Id, warehouseEventId: entry.Id);
                    return audit.IsSuccess ? new CommandExecutionResult(entry.Id, [audit.Value!]) : audit.Error!;
                }, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await DeferAsync(next, $"{exception.GetType().Name}: подробности в журнале обработки складских событий.", ct);
            throw;
        }

        if (result.IsSuccess || skipped)
            return true;

        await DeferAsync(next, result.Error!.Message, ct);
        return result.Error!;
    }

    private Task DeferAsync(WarehouseEventProcessing candidate, string reason, CancellationToken ct) =>
        store.DeferAsync(candidate, clock.GetUtcNow() + options.RetryDelay(candidate.FailedAttempts), reason, ct);
}
