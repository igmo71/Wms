using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Common;

namespace Wms.Application.Receiving;

public sealed record EditReceivingLpnRequest(
    Guid RequestId, Guid OrderId, Guid LpnId, Guid SkuId,
    decimal Quantity, DateOnly? ExpirationDate, string UserId, long ExpectedRevision);

public sealed class EditReceivingLpn(
    CommandExecutor executor, IReceivingWorkStore store,
    WarehousePermission permission, TimeProvider clock)
{
    private const string CommandType = "receiving.lpn.edit";

    public Task<OperationResult<Guid>> ExecuteAsync(
        EditReceivingLpnRequest request, CancellationToken ct = default)
    {
        if (request is null || request.OrderId == Guid.Empty || request.LpnId == Guid.Empty
            || request.SkuId == Guid.Empty || request.ExpectedRevision <= 0)
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Ордер, LPN и SKU обязательны. Укажите версию LPN."));

        var hash = CommandExecutor.ComputeHash(FormattableString.Invariant(
            $"{request.OrderId:N}:{request.LpnId:N}:{request.SkuId:N}:{request.Quantity}:{request.ExpirationDate:yyyy-MM-dd}:{request.ExpectedRevision}"));
        return executor.ExecuteAsync(CommandType, request.RequestId, hash, request.UserId,
            async (session, operationCt) =>
            {
                var access = await permission.RequireOperatorAsync(
                    request.UserId, operationCt);
                if (!access.IsSuccess)
                    return access.Error!;
                var order = await store.LoadCycleOrderAsync(session, request.OrderId, operationCt, request.SkuId);
                if (order is null)
                    return OperationError.NotFound("Приходный ордер не найден.");
                var lpn = await store.LoadLpnAsync(session, request.LpnId, operationCt);
                if (lpn is null)
                    return OperationError.NotFound("LPN не найден.");
                if (lpn.OperationalRevision != request.ExpectedRevision)
                    return OperationError.Conflict("LPN изменился. Обновите его перед сохранением.");
                var sku = await store.LoadSkuAsync(session, request.SkuId, operationCt);
                if (sku is null)
                    return OperationError.NotFound("SKU не найден.");
                var previous = lpn.Items.SingleOrDefault(x => !x.IsDeleted);
                var before = previous is null ? null : new
                {
                    previous.StockKeepingUnitId, previous.Quantity, previous.ExpirationDate
                };
                var now = clock.GetUtcNow();
                if (sku.TracksExpirationDate && request.ExpirationDate is null)
                    return OperationError.Invalid("Для этого SKU укажите срок годности.");
                if (request.ExpirationDate is DateOnly expirationDate
                    && expirationDate < DateOnly.FromDateTime(now.UtcDateTime))
                    return OperationError.Invalid("Срок годности не может быть раньше сегодняшней даты.");
                var changed = order.EditReceivingLpn(lpn, request.SkuId,
                    request.ExpirationDate, request.Quantity, request.UserId, now);
                if (!changed.IsSuccess)
                    return changed.Error!;
                var activeItem = lpn.Items.Single(x => !x.IsDeleted);
                if (previous?.Id != activeItem.Id)
                    session.Stage(activeItem);
                var audit = ReceivingWorkAudit.Create("receiving.lpn.edited", now,
                    request.UserId, order.Id, lpn.Id, request.SkuId, before,
                    new { request.SkuId, request.Quantity, request.ExpirationDate },
                    CommandType, request.RequestId);
                if (!audit.IsSuccess)
                    return audit.Error!;
                return new CommandExecutionResult(lpn.Id, [audit.Value!]);
            }, ct);
    }
}
