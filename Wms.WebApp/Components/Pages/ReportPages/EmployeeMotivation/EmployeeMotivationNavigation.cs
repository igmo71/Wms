using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Wms.Application.Reports;

namespace Wms.WebApp.Components.Pages.ReportPages.EmployeeMotivation;

internal static class EmployeeMotivationNavigation
{
    public const string ReportPath = "/reports/employee-motivation";
    public const string AllWarehouses = "all";

    public static readonly (EmployeeMotivationSort Sort, string Title, EmployeeMotivationMetric? Metric)[] Columns =
    [
        (EmployeeMotivationSort.User, "Исполнитель", null),
        (EmployeeMotivationSort.Receiving, "Приемка", EmployeeMotivationMetric.Receiving),
        (EmployeeMotivationSort.Putaway, "Размещение", EmployeeMotivationMetric.Putaway),
        (EmployeeMotivationSort.Transfer, "Перемещение", EmployeeMotivationMetric.Transfer),
        (EmployeeMotivationSort.Picking, "Сборка", EmployeeMotivationMetric.Picking),
        (EmployeeMotivationSort.WeightPicking, "Сборка вес", EmployeeMotivationMetric.WeightPicking),
        (EmployeeMotivationSort.PalletPicking, "Сборка паллет", EmployeeMotivationMetric.PalletPicking),
        (EmployeeMotivationSort.InventoryCount, "Инвентаризация", EmployeeMotivationMetric.InventoryCount),
        (EmployeeMotivationSort.EmptyInventoryCount, "Инвентаризация пусто", EmployeeMotivationMetric.EmptyInventoryCount),
        (EmployeeMotivationSort.Total, "Общий итог", null),
        (EmployeeMotivationSort.PickingKg, "Сборка КГ", EmployeeMotivationMetric.PickingKg)
    ];

    public static string MetricTitle(EmployeeMotivationMetric metric) => Columns.First(x => x.Metric == metric).Title;

    public static bool TryParseName<T>(string? value, out T parsed) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out parsed) && Enum.IsDefined(parsed)
        && string.Equals(value, parsed.ToString(), StringComparison.OrdinalIgnoreCase);

    public static (DateTime From, DateTime To) CurrentMonth(DateOnly today)
    {
        var first = new DateTime(today.Year, today.Month, 1);
        return (first, first.AddMonths(1).AddDays(-1));
    }

    public static bool IsValidPeriod(DateTime? from, DateTime? to) => from.HasValue && to.HasValue
        && from.Value.Date <= to.Value.Date && from.Value.Date > DateTime.MinValue.Date
        && to.Value.Date < DateTime.MaxValue.Date;

    public static async Task<(EmployeeMotivationWarehouse? Warehouse, bool Valid)> GetWarehouseAsync(
        GetEmployeeMotivationReport report, string? value, string? userId)
    {
        if (value is null)
            return (userId is null ? null : await report.ReadDefaultWarehouseAsync(userId), true);
        if (value == AllWarehouses)
            return (null, true);
        if (!Guid.TryParse(value, out var warehouseId))
            return (null, false);

        var warehouse = await report.ReadWarehouseAsync(warehouseId);
        return (warehouse, warehouse is not null);
    }

    public static string ReportUrl(DateTime? from, DateTime? to, string? warehouse, string? employee,
        EmployeeMotivationSort sort, bool descending, string? detailUserId = null, EmployeeMotivationMetric? metric = null)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["from"] = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["warehouse"] = warehouse,
            ["employee"] = employee,
            ["sort"] = sort.ToString(),
            ["descending"] = descending ? "true" : "false",
            ["metric"] = metric?.ToString()
        };
        var path = detailUserId is null ? ReportPath : $"{ReportPath}/{Uri.EscapeDataString(detailUserId)}";
        return QueryHelpers.AddQueryString(path, parameters);
    }

    public static string UserLabel(EmployeeMotivationUser? user) => user?.Login is { Length: > 0 } login
        && !string.Equals(login, user.Name, StringComparison.OrdinalIgnoreCase)
        ? $"{user.Name} ({login})"
        : user?.Name ?? string.Empty;
}
