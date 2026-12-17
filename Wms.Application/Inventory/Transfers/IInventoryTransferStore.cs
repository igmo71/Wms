using Wms.Application.CommandExecution;
using Wms.Domain;

namespace Wms.Application.Inventory.Transfers;

public sealed record TransferBalance(Guid SkuId, DateOnly? ExpirationDate, decimal Quantity);

public interface IInventoryTransferStore
{
    Task<IReadOnlyDictionary<Guid, StorageLocation>> LockLocationsAsync(
        ICommandExecutionContext context, Guid sourceId, Guid destinationId, CancellationToken ct);

    Task<IReadOnlyList<TransferStockGroup>> ReadSourceAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid locationId, CancellationToken ct);

    Task<IReadOnlyList<TransferBalance>> ReadDestinationAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid locationId, CancellationToken ct);
}
