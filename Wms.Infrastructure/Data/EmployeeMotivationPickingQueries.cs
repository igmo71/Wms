using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

internal static class EmployeeMotivationPickingQueries
{
    private const string PalletHeld = "picking.pallet.held";
    private const string PalletReturned = "picking.pallet.returned";

    internal static async Task<List<EmployeeMotivationOperation>> ReadAsync(
        ApplicationDbContext db, EmployeeMotivationFilter filter, CancellationToken ct)
    {
        var positiveEntries = db.PickingEntries.AsNoTracking().Where(entry => entry.Quantity > 0);
        var periodEntries = positiveEntries.Where(entry => entry.ConfirmedAtUtc >= filter.FromUtc
            && entry.ConfirmedAtUtc < filter.ToUtcExclusive);
        var entries = await (
            from entry in positiveEntries
            join assembly in db.PickingAssemblies.AsNoTracking() on entry.PickingAssemblyId equals assembly.Id
            join sku in db.StockKeepingUnits.AsNoTracking() on entry.StockKeepingUnitId equals sku.Id
            where assembly.Status == PickingAssemblyStatus.Closed
                && (filter.WarehouseId == null || entry.WarehouseId == filter.WarehouseId)
                && periodEntries.Any(candidate => candidate.PickingAssemblyId == entry.PickingAssemblyId
                    && candidate.StorageLocationId == entry.StorageLocationId
                    && candidate.StockKeepingUnitId == entry.StockKeepingUnitId)
            select new ReportEntry(entry, assembly.Number, assembly.ClosedAtUtc, sku, sku.BaseUnitOfMeasure))
            .ToListAsync(ct);

        if (entries.Count == 0)
            return [];

        var assemblyIds = entries.Select(row => row.Entry.PickingAssemblyId).Distinct().ToArray();
        var audit = await db.WarehouseAuditEvents.AsNoTracking()
            .Where(item => item.PickingAssemblyId.HasValue && assemblyIds.Contains(item.PickingAssemblyId.Value)
                && (item.EventType == PalletHeld || item.EventType == PalletReturned))
            .Select(item => new
            {
                item.Id, item.PickingAssemblyId, item.OccurredAtUtc, item.EventType,
                item.StockKeepingUnitId, item.StorageLocationId, item.AfterValuesJson
            })
            .ToListAsync(ct);
        var auditByAssembly = audit.ToLookup(item => item.PickingAssemblyId!.Value,
            item => new PalletEvent(item.Id, item.OccurredAtUtc, item.EventType == PalletHeld,
                item.StockKeepingUnitId, ReadLocationId(item.StorageLocationId, item.AfterValuesJson)));

        var operations = new List<EmployeeMotivationOperation>();
        foreach (var assembly in entries.GroupBy(row => row.Entry.PickingAssemblyId))
        {
            var history = auditByAssembly[assembly.Key];
            var hasUnlocatedEvent = history.Any(item => item.LocationId is null);
            var historyByLocation = history.ToLookup(item => item.LocationId);
            foreach (var location in assembly.GroupBy(row => row.Entry.StorageLocationId))
            {
                var intervals = hasUnlocatedEvent ? null : ReadPalletIntervals(historyByLocation[location.Key]);
                var classified = location.Select(row => Classify(row, intervals)).ToArray();
                AddOperations(operations, classified, filter);
            }
        }

        return operations;
    }

    private static void AddOperations(List<EmployeeMotivationOperation> operations,
        IReadOnlyList<ClassifiedEntry> entries, EmployeeMotivationFilter filter)
    {
        var incomplete = entries.Where(row => row.HasIncompleteHistory)
            .Select(row => row.Row.Entry.Id).ToHashSet();

        foreach (var group in entries.Where(row => row.PalletId.HasValue).GroupBy(row => row.PalletId!.Value))
        {
            var picks = OrderEntries(group.Select(row => row.Row)).ToArray();
            var last = picks[^1];
            var differentActorsAtLastConfirmation = picks.Any(row =>
                row.Entry.ConfirmedAtUtc == last.Entry.ConfirmedAtUtc
                && row.Entry.ConfirmedBy != last.Entry.ConfirmedBy);
            if (group.Any(row => row.HasIncompleteHistory) || differentActorsAtLastConfirmation)
            {
                incomplete.UnionWith(picks.Select(row => row.Entry.Id));
                continue;
            }

            if (Matches(last.Entry, filter))
                operations.Add(CreateOperation(EmployeeMotivationMetric.PalletPicking, group.Key, last, picks));
        }

        var ordinaryGroups = entries.Where(row => row.PalletId is null && !row.HasIncompleteHistory)
            .Select(row => row.Row)
            .GroupBy(row => (row.Entry.StockKeepingUnitId, row.Entry.ConfirmedBy));
        foreach (var group in ordinaryGroups)
        {
            var picks = OrderEntries(group).ToArray();
            var first = picks[0];
            if (!Matches(first.Entry, filter))
                continue;

            var metric = IsKilogram(first.Unit) ? EmployeeMotivationMetric.WeightPicking : EmployeeMotivationMetric.Picking;
            operations.Add(CreateOperation(metric, first.Entry.Id, first, picks));
        }

        foreach (var row in entries.Select(item => item.Row).Where(row => Matches(row.Entry, filter)))
        {
            operations.Add(CreateOperation(EmployeeMotivationMetric.PickingKg, row.Entry.Id, row, [row]) with
            {
                WeightKg = WeightCalculation.CalculateKg(row.Entry.Quantity, row.Sku),
                HasIncompletePickingHistory = incomplete.Contains(row.Entry.Id)
            });
        }
    }

