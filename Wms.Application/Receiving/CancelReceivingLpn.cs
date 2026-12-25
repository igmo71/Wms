using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Common;

namespace Wms.Application.Receiving;

public sealed record CancelReceivingLpnRequest(
    Guid RequestId, Guid OrderId, Guid LpnId, string UserId, long ExpectedRevision);

public sealed class CancelReceivingLpn(
    CommandExecutor executor, IReceivingWorkStore store,
    WarehousePermission permission, TimeProvider clock)
{
    private const string CommandType = "receiving.lpn.cancel";

    public async Task<OperationResult<Guid>> ExecuteAsync(
        CancelReceivingLpnRequest request, CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(request?.UserId, ct);
        if (!access.IsSuccess) return access.Error!;
        return await ExecuteCoreAsync(request!, canManage: false, reason: null, ct);
    }

    public async Task<OperationResult<Guid>> ExecuteFromWebAsync(
        CancelReceivingLpnRequest request, string reason, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(request?.UserId, ct);
        if (!access.IsSuccess) return access.Error!;
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return OperationError.Invalid("Укажите причину отмены LPN до 500 символов.");
        return await ExecuteCoreAsync(request!, canManage: true, reason.Trim(), ct);
    }

    private Task<OperationResult<Guid>> ExecuteCoreAsync(
        CancelReceivingLpnRequest request, bool canManage, string? reason, CancellationToken ct)
    {
        if (request is null || request.OrderId == Guid.Empty || request.LpnId == Guid.Empty
            || request.ExpectedRevision <= 0)
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Ордер, LPN и версия LPN обязательны."));

        var hash = CommandExecutor.ComputeHash(
            $"{request.OrderId:N}:{request.LpnId:N}:{request.ExpectedRevision}:{canManage}:{reason}");
        return executor.ExecuteAsync(CommandType, request.RequestId, hash, request.UserId,
            async (session, operationCt) =>
            {
                var order = await store.LoadCycleOrderAsync(session, request.OrderId, operationCt);
                if (order is null)
                    return OperationError.NotFound("Приходный ордер не найден.");
                var lpn = await store.LoadLpnAsync(session, request.LpnId, operationCt);
                if (lpn is null)
                    return OperationError.NotFound("LPN не найден.");

                if (lpn.OperationalRevision != request.ExpectedRevision)
                    return OperationError.Conflict("LPN изменился. Обновите его перед отменой.");
                var before = lpn.Items.Where(x => !x.IsDeleted)
                    .Select(x => new { x.StockKeepingUnitId, x.Quantity, x.ExpirationDate })
                    .ToArray();
                var now = clock.GetUtcNow();
                var cancelled = order.CancelReceivingLpn(lpn, request.UserId, now, canManage);
                if (!cancelled.IsSuccess)
                    return cancelled.Error!;
                var audit = ReceivingWorkAudit.Create("receiving.lpn.cancelled", now,
                    request.UserId, order.Id, lpn.Id, null,
                    new { Status = "Open", Items = before },
                    new { Status = "Cancelled", lpn.CancelledBy, lpn.CancelledAtUtc, Reason = reason },
                    CommandType, request.RequestId);
                if (!audit.IsSuccess)
                    return audit.Error!;
                return new CommandExecutionResult(lpn.Id, [audit.Value!]);
            }, ct);
    }
}
