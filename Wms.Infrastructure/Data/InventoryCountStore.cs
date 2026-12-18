using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory.Counts;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class InventoryCountStore : IInventoryCountStore
{
    public Task<Guid?> FindLocationIdAsync(ICommandExecutionContext session,
        Guid warehouseId, string code, CancellationToken ct) =>
        Db(session).StorageLocations.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.Code == code)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

    public async Task<StorageLocation?> LockLocationAsync(ICommandExecutionContext session,
        Guid locationId, CancellationToken ct) =>
        (await InventoryLocationLock.AcquireAsync(Db(session), [locationId], ct)).GetValueOrDefault(locationId);

    public async Task<(InventoryCount Count, StorageLocation Location)?> LoadDraftAsync(
        ICommandExecutionContext session, Guid countId, CancellationToken ct)
    {
        var db = Db(session);
        var locationId = await db.InventoryCounts.AsNoTracking()
            .Where(x => x.Id == countId && x.Status == InventoryCountStatus.Draft)
            .Select(x => (Guid?)x.StorageLocationId).SingleOrDefaultAsync(ct);
        if (locationId is not Guid id)
            return null;
        var location = await LockLocationAsync(session, id, ct);
        if (location is null
            || location.ActiveLock is not { OwnerType: StorageLocationLockOwnerType.InventoryCount } hold
            || hold.OwnerId != countId)
            return null;
        var count = await db.InventoryCounts.Include(x => x.Items)
            .ThenInclude(x => x.StockKeepingUnit)
            .SingleOrDefaultAsync(x => x.Id == countId && x.Status == InventoryCountStatus.Draft, ct);
        return count is null ? null : (count, location);
    }

    private static async Task<IReadOnlyList<InventoryCountBalance>> LoadBalancesAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, CancellationToken ct) =>
        await Db(session).InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.StorageLocationId == locationId && x.Quantity != 0)
            .OrderBy(x => x.StockKeepingUnitId).ThenBy(x => x.ExpirationDate)
            .Select(x => new InventoryCountBalance(x.StockKeepingUnitId, x.ExpirationDate, x.Quantity, 0))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<InventoryCountBalance>> LoadSnapshotAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, CancellationToken ct)
    {
        var balances = await LoadBalancesAsync(session, warehouseId, locationId, ct);
        var snapshot = balances.ToDictionary(x => (x.SkuId, x.ExpirationDate));
        var confirmedPicks = await Db(session).PickingReservations.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.StorageLocationId == locationId && x.CompletedAtUtc == null)
            .GroupBy(x => new { x.StockKeepingUnitId, x.ExpirationDate })
            .Select(x => new { x.Key.StockKeepingUnitId, x.Key.ExpirationDate, Quantity = x.Sum(pick => pick.Quantity) })
            .ToListAsync(ct);

        foreach (var pick in confirmedPicks)
        {
            var group = (pick.StockKeepingUnitId, pick.ExpirationDate);
            var accountingQuantity = snapshot.GetValueOrDefault(group)?.Quantity ?? 0;
            snapshot[group] = new(pick.StockKeepingUnitId, pick.ExpirationDate, accountingQuantity, pick.Quantity);
        }

        return snapshot.Values.OrderBy(x => x.SkuId).ThenBy(x => x.ExpirationDate).ToArray();
    }

    public Task<IReadOnlyDictionary<(Guid SkuId, DateOnly? ExpirationDate), decimal>> LoadRouteReservationsAsync(
        ICommandExecutionContext session, Guid warehouseId, Guid locationId, CancellationToken ct) =>
        LoadRouteReservationsAsync(Db(session), warehouseId, locationId, ct);

    internal static async Task<IReadOnlyDictionary<(Guid SkuId, DateOnly? ExpirationDate), decimal>>
        LoadRouteReservationsAsync(ApplicationDbContext db, Guid warehouseId, Guid locationId, CancellationToken ct) =>
        await db.PickingRouteReservations.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.StorageLocationId == locationId)
            .GroupBy(x => new { x.StockKeepingUnitId, x.ExpirationDate })
            .Select(x => new { x.Key.StockKeepingUnitId, x.Key.ExpirationDate, Quantity = x.Sum(route => route.Quantity) })
            .ToDictionaryAsync(x => (x.StockKeepingUnitId, x.ExpirationDate), x => x.Quantity, ct);

    public async Task<IReadOnlyList<InventoryCountShortage>> LoadOpenShortagesAsync(
        ICommandExecutionContext session, Guid warehouseId, Guid locationId, CancellationToken ct)
    {
        var db = Db(session);
        return await (from shortage in db.StockShortages.AsNoTracking()
                      join sku in db.StockKeepingUnits.AsNoTracking() on shortage.StockKeepingUnitId equals sku.Id
                      where shortage.WarehouseId == warehouseId && shortage.StorageLocationId == locationId
                          && shortage.ResolvedAtUtc == null
                      orderby sku.Name, sku.Code, shortage.ExpirationDate, shortage.Id
                      select new InventoryCountShortage(sku.Name ?? sku.Code ?? sku.Id.ToString(),
                          shortage.ExpirationDate, shortage.ExpectedQuantity - shortage.FoundQuantity)).ToListAsync(ct);
    }

    public async Task<OperationResult<StockKeepingUnit>> ResolveSkuAsync(ICommandExecutionContext session,
        string? barcode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return OperationError.Invalid("Штрихкод товара не указан.");
        var matches = await Db(session).SkuBarcodes.AsNoTracking()
            .Where(x => x.Value == barcode).Select(x => x.Sku!).Take(2).ToListAsync(ct);
        return matches.Count switch
        {
            0 => OperationError.NotFound("Товар с таким штрихкодом не найден."),
            1 => matches[0],
            _ => OperationError.Conflict("Штрихкод соответствует нескольким товарам.")
        };
    }

    public Task<StockKeepingUnit?> LoadSkuAsync(ICommandExecutionContext session, Guid skuId, CancellationToken ct) =>
        Db(session).StockKeepingUnits.AsNoTracking().SingleOrDefaultAsync(x => x.Id == skuId, ct);

    public void Remove(ICommandExecutionContext session, object entity) => Db(session).Remove(entity);

    private static ApplicationDbContext Db(ICommandExecutionContext session) =>
        session is CommandExecutionStore.Session command ? command.Db
            : throw new InvalidOperationException("Инвентаризация требует сессию команды.");
}
