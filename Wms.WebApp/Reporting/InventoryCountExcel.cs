using System.Globalization;
using ClosedXML.Excel;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.WebApp.Components.Pages.InventoryCountPages;

namespace Wms.WebApp.Reporting;

internal sealed record InventoryCountExcelFile(MemoryStream Content, string FileName);

internal static class InventoryCountExcel
{
    internal const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int MaxSheetRows = 1_048_576;
    private const int MaxCellTextLength = 32_767;
    private const string DateFormat = "dd.mm.yyyy";
    private const string DateTimeFormat = "dd.mm.yyyy hh:mm";
    private const string QuantityFormat = "0.###";
    private const string SignedQuantityFormat = "+0.###;-0.###;0";
    private const string PercentFormat = "0.0%";

    internal static Task<OperationResult<InventoryCountExcelFile>> CreateAsync(GetInventoryCountReport report,
        InventoryCountReportState state, string? userId, DateTimeOffset generatedAtUtc, CancellationToken ct) =>
        state.View switch
        {
            InventoryCountReportView.History => CreateHistoryAsync(report, state.History, userId, generatedAtUtc, ct),
            InventoryCountReportView.Coverage => CreateCoverageAsync(report, state.Coverage, userId, ct),
            InventoryCountReportView.Discrepancies => CreateDiscrepanciesAsync(report, state.Discrepancies, userId, generatedAtUtc, ct),
            _ => Task.FromResult(OperationResult<InventoryCountExcelFile>.Failure(
                OperationError.Invalid("Неизвестное представление отчёта.")))
        };

    private static async Task<OperationResult<InventoryCountExcelFile>> CreateHistoryAsync(GetInventoryCountReport report,
        InventoryCountHistoryFilter filter, string? userId, DateTimeOffset generatedAtUtc, CancellationToken ct)
    {
        var read = await report.ReadHistoryAsync(userId, filter, 0, int.MaxValue, ct);
        if (!read.IsSuccess)
            return read.Error!;
        var labels = await ReadLabelsAsync(report, filter.Scope, userId, ct);
        if (!labels.IsSuccess)
            return labels.Error!;

        var result = read.Value!;
        var fields = ScopeFields(filter.Scope, labels.Value!, report.ToLocalTime(generatedAtUtc));
        fields.AddRange([
            new("Сотрудник", labels.Value!.Employee),
            new("Товар", labels.Value.Sku),
            new("Статус", filter.OpenDraftsOnly ? "Черновик" : filter.Status?.GetDisplayName() ?? "Все"),
            new("Расхождения", filter.OpenDraftsOnly ? "Все" : DifferenceFilterLabel(filter.Differences)),
            new("Режим", filter.OpenDraftsOnly ? "Открытые черновики за всё время" : "По календарному периоду"),
            new("Сортировка", SortLabel(HistorySortLabel(filter.Sort), filter.Descending)),
            new("Документов", result.TotalItems),
            new("Проведено", result.Summary.PostedCount),
            new("Ячеек", result.Summary.DistinctCountedCells),
            new("С расхождениями", result.Summary.WithDifferencesCount),
            new("Без расхождений", result.Summary.WithoutDifferencesCount),
            new("Доля с расхождениями", Percent(result.Summary.WithDifferencesPercent), PercentFormat)
        ]);

        using var workbook = new XLWorkbook();
        WriteTables(workbook, "История", "История инвентаризаций", fields,
            [
                new("Номер", 21), new("Открыто", 20, NumberFormat: DateTimeFormat),
                new("Проведено", 20, NumberFormat: DateTimeFormat), new("Склад", 26, Wrap: true),
                new("Ячейка", 17), new("Зона", 24, Wrap: true), new("Статус", 16),
                new("Сотрудник", 28, Wrap: true), new("Позиции", 12), new("Расхождения", 16)
            ], result.Rows, (sheet, row, item) =>
            {
                Text(sheet.Cell(row, 1), item.Number);
                DateTimeCell(sheet.Cell(row, 2), report.ToLocalTime(item.CreatedAtUtc).DateTime);
                LocalDateTimeCell(sheet.Cell(row, 3), item.PostedAtUtc, report);
                Text(sheet.Cell(row, 4), item.WarehouseName);
                Text(sheet.Cell(row, 5), StorageLocationAddress.Format(item.LocationCode));
                Text(sheet.Cell(row, 6), item.ZoneName);
                Text(sheet.Cell(row, 7), item.Status.GetDisplayName());
                Text(sheet.Cell(row, 8), item.EmployeeName);
                sheet.Cell(row, 9).Value = item.LineCount;
                if (item.Status == InventoryCountStatus.Posted)
                    sheet.Cell(row, 10).Value = item.DifferenceLineCount;
            }, ct);

        return Save(workbook, "Инвентаризация-история", filter.Scope, ct);
    }

