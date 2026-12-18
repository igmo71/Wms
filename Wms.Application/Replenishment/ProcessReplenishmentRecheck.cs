using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Replenishment;

public sealed class ProcessReplenishmentRecheck(CommandExecutor executor, IReplenishmentDispatchStore store,
    ReplenishmentDispatcher dispatcher, TimeProvider clock)
{
    private const string CommandType = "replenishment.reconcile";
    private const string Actor = "replenishment-dispatcher";

    public async Task<OperationResult<bool>> ExecuteAsync(CancellationToken ct)
    {
        var next = await store.FindNextAsync(clock.GetUtcNow(), ct);
        if (next is null)
            return false;

        OperationResult<Guid> result;
        try
        {
            result = await executor.ExecuteAsync(CommandType, next.Id, CommandExecutor.ComputeHash(next.Id.ToString("N")),
                Actor, async (session, token) =>
                {
                    var locked = await dispatcher.LockSkusAsync(session, next.WarehouseId, [next.StockKeepingUnitId], token);
                    if (!locked.IsSuccess) return locked.Error!;

                    var entry = await store.LoadEventAsync(session, next.Id, token);
                    if (entry is null || entry.ProcessedAtUtc is not null)
                        return OperationError.Conflict("Событие пересчёта уже обработано.");

                    var now = clock.GetUtcNow();
                    var reconciled = await dispatcher.ReconcileAsync(session, entry.WarehouseId, entry.StockKeepingUnitId,
                        Actor, now, token);
                    if (!reconciled.IsSuccess) return reconciled.Error!;
                    entry.Complete(now);

                    var audit = WarehouseAuditEvent.Create(CommandType, now, null, Actor, null, null,
                        entry.StockKeepingUnitId, null, null, JsonSerializer.Serialize(new { entry.WarehouseId, EventId = entry.Id,
                            entry.Fact, entry.ResourceId, entry.RequestId }),
                        commandUserId: Actor, commandType: CommandType, requestId: entry.Id);
                    return audit.IsSuccess ? new CommandExecutionResult(entry.Id, [audit.Value!]) : audit.Error!;
                }, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await store.DeferEventAsync(next.Id, clock.GetUtcNow().AddSeconds(5), ct);
            throw;
        }

        if (result.IsSuccess)
            return true;
        await store.DeferEventAsync(next.Id, clock.GetUtcNow().AddSeconds(5), ct);
        return result.Error!;
    }
}
