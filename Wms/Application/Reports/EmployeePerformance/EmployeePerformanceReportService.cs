using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Reports.EmployeePerformance;

public sealed class EmployeePerformanceReportService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<EmployeePerformanceSummaryResult> GetSummaryAsync(
        EmployeePerformanceSummaryQuery reportQuery,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var documents = ApplyCommonFilters(BuildDocuments(dbContext), reportQuery);

        var summaryQuery = documents
            .GroupBy(x => new
            {
                x.WarehouseId,
                x.WarehouseName,
                x.UserId,
                x.UserName
            })
            .Select(group => new EmployeePerformanceSummaryItem
            {
                WarehouseId = group.Key.WarehouseId,
                WarehouseName = group.Key.WarehouseName,
                UserId = group.Key.UserId,
                UserName = group.Key.UserName,
                DocumentCount = group.Count(),
                PositiveLineCount = group.Sum(x => x.PositiveLineCount),
                KnownFactWeightKg = group.Sum(x => x.KnownFactWeightKg),
                IsFactWeightComplete = !group.Any(x => !x.IsFactWeightComplete)
            });

        var storeDocuments = await ReadStoreDocumentsAsync(dbContext, reportQuery, null, null, ct);
        if (storeDocuments.Count > 0)
        {
            var combinedSummary = (await summaryQuery.ToListAsync(ct))
                .Concat(storeDocuments.Select(item => new EmployeePerformanceSummaryItem
                {
                    WarehouseId = item.WarehouseId, WarehouseName = item.WarehouseName,
                    UserId = item.UserId, UserName = item.UserName,
                    DocumentCount = 1,
                    PositiveLineCount = item.PositiveLineCount,
                    KnownFactWeightKg = item.KnownFactWeightKg,
                    IsFactWeightComplete = item.IsFactWeightComplete
                }))
                .GroupBy(item => new { item.WarehouseId, item.WarehouseName, item.UserId, item.UserName })
                .Select(group => new EmployeePerformanceSummaryItem
                {
                    WarehouseId = group.Key.WarehouseId, WarehouseName = group.Key.WarehouseName,
                    UserId = group.Key.UserId, UserName = group.Key.UserName,
                    DocumentCount = group.Sum(item => item.DocumentCount),
                    PositiveLineCount = group.Sum(item => item.PositiveLineCount),
                    KnownFactWeightKg = group.Sum(item => item.KnownFactWeightKg),
                    IsFactWeightComplete = group.All(item => item.IsFactWeightComplete)
                }).ToArray();
            return new EmployeePerformanceSummaryResult
            {
                Items = ApplySummarySorting(combinedSummary.AsQueryable(), reportQuery.SortBy, reportQuery.SortDescending)
                    .Skip(reportQuery.Skip).Take(reportQuery.Take).ToList(),
                TotalItems = combinedSummary.Length,
                Totals = new EmployeePerformanceTotals
                {
                    DocumentCount = combinedSummary.Sum(item => item.DocumentCount),
                    PositiveLineCount = combinedSummary.Sum(item => item.PositiveLineCount),
                    KnownFactWeightKg = combinedSummary.Sum(item => item.KnownFactWeightKg),
                    IsFactWeightComplete = combinedSummary.All(item => item.IsFactWeightComplete)
                }
            };
        }

        var totalItems = await summaryQuery.CountAsync(ct);
        var documentCount = await documents.CountAsync(ct);
        var positiveLineCount = await documents
            .SumAsync(x => (int?)x.PositiveLineCount, ct) ?? 0;
        var knownFactWeightKg = await documents
            .SumAsync(x => (double?)x.KnownFactWeightKg, ct) ?? 0;
        var isFactWeightComplete = !await documents
            .AnyAsync(x => !x.IsFactWeightComplete, ct);

        var items = await ApplySummarySorting(
                summaryQuery,
                reportQuery.SortBy,
                reportQuery.SortDescending)
            .Skip(reportQuery.Skip)
            .Take(reportQuery.Take)
            .ToListAsync(ct);

        return new EmployeePerformanceSummaryResult
        {
            Items = items,
            TotalItems = totalItems,
            Totals = new EmployeePerformanceTotals
            {
                DocumentCount = documentCount,
                PositiveLineCount = positiveLineCount,
                KnownFactWeightKg = knownFactWeightKg,
                IsFactWeightComplete = isFactWeightComplete
            }
        };
    }

    public async Task<EmployeePerformanceDetailsResult> GetDetailsAsync(
        EmployeePerformanceDetailsQuery reportQuery,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var commonQuery = new EmployeePerformanceSummaryQuery
        {
            WarehouseId = reportQuery.WarehouseId,
            UserId = reportQuery.UserId,
            DateFrom = reportQuery.DateFrom,
            DateTo = reportQuery.DateTo
        };

        var documents = ApplyCommonFilters(BuildDocuments(dbContext), commonQuery);

        if (reportQuery.DocumentType is EmployeePerformanceDocumentType documentType)
            documents = documents.Where(x => x.DocumentType == documentType);

        if (!string.IsNullOrWhiteSpace(reportQuery.SearchString))
            documents = documents.Where(x => x.Number != null
                && x.Number.Contains(reportQuery.SearchString));

        var storeDocuments = await ReadStoreDocumentsAsync(dbContext, commonQuery, reportQuery.DocumentType,
            reportQuery.SearchString, ct);
        int totalItems;
        if (storeDocuments.Count > 0)
        {
            var addressDocuments = await documents.ToListAsync(ct);
            totalItems = addressDocuments.Count + storeDocuments.Count;
            documents = addressDocuments.Concat(storeDocuments).AsQueryable();
        }
        else
            totalItems = await documents.CountAsync(ct);

        var projected = documents.Select(x => new EmployeePerformanceDocumentItem
        {
            DocumentType = x.DocumentType,
            DocumentId = x.DocumentId,
            Number = x.Number,
            DocumentDate = x.DocumentDate,
            WarehouseId = x.WarehouseId,
            WarehouseName = x.WarehouseName,
            PositiveLineCount = x.PositiveLineCount,
            KnownFactWeightKg = x.KnownFactWeightKg,
            IsFactWeightComplete = x.IsFactWeightComplete,
            StartedAtUtc = x.StartedAtUtc,
            CompletedAtUtc = x.CompletedAtUtc,
            DurationMinutes = x.DurationMinutes
        });

        var page = ApplyDetailsSorting(
                projected,
                reportQuery.SortBy,
                reportQuery.SortDescending)
            .Skip(reportQuery.Skip)
            .Take(reportQuery.Take);

        return new EmployeePerformanceDetailsResult
        {
            Items = storeDocuments.Count > 0 ? page.ToList() : await page.ToListAsync(ct),
            TotalItems = totalItems
        };
    }

    public async Task<List<EmployeePerformanceUserOption>> SearchUsersAsync(
        EmployeePerformanceUserSearchQuery searchQuery,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var filters = new EmployeePerformanceSummaryQuery
        {
            WarehouseId = searchQuery.WarehouseId,
            DateFrom = searchQuery.DateFrom,
            DateTo = searchQuery.DateTo
        };
        var pickingUsers = ApplyCommonFilters(BuildDocuments(dbContext), filters).Select(item => new { item.UserId, item.UserName });
        var storeUsers =
            from completion in StoreCompletions(dbContext, filters)
            from user in dbContext.Users.Where(item => item.Id == completion.OperatorUserId).DefaultIfEmpty()
            select new
            {
                UserId = completion.OperatorUserId,
                UserName = user != null && !string.IsNullOrWhiteSpace(user.DisplayName) ? user.DisplayName
                    : user != null && user.UserName != null ? user.UserName : "Удаленный пользователь (" + completion.OperatorUserId + ")"
            };
        var users = pickingUsers.Concat(storeUsers);

        if (!string.IsNullOrWhiteSpace(searchQuery.SearchString))
            users = users.Where(x => x.UserName.Contains(searchQuery.SearchString)
                || x.UserId.Contains(searchQuery.SearchString));

        return await users
            .GroupBy(x => new { x.UserId, x.UserName })
            .Select(group => new EmployeePerformanceUserOption
            {
                Id = group.Key.UserId,
                Name = group.Key.UserName
            })
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Take(searchQuery.Take)
            .ToListAsync(ct);
    }

    public async Task<string> GetUserNameAsync(string userId, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var userName = await dbContext.Users
            .AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => string.IsNullOrWhiteSpace(x.DisplayName)
                ? x.UserName
                : x.DisplayName)
            .SingleOrDefaultAsync(ct);

        return userName ?? GetDeletedUserName(userId);
    }

    private static IQueryable<EmployeePerformanceDocumentProjection> BuildDocuments(
        ApplicationDbContext dbContext)
    {
        var facts =
            from entry in dbContext.PickingEntries.AsNoTracking()
            where entry.Quantity > 0
            join assembly in dbContext.PickingAssemblies.AsNoTracking()
                on entry.PickingAssemblyId equals assembly.Id
            where assembly.Status == PickingAssemblyStatus.Closed
            join warehouse in dbContext.Warehouses.AsNoTracking()
                on assembly.WarehouseId equals warehouse.Id
            join sku in dbContext.StockKeepingUnits.AsNoTracking()
                on entry.StockKeepingUnitId equals sku.Id
            group new { entry.Quantity, entry.ConfirmedAtUtc, sku.WeightKg } by new
            {
                assembly.Id, assembly.Number, assembly.CreatedAtUtc,
                assembly.WarehouseId, WarehouseName = warehouse.Name,
                entry.ConfirmedBy
            } into groupByWorker
            select new
            {
                groupByWorker.Key.Id,
                groupByWorker.Key.Number,
                groupByWorker.Key.CreatedAtUtc,
                groupByWorker.Key.WarehouseId,
                groupByWorker.Key.WarehouseName,
                groupByWorker.Key.ConfirmedBy,
                PositiveLineCount = groupByWorker.Count(),
                KnownFactWeightKg = groupByWorker.Sum(x => x.WeightKg != null
                    ? (double)x.Quantity * x.WeightKg.Value : 0d),
                IsFactWeightComplete = groupByWorker.Count(x => x.WeightKg == null) == 0,
                StartedAtUtc = groupByWorker.Min(x => x.ConfirmedAtUtc),
                CompletedAtUtc = groupByWorker.Max(x => x.ConfirmedAtUtc)
            };

        var picking =
            from fact in facts
            from user in dbContext.Users
                .Where(x => x.Id == fact.ConfirmedBy).DefaultIfEmpty()
            select new EmployeePerformanceDocumentProjection
            {
                DocumentType = EmployeePerformanceDocumentType.Picking,
                DocumentId = fact.Id,
                Number = fact.Number,
                DocumentDate = fact.CreatedAtUtc.UtcDateTime,
                WarehouseId = fact.WarehouseId,
                WarehouseName = fact.WarehouseName,
                UserId = fact.ConfirmedBy,
                UserName = user != null && !string.IsNullOrWhiteSpace(user.DisplayName)
                    ? user.DisplayName
                    : user != null && user.UserName != null
                    ? user.UserName
                    : "Удаленный пользователь (" + fact.ConfirmedBy + ")",
                PositiveLineCount = fact.PositiveLineCount,
                KnownFactWeightKg = fact.KnownFactWeightKg,
                IsFactWeightComplete = fact.IsFactWeightComplete,
                StartedAtUtc = fact.StartedAtUtc,
                CompletedAtUtc = fact.CompletedAtUtc,
                DurationMinutes = EF.Functions.DateDiffSecond(fact.StartedAtUtc, fact.CompletedAtUtc) / 60.0
            };

        return picking;
    }

    private static IQueryable<WarehouseQueueTransition> StoreCompletions(
        ApplicationDbContext db, EmployeePerformanceSummaryQuery filters)
    {
        var query = db.WarehouseQueueTransitions.AsNoTracking().Where(transition =>
            transition.Action == WarehouseQueueTransitionAction.Complete && transition.ConfirmedAtUtc != null);
        if (filters.WarehouseId is Guid warehouseId)
            query = query.Where(item => item.WarehouseId == warehouseId);
        if (!string.IsNullOrWhiteSpace(filters.UserId))
            query = query.Where(item => item.OperatorUserId == filters.UserId);
        if (ToUtc(filters.DateFrom) is DateTimeOffset from)
            query = query.Where(item => item.ConfirmedAtUtc >= from);
        if (ToUtc(filters.DateTo?.Date.AddDays(1)) is DateTimeOffset to)
            query = query.Where(item => item.ConfirmedAtUtc < to);
        return query;
    }

    private static async Task<List<EmployeePerformanceDocumentProjection>> ReadStoreDocumentsAsync(
        ApplicationDbContext db, EmployeePerformanceSummaryQuery filters,
        EmployeePerformanceDocumentType? type, string? number, CancellationToken ct)
    {
        if (type is not (null or EmployeePerformanceDocumentType.StoreReceiving or EmployeePerformanceDocumentType.StoreShipping))
            return [];
        var completions = StoreCompletions(db, filters);
        if (type is not null)
        {
            var kind = type == EmployeePerformanceDocumentType.StoreReceiving
                ? WarehouseQueueOrderKind.Receiving : WarehouseQueueOrderKind.Shipping;
            completions = completions.Where(item => item.Kind == kind);
        }

        var rows = await (
            from completion in completions
            join warehouse in db.Warehouses.AsNoTracking() on completion.WarehouseId equals warehouse.Id
            from user in db.Users.AsNoTracking().Where(item => item.Id == completion.OperatorUserId).DefaultIfEmpty()
            select new
            {
                completion.Kind, completion.RefKey, completion.WarehouseId, completion.OperatorUserId,
                completion.TargetJson, completion.ConfirmedSourceJson, completion.ConfirmedAtUtc,
                WarehouseName = warehouse.Name,
                UserName = user != null && !string.IsNullOrWhiteSpace(user.DisplayName) ? user.DisplayName
                    : user != null && user.UserName != null ? user.UserName : null,
                StartedAtUtc = db.WarehouseQueueTransitions
                    .Where(start => start.Kind == completion.Kind && start.RefKey == completion.RefKey
                        && start.WarehouseId == completion.WarehouseId && start.CycleNumber == completion.CycleNumber
                        && start.Action == WarehouseQueueTransitionAction.Start
                        && start.ConfirmedAtUtc <= completion.ConfirmedAtUtc)
                    .Select(start => start.ConfirmedAtUtc).FirstOrDefault()
            }).ToListAsync(ct);
        var selected = rows.Select(row => (Row: row, Header: ReadStoreOrderHeader(row.ConfirmedSourceJson!)))
            .Where(item => string.IsNullOrWhiteSpace(number)
                || item.Header.Number?.Contains(number, StringComparison.OrdinalIgnoreCase) == true)
            .Select(item =>
            {
                var target = WarehouseQueueCompletionTarget.Read(item.Row.TargetJson);
                if (!target.IsSuccess)
                    throw new InvalidOperationException(target.Error!.Message);
                return (item.Row, item.Header, Lines: target.Value!.Plan.Lines.Where(line => line.FactQuantity > 0).ToArray());
            }).ToArray();
        if (selected.Length == 0)
            return [];

        var skuIds = selected.SelectMany(item => item.Lines)
            .Where(line => line.PackageRefKey == Guid.Empty).Select(line => line.SkuRefKey).Distinct().ToArray();
        var skus = skuIds.Length == 0 ? new Dictionary<Guid, StockKeepingUnit>()
            : await db.StockKeepingUnits.AsNoTracking().Where(sku => skuIds.Contains(sku.Id))
                .ToDictionaryAsync(sku => sku.Id, ct);
        var documents = new List<EmployeePerformanceDocumentProjection>(selected.Length);
        foreach (var (row, header, lines) in selected)
        {
            var weights = lines.Select(line => line.PackageRefKey == Guid.Empty
                ? WeightCalculation.CalculateKg(line.FactQuantity, skus.GetValueOrDefault(line.SkuRefKey))
                : null).ToArray();
            var completed = row.ConfirmedAtUtc!.Value;
            documents.Add(new EmployeePerformanceDocumentProjection
            {
                DocumentType = row.Kind == WarehouseQueueOrderKind.Receiving
                    ? EmployeePerformanceDocumentType.StoreReceiving : EmployeePerformanceDocumentType.StoreShipping,
                DocumentId = row.RefKey,
                Number = header.Number,
                DocumentDate = header.Date,
                WarehouseId = row.WarehouseId,
                WarehouseName = row.WarehouseName,
                UserId = row.OperatorUserId,
                UserName = row.UserName ?? GetDeletedUserName(row.OperatorUserId),
                PositiveLineCount = lines.Length,
                KnownFactWeightKg = weights.Sum(weight => weight ?? 0),
                IsFactWeightComplete = weights.All(weight => weight.HasValue),
                StartedAtUtc = row.StartedAtUtc,
                CompletedAtUtc = completed,
                DurationMinutes = (completed - row.StartedAtUtc)?.TotalMinutes
            });
        }
        return documents;
    }

    private static (string? Number, DateTime? Date) ReadStoreOrderHeader(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var number = root.TryGetProperty("Number", out var numberValue) && numberValue.ValueKind == JsonValueKind.String
            ? numberValue.GetString() : null;
        var date = root.TryGetProperty("Date", out var dateValue) && dateValue.ValueKind == JsonValueKind.String
            && DateTime.TryParse(dateValue.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : (DateTime?)null;
        return (number, date);
    }

    private static IQueryable<EmployeePerformanceDocumentProjection> ApplyCommonFilters(
        IQueryable<EmployeePerformanceDocumentProjection> query,
        EmployeePerformanceSummaryQuery reportQuery)
    {
        if (reportQuery.WarehouseId is Guid warehouseId)
            query = query.Where(x => x.WarehouseId == warehouseId);

        if (!string.IsNullOrWhiteSpace(reportQuery.UserId))
            query = query.Where(x => x.UserId == reportQuery.UserId);

        if (ToUtc(reportQuery.DateFrom) is DateTimeOffset dateFromUtc)
            query = query.Where(x => x.CompletedAtUtc >= dateFromUtc);

        if (ToUtc(reportQuery.DateTo?.Date.AddDays(1)) is DateTimeOffset dateToUtc)
            query = query.Where(x => x.CompletedAtUtc < dateToUtc);

        return query;
    }

    private static IOrderedQueryable<EmployeePerformanceSummaryItem> ApplySummarySorting(
        IQueryable<EmployeePerformanceSummaryItem> query,
        string? sortBy,
        bool sortDescending)
    {
        return sortBy switch
        {
            "WarehouseName" => sortDescending
                ? query.OrderByDescending(x => x.WarehouseName).ThenBy(x => x.UserName).ThenBy(x => x.UserId)
                : query.OrderBy(x => x.WarehouseName).ThenBy(x => x.UserName).ThenBy(x => x.UserId),
            "UserName" => sortDescending
                ? query.OrderByDescending(x => x.UserName).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserId)
                : query.OrderBy(x => x.UserName).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserId),
            "DocumentCount" => sortDescending
                ? query.OrderByDescending(x => x.DocumentCount).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName)
                : query.OrderBy(x => x.DocumentCount).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName),
            "PositiveLineCount" => sortDescending
                ? query.OrderByDescending(x => x.PositiveLineCount).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName)
                : query.OrderBy(x => x.PositiveLineCount).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName),
            "KnownFactWeightKg" => sortDescending
                ? query.OrderByDescending(x => x.KnownFactWeightKg).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName)
                : query.OrderBy(x => x.KnownFactWeightKg).ThenBy(x => x.WarehouseName).ThenBy(x => x.UserName),
            _ => query.OrderByDescending(x => x.DocumentCount)
                .ThenBy(x => x.WarehouseName)
                .ThenBy(x => x.UserName)
        };
    }

    private static IOrderedQueryable<EmployeePerformanceDocumentItem> ApplyDetailsSorting(
        IQueryable<EmployeePerformanceDocumentItem> query,
        string? sortBy,
        bool sortDescending)
    {
        return sortBy switch
        {
            "DocumentType" => sortDescending
                ? query.OrderByDescending(x => x.DocumentType).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.DocumentType).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "Number" => sortDescending
                ? query.OrderByDescending(x => x.Number).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.Number).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "DocumentDate" => sortDescending
                ? query.OrderByDescending(x => x.DocumentDate).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.DocumentDate).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "WarehouseName" => sortDescending
                ? query.OrderByDescending(x => x.WarehouseName).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.WarehouseName).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "PositiveLineCount" => sortDescending
                ? query.OrderByDescending(x => x.PositiveLineCount).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.PositiveLineCount).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "KnownFactWeightKg" => sortDescending
                ? query.OrderByDescending(x => x.KnownFactWeightKg).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.KnownFactWeightKg).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "StartedAtUtc" => sortDescending
                ? query.OrderByDescending(x => x.StartedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.StartedAtUtc).ThenBy(x => x.DocumentId),
            "CompletedAtUtc" => sortDescending
                ? query.OrderByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            "DurationMinutes" => sortDescending
                ? query.OrderByDescending(x => x.DurationMinutes).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
                : query.OrderBy(x => x.DurationMinutes).ThenByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId),
            _ => query.OrderByDescending(x => x.CompletedAtUtc).ThenBy(x => x.DocumentId)
        };
    }

    private static DateTimeOffset? ToUtc(DateTime? localDate)
    {
        if (localDate is null)
            return null;

        var unspecified = DateTime.SpecifyKind(localDate.Value, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, TimeZoneInfo.Local);
        return new DateTimeOffset(utc);
    }

    private static string GetDeletedUserName(string userId) =>
        $"Удаленный пользователь ({userId})";

    private sealed class EmployeePerformanceDocumentProjection
    {
        public EmployeePerformanceDocumentType DocumentType { get; init; }
        public Guid DocumentId { get; init; }
        public string? Number { get; init; }
        public DateTime? DocumentDate { get; init; }
        public Guid WarehouseId { get; init; }
        public required string WarehouseName { get; init; }
        public required string UserId { get; init; }
        public required string UserName { get; init; }
        public int PositiveLineCount { get; init; }
        public double KnownFactWeightKg { get; init; }
        public bool IsFactWeightComplete { get; init; }
        public DateTimeOffset? StartedAtUtc { get; init; }
        public DateTimeOffset CompletedAtUtc { get; init; }
        public double? DurationMinutes { get; init; }
    }
}