    private static async Task<OperationResult<InventoryCountExcelFile>> CreateCoverageAsync(GetInventoryCountReport report,
        InventoryCountCoverageFilter filter, string? userId, CancellationToken ct)
    {
        var read = await report.ReadCoverageAsync(userId, filter, ct);
        if (!read.IsSuccess)
            return read.Error!;

        var result = read.Value!;
        var labels = new FilterLabels(result.WarehouseName, result.ZoneName ?? "Все зоны",
            result.AreaName ?? "Весь склад", "Все", "Все");
        var fields = ScopeFields(result.Filter.Scope, labels, report.ToLocalTime(result.GeneratedAtUtc));
        fields.AddRange([
            new("Режим ячеек", CoverageModeLabel(result.Filter.Mode)),
            new("Всего ячеек", result.Summary.TotalCells),
            new("Пересчитано", result.Summary.CountedCells),
            new("Пропущено", result.Summary.MissedCells),
            new("Охват", Percent(result.Summary.CoveragePercent), PercentFormat)
        ]);

        using var workbook = new XLWorkbook();
        var overflowShortages = new List<CoverageShortageRow>();
        WriteTables(workbook, "Контроль", "Контроль пересчёта ячеек", fields,
            [
                new("Ячейка", 17), new("Зона", 24, Wrap: true), new("Пересчётов за период", 18),
                new("Последний пересчёт", 20, NumberFormat: DateTimeFormat),
                new("Провёл", 27, Wrap: true), new("Текущее состояние", 22),
                new("Черновик", 20), new("Открыт", 20, NumberFormat: DateTimeFormat),
                new("Последнее действие", 20, NumberFormat: DateTimeFormat), new("Сотрудник последнего действия", 28, Wrap: true),
                new("Удержание", 34, Wrap: true), new("Неразрешённые недостачи", 55, Wrap: true)
            ], result.Rows, (sheet, row, item) =>
            {
                Text(sheet.Cell(row, 1), StorageLocationAddress.Format(item.LocationCode));
                Text(sheet.Cell(row, 2), item.ZoneName);
                sheet.Cell(row, 3).Value = item.PeriodPostedCount;
                if (item.LastPostedAtUtc.HasValue)
                    LocalDateTimeCell(sheet.Cell(row, 4), item.LastPostedAtUtc, report);
                else
                    Text(sheet.Cell(row, 4), "Никогда");
                Text(sheet.Cell(row, 5), item.LastPostedBy);
                Text(sheet.Cell(row, 6), item.HasBlocker ? "Заблокирована"
                    : item.Draft is not null ? "Открыт черновик" : "Доступна");
                if (item.Draft is { } draft)
                {
                    Text(sheet.Cell(row, 7), draft.Number);
                    LocalDateTimeCell(sheet.Cell(row, 8), draft.OpenedAtUtc, report);
                    LocalDateTimeCell(sheet.Cell(row, 9), draft.LastActionAtUtc, report);
                    Text(sheet.Cell(row, 10), draft.LastActionBy);
                }
                Text(sheet.Cell(row, 11), item.OtherHoldReason);
                var shortages = string.Join(Environment.NewLine, item.Shortages.Select(InventoryCountCoverageText.Shortage));
                if (shortages.Length > MaxCellTextLength || shortages.Count(character => character == '\n') > 253)
                {
                    Text(sheet.Cell(row, 12), "См. лист «Недостачи»");
                    overflowShortages.AddRange(item.Shortages.Select(shortage =>
                        new CoverageShortageRow(item.LocationCode, item.ZoneName, shortage)));
                }
                else
                {
                    Text(sheet.Cell(row, 12), shortages);
                    if (item.Shortages.Count > 1)
                        sheet.Row(row).Height = Math.Min(409, 16 * item.Shortages.Count);
                }
            }, ct);

        if (overflowShortages.Count > 0)
        {
            WriteTables(workbook, "Недостачи", "Неразрешённые недостачи по ячейкам", fields,
                [
                    new("Ячейка", 17), new("Зона", 24, Wrap: true), new("Товар", 42, Wrap: true),
                    new("Срок годности", 17, DateFormat), new("Спорное количество", 20), new("Ед.", 12)
                ], overflowShortages, (sheet, row, item) =>
                {
                    Text(sheet.Cell(row, 1), StorageLocationAddress.Format(item.LocationCode));
                    Text(sheet.Cell(row, 2), item.ZoneName);
                    Text(sheet.Cell(row, 3), item.Shortage.SkuName);
                    if (item.Shortage.ExpirationDate.HasValue)
                        DateTimeCell(sheet.Cell(row, 4), item.Shortage.ExpirationDate.Value.ToDateTime(TimeOnly.MinValue), DateFormat);
                    Quantity(sheet.Cell(row, 5), item.Shortage.Quantity);
                    Text(sheet.Cell(row, 6), item.Shortage.Unit);
                }, ct);
        }

        return Save(workbook, "Инвентаризация-контроль", filter.Scope, ct);
    }

