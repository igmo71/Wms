using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Inventory.Counts;

public sealed record InventoryCountBalance(Guid SkuId, DateOnly? ExpirationDate,
    decimal Quantity, decimal ConfirmedPickQuantity);

public sealed record InventoryCountShortage(string SkuName, DateOnly? ExpirationDate, decimal Quantity);

public interface IInventoryCountStore
{
    Task<Guid?> FindLocationIdAsync(ICommandExecutionContext session,
        Guid warehouseId, string code, CancellationToken ct);
    Task<StorageLocation?> LockLocationAsync(ICommandExecutionContext session,
        Guid locationId, CancellationToken ct);
    Task<(InventoryCount Count, StorageLocation Location)?> LoadDraftAsync(
        ICommandExecutionContext session, Guid countId, CancellationToken ct);
    Task<IReadOnlyList<InventoryCountBalance>> LoadBalancesAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, CancellationToken ct);
    Task<IReadOnlyList<InventoryCountBalance>> LoadSnapshotAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, CancellationToken ct);
    Task<IReadOnlyDictionary<(Guid SkuId, DateOnly? ExpirationDate), decimal>> LoadRouteReservationsAsync(
        ICommandExecutionContext session, Guid warehouseId, Guid locationId, CancellationToken ct);
    Task<IReadOnlyList<InventoryCountShortage>> LoadOpenShortagesAsync(
        ICommandExecutionContext session, Guid warehouseId, Guid locationId, CancellationToken ct);
    Task<OperationResult<StockKeepingUnit>> ResolveSkuAsync(ICommandExecutionContext session,
        string? barcode, CancellationToken ct);
    Task<StockKeepingUnit?> LoadSkuAsync(ICommandExecutionContext session, Guid skuId, CancellationToken ct);
    void Remove(ICommandExecutionContext session, object entity);
}
