using Microsoft.EntityFrameworkCore;
using Wms.Application.Inventory.Transfers;
using Wms.Application.Reports;
using Wms.Domain;

namespace Wms.Data;

public sealed partial class EmployeeMotivationReportStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IEmployeeMotivationReportStore
{
    public async Task<EmployeeMotivationSummary> ReadSummaryAsync(EmployeeMotivationFilter filter,
        EmployeeMotivationSort sort, bool descending, int skip, int take, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var operations = await ReadOperationsAsync(db, filter, ct);
        var users = await ReadUsersAsync(db, operations.Select(x => x.UserId), ct);
        var rows = operations.GroupBy(x => x.UserId)
            .Select(group => new EmployeeMotivationSummaryRow(User(users, group.Key), Summarize(group)))
            .ToArray();

        return new EmployeeMotivationSummary(SortRows(rows, sort, descending).Skip(skip).Take(take).ToArray(),
            rows.Length, Summarize(operations));
    }

    public async Task<EmployeeMotivationDetails> ReadDetailsAsync(EmployeeMotivationFilter filter,
        EmployeeMotivationMetric metric, EmployeeMotivationViewer viewer, int skip, int take, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var operations = (await ReadOperationsAsync(db, filter, ct, metric)).Where(x => x.Metric == metric).ToArray();
        var groups = metric == EmployeeMotivationMetric.PickingKg
            ? operations.GroupBy(x => x.DocumentId).Select(group => group.ToArray())
            : operations.Select(x => new[] { x });
        var ordered = groups.OrderByDescending(x => x.Max(operation => operation.OccurredAtUtc))
            .ThenBy(x => x[0].DocumentId).ThenBy(x => x[0].OperationId).ToArray();
        var page = ordered.Skip(skip).Take(take).ToArray();
        var items = await ReadDetailsPageAsync(db, page, metric, viewer, ct);
        var user = await ReadUserAsync(db, filter.UserId!, ct);
        return new EmployeeMotivationDetails(user, items, ordered.Length, Summarize(operations));
    }

    public async Task<IReadOnlyList<EmployeeMotivationUser>> SearchUsersAsync(EmployeeMotivationFilter filter,
        string? text, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Users.AsNoTracking();
        var term = text?.Trim();
        if (!string.IsNullOrEmpty(term))
            query = query.Where(user => user.DisplayName.Contains(term)
                || (user.UserName != null && user.UserName.Contains(term)) || user.Id == term);

        var users = await query.OrderBy(user => user.DisplayName == "" ? user.UserName : user.DisplayName)
            .ThenBy(user => user.Id).Take(10).ToArrayAsync(ct);
        if (users.Length != 0 || string.IsNullOrEmpty(term))
            return users.Select(ToUser).ToArray();

        // Historical facts can outlive the account and remain searchable by its stored identifier.
        var historical = await ReadOperationsAsync(db, filter with { UserId = term }, ct);
        return historical.Count > 0 ? [UnknownUser(term)] : [];
    }

    public async Task<EmployeeMotivationUser> ReadUserAsync(string userId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadUserAsync(db, userId, ct);
    }

    public async Task<EmployeeMotivationWarehouse?> ReadWarehouseAsync(Guid warehouseId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Warehouses.AsNoTracking().Where(x => x.Id == warehouseId)
            .Select(x => new EmployeeMotivationWarehouse(x.Id, x.Name ?? x.Id.ToString())).SingleOrDefaultAsync(ct);
    }

    public async Task<EmployeeMotivationWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await (from user in db.Users.AsNoTracking()
                      join warehouse in db.Warehouses.AsNoTracking() on user.DefaultWarehouseId equals (Guid?)warehouse.Id
                      where user.Id == userId && !warehouse.DeletionMark
                      select new EmployeeMotivationWarehouse(warehouse.Id, warehouse.Name ?? warehouse.Id.ToString()))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<EmployeeMotivationWarehouse>> SearchWarehousesAsync(string? text,
        CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Warehouses.AsNoTracking();
        var term = text?.Trim();
        if (!string.IsNullOrEmpty(term))
            query = query.Where(x => x.Name != null && x.Name.Contains(term));

        return await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Take(10)
            .Select(x => new EmployeeMotivationWarehouse(x.Id, x.Name ?? x.Id.ToString())).ToListAsync(ct);
    }

    private static async Task<List<EmployeeMotivationOperation>> ReadOperationsAsync(ApplicationDbContext db,
        EmployeeMotivationFilter filter, CancellationToken ct, EmployeeMotivationMetric? metric = null)
    {
        var operations = await ReadWarehouseOperationsAsync(db, filter, metric, ct);
        if (metric is null or EmployeeMotivationMetric.Picking or EmployeeMotivationMetric.WeightPicking
            or EmployeeMotivationMetric.PalletPicking or EmployeeMotivationMetric.PickingKg)
            operations.AddRange(await EmployeeMotivationPickingQueries.ReadAsync(db, filter, ct));
        return operations;
    }

