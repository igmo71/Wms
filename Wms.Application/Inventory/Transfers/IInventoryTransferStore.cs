using Wms.Application.CommandExecution;
using Wms.Domain;

namespace Wms.Application.Inventory.Transfers;

public interface IInventoryTransferStore
{
    Task<bool> IsActiveWarehouseAsync(ICommandExecutionContext context, Guid warehouseId, CancellationToken ct);

    Task<Warehouse?> LockActiveWarehouseAsync(
        ICommandExecutionContext context, Guid warehouseId, CancellationToken ct);

    Task<InventoryTransfer?> LockTransferAsync(
        ICommandExecutionContext context, Guid transferId, CancellationToken ct);

    Task<Guid?> FindActiveTransitTransferIdAsync(ICommandExecutionContext context, Guid locationId, CancellationToken ct);

    Task<OperatorTransitLocation?> FindTransitAssignmentAsync(ICommandExecutionContext context, Guid warehouseId,
        string userId, CancellationToken ct);

    Task<Zone?> FindTransitZoneAsync(ICommandExecutionContext context, Guid warehouseId, CancellationToken ct);

    Task<bool> HasTransitStockAsync(ICommandExecutionContext context, Guid warehouseId, Guid locationId, CancellationToken ct);

    Task<bool> IsActiveSkuAsync(ICommandExecutionContext context, Guid skuId, CancellationToken ct);

    Task<int> GetNextMovementLineAsync(ICommandExecutionContext context, Guid transferId, CancellationToken ct);

    void RemoveDraft(ICommandExecutionContext context, InventoryTransfer transfer);
}
