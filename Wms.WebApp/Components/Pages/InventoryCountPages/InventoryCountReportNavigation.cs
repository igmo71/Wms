using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryCountPages;

internal enum InventoryCountReportView
{
    History,
    Coverage,
    Discrepancies
}

internal sealed record InventoryCountReportState(InventoryCountHistoryFilter History, InventoryCountReportView View,
    InventoryCountCoverageMode CoverageMode,
    InventoryCountDiscrepancySort DiscrepancySort = InventoryCountDiscrepancySort.Sku,
    bool DiscrepancyDescending = false, Guid? DetailSku = null, int SummaryPage = 0, int DetailPage = 0)
{
    public InventoryCountCoverageFilter Coverage => new(History.Scope, CoverageMode);
    public InventoryCountDiscrepancyFilter Discrepancies => new(History.Scope, DiscrepancySort, DiscrepancyDescending);
}

internal static class InventoryCountReportNavigation
{
    internal const string Path = "/inventory-counts";

    public static InventoryCountHistoryFilter Default(DateOnly today, Guid? warehouseId)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return new(new(first, first.AddMonths(1).AddDays(-1), warehouseId, null, null, null, null),
            null, InventoryCountDifferenceFilter.Any, false);
    }

    public static OperationResult<InventoryCountReportState> Parse(Uri uri, DateOnly today, Guid? preferredWarehouse)
    {
        var values = QueryHelpers.ParseQuery(uri.Query);
        var defaults = Default(today, preferredWarehouse);

        string? Read(string key)
        {
            if (!values.TryGetValue(key, out var value))
                return null;
            if (value.Count != 1 || string.IsNullOrEmpty(value[0]))
                throw new FormatException();
            return value[0];
        }

        try
        {
            var warehouseText = Read("warehouse");
            Guid? warehouseId = warehouseText is null ? preferredWarehouse
                : warehouseText == "all" ? null : ParseGuid(warehouseText);
            var scope = new InventoryCountReportScope(
                ParseDate(Read("from"), defaults.Scope.From),
                ParseDate(Read("to"), defaults.Scope.To),
                warehouseId, ParseOptionalGuid(Read("zone")), ParseOptionalGuid(Read("location")),
                Read("employee"), ParseOptionalGuid(Read("sku")));
            var statusValue = Read("status");
            var status = statusValue is null || statusValue == "all"
                ? (InventoryCountStatus?)null : ParseEnum(statusValue, InventoryCountStatus.Draft);
            var differences = ParseEnum(Read("differences"), InventoryCountDifferenceFilter.Any);
            var sort = ParseEnum(Read("sort"), InventoryCountHistorySort.Time);
            var openDrafts = ParseBool(Read("openDrafts"), false);
            var descending = ParseBool(Read("descending"), true);
            if (openDrafts)
            {
                status = InventoryCountStatus.Draft;
                differences = InventoryCountDifferenceFilter.Any;
            }

            var view = ParseEnum(Read("view"), InventoryCountReportView.History);
            var coverageMode = ParseEnum(Read("coverage"), InventoryCountCoverageMode.All);
            var discrepancySort = ParseEnum(Read("discrepancySort"), InventoryCountDiscrepancySort.Sku);
            var discrepancyDescending = ParseBool(Read("discrepancyDescending"), false);
            var detailSku = ParseOptionalGuid(Read("detailSku"));
            var summaryPage = ParsePage(Read("summaryPage"));
            var detailPage = ParsePage(Read("detailPage"));
            if (detailSku.HasValue && scope.SkuId.HasValue && detailSku != scope.SkuId)
                throw new FormatException();

            return new InventoryCountReportState(new(scope, status, differences, openDrafts, sort, descending),
                view, coverageMode, discrepancySort, discrepancyDescending, detailSku, summaryPage, detailPage);
        }
        catch (FormatException)
        {
            return OperationError.Invalid("Некорректные параметры ссылки отчёта. Выберите фильтры заново.");
        }
    }

    public static string ListUrl(InventoryCountReportState state) =>
        QueryHelpers.AddQueryString(Path, Parameters(state));

    public static string DetailUrl(Guid id, InventoryCountReportState state) =>
        QueryHelpers.AddQueryString($"{Path}/{id}", Parameters(state));

    public static string PrintMissedUrl(InventoryCountReportState state) =>
        QueryHelpers.AddQueryString($"{Path}/print-missed", Parameters(state with
        {
            View = InventoryCountReportView.Coverage,
            CoverageMode = InventoryCountCoverageMode.Missed,
            DetailSku = null,
            SummaryPage = 0,
            DetailPage = 0
        }));

    public static string ExportUrl(InventoryCountReportState state) =>
        QueryHelpers.AddQueryString($"{Path}/export", Parameters(state with
        {
            DetailSku = null,
            SummaryPage = 0,
            DetailPage = 0
        }));

    public static string BackUrl(Uri detailUri) => Path + detailUri.Query;

    private static Dictionary<string, string?> Parameters(InventoryCountReportState state)
    {
        var filter = state.History;
        return new Dictionary<string, string?>
        {
            ["view"] = state.View.ToString().ToLowerInvariant(),
            ["coverage"] = state.CoverageMode.ToString().ToLowerInvariant(),
            ["discrepancySort"] = state.DiscrepancySort.ToString().ToLowerInvariant(),
            ["discrepancyDescending"] = state.DiscrepancyDescending ? "true" : "false",
            ["detailSku"] = state.DetailSku?.ToString(),
            ["summaryPage"] = state.SummaryPage > 0 ? state.SummaryPage.ToString(CultureInfo.InvariantCulture) : null,
            ["detailPage"] = state.DetailPage > 0 ? state.DetailPage.ToString(CultureInfo.InvariantCulture) : null,
            ["from"] = filter.Scope.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = filter.Scope.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["warehouse"] = filter.Scope.WarehouseId?.ToString() ?? "all",
            ["zone"] = filter.Scope.ZoneId?.ToString(),
            ["location"] = filter.Scope.LocationId?.ToString(),
            ["employee"] = filter.Scope.UserId,
            ["sku"] = filter.Scope.SkuId?.ToString(),
            ["status"] = filter.Status?.ToString().ToLowerInvariant() ?? "all",
            ["differences"] = filter.Differences.ToString().ToLowerInvariant(),
            ["openDrafts"] = filter.OpenDraftsOnly ? "true" : null,
            ["sort"] = filter.Sort.ToString().ToLowerInvariant(),
            ["descending"] = filter.Descending ? "true" : "false"
        };
    }

    private static DateOnly ParseDate(string? value, DateOnly fallback) =>
        value is null ? fallback : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : throw new FormatException();

    private static Guid? ParseOptionalGuid(string? value) => value is null ? null : ParseGuid(value);
    private static Guid ParseGuid(string value) =>
        Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new FormatException();

    private static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum =>
        value is null ? fallback
        : Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
          && string.Equals(value, parsed.ToString(), StringComparison.OrdinalIgnoreCase)
            ? parsed : throw new FormatException();

    private static int ParsePage(string? value) =>
        value is null ? 0 : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page)
            && page >= 0 && page <= int.MaxValue / 25 ? page : throw new FormatException();

    private static bool ParseBool(string? value, bool fallback) =>
        value is null ? fallback : bool.TryParse(value, out var parsed) ? parsed : throw new FormatException();
}