    private static EmployeeMotivationTotals Summarize(IEnumerable<EmployeeMotivationOperation> operations)
    {
        var counts = new Dictionary<EmployeeMotivationMetric, int>();
        var weight = 0d;
        var weightComplete = true;
        var pickingComplete = true;
        foreach (var operation in operations)
        {
            if (operation.Metric == EmployeeMotivationMetric.PickingKg)
            {
                weight += operation.WeightKg.GetValueOrDefault();
                weightComplete &= operation.WeightKg.HasValue;
                pickingComplete &= !operation.HasIncompletePickingHistory;
            }
            else
            {
                counts[operation.Metric] = counts.GetValueOrDefault(operation.Metric) + 1;
            }
        }

        return new EmployeeMotivationTotals(counts, weight, weightComplete, !pickingComplete);
    }

    private static IEnumerable<EmployeeMotivationSummaryRow> SortRows(EmployeeMotivationSummaryRow[] rows,
        EmployeeMotivationSort sort, bool descending)
    {
        if (sort == EmployeeMotivationSort.User)
            return (descending ? rows.OrderByDescending(x => x.User.Name) : rows.OrderBy(x => x.User.Name))
                .ThenBy(x => x.User.Id, StringComparer.Ordinal);

        var metric = sort switch
        {
            EmployeeMotivationSort.Receiving => EmployeeMotivationMetric.Receiving,
            EmployeeMotivationSort.Putaway => EmployeeMotivationMetric.Putaway,
            EmployeeMotivationSort.Transfer => EmployeeMotivationMetric.Transfer,
            EmployeeMotivationSort.Picking => EmployeeMotivationMetric.Picking,
            EmployeeMotivationSort.WeightPicking => EmployeeMotivationMetric.WeightPicking,
            EmployeeMotivationSort.PalletPicking => EmployeeMotivationMetric.PalletPicking,
            EmployeeMotivationSort.InventoryCount => EmployeeMotivationMetric.InventoryCount,
            EmployeeMotivationSort.EmptyInventoryCount => EmployeeMotivationMetric.EmptyInventoryCount,
            EmployeeMotivationSort.PickingKg => EmployeeMotivationMetric.PickingKg,
            _ => (EmployeeMotivationMetric?)null
        };
        double Value(EmployeeMotivationSummaryRow row) => metric switch
        {
            null => row.Totals.Total,
            EmployeeMotivationMetric.PickingKg => row.Totals.KnownWeightKg,
            _ => row.Totals.GetCount(metric.Value)
        };
        return (descending ? rows.OrderByDescending(Value) : rows.OrderBy(Value))
            .ThenBy(x => x.User.Name).ThenBy(x => x.User.Id, StringComparer.Ordinal);
    }

