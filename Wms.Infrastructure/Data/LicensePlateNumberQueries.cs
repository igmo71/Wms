using Microsoft.EntityFrameworkCore;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public enum LicensePlateNumberPlacement
{
    NotPlaced,
    PartiallyPlaced,
    FullyPlaced
}

public sealed record LicensePlateNumberListFilter(
    string? Code,
    LicensePlateNumberStatus? Status,
    string? OrderNumber,
    Guid? WarehouseId,
    string? ResponsibleUserId,
    string? SkuSearch,
    LicensePlateNumberPlacement? Placement,
    DateTime? ClosedFrom,
    DateTime? ClosedTo);

public sealed record LicensePlateNumberListItem(
    Guid SkuId, string? SkuName, string? SkuCode, decimal Quantity,
    string? UnitOfMeasure, DateOnly? ExpirationDate);

public sealed record LicensePlateNumberListRow(
    Guid Id, string Code, LicensePlateNumberStatus Status, Guid BatchId,
    DateTimeOffset IssuedAtUtc, string IssuedBy,
    Guid? OrderId, string? OrderNumber, ReceivingOrderStatus? OrderStatus,
    Guid? WarehouseId, string? WarehouseName, string? ResponsibleUserId,
    string? ClosedBy, DateTimeOffset? ClosedAtUtc, LicensePlateNumberListItem? Item,
    LicensePlateNumberPlacement? Placement);

public sealed class LicensePlateNumberQueries(IDbContextFactory<ApplicationDbContext> factory)
{
    public async Task<(IReadOnlyList<LicensePlateNumberListRow> Items, int TotalBatches)> ListByBatchAsync(
        LicensePlateNumberListFilter filter, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.LicensePlateNumbers.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(filter.Code))
        {
            var code = filter.Code.Trim();
            query = query.Where(x => x.Code.Contains(code));
        }
        if (filter.Status is { } status)
            query = query.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(filter.OrderNumber))
        {
            var number = filter.OrderNumber.Trim();
            query = query.Where(x => x.ReceivingOrder != null && x.ReceivingOrder.Number.Contains(number));
        }
        if (filter.WarehouseId is Guid warehouseId)
            query = query.Where(x => x.ReceivingOrder != null && x.ReceivingOrder.WarehouseId == warehouseId);
        if (!string.IsNullOrWhiteSpace(filter.ResponsibleUserId))
            query = query.Where(x => x.ResponsibleUserId == filter.ResponsibleUserId);
        if (!string.IsNullOrWhiteSpace(filter.SkuSearch))
        {
            var search = filter.SkuSearch.Trim();
            query = query.Where(x => x.Items.Any(item => item.DeletedAtUtc == null
                && (item.StockKeepingUnit.Name != null && item.StockKeepingUnit.Name.Contains(search)
                    || item.StockKeepingUnit.Code != null && item.StockKeepingUnit.Code.Contains(search))));
        }

        if (filter.ClosedFrom is DateTime from && filter.ClosedTo is DateTime to && from.Date > to.Date)
            return ([], 0);
        if (filter.ClosedFrom is DateTime dateFrom)
        {
            var fromUtc = StartOfLocalDayUtc(dateFrom);
            query = query.Where(x => x.ClosedAtUtc >= fromUtc);
        }
        if (filter.ClosedTo is DateTime dateTo)
        {
            query = query.Where(x => x.ClosedAtUtc != null);
            if (dateTo.Date < DateTime.MaxValue.Date)
            {
                var throughUtc = StartOfLocalDayUtc(dateTo.Date.AddDays(1));
                query = query.Where(x => x.ClosedAtUtc < throughUtc);
            }
        }

        var rows = query.Select(label => new
        {
            Label = label,
            Placement = label.ReceivingOrderId == null
                || label.Status != LicensePlateNumberStatus.Closed && label.ClosedAtUtc == null
                    && !(label.Status == LicensePlateNumberStatus.Deleted
                        && db.InventoryMovements.Any(movement =>
                            movement.LicensePlateNumberId == label.Id
                            && movement.RecorderType == RecorderType.ReceivingOrder
                            && movement.RecorderId == label.ReceivingOrderId
                            && movement.PostedAtUtc != null && movement.ReversedMovementId == null))
                ? (LicensePlateNumberPlacement?)null
                : !label.Putaways.Any() ? LicensePlateNumberPlacement.NotPlaced
                : label.Putaways.Sum(x => x.Quantity) < label.Items
                    .Where(x => x.DeletedAtUtc == null).Sum(x => x.Quantity)
                    ? LicensePlateNumberPlacement.PartiallyPlaced
                    : LicensePlateNumberPlacement.FullyPlaced
        });
        if (filter.Placement is { } placement)
            rows = rows.Where(x => x.Placement == placement);

        var batches = rows.GroupBy(x => x.Label.BatchId)
            .Select(group => new { BatchId = group.Key, LatestCode = group.Max(x => x.Label.Code) });
        var total = await batches.CountAsync(ct);
        var page = batches.OrderByDescending(x => x.LatestCode)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 5));
        var items = await (
            from row in rows
            join batch in page on row.Label.BatchId equals batch.BatchId
            join item in db.LicensePlateNumberItems.AsNoTracking().Where(x => x.DeletedAtUtc == null)
                on row.Label.Id equals item.LicensePlateNumberId into activeItems
            from item in activeItems.DefaultIfEmpty()
            orderby batch.LatestCode descending, row.Label.Code descending
            select new LicensePlateNumberListRow(
                row.Label.Id, row.Label.Code, row.Label.Status, row.Label.BatchId,
                row.Label.Batch.IssuedAtUtc, row.Label.Batch.IssuedBy,
                row.Label.ReceivingOrderId,
                row.Label.ReceivingOrder == null ? null : row.Label.ReceivingOrder.Number,
                row.Label.ReceivingOrder == null ? (ReceivingOrderStatus?)null : row.Label.ReceivingOrder.Status,
                row.Label.ReceivingOrder == null ? (Guid?)null : row.Label.ReceivingOrder.WarehouseId,
                row.Label.ReceivingOrder == null || row.Label.ReceivingOrder.Warehouse == null
                    ? null : row.Label.ReceivingOrder.Warehouse.Name,
                row.Label.ResponsibleUserId, row.Label.ClosedBy, row.Label.ClosedAtUtc,
                item == null ? null : new LicensePlateNumberListItem(
                    item.StockKeepingUnitId, item.StockKeepingUnit.Name, item.StockKeepingUnit.Code,
                    item.Quantity, item.StockKeepingUnit.BaseUnitOfMeasure == null ? null
                        : item.StockKeepingUnit.BaseUnitOfMeasure.Description
                            ?? item.StockKeepingUnit.BaseUnitOfMeasure.Abbreviation
                            ?? item.StockKeepingUnit.BaseUnitOfMeasure.Name,
                    item.ExpirationDate),
                row.Placement))
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<string>> ListResponsibleUserIdsAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.LicensePlateNumbers.AsNoTracking()
            .Where(x => x.ResponsibleUserId != null)
            .Select(x => x.ResponsibleUserId!)
            .Distinct()
            .ToArrayAsync(ct);
    }

    private static DateTimeOffset StartOfLocalDayUtc(DateTime date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified),
            TimeZoneInfo.Local), TimeSpan.Zero);

    public async Task<IReadOnlyList<LicensePlateNumber>> GetForPrintAsync(Guid id, bool batch, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.LicensePlateNumbers.AsNoTracking().Include(x => x.Batch)
            .Where(x => batch ? x.BatchId == id : x.Id == id).OrderBy(x => x.Code).ToListAsync(ct);
    }
}
