using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public sealed record WarehouseQueueOrderReference(WarehouseQueueOrderKind Kind, Guid RefKey);

public sealed class FindWarehouseQueueOrderByRefKey(
    WarehouseQueueWorkspace workspace,
    IWarehouseQueueQueryStore orders,
    IReceivingSourceReader receivingReader,
    IReceivingSourceParser receivingParser,
    IShippingSourceReader shippingReader,
    SynchronizeReceivingSource synchronizeReceiving,
    SynchronizeShippingSource synchronizeShipping)
{
    public async Task<OperationResult<WarehouseQueueOrderReference>> ExecuteAsync(
        string? userId, Guid refKey, CancellationToken ct = default)
    {
        if (refKey == Guid.Empty)
            return OperationError.Invalid("Штрихкод ордера 1С содержит нулевой Ref_Key.");

        var access = await workspace.ResolveAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        var workplace = access.Value!;

        var receivingInWmsTask = orders.FindAsync(workplace, WarehouseQueueOrderKind.Receiving, refKey, ct);
        var shippingInWmsTask = orders.FindAsync(workplace, WarehouseQueueOrderKind.Shipping, refKey, ct);
        await Task.WhenAll(receivingInWmsTask, shippingInWmsTask);
        var receivingInWms = await receivingInWmsTask;
        var shippingInWms = await shippingInWmsTask;
        if (receivingInWms is not null && shippingInWms is not null)
            return AmbiguousBarcode();
        if ((receivingInWms ?? shippingInWms) is { Order: var order })
            return new WarehouseQueueOrderReference(order.Kind, order.RefKey);

        // Both document types share the lock for this Ref_Key until the identified source is saved.
        var acquired = await synchronizeReceiving.AcquireAsync(refKey, ct);
        if (!acquired.IsSuccess) return acquired.Error!;
        await using var lease = acquired.Value!;
        var receivingReadTask = receivingReader.ReadAsync(refKey, ct);
        var shippingReadTask = shippingReader.ReadAsync(refKey, ct);
        await Task.WhenAll(receivingReadTask, shippingReadTask);
        var receivingRead = await receivingReadTask;
        if (receivingRead.Value is { } receivingSource && receivingSource.RefKey != refKey)
            return OperationError.Failure("1С вернула другой приходный ордер.");
        var receiving = receivingRead.IsSuccess
            ? receivingParser.Parse(refKey, receivingRead.Value!.RawResponseJson)
            : OperationResult<ParsedReceivingSource>.Failure(receivingRead.Error!);
        var shipping = await shippingReadTask;

        if (receiving.Error is { Type: not OperationErrorType.NotFound } receivingError)
            return receivingError;
        if (shipping.Error is { Type: not OperationErrorType.NotFound } shippingError)
            return shippingError;
        if (shipping.Value is { } shippingSource && shippingSource.RefKey != refKey)
            return OperationError.Failure("1С вернула другой расходный ордер.");

        var hasReceiving = receiving.Value is { Posted: true, DeletionMark: false } incoming
            && workplace.CanReadWarehouse(incoming.WarehouseId);
        var hasShipping = shipping.Value is { Posted: true, DeletionMark: false } outgoing
            && workplace.CanReadWarehouse(outgoing.WarehouseId);
        if (hasReceiving && hasShipping)
            return AmbiguousBarcode();

        if (hasReceiving)
        {
            var saved = await synchronizeReceiving.SaveReadUnderLockAsync(receiving.Value!, receivingRead.Value!.RawResponseJson, ct);
            if (!saved.IsSuccess)
                return saved.Error!;
            return new WarehouseQueueOrderReference(WarehouseQueueOrderKind.Receiving, refKey);
        }

        if (hasShipping)
        {
            var saved = await synchronizeShipping.SaveReadUnderLockAsync(shipping.Value!, ct);
            if (!saved.IsSuccess)
                return saved.Error!;
            return new WarehouseQueueOrderReference(WarehouseQueueOrderKind.Shipping, refKey);
        }

        return OperationError.NotFound("Доступный проведённый ордер по штрихкоду не найден.");
    }

    private static OperationError AmbiguousBarcode() =>
        OperationError.Conflict("Штрихкод соответствует доступному приходному и расходному ордеру.");
}