    private static async Task<OperationResult<InventoryCountExcelFile>> CreateDiscrepanciesAsync(
        GetInventoryCountReport report, InventoryCountDiscrepancyFilter filter, string? userId,
        DateTimeOffset generatedAtUtc, CancellationToken ct)
    {
        var read = await report.ReadDiscrepancyExportAsync(userId, filter, ct);
        if (!read.IsSuccess)
            return read.Error!;
        var labels = await ReadLabelsAsync(report, filter.Scope, userId, ct);
        if (!labels.IsSuccess)
            return labels.Error!;

        var result = read.Value!;
        var fields = ScopeFields(filter.Scope, labels.Value!, report.ToLocalTime(generatedAtUtc));
        fields.AddRange([
            new("Сотрудник", labels.Value!.Employee),
            new("Товар", labels.Value.Sku),
            new("Сортировка", SortLabel(DiscrepancySortLabel(filter.Sort), filter.Descending)),
            new("Товаров с расхождениями", result.Summary.Count),
            new("Строк детализации", result.Details.Count)
        ]);

        using var workbook = new XLWorkbook();
        WriteTables(workbook, "Сводка", "Расхождения по SKU", fields,
            [
                new("Товар", 42, Wrap: true), new("Код", 18), new("Ед.", 12),
                new("Недостача", 18), new("Излишек", 18),
                new("Итог", 18), new("Ячеек с расхождениями", 23)
            ], result.Summary, (sheet, row, item) =>
            {
                Text(sheet.Cell(row, 1), item.SkuName ?? item.SkuId.ToString());
                Text(sheet.Cell(row, 2), item.SkuCode);
                Text(sheet.Cell(row, 3), item.Unit);
                Quantity(sheet.Cell(row, 4), item.ShortageQuantity);
                Quantity(sheet.Cell(row, 5), item.SurplusQuantity);
                Quantity(sheet.Cell(row, 6), item.NetQuantity, signed: true);
                sheet.Cell(row, 7).Value = item.AffectedCellsCount;
            }, ct);

        var skuById = result.Summary.ToDictionary(x => x.SkuId);
        WriteTables(workbook, "Детализация", "Строки инвентаризаций с расхождениями", fields,
            [
                new("Товар", 42, Wrap: true), new("Код", 18), new("Ед.", 12),
                new("Документ", 21), new("Склад", 24, Wrap: true), new("Ячейка", 17),
                new("Срок годности", 17, DateFormat), new("Проведено", 20, DateTimeFormat),
                new("Сотрудник", 28, Wrap: true), new("Корректировка", 20),
                new("Строка документа", 17), new("ID документа", 39)
            ], result.Details, (sheet, row, item) =>
            {
                var sku = skuById[item.SkuId];
                Text(sheet.Cell(row, 1), sku.SkuName ?? item.SkuId.ToString());
                Text(sheet.Cell(row, 2), sku.SkuCode);
                Text(sheet.Cell(row, 3), item.Unit);
                Text(sheet.Cell(row, 4), item.CountNumber);
                Text(sheet.Cell(row, 5), item.WarehouseName);
                Text(sheet.Cell(row, 6), StorageLocationAddress.Format(item.LocationCode));
                if (item.ExpirationDate.HasValue)
                    DateTimeCell(sheet.Cell(row, 7), item.ExpirationDate.Value.ToDateTime(TimeOnly.MinValue), DateFormat);
                LocalDateTimeCell(sheet.Cell(row, 8), item.PostedAtUtc, report);
                Text(sheet.Cell(row, 9), item.PostedBy);
                Quantity(sheet.Cell(row, 10), item.SignedCorrection, signed: true);
                sheet.Cell(row, 11).Value = item.LineNumber;
                Text(sheet.Cell(row, 12), item.CountId.ToString());
            }, ct);

        return Save(workbook, "Инвентаризация-расхождения", filter.Scope, ct);
    }

