using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Receiving;

public sealed record CompleteReceivingOrderRequest(
    Guid RequestId, Guid OrderId, string UserId);

public sealed class CompleteReceivingOrder(
    CommandExecutor executor, IReceivingWorkStore store,
    SynchronizeReceivingSource synchronize, WarehousePermission permission,
    TimeProvider clock)
{
    private const string CommandType = "receiving.order.complete-cycle";

    public async Task<OperationResult<Guid>> ExecuteAsync(
        CompleteReceivingOrderRequest request, CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(request?.UserId, ct);
        if (!access.IsSuccess) return access.Error!;
        return await ExecuteCoreAsync(request!, canManage: false, ct);
    }

    public async Task<OperationResult<Guid>> ExecuteFromWebAsync(
        CompleteReceivingOrderRequest request, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(request?.UserId, ct);
        if (!access.IsSuccess) return access.Error!;
        return await ExecuteCoreAsync(request!, canManage: true, ct);
    }

    private Task<OperationResult<Guid>> ExecuteCoreAsync(
        CompleteReceivingOrderRequest request, bool canManage, CancellationToken ct)
    {
        if (request is null || request.OrderId == Guid.Empty)
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Приходный ордер обязателен."));

        var hash = CommandExecutor.ComputeHash($"{request.OrderId:N}:{canManage}");
        return executor.ExecuteAsync(CommandType, request.RequestId, hash, request.UserId,
            async (session, operationCt) =>
            {
                var inputs = await store.LoadCycleInputsAsync(request.OrderId, operationCt);
                if (inputs is null)
                    return OperationError.NotFound("Приходный ордер не найден.");
                var failedChecks = new List<string>();
                foreach (var refKey in inputs.RefKeys)
                {
                    var refreshed = await synchronize.ExecuteAsync(refKey, operationCt);
                    if (!refreshed.IsSuccess)
                        failedChecks.Add($"{refKey}: {refreshed.Error!.Message}");
                }

                var order = await store.LoadOrderAsync(session, request.OrderId, operationCt);
                if (order is null)
                    return OperationError.NotFound("Приходный ордер не найден.");
                var sources = await store.LoadClosingSourcesAsync(session, order.Id, operationCt);
                if (!inputs.Matches(order, sources))
                    return OperationError.Conflict("Цикл или состав источников изменился. Повторите завершение.");
                if (sources.Any(x => x.LastSuccessfulVersionId is null))
                    return OperationError.Conflict("Версия связанного источника не найдена.");

                var planJson = JsonSerializer.Serialize(order.Items
                    .OrderBy(x => x.StockKeepingUnitId)
                    .Select(x => new { SkuId = x.StockKeepingUnitId,
                        Quantity = x.CurrentPlanQuantity }));
                var factJson = JsonSerializer.Serialize(order.Items
                    .OrderBy(x => x.StockKeepingUnitId)
                    .Select(x => new { SkuId = x.StockKeepingUnitId,
                        Quantity = x.FactQuantity }));
                var sourceCheckFailed = failedChecks.Count > 0
                    || sources.Any(x => x.LastAttemptError is not null);
                var versions = sources.Select(x =>
                    (x.Id, x.LastSuccessfulVersionId!.Value)).ToArray();
                var now = clock.GetUtcNow();
                var completed = order.CompleteCurrentCycle(
                    request.UserId, now, canManage, planJson, factJson,
                    sourceCheckFailed, versions);
                if (!completed.IsSuccess)
                    return completed.Error!;

                foreach (var version in completed.Value!.SourceVersions)
                    session.Stage(version);
                store.GuardSources(session, order.Id, sources);
                var checkError = string.Join("; ", failedChecks);
                if (checkError.Length > 500)
                    checkError = checkError[..500];
                var audit = ReceivingWorkAudit.Create(
                    "receiving.order.cycle-completed", now, request.UserId,
                    order.Id, null, null,
                    new { Status = "InReceiving", CycleNumber = completed.Value.Number },
                    new
                    {
                        Status = "Received", CycleId = completed.Value.Id,
                        SourceCheckFailed = sourceCheckFailed,
                        SourceCheckError = failedChecks.Count == 0 ? null : checkError
                    }, CommandType, request.RequestId);
                if (!audit.IsSuccess)
                    return audit.Error!;
                return new CommandExecutionResult(order.Id, [audit.Value!]);
            }, ct);
    }
}