    private static async Task<IReadOnlyList<EmployeeMotivationDetailRow>> ReadDetailsPageAsync(ApplicationDbContext db,
        EmployeeMotivationOperation[][] groups, EmployeeMotivationMetric metric, EmployeeMotivationViewer viewer,
        CancellationToken ct)
    {
        if (groups.Length == 0)
            return [];

        var operations = groups.SelectMany(x => x).ToArray();
        var warehouseIds = operations.Select(x => x.WarehouseId).Distinct().ToArray();
        var warehouseNames = await db.Warehouses.AsNoTracking().Where(x => warehouseIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var transferIds = operations.Where(x => x.DocumentKind == EmployeeMotivationDocumentKind.InventoryTransfer)
            .Select(x => x.DocumentId).Distinct().ToArray();
        HashSet<Guid> visibleTransfers = viewer.CanOpenWarehouseDocuments && transferIds.Length > 0
            ? (await InventoryTransferQueryStore.Visible(db, db.InventoryTransfers.AsNoTracking(),
                new TransferViewer(viewer.UserId, viewer.CanOpenOtherTransit))
                .Where(x => transferIds.Contains(x.Id)).Select(x => x.Id).ToArrayAsync(ct)).ToHashSet()
            : [];

        bool CanOpen(EmployeeMotivationOperation operation) => viewer.CanOpenWarehouseDocuments
            && (operation.DocumentKind != EmployeeMotivationDocumentKind.InventoryTransfer
                || visibleTransfers.Contains(operation.DocumentId));

        var visibleFacts = operations.Where(CanOpen).SelectMany(x => x.Facts).ToArray();
        var skuIds = visibleFacts.Select(x => x.SkuId).OfType<Guid>().Distinct().ToArray();
        var skuNames = await db.StockKeepingUnits.AsNoTracking().Where(x => skuIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? x.ArticleNumber ?? x.Code, ct);
        var locationIds = visibleFacts.SelectMany(x => new[] { x.SourceLocationId, x.DestinationLocationId })
            .OfType<Guid>().Distinct().ToArray();
        var locationCodes = await db.StorageLocations.AsNoTracking().Where(x => locationIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var users = await ReadUsersAsync(db, operations.SelectMany(x => new[] { x.UserId, x.StartedBy })
            .Concat(visibleFacts.Select(x => x.UserId)).OfType<string>(), ct);
        var orders = metric == EmployeeMotivationMetric.PickingKg && viewer.CanOpenWarehouseDocuments
            ? await ReadShippingOrdersAsync(db, operations, skuIds, ct)
            : null;

        return groups.Select(group =>
        {
            var operation = group[0];
            var canOpen = CanOpen(operation);
            var totals = Summarize(group);
            EmployeeMotivationFactDetail[] details = canOpen
                ? group.SelectMany(x => x.Facts).OrderBy(x => x.OccurredAtUtc).Select(fact =>
                    new EmployeeMotivationFactDetail(Name(skuNames, fact.SkuId),
                        Address(locationCodes, fact.SourceLocationId), Address(locationCodes, fact.DestinationLocationId),
                        fact.ExpirationDate, fact.Quantity, fact.OccurredAtUtc,
                        fact.UserId is { } actor ? User(users, actor).Name : null)).ToArray()
                : [];
            EmployeeMotivationShippingOrder[] shipping = orders is null ? [] : group.SelectMany(x => x.Facts).Select(x => x.SkuId).OfType<Guid>()
                .Distinct().SelectMany(sku => orders[(operation.DocumentId, sku)])
                .DistinctBy(x => x.Id).OrderBy(x => x.Number).ThenBy(x => x.Id).ToArray();
            return new EmployeeMotivationDetailRow(group.Max(x => x.OccurredAtUtc),
                warehouseNames.GetValueOrDefault(operation.WarehouseId) ?? operation.WarehouseId.ToString(),
                canOpen ? operation.Reference : null,
                canOpen ? new EmployeeMotivationDocument(operation.DocumentKind, operation.DocumentId, operation.DocumentNumber) : null,
                canOpen && operation.StartedBy is { } starter ? User(users, starter).Name : null,
                User(users, operation.UserId).Name, totals.Total, totals.KnownWeightKg, totals.IsWeightComplete, details, shipping);
        }).ToArray();
    }

    private static async Task<ILookup<(Guid Assembly, Guid Sku), EmployeeMotivationShippingOrder>> ReadShippingOrdersAsync(
        ApplicationDbContext db, EmployeeMotivationOperation[] operations, Guid[] skuIds, CancellationToken ct)
    {
        var assemblyIds = operations.Select(x => x.DocumentId).Distinct().ToArray();
        var orders = await (from allocation in db.PickingAllocations.AsNoTracking()
                            join order in db.ShippingOrders.AsNoTracking() on allocation.ShippingOrderId equals order.Id
                            where assemblyIds.Contains(allocation.PickingAssemblyId)
                                && skuIds.Contains(allocation.StockKeepingUnitId) && allocation.Quantity > 0
                            select new { allocation.PickingAssemblyId, allocation.StockKeepingUnitId, order.Id, order.Number })
            .ToArrayAsync(ct);
        return orders.ToLookup(x => (x.PickingAssemblyId, x.StockKeepingUnitId),
            x => new EmployeeMotivationShippingOrder(x.Id, x.Number));
    }

    private static string? Name(Dictionary<Guid, string?> names, Guid? id) =>
        id is Guid key ? names.GetValueOrDefault(key) ?? key.ToString() : null;

    private static string? Address(Dictionary<Guid, string> locationCodes, Guid? id) =>
        id is Guid key ? (locationCodes.TryGetValue(key, out var code)
            ? StorageLocationAddress.Format(code) : key.ToString()) : null;

    private static async Task<Dictionary<string, EmployeeMotivationUser>> ReadUsersAsync(
        ApplicationDbContext db, IEnumerable<string> ids, CancellationToken ct)
    {
        var keys = ids.Distinct(StringComparer.Ordinal).ToArray();
        var users = await db.Users.AsNoTracking().Where(x => keys.Contains(x.Id)).ToListAsync(ct);
        return users.Select(ToUser).ToDictionary(x => x.Id, StringComparer.Ordinal);
    }

    private static async Task<EmployeeMotivationUser> ReadUserAsync(ApplicationDbContext db, string id, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return user is null ? UnknownUser(id) : ToUser(user);
    }

    private static EmployeeMotivationUser User(Dictionary<string, EmployeeMotivationUser> users, string id) =>
        users.GetValueOrDefault(id) ?? UnknownUser(id);

    private static EmployeeMotivationUser ToUser(ApplicationUser user) => new(user.Id, user.GetDisplayName(), user.UserName);

    private static EmployeeMotivationUser UnknownUser(string id) => new(id, $"Удаленный пользователь ({id})", null);
}