    private static async Task<OperationResult<FilterLabels>> ReadLabelsAsync(GetInventoryCountReport report,
        InventoryCountReportScope scope, string? userId, CancellationToken ct)
    {
        var warehouse = "Все склады";
        var zone = "Все зоны";
        var area = "Все адреса";
        if (scope.WarehouseId is Guid warehouseId)
        {
            area = "Весь склад";
            var lookup = await report.ReadLookupsAsync(userId, warehouseId, ct);
            if (!lookup.IsSuccess)
                return lookup.Error!;
            warehouse = lookup.Value!.Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Name ?? warehouseId.ToString();
            if (scope.ZoneId is Guid zoneId)
                zone = lookup.Value.Zones.FirstOrDefault(x => x.Id == zoneId)?.Name ?? zoneId.ToString();
            if (scope.LocationId is Guid locationId)
            {
                var location = lookup.Value.Locations.FirstOrDefault(x => x.Id == locationId);
                area = location is null ? locationId.ToString()
                    : location.IsFolder ? location.Name : StorageLocationAddress.Format(location.Code);
            }
        }

        var employee = "Все";
        if (scope.UserId is { } employeeId)
        {
            var users = await report.SearchUsersAsync(userId, null, employeeId, ct);
            if (!users.IsSuccess)
                return users.Error!;
            employee = users.Value!.FirstOrDefault()?.Name ?? employeeId;
        }

        var sku = "Все";
        if (scope.SkuId is Guid skuId)
        {
            var skus = await report.SearchSkusAsync(userId, null, skuId, ct);
            if (!skus.IsSuccess)
                return skus.Error!;
            var item = skus.Value!.FirstOrDefault();
            sku = item is null ? skuId.ToString() : $"{item.Name ?? "Без наименования"} · {item.Code ?? "—"}";
        }

        return new FilterLabels(warehouse, zone, area, employee, sku);
    }

