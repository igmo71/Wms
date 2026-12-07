using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Reports;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed partial class EmployeeMotivationReportStore
{
    private static async Task<List<EmployeeMotivationOperation>> ReadWarehouseOperationsAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, EmployeeMotivationMetric? metric, CancellationToken ct)
    {
        var operations = new List<EmployeeMotivationOperation>();
        if (metric is null or EmployeeMotivationMetric.Receiving)
            operations.AddRange(await ReadReceiptsAsync(db, filter, ct));
        if (metric is null or EmployeeMotivationMetric.Putaway)
            operations.AddRange(await ReadPutawaysAsync(db, filter, ct));
        if (metric is null or EmployeeMotivationMetric.Transfer)
        {
            operations.AddRange(await ReadTransfersAsync(db, filter, ct));
            operations.AddRange(await ReadReplenishmentsAsync(db, filter, ct));
        }
        if (metric is null or EmployeeMotivationMetric.InventoryCount or EmployeeMotivationMetric.EmptyInventoryCount)
            operations.AddRange(await ReadInventoryCountsAsync(db, filter, ct));
        return operations;
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadReceiptsAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var receipts = await (
            from lpn in db.LicensePlateNumbers.AsNoTracking()
            join order in db.ReceivingOrders.AsNoTracking() on lpn.ReceivingOrderId equals (Guid?)order.Id
            where lpn.Status == LicensePlateNumberStatus.Closed && order.Status != ReceivingOrderStatus.Deleted
                && lpn.ClosedBy != null && lpn.ClosedAtUtc >= filter.FromUtc && lpn.ClosedAtUtc < filter.ToUtcExclusive
                && (filter.WarehouseId == null || order.WarehouseId == filter.WarehouseId)
                && (filter.UserId == null || lpn.ClosedBy == filter.UserId)
            select new
            {
                lpn.Id, lpn.Code, lpn.CreatedBy, lpn.ClosedBy, lpn.ClosedAtUtc, lpn.OriginalReceivingLocationId,
                order.WarehouseId, OrderId = order.Id, order.Number
            }).ToListAsync(ct);

        return receipts.Select(receipt => new EmployeeMotivationOperation(
            EmployeeMotivationMetric.Receiving, receipt.Id, receipt.WarehouseId, receipt.ClosedBy!,
            receipt.ClosedAtUtc!.Value, EmployeeMotivationDocumentKind.ReceivingOrder, receipt.OrderId)
        {
            Reference = receipt.Code,
            DocumentNumber = receipt.Number,
            StartedBy = receipt.CreatedBy,
            Facts = [new(null, null, receipt.OriginalReceivingLocationId, null, null,
                receipt.ClosedAtUtc.Value, receipt.ClosedBy)]
        }).ToList();
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadPutawaysAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var postedPutaways = db.LicensePlateNumberPutaways.AsNoTracking()
            .Where(x => x.InventoryMovement.PostedAtUtc != null
                && (filter.WarehouseId == null || x.InventoryMovement.WarehouseId == filter.WarehouseId));
        var candidates = postedPutaways
            .Where(x => x.CreatedAtUtc >= filter.FromUtc && x.CreatedAtUtc < filter.ToUtcExclusive
                && (filter.UserId == null || x.CreatedBy == filter.UserId))
            .Select(x => x.LicensePlateNumberId);
        var parts = await (
            from part in postedPutaways
            join order in db.ReceivingOrders.AsNoTracking()
                on part.LicensePlateNumber.ReceivingOrderId equals (Guid?)order.Id
            where candidates.Contains(part.LicensePlateNumberId)
                && part.LicensePlateNumber.Status == LicensePlateNumberStatus.Closed
                && order.Status != ReceivingOrderStatus.Deleted
                && part.LicensePlateNumberItem.DeletedAtUtc == null
                && part.LicensePlateNumberItem.Quantity > 0
                && (filter.WarehouseId == null || order.WarehouseId == filter.WarehouseId)
            select new PutawayPart(part.LicensePlateNumberId, part.LicensePlateNumber.Code,
                part.Id, order.Id, order.Number, order.WarehouseId, part.LicensePlateNumberItem.Quantity,
                part.StockKeepingUnitId, part.SourceStorageLocationId, part.DestinationStorageLocationId,
                part.ExpirationDate, part.Quantity, part.CreatedAtUtc, part.CreatedBy)).ToListAsync(ct);

        var completed = parts.GroupBy(part => part.LpnId)
            .Where(group => group.Sum(part => part.Quantity) == group.First().ReceivedQuantity)
            .Select(group => group.OrderBy(part => part.CreatedAtUtc).ThenBy(part => part.Id).ToArray())
            .Where(group => group[^1].CreatedAtUtc >= filter.FromUtc && group[^1].CreatedAtUtc < filter.ToUtcExclusive)
            .ToArray();
        var tiedLpnIds = completed.Where(HasDifferentAuthorsAtCompletion).Select(group => group[0].LpnId).ToArray();
        var finishingPartIds = await ReadAuditedFinishingPartIdsAsync(db, tiedLpnIds, ct);

        var operations = new List<EmployeeMotivationOperation>();
        foreach (var group in completed)
        {
            var finalPart = group[^1];
            if (HasDifferentAuthorsAtCompletion(group))
            {
                var matchingParts = group.Where(part => part.CreatedAtUtc == finalPart.CreatedAtUtc
                    && finishingPartIds.Contains(part.Id)).Take(2).ToArray();
                if (matchingParts.Length != 1)
                    continue;
                finalPart = matchingParts[0];
            }

            if (filter.UserId is not null && finalPart.CreatedBy != filter.UserId)
                continue;

            operations.Add(new(EmployeeMotivationMetric.Putaway, finalPart.LpnId, finalPart.WarehouseId,
                finalPart.CreatedBy, finalPart.CreatedAtUtc, EmployeeMotivationDocumentKind.ReceivingOrder,
                finalPart.OrderId)
            {
                Reference = finalPart.LpnCode,
                DocumentNumber = finalPart.OrderNumber,
                Facts = group.Select(part => new EmployeeMotivationFact(part.SkuId, part.SourceLocationId,
                    part.DestinationLocationId, part.ExpirationDate, part.Quantity, part.CreatedAtUtc,
                    part.CreatedBy)).ToArray()
            });
        }

        return operations;
    }

    private static bool HasDifferentAuthorsAtCompletion(PutawayPart[] parts) => parts.Any(part =>
        part.CreatedAtUtc == parts[^1].CreatedAtUtc && part.CreatedBy != parts[^1].CreatedBy);

    private static async Task<HashSet<Guid>> ReadAuditedFinishingPartIdsAsync(
        ApplicationDbContext db, Guid[] lpnIds, CancellationToken ct)
    {
        if (lpnIds.Length == 0)
            return [];

        var events = await db.WarehouseAuditEvents.AsNoTracking()
            .Where(x => x.EventType == "receiving.lpn.putaway" && x.LicensePlateNumberId.HasValue
                && lpnIds.Contains(x.LicensePlateNumberId.Value) && x.AfterValuesJson != null)
            .Select(x => x.AfterValuesJson!).ToListAsync(ct);
        var partIds = new HashSet<Guid>();
        foreach (var payload in events)
        {
            try
            {
                using var audit = JsonDocument.Parse(payload);
                var root = audit.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("RemainingQuantity", out var remaining)
                    && remaining.ValueKind == JsonValueKind.Number && remaining.TryGetDecimal(out var value) && value == 0
                    && root.TryGetProperty("PutawayId", out var id)
                    && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var partId))
                    partIds.Add(partId);
            }
            catch (JsonException)
            {
                // An unreadable audit event cannot resolve equal confirmation times.
            }
        }

        return partIds;
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadTransfersAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var movements = await (
            from movement in db.InventoryMovements.AsNoTracking()
            join transfer in db.InventoryTransfers.AsNoTracking() on movement.RecorderId equals (Guid?)transfer.Id
            where movement.RecorderType == RecorderType.InventoryTransfer && movement.ReversedMovementId == null
                && movement.PostedAtUtc >= filter.FromUtc && movement.PostedAtUtc < filter.ToUtcExclusive
                && movement.ConfirmedBy != null && movement.DestinationStorageLocationId != null
                && (transfer.TransitStorageLocationId == null
                    || movement.DestinationStorageLocationId != transfer.TransitStorageLocationId)
                && (filter.WarehouseId == null || movement.WarehouseId == filter.WarehouseId)
                && (filter.UserId == null || movement.ConfirmedBy == filter.UserId)
            select new
            {
                movement.Id, movement.WarehouseId, movement.ConfirmedBy, movement.PostedAtUtc,
                movement.StockKeepingUnitId, movement.SourceStorageLocationId, movement.DestinationStorageLocationId,
                movement.ExpirationDate, movement.Quantity, movement.RecorderLineNumber, TransferId = transfer.Id, transfer.Number
            }).ToListAsync(ct);

        return movements.Select(movement => new EmployeeMotivationOperation(EmployeeMotivationMetric.Transfer,
            movement.Id, movement.WarehouseId, movement.ConfirmedBy!, movement.PostedAtUtc!.Value,
            EmployeeMotivationDocumentKind.InventoryTransfer, movement.TransferId)
        {
            DocumentNumber = movement.Number,
            Reference = movement.RecorderLineNumber is int line ? $"Шаг {line}" : null,
            Facts = [new(movement.StockKeepingUnitId, movement.SourceStorageLocationId,
                movement.DestinationStorageLocationId, movement.ExpirationDate, movement.Quantity,
                movement.PostedAtUtc.Value, movement.ConfirmedBy)]
        }).ToList();
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadReplenishmentsAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var transfers = await (
            from transfer in db.ReplenishmentTransfers.AsNoTracking()
            join cycle in db.ReplenishmentSourceCycles.AsNoTracking() on transfer.ReplenishmentSourceCycleId equals cycle.Id
            join task in db.ReplenishmentTasks.AsNoTracking() on cycle.ReplenishmentTaskId equals task.Id
            join assembly in db.PickingAssemblies.AsNoTracking() on task.PickingAssemblyId equals assembly.Id
            join movement in db.InventoryMovements.AsNoTracking() on transfer.InventoryMovementId equals movement.Id
            where movement.PostedAtUtc != null && movement.RecorderType == RecorderType.ReplenishmentTask
                && transfer.ConfirmedAtUtc >= filter.FromUtc && transfer.ConfirmedAtUtc < filter.ToUtcExclusive
                && (filter.WarehouseId == null || task.WarehouseId == filter.WarehouseId)
                && (filter.UserId == null || transfer.ConfirmedBy == filter.UserId)
            select new
            {
                transfer.Id, transfer.ConfirmedBy, transfer.ConfirmedAtUtc, cycle.SourceStorageLocationId,
                transfer.DestinationStorageLocationId, transfer.ExpirationDate, transfer.Quantity,
                task.WarehouseId, task.StockKeepingUnitId, TaskId = task.Id, task.PickingAssemblyId, assembly.Number
            }).ToListAsync(ct);

        return transfers.Select(transfer => new EmployeeMotivationOperation(EmployeeMotivationMetric.Transfer,
            transfer.Id, transfer.WarehouseId, transfer.ConfirmedBy, transfer.ConfirmedAtUtc,
            EmployeeMotivationDocumentKind.Replenishment, transfer.PickingAssemblyId)
        {
            Reference = transfer.TaskId.ToString("D"),
            DocumentNumber = transfer.Number,
            Facts = [new(transfer.StockKeepingUnitId, transfer.SourceStorageLocationId,
                transfer.DestinationStorageLocationId, transfer.ExpirationDate, transfer.Quantity,
                transfer.ConfirmedAtUtc, transfer.ConfirmedBy)]
        }).ToList();
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadInventoryCountsAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var counts = await db.InventoryCounts.AsNoTracking()
            .Where(count => count.Status == InventoryCountStatus.Posted && count.PostedBy != null
                && count.PostedAtUtc >= filter.FromUtc && count.PostedAtUtc < filter.ToUtcExclusive
                && (filter.WarehouseId == null || count.WarehouseId == filter.WarehouseId)
                && (filter.UserId == null || count.PostedBy == filter.UserId))
            .Select(count => new
            {
                count.Id, count.WarehouseId, count.Number, count.PostedBy, count.PostedAtUtc, count.StorageLocationId,
                HasStock = count.Items.Any(item => item.CountedQuantity > 0)
            }).ToListAsync(ct);

        return counts.Select(count => new EmployeeMotivationOperation(
            count.HasStock ? EmployeeMotivationMetric.InventoryCount : EmployeeMotivationMetric.EmptyInventoryCount,
            count.Id, count.WarehouseId, count.PostedBy!, count.PostedAtUtc!.Value,
            EmployeeMotivationDocumentKind.InventoryCount, count.Id)
        {
            DocumentNumber = count.Number,
            Facts = [new(null, count.StorageLocationId, null, null, null, count.PostedAtUtc.Value, count.PostedBy)]
        }).ToList();
    }

    private sealed record PutawayPart(Guid LpnId, string LpnCode, Guid Id, Guid OrderId, string OrderNumber,
        Guid WarehouseId, decimal ReceivedQuantity, Guid SkuId, Guid SourceLocationId, Guid DestinationLocationId,
        DateOnly? ExpirationDate, decimal Quantity, DateTimeOffset CreatedAtUtc, string CreatedBy);
}