    private static IOrderedEnumerable<ReportEntry> OrderEntries(IEnumerable<ReportEntry> rows) =>
        rows.OrderBy(row => row.Entry.ConfirmedAtUtc).ThenBy(row => row.Entry.Id);

    private static bool Matches(PickingEntry entry, EmployeeMotivationFilter filter) =>
        entry.ConfirmedAtUtc >= filter.FromUtc && entry.ConfirmedAtUtc < filter.ToUtcExclusive
        && (filter.UserId is null || entry.ConfirmedBy == filter.UserId);

    private static EmployeeMotivationOperation CreateOperation(EmployeeMotivationMetric metric,
        Guid operationId, ReportEntry representative, IReadOnlyList<ReportEntry> rows)
    {
        var entry = representative.Entry;
        return new EmployeeMotivationOperation(metric, operationId, entry.WarehouseId,
            entry.ConfirmedBy, entry.ConfirmedAtUtc, EmployeeMotivationDocumentKind.PickingAssembly,
            entry.PickingAssemblyId)
        {
            DocumentNumber = representative.AssemblyNumber,
            Facts = rows.Select(row => new EmployeeMotivationFact(row.Entry.StockKeepingUnitId,
                row.Entry.StorageLocationId, null, row.Entry.ExpirationDate, row.Entry.Quantity,
                row.Entry.ConfirmedAtUtc, row.Entry.ConfirmedBy)).ToArray()
        };
    }

    private static ClassifiedEntry Classify(ReportEntry row, IReadOnlyList<PalletInterval>? intervals)
    {
        var time = row.Entry.ConfirmedAtUtc;
        if (intervals is null || time > row.ClosedAtUtc)
            return new ClassifiedEntry(row, null, true);

        var interval = intervals.SingleOrDefault(item => item.HeldAtUtc <= time
            && (item.ReturnedAtUtc is null || time <= item.ReturnedAtUtc));
        if (interval is null)
            return new ClassifiedEntry(row, null, false);

        // A returned hold cannot retain any positive picks.
        return new ClassifiedEntry(row, interval.Id,
            interval.ReturnedAtUtc.HasValue || interval.SkuId != row.Entry.StockKeepingUnitId);
    }

    private static IReadOnlyList<PalletInterval>? ReadPalletIntervals(IEnumerable<PalletEvent> events)
    {
        var intervals = new List<PalletInterval>();
        PalletInterval? active = null;
        DateTimeOffset? previousTime = null;
        foreach (var item in events.OrderBy(item => item.Time))
        {
            if (item.Time == previousTime)
                return null;
            previousTime = item.Time;

            if (item.IsHold)
            {
                if (active is not null || item.SkuId is not Guid skuId)
                    return null;
                active = new PalletInterval(item.Id, skuId, item.Time, null);
            }
            else
            {
                if (active is null)
                    return null;
                intervals.Add(active with { ReturnedAtUtc = item.Time });
                active = null;
            }
        }

        if (active is not null)
            intervals.Add(active);

        return intervals;
    }

    private static Guid? ReadLocationId(Guid? locationId, string? json)
    {
        if (json is null)
            return locationId;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("LocationId", out var property))
                return locationId;
            if (property.ValueKind != JsonValueKind.String || !property.TryGetGuid(out var id)
                || id == Guid.Empty || (locationId.HasValue && locationId != id))
                return null;
            return id;
        }
        catch (JsonException)
        {
            return locationId;
        }
    }

    private static bool IsKilogram(UnitOfMeasure? unit)
    {
        var abbreviation = unit?.Abbreviation?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(abbreviation)
            ? unit?.Name?.Trim().ToLowerInvariant() is "килограмм" or "kilogram"
            : abbreviation is "кг" or "kg";
    }

    private sealed record ReportEntry(PickingEntry Entry, string AssemblyNumber, DateTimeOffset? ClosedAtUtc,
        StockKeepingUnit Sku, UnitOfMeasure? Unit);

    private sealed record PalletEvent(Guid Id, DateTimeOffset Time, bool IsHold, Guid? SkuId, Guid? LocationId);

    private sealed record PalletInterval(Guid Id, Guid SkuId, DateTimeOffset HeldAtUtc, DateTimeOffset? ReturnedAtUtc);

    private sealed record ClassifiedEntry(ReportEntry Row, Guid? PalletId, bool HasIncompleteHistory);
}