    private static List<ExcelField> ScopeFields(InventoryCountReportScope scope, FilterLabels labels,
        DateTimeOffset generatedAt) =>
        [
            new("Склад", labels.Warehouse),
            new("Функциональная зона", labels.Zone),
            new("Адресная область", labels.Area),
            new("Сформировано", generatedAt.DateTime, DateTimeFormat),
            new("Период с", scope.From.ToDateTime(TimeOnly.MinValue), DateFormat),
            new("Период по", scope.To.ToDateTime(TimeOnly.MinValue), DateFormat)
        ];

    private static void WriteTables<T>(XLWorkbook workbook, string sheetName, string title,
        IReadOnlyList<ExcelField> fields, IReadOnlyList<ExcelColumn> columns,
        IReadOnlyList<T> rows, Action<IXLWorksheet, int, T> writeRow, CancellationToken ct)
    {
        var offset = 0;
        var part = 1;
        do
        {
            ct.ThrowIfCancellationRequested();
            var sheet = workbook.Worksheets.Add(part == 1 ? sheetName : $"{sheetName} {part}");
            var header = WriteHeader(sheet, title, fields, columns);
            var count = Math.Min(rows.Count - offset, MaxSheetRows - header);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                writeRow(sheet, header + 1 + i, rows[offset + i]);
            }

            if (count > 0)
            {
                var data = sheet.Range(header + 1, 1, header + count, columns.Count);
                data.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                for (var column = 0; column < columns.Count; column++)
                {
                    var cells = sheet.Range(header + 1, column + 1, header + count, column + 1);
                    if (columns[column].NumberFormat is { } format)
                        cells.Style.NumberFormat.Format = format;
                    if (columns[column].Wrap)
                        cells.Style.Alignment.WrapText = true;
                }
                sheet.Range(header, 1, header + count, columns.Count).SetAutoFilter();
            }

            offset += count;
            part++;
        } while (offset < rows.Count);
    }

    private static int WriteHeader(IXLWorksheet sheet, string title, IReadOnlyList<ExcelField> fields,
        IReadOnlyList<ExcelColumn> columns)
    {
        sheet.Range(1, 1, 1, columns.Count).Merge();
        Text(sheet.Cell(1, 1), title);
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;
        sheet.Row(1).Height = 24;
        for (var i = 0; i < fields.Count; i++)
        {
            var row = 2 + i / 2;
            var column = i % 2 == 0 ? 1 : 4;
            var field = fields[i];
            Text(sheet.Cell(row, column), field.Label);
            sheet.Cell(row, column).Style.Font.Bold = true;
            sheet.Range(row, column + 1, row, column + 2).Merge();
            SetField(sheet.Cell(row, column + 1), field);
            sheet.Range(row, column, row, column + 2).Style.Alignment.WrapText = true;
            sheet.Row(row).Height = 31;
        }

        var header = 3 + (fields.Count + 1) / 2;
        for (var i = 0; i < columns.Count; i++)
        {
            Text(sheet.Cell(header, i + 1), columns[i].Label);
            sheet.Column(i + 1).Width = columns[i].Width;
        }

        var headerRange = sheet.Range(header, 1, header, columns.Count);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;
        headerRange.Style.Alignment.WrapText = true;
        sheet.Row(header).Height = 30;
        sheet.SheetView.FreezeRows(header);
        return header;
    }

    private static void SetField(IXLCell cell, ExcelField field)
    {
        switch (field.Value)
        {
            case string text: Text(cell, text); break;
            case DateTime date: DateTimeCell(cell, date, field.NumberFormat ?? DateTimeFormat); break;
            case int integer: cell.Value = integer; break;
            case double number: cell.Value = number; break;
            case null: break;
            default: throw new InvalidOperationException("Неподдерживаемый тип реквизита отчёта.");
        }
        if (field.NumberFormat is not null)
            cell.Style.NumberFormat.Format = field.NumberFormat;
    }

    private static void LocalDateTimeCell(IXLCell cell, DateTimeOffset? value, GetInventoryCountReport report)
    {
        if (value.HasValue)
            DateTimeCell(cell, report.ToLocalTime(value.Value).DateTime);
    }

    private static void DateTimeCell(IXLCell cell, DateTime value, string format = DateTimeFormat)
    {
        if (value.Year < 1900)
            Text(cell, value.ToString(format == DateFormat ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
        else
            cell.Value = value;
    }

    private static void Text(IXLCell cell, string? value)
    {
        // ClosedXML treats an initial apostrophe as Excel's quote prefix.
        // Add another one to preserve a literal apostrophe in identifiers or text.
        if (value is not null)
            cell.Value = value.StartsWith("'", StringComparison.Ordinal) ? "'" + value : value;
    }

    private static void Quantity(IXLCell cell, decimal value, bool signed = false)
    {
        var numeric = (double)value;
        try
        {
            if ((decimal)numeric == value)
            {
                cell.Value = numeric;
                var decimals = value == decimal.Truncate(value) ? 0
                    : value == decimal.Round(value, 1) ? 1
                    : value == decimal.Round(value, 2) ? 2 : 3;
                var format = decimals == 0 ? "0" : "0." + new string('0', decimals);
                cell.Style.NumberFormat.Format = signed ? $"+{format};-{format};0" : format;
                return;
            }
        }
        catch (OverflowException)
        {
        }

        // Excel numbers have 15 significant digits. Preserve exceptional aggregates as exact text.
        Text(cell, value.ToString(signed ? SignedQuantityFormat : QuantityFormat, CultureInfo.InvariantCulture));
    }

    private static double? Percent(decimal? value) => value.HasValue ? (double)(value.Value / 100m) : null;

    private static InventoryCountExcelFile Save(XLWorkbook workbook, string name, InventoryCountReportScope scope,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stream = new MemoryStream();
        try
        {
            workbook.SaveAs(stream);
            ct.ThrowIfCancellationRequested();
            stream.Position = 0;
            return new InventoryCountExcelFile(stream, $"{name}_{scope.From:yyyy-MM-dd}_{scope.To:yyyy-MM-dd}.xlsx");
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static string DifferenceFilterLabel(InventoryCountDifferenceFilter filter) => filter switch
    {
        InventoryCountDifferenceFilter.With => "С расхождениями",
        InventoryCountDifferenceFilter.Without => "Без расхождений",
        _ => "Все"
    };

    private static string CoverageModeLabel(InventoryCountCoverageMode mode) => mode switch
    {
        InventoryCountCoverageMode.Counted => "Пересчитанные",
        InventoryCountCoverageMode.Missed => "Пропущенные",
        _ => "Все"
    };

    private static string HistorySortLabel(InventoryCountHistorySort sort) => sort switch
    {
        InventoryCountHistorySort.Number => "Номер документа",
        InventoryCountHistorySort.Warehouse => "Склад",
        InventoryCountHistorySort.Location => "Ячейка",
        _ => "Время операции"
    };

    private static string DiscrepancySortLabel(InventoryCountDiscrepancySort sort) => sort switch
    {
        InventoryCountDiscrepancySort.Shortage => "Недостача",
        InventoryCountDiscrepancySort.Surplus => "Излишек",
        InventoryCountDiscrepancySort.Net => "Итог",
        InventoryCountDiscrepancySort.AffectedCells => "Число ячеек",
        _ => "Товар"
    };

    private static string SortLabel(string label, bool descending) =>
        $"{label} ({(descending ? "по убыванию" : "по возрастанию")})";

    private sealed record CoverageShortageRow(string LocationCode, string ZoneName, InventoryCountCoverageShortage Shortage);
    private sealed record FilterLabels(string Warehouse, string Zone, string Area, string Employee, string Sku);
    private sealed record ExcelField(string Label, object? Value, string? NumberFormat = null);
    private sealed record ExcelColumn(string Label, double Width, string? NumberFormat = null, bool Wrap = false);
}
