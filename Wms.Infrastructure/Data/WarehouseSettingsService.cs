using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class WarehouseSettingsService(
    IDbContextFactory<ApplicationDbContext> factory, WarehousePermission permission,
    IReceivingSourceParser receivingParser, IShippingStoredSnapshotParser shippingParser)
{
    public async Task<OperationResult> UpdateAsync(string? actor, Warehouse original, bool active,
        WarehouseType? type, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(actor, ct);
        if (!access.IsSuccess) return access;

        await using var db = await factory.CreateDbContextAsync(ct);
        var scope = await InventoryLocationLock.AcquireScopeAsync(db, x => x.WarehouseId == original.Id, ct);
        if (!scope.IsSuccess) return scope.Error!;

        var warehouse = await db.Warehouses.FromSqlInterpolated(
                $"SELECT * FROM [Warehouses] WITH (XLOCK, HOLDLOCK) WHERE [Id] = {original.Id}")
            .SingleOrDefaultAsync(ct);
        if (warehouse is null) return OperationError.NotFound("Склад не найден.");
        if (warehouse.IsActive != original.IsActive || warehouse.Type != original.Type
            || warehouse.DeletionMark != original.DeletionMark)
            return OperationError.Conflict("Склад изменился. Обновите справочник.");
        if (warehouse.DeletionMark && active)
            return OperationError.Conflict("Склад помечен на удаление в 1С.");

        var id = warehouse.Id;
        var changingType = warehouse.Type != type;
        var disabling = warehouse.IsActive && !active;
        if (changingType && await db.InventoryBalances.AnyAsync(x => x.WarehouseId == id && x.Quantity != 0, ct))
            return OperationError.Conflict("Нельзя менять тип склада с ненулевыми остатками.");
        if (changingType || disabling)
        {
            if (await HasUnfinishedWorkAsync(db, id, ct))
                return OperationError.Conflict("Сначала завершите складские операции и обмен по документам.");
            if (warehouse.Type == WarehouseType.Store
                && await new WarehouseQueueQueryStore(factory, receivingParser, shippingParser)
                    .HasWorkingOrdersAsync(db, warehouse, ct))
                return OperationError.Conflict("В магазине есть ордера в работе.");
        }

        var configured = warehouse.ConfigureOperations(active, type);
        if (!configured.IsSuccess) return configured;
        if (original.IsAddressed != warehouse.IsAddressed)
            await WarehouseCatalogStore.InvalidateLocationsAsync(db, id, scope.Value!.Values, actor!, ct);
        return await ApplicationPersistence.SaveChangesAndCommitAsync(db, ct);
    }

    private static async Task<bool> HasUnfinishedWorkAsync(ApplicationDbContext db, Guid id, CancellationToken ct) =>
        await db.ReceivingOrders.AnyAsync(x => x.WarehouseId == id
            && (x.Status == ReceivingOrderStatus.ReadyForReceiving || x.Status == ReceivingOrderStatus.InReceiving), ct)
        || await db.LicensePlateNumbers.AnyAsync(x => x.ReceivingOrder!.WarehouseId == id
            && (x.Status == LicensePlateNumberStatus.Open || x.Status == LicensePlateNumberStatus.Closed
                && x.Items.Any(i => i.DeletedAtUtc == null && i.Quantity >
                    x.Putaways.Where(p => p.LicensePlateNumberItemId == i.Id).Sum(p => p.Quantity))), ct)
        || await db.PickingAssemblies.AnyAsync(x => x.WarehouseId == id && x.Status != PickingAssemblyStatus.Cancelled
            && (x.Status != PickingAssemblyStatus.Closed || x.SourceLinks.Any(link => link.DetachedAtUtc == null
                && !db.ShippingExchangeTargets.Any(t => t.PickingAssemblyId == x.Id
                    && t.ShippingOrderId == link.ShippingOrderId && t.Stage == ShippingExchangeStage.PostConfirmed))), ct)
        || await db.ReplenishmentTasks.AnyAsync(x => x.WarehouseId == id
            && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress), ct)
        || await db.StockShortages.AnyAsync(x => x.WarehouseId == id && x.ResolvedAtUtc == null, ct)
        || await db.InventoryCounts.AnyAsync(x => x.WarehouseId == id && x.Status == InventoryCountStatus.Draft, ct)
        || await db.WarehouseOpeningImports.AnyAsync(x => x.WarehouseId == id
            && x.Status == WarehouseOpeningImportStatus.TopologyImported, ct)
        || await db.WarehouseQueueTransitions.AnyAsync(x => x.WarehouseId == id
            && (x.Stage != WarehouseQueueTransitionStage.Confirmed
                || x.Action == WarehouseQueueTransitionAction.Start
                    && !db.WarehouseQueueTransitions.Any(end => end.Kind == x.Kind && end.RefKey == x.RefKey
                        && end.CycleNumber == x.CycleNumber && end.Action == WarehouseQueueTransitionAction.Complete)
                    && !db.WarehouseAuditEvents.Any(a => a.WarehouseQueueTransitionId == x.Id
                        && a.EventType == WarehouseQueueTransition.SourceReturnedEventType)), ct);
}
