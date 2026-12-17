using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory.Transfers;
using Wms.Domain;

namespace Wms.Data;

public sealed class InventoryTransferStore : IInventoryTransferStore
{
    public Task<IReadOnlyDictionary<Guid, StorageLocation>> LockLocationsAsync(
        ICommandExecutionContext context, Guid sourceId, Guid destinationId, CancellationToken ct) =>
        InventoryLocationLock.AcquireAsync(Db(context), [sourceId, destinationId], ct);

    public Task<IReadOnlyList<TransferStockGroup>> ReadSourceAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid locationId, CancellationToken ct) =>
        InventoryTransferQueryStore.ReadGroupsAsync(Db(context), warehouseId, locationId, ct);

    public async Task<IReadOnlyList<TransferBalance>> ReadDestinationAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid locationId, CancellationToken ct) =>
        await Db(context).InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.StorageLocationId == locationId && x.Quantity != 0)
            .Select(x => new TransferBalance(x.StockKeepingUnitId, x.ExpirationDate, x.Quantity))
            .ToArrayAsync(ct);

    private static ApplicationDbContext Db(ICommandExecutionContext context) =>
        context is CommandExecutionStore.Session session ? session.Db
            : throw new InvalidOperationException("Перемещение должно использовать сессию команды.");
}
