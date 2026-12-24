using Wms.Application.CommandExecution;
using Wms.Application.Replenishment;
using Wms.Common;

namespace Wms.Application.Picking;

public sealed class PickingSupplyCoordinator(PickingReservationDispatcher reservations,
    ReplenishmentDispatcher replenishment)
{
    public Task<OperationResult> LockSkusAsync(ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct) =>
        replenishment.LockSkusAsync(session, warehouseId, skuIds, ct);

    public Task<OperationResult> ReserveAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, CancellationToken ct) => reservations.ReconcileAsync(session, warehouseId, skuId, ct);

    public async Task<OperationResult> ReconcileAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var reserved = await ReserveAsync(session, warehouseId, skuId, ct);
        return reserved.IsSuccess
            ? await replenishment.ReconcileAsync(session, warehouseId, skuId, actor, now, ct)
            : reserved;
    }
}
