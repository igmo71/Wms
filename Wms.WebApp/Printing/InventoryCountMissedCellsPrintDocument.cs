using System.Net;
using System.Text;
using Wms.Application.Reports;
using Wms.Domain;
using Wms.WebApp.Components.Pages.InventoryCountPages;

namespace Wms.WebApp.Printing;

internal static class InventoryCountMissedCellsPrintDocument
{
    internal static string Render(InventoryCountCoverageResult result, Func<DateTimeOffset, DateTimeOffset> toLocal)
    {
        string FormatDate(DateTimeOffset? value) =>
            value.HasValue ? toLocal(value.Value).ToString("dd.MM.yyyy HH:mm") : "—";

        var scope = result.Filter.Scope;
        var html = new StringBuilder("""
            <!doctype html>
            <html lang="ru"><head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Пропущенные ячейки инвентаризации</title>
                <style>
                    * { box-sizing: border-box; }
                    body { margin: 0; background: #eee; color: #111; font: 10pt/1.35 Arial, sans-serif; }
                    .actions { padding: 10px; text-align: center; }
                    button { padding: 6px 20px; font: inherit; cursor: pointer; }
                    main { width: min(100%, 210mm); margin: 0 auto 12mm; padding: 12mm; background: #fff; }
                    h1 { font-size: 15pt; margin-top: 0; }
                    .params { margin: 0 0 4mm; }
                    .params p { margin: 1mm 0; overflow-wrap: anywhere; }
                    table { width: 100%; border-collapse: collapse; }
                    thead { display: table-header-group; }
                    th, td { padding: 1.5mm; border: 1px solid #999; text-align: left; vertical-align: top; }
                    tr { break-inside: avoid; }
                    .address { white-space: nowrap; font-weight: bold; }
                    .state { overflow-wrap: anywhere; }
                    .mark { width: 12mm; text-align: center; }
                    .square { display: inline-block; width: 4mm; height: 4mm; border: 1px solid #888; }
                    @page { size: A4 portrait; margin: 12mm; }
                    @media print {
                        body { background: #fff; }
                        main { width: auto; margin: 0; padding: 0; }
                        .actions { display: none; }
                    }
                </style>
            </head><body>
                <div class="actions"><button type="button" onclick="window.print()">Печать</button></div>
                <main>
                    <h1>Пропущенные ячейки инвентаризации</h1>
            """);
        html.Append("<div class=\"params\"><p><b>Склад</b> ").Append(Html(result.WarehouseName))
            .Append("</p><p><b>Период</b> ").Append(Html($"{scope.From:dd.MM.yyyy} — {scope.To:dd.MM.yyyy}"))
            .Append("</p><p><b>Зона</b> ").Append(Html(result.ZoneName ?? "Все"))
            .Append("</p><p><b>Адресная область</b> ").Append(Html(result.AreaName ?? "Весь склад"))
            .Append("</p><p><b>Сформировано</b> ").Append(Html(FormatDate(result.GeneratedAtUtc)))
            .Append("</p><p><b>Пропущено</b> ").Append(result.Summary.MissedCells)
            .Append(" из ").Append(result.Summary.TotalCells).Append("</p></div>");

        if (result.Rows.Count == 0)
            return html.Append("<p>Пропущенных ячеек нет.</p></main></body></html>").ToString();

        html.Append("<table><thead><tr><th>Ячейка</th><th>Зона</th><th>Последний пересчёт</th>")
            .Append("<th>Текущее состояние</th><th class=\"mark\">Отметка</th></tr></thead><tbody>");
        foreach (var row in result.Rows.OrderBy(x => x.LocationCode, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.LocationId))
        {
            html.Append("<tr><td class=\"address\">").Append(Html(StorageLocationAddress.Format(row.LocationCode)))
                .Append("</td><td>").Append(Html(row.ZoneName)).Append("</td><td>")
                .Append(Html(row.LastPostedAtUtc.HasValue ? FormatDate(row.LastPostedAtUtc) : "Никогда"));
            if (row.LastPostedBy is { } employee)
                html.Append("<br>").Append(Html(employee));
            html.Append("</td><td class=\"state\">")
                .Append(string.Join("<br>", InventoryCountCoverageText.StatusLines(row, FormatDate).Select(Html)))
                .Append("</td><td class=\"mark\"><span class=\"square\"></span></td></tr>");
        }

        return html.Append("</tbody></table></main></body></html>").ToString();
    }

    private static string Html(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
