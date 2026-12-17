using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Inventory.Movements;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public class InventoryMovementQueryService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<ListResult<InventoryMovementListItem>> ListAsync(
        InventoryMovementListQuery listQuery,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        IQueryable<InventoryMovement> query = dbContext.InventoryMovements
            .AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.SourceStorageLocation)
                .ThenInclude(x => x!.Zone)
            .Include(x => x.DestinationStorageLocation)
                .ThenInclude(x => x!.Zone)
            .Include(x => x.StockKeepingUnit)
                .ThenInclude(x => x!.BaseUnitOfMeasure)
            .Where(x => x.PostedAtUtc != null);

        query = await ApplyFiltersAsync(query, listQuery, dbContext, ct);

        var totalItems = await query.CountAsync(ct);

        query = ApplySorting(query, listQuery.SortBy, listQuery.SortDescending).ThenBy(x => x.Id);

        var items = await query
            .Skip(listQuery.Skip)
            .Take(listQuery.Take)
            .ToListAsync(ct);

        var actorIds = listQuery.InternalTransfersOnly
            ? items.Select(x => x.ConfirmedBy).OfType<string>().Distinct().ToArray()
            : Array.Empty<string>();
        var actors = actorIds.Length == 0 ? new Dictionary<string, string>() :
            (await dbContext.Users.AsNoTracking().Where(x => actorIds.Contains(x.Id)).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.GetDisplayName());

        var receivingOrderIds = items
            .Where(x => x.RecorderType == Domain.Enums.RecorderType.ReceivingOrder && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value)
            .Distinct()
            .ToArray();
        var shippingOrderIds = items
            .Where(x => x.RecorderType == Domain.Enums.RecorderType.ShippingOrder && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value)
            .Distinct()
            .ToArray();
        var pickingAssemblyIds = items
            .Where(x => x.RecorderType == RecorderType.PickingAssembly && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value).Distinct().ToArray();
        var replenishmentTaskIds = items
            .Where(x => x.RecorderType == RecorderType.ReplenishmentTask && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value).Distinct().ToArray();
        var inventoryCountIds = items
            .Where(x => x.RecorderType == RecorderType.InventoryCount && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value)
            .Distinct()
            .ToArray();
        var transferIds = items
            .Where(x => x.RecorderType == RecorderType.InventoryTransfer && x.RecorderId is not null)
            .Select(x => x.RecorderId!.Value)
            .Distinct()
            .ToArray();

        var receivingOrders = await dbContext.ReceivingOrders
            .AsNoTracking()
            .Where(x => receivingOrderIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var shippingOrders = await dbContext.ShippingOrders
            .AsNoTracking()
            .Where(x => shippingOrderIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var replenishmentTasks = await dbContext.ReplenishmentTasks.AsNoTracking().Include(x => x.Contributions)
            .Where(x => replenishmentTaskIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var relatedAssemblyIds = pickingAssemblyIds.Concat(replenishmentTasks.Values
            .SelectMany(x => x.Contributions).Select(x => x.PickingAssemblyId)).Distinct().ToArray();
        var pickingAssemblies = await dbContext.PickingAssemblies.AsNoTracking()
            .Where(x => relatedAssemblyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var inventoryCounts = await dbContext.InventoryCounts
            .AsNoTracking()
            .Where(x => inventoryCountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var transfers = await dbContext.InventoryTransfers
            .AsNoTracking()
            .Where(x => transferIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        return new ListResult<InventoryMovementListItem>
        {
            Items = items.Select(movement => new InventoryMovementListItem
            {
                Movement = movement,
                OperatorName = movement.ConfirmedBy is { } actor ? actors.GetValueOrDefault(actor, actor) : null,
                RecorderNumber = movement.RecorderType switch
                {
                    Domain.Enums.RecorderType.ReceivingOrder when movement.RecorderId is Guid recorderId
                        && receivingOrders.TryGetValue(recorderId, out var order) => order.Number,
                    Domain.Enums.RecorderType.ShippingOrder when movement.RecorderId is Guid recorderId
                        && shippingOrders.TryGetValue(recorderId, out var order) => order.Number,
                    RecorderType.PickingAssembly when movement.RecorderId is Guid recorderId
                        && pickingAssemblies.TryGetValue(recorderId, out var assembly) => assembly.Number,
                    RecorderType.ReplenishmentTask when movement.RecorderId is Guid recorderId
                        && replenishmentTasks.TryGetValue(recorderId, out var task) =>
                            string.Join(", ", task.Contributions.Select(c => pickingAssemblies.GetValueOrDefault(c.PickingAssemblyId)?.Number)
                                .OfType<string>().Order()),
                    RecorderType.InventoryCount when movement.RecorderId is Guid recorderId
                        && inventoryCounts.TryGetValue(recorderId, out var count) => count.Number,
                    RecorderType.InventoryTransfer when movement.RecorderId is Guid recorderId
                        && transfers.TryGetValue(recorderId, out var transfer) => transfer.Number,
                    _ => null
                },
                RecorderDate = movement.RecorderType switch
                {
                    Domain.Enums.RecorderType.ReceivingOrder when movement.RecorderId is Guid recorderId
                        && receivingOrders.TryGetValue(recorderId, out var order) => order.CreatedAtUtc.UtcDateTime,
                    Domain.Enums.RecorderType.ShippingOrder when movement.RecorderId is Guid recorderId
                        && shippingOrders.TryGetValue(recorderId, out var order) => order.Date,
                    RecorderType.PickingAssembly when movement.RecorderId is Guid recorderId
                        && pickingAssemblies.TryGetValue(recorderId, out var assembly) => assembly.CreatedAtUtc.UtcDateTime,
                    RecorderType.ReplenishmentTask when movement.RecorderId is Guid recorderId
                        && replenishmentTasks.TryGetValue(recorderId, out var task) => task.OrderedAtUtc.UtcDateTime,
                    RecorderType.InventoryCount when movement.RecorderId is Guid recorderId
                        && inventoryCounts.TryGetValue(recorderId, out var count) => count.Date,
                    RecorderType.InventoryTransfer when movement.RecorderId is Guid recorderId
                        && transfers.TryGetValue(recorderId, out var transfer) => transfer.Date,
                    _ => null
                }
            }).ToList(),
            TotalItems = totalItems
        };
    }

    public async Task<ReplenishmentMovementHistory?> ReadReplenishmentStepAsync(Guid movementId,
        CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        var movement = await db.InventoryMovements.AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.SourceStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.DestinationStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.StockKeepingUnit).ThenInclude(x => x!.BaseUnitOfMeasure)
            .SingleOrDefaultAsync(x => x.Id == movementId && x.RecorderType == RecorderType.ReplenishmentTask
                && x.PostedAtUtc != null, ct);
        if (movement?.RecorderId is not Guid taskId)
            return null;

        var step = await db.ReplenishmentTransfers.AsNoTracking().Include(x => x.Allocations)
            .SingleOrDefaultAsync(x => x.InventoryMovementId == movementId, ct);
        var task = await db.ReplenishmentTasks.AsNoTracking().Include(x => x.Contributions).SingleOrDefaultAsync(x => x.Id == taskId, ct);
        if (step is null || task is null)
            return null;

        var ids = task.Contributions.Select(x => x.PickingAssemblyId).ToArray();
        var assemblies = await db.PickingAssemblies.AsNoTracking().Where(x => ids.Contains(x.Id))
            .OrderBy(x => x.Number).Select(x => new { x.Id, x.Number }).ToArrayAsync(ct);
        var allocations = step.Allocations.ToDictionary(x => x.PickingAssemblyId, x => x.Quantity);
        var stepKey = step.Id.ToString("D");
        var actor = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == step.ConfirmedBy, ct);
        var corrections = await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.StockCorrection && x.RecorderId == step.Id && x.PostedAtUtc != null)
            .OrderBy(x => x.PostedAtUtc).ThenBy(x => x.Id).ToArrayAsync(ct);
        var reasons = new Dictionary<Guid, string>();
        if (corrections.Length > 0)
        {
            var audit = await db.WarehouseAuditEvents.AsNoTracking()
                .Where(x => x.StockKeepingUnitId == task.StockKeepingUnitId && x.EventType == "replenishment.transfer.corrected" && x.AfterValuesJson != null && x.AfterValuesJson.Contains(stepKey))
                .Select(x => x.AfterValuesJson!).ToArrayAsync(ct);
            foreach (var json in audit)
            {
                using var details = JsonDocument.Parse(json);
                var root = details.RootElement;
                if (root.TryGetProperty("MovementId", out var id) && id.TryGetGuid(out var key)
                    && root.TryGetProperty("Reason", out var reason) && reason.GetString() is string text)
                    reasons[key] = text;
            }
        }

        var relatedSteps = await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.ReplenishmentTask && x.RecorderId == taskId
                && x.Id != movementId && x.PostedAtUtc != null)
            .OrderBy(x => x.RecorderLineNumber).ThenBy(x => x.Id)
            .Select(x => new ReplenishmentMovementLink(x.Id, x.RecorderLineNumber)).ToArrayAsync(ct);
        return new(movement, task.Id, task.OrderedQuantity, actor?.GetDisplayName() ?? step.ConfirmedBy,
            assemblies.Select(x => new ReplenishmentMovementAssembly(x.Id, x.Number,
                allocations.GetValueOrDefault(x.Id))).ToArray(),
            corrections.Select(x => new ReplenishmentMovementCorrection(x.PostedAtUtc!.Value,
                x.DestinationStorageLocationId == movement.DestinationStorageLocationId ? x.Quantity : -x.Quantity,
                reasons.GetValueOrDefault(x.Id))).ToArray(), relatedSteps);
    }

    private static async Task<IQueryable<InventoryMovement>> ApplyFiltersAsync(
        IQueryable<InventoryMovement> query,
        InventoryMovementListQuery listQuery,
        ApplicationDbContext dbContext,
        CancellationToken ct)
    {
        if (listQuery.InternalTransfersOnly)
            query = query.Where(x => x.RecorderType == RecorderType.InventoryTransfer
                || x.RecorderType == RecorderType.ReplenishmentTask);

        if (listQuery.RecorderType is RecorderType type)
            query = query.Where(x => x.RecorderType == type);

        if (listQuery.WarehouseId is Guid warehouseId)
            query = query.Where(x => x.WarehouseId == warehouseId);

        if (listQuery.StorageLocationId is Guid storageLocationId)
            query = query.Where(x => x.SourceStorageLocationId == storageLocationId
                || x.DestinationStorageLocationId == storageLocationId);

        if (listQuery.StockKeepingUnitId is Guid stockKeepingUnitId)
            query = query.Where(x => x.StockKeepingUnitId == stockKeepingUnitId);

        if (listQuery.DateFrom is DateTime dateFrom)
            query = query.Where(x => x.PostedAtUtc >= dateFrom);

        if (listQuery.DateTo is DateTime dateTo)
            query = query.Where(x => x.PostedAtUtc < dateTo.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(listQuery.DocumentSearchString))
        {
            var searchString = listQuery.DocumentSearchString;
            var receivingOrderIds = await dbContext.ReceivingOrders
                .Where(x => x.Number.Contains(searchString))
                .Select(x => x.Id).ToArrayAsync(ct);
            var shippingOrderIds = await dbContext.ShippingOrders
                .Where(x => x.Number!.Contains(searchString))
                .Select(x => x.Id)
                .ToArrayAsync(ct);
            var pickingAssemblyIds = await dbContext.PickingAssemblies
                .Where(x => x.Number.Contains(searchString))
                .Select(x => x.Id).ToArrayAsync(ct);
            var replenishmentTaskIds = await dbContext.ReplenishmentTasks
                .Where(x => x.Contributions.Any(c => pickingAssemblyIds.Contains(c.PickingAssemblyId)))
                .Select(x => x.Id).ToArrayAsync(ct);
            var inventoryCountIds = await dbContext.InventoryCounts
                .Where(x => x.Number.Contains(searchString))
                .Select(x => x.Id)
                .ToArrayAsync(ct);
            var transferIds = await dbContext.InventoryTransfers
                .Where(x => x.Number!.Contains(searchString))
                .Select(x => x.Id)
                .ToArrayAsync(ct);

            query = query.Where(x => x.RecorderId != null
                && ((x.RecorderType == RecorderType.ReceivingOrder
                        && receivingOrderIds.Contains(x.RecorderId.Value))
                    || (x.RecorderType == RecorderType.ShippingOrder
                        && shippingOrderIds.Contains(x.RecorderId.Value))
                    || (x.RecorderType == RecorderType.PickingAssembly
                        && pickingAssemblyIds.Contains(x.RecorderId.Value))
                    || (x.RecorderType == RecorderType.ReplenishmentTask
                        && replenishmentTaskIds.Contains(x.RecorderId.Value))
                    || (x.RecorderType == RecorderType.InventoryCount
                        && inventoryCountIds.Contains(x.RecorderId.Value))
                    || (x.RecorderType == RecorderType.InventoryTransfer
                        && transferIds.Contains(x.RecorderId.Value))));
        }

        return query;
    }

    private static IOrderedQueryable<InventoryMovement> ApplySorting(
        IQueryable<InventoryMovement> query,
        string? sortBy,
        bool sortDescending)
    {
        return sortBy switch
        {
            "Warehouse" or "Warehouse.Name" => sortDescending
                ? query.OrderByDescending(x => x.Warehouse!.Name)
                : query.OrderBy(x => x.Warehouse!.Name),
            "SourceStorageLocation" or "SourceStorageLocation.Name" => sortDescending
                ? query.OrderByDescending(x => x.SourceStorageLocation!.Name)
                : query.OrderBy(x => x.SourceStorageLocation!.Name),
            "SourceStorageLocation.Code" => sortDescending
                ? query.OrderByDescending(x => x.SourceStorageLocation!.Zone!.Code)
                    .ThenByDescending(x => x.SourceStorageLocation!.Code)
                : query.OrderBy(x => x.SourceStorageLocation!.Zone!.Code)
                    .ThenBy(x => x.SourceStorageLocation!.Code),
            "DestinationStorageLocation" or "DestinationStorageLocation.Name" => sortDescending
                ? query.OrderByDescending(x => x.DestinationStorageLocation!.Name)
                : query.OrderBy(x => x.DestinationStorageLocation!.Name),
            "DestinationStorageLocation.Code" => sortDescending
                ? query.OrderByDescending(x => x.DestinationStorageLocation!.Zone!.Code)
                    .ThenByDescending(x => x.DestinationStorageLocation!.Code)
                : query.OrderBy(x => x.DestinationStorageLocation!.Zone!.Code)
                    .ThenBy(x => x.DestinationStorageLocation!.Code),
            "StockKeepingUnit" or "StockKeepingUnit.Name" => sortDescending
                ? query.OrderByDescending(x => x.StockKeepingUnit!.Name)
                : query.OrderBy(x => x.StockKeepingUnit!.Name),
            "Quantity" => sortDescending
                ? query.OrderByDescending(x => x.Quantity)
                : query.OrderBy(x => x.Quantity),
            "PostedAtUtc" => sortDescending
                ? query.OrderByDescending(x => x.PostedAtUtc)
                : query.OrderBy(x => x.PostedAtUtc),
            _ => query.OrderByDescending(x => x.PostedAtUtc)
        };
    }
}
