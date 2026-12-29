using System.Net;
using System.Text;
using Wms.Application.WarehouseQueues;
using Wms.Domain;
using Wms.Integration.OneS;
using Wms.WebApp.Barcodes;
using Wms.WebApp.Components.Pages.WarehouseQueuePages;

namespace Wms.WebApp.Printing;

internal static class WarehouseQueueOrderPrintDocument
{
    internal static string Render(WarehouseQueueOrderDetails details, string? queueNumber)
    {
        var order = details.Order;
        var title = HtmlText(WarehouseQueueView.OrderTitle(order));
        var barcode = OneSDocumentBarcodeCodec.Encode(order.RefKey);
        var svg = OneSDocumentBarcode.RenderSvg(order.RefKey, width: 1000, height: 150);
        var barcodeClass = queueNumber is null ? string.Empty : "barcode-with-queue";
        var queueNumberHtml = queueNumber is null
            ? string.Empty
            : $"""<span class="queue-number">{HtmlText(queueNumber)}</span>""";

        var html = new StringBuilder($$"""
            <!doctype html>
            <html lang="ru">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{title}}</title>
                <style>
                    * { box-sizing: border-box; }
                    body { margin: 0; background: #eee; color: #111; font: 10pt/1.35 Arial, sans-serif; }
                    .actions { padding: 0.75rem; text-align: center; }
                    button { padding: 0.5rem 1.25rem; font: inherit; cursor: pointer; }
                    .sheet { width: min(100%, 210mm); margin: 0 auto 1rem; padding: 12mm; background: #fff; }
                    .heading { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 4mm; }
                    h1 { flex: 1 1 50mm; margin: 0; font-size: 15pt; overflow-wrap: anywhere; }
                    figure { width: min(100%, 100mm); margin: 0; }
                    figure svg { display: block; width: 100%; height: auto; }
                    figcaption { font: 8pt monospace; text-align: center; overflow-wrap: anywhere; }
                    .barcode-with-queue {
                        display: grid;
                        width: min(100%, 131mm);
                        grid-template-columns: minmax(0, 1fr) auto;
                        column-gap: 3mm;
                    }
                    .queue-number {
                        display: grid;
                        place-items: center;
                        min-width: 28mm;
                        padding-inline: 2mm;
                        border: 0.4mm solid currentColor;
                        font: bold 26pt/1 Arial, sans-serif;
                        white-space: nowrap;
                    }
                    .metadata { margin: 4mm 0; }
                    .metadata-columns { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); align-items: start; gap: 2mm 6mm; }
                    dl { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 1mm 3mm; margin: 0; }
                    dt { font-weight: bold; }
                    dd { margin: 0; }
                    dd, .comment { white-space: pre-wrap; overflow-wrap: anywhere; }
                    .delivery, .comment { margin-top: 2mm; }
                    table { width: 100%; border-collapse: collapse; }
                    thead { display: table-header-group; }
                    th, td { padding: 1.5mm; border: 1px solid #aaa; text-align: left; vertical-align: top; }
                    tbody tr, .heading { break-inside: avoid; }
                    .product { width: 50%; overflow-wrap: anywhere; }
                    .number { text-align: right; white-space: nowrap; }
                    .row-note { display: block; font-size: 8pt; }
                    @media screen and (max-width: 560px) {
                        .metadata-columns { grid-template-columns: minmax(0, 1fr); }
                        .queue-number { font-size: clamp(10pt, 4vw, 18pt); }
                    }
                    @page { size: A4 portrait; margin: 12mm; }
                    @media print {
                        body { background: #fff; }
                        .actions { display: none; }
                        .sheet { width: auto; margin: 0; padding: 0; }
                    }
                </style>
            </head>
            <body>
                <div class="actions"><button id="print" type="button">Печать</button></div>
                <main class="sheet">
                    <header class="heading">
                        <h1>{{title}}</h1>
                        <figure class="{{barcodeClass}}" aria-label="Штрихкод ордера">
                            {{svg}}{{queueNumberHtml}}
                            <figcaption>{{barcode}}</figcaption>
                        </figure>
                    </header>
                    <div class="metadata"><div class="metadata-columns"><dl>
            """);

        AppendField(html, "Дата", order.Date?.ToString("dd.MM.yyyy HH:mm"));
        AppendField(html, "Склад", order.WarehouseName ?? order.WarehouseId.ToString());
        AppendField(html, order.Kind == WarehouseQueueOrderKind.Receiving ? "Отправитель" : "Получатель", order.CounterpartyName);

        html.Append("</dl><dl>");
        AppendField(html, "Статус", WarehouseQueueView.StatusLabel(order.Status));
        AppendField(html, "Тип очереди", WarehouseQueueView.QueueLabel(order.QueueType));
        var showFact = order.Status == WarehouseQueueStatus.ForTab(order.Kind, WarehouseQueueTab.Completed)
            && details.Lines.All(line => line.PlanQuantity is null);
        double? PrintWeight(WarehouseQueueOrderLine line) =>
            showFact || line.FactQuantity is null ? line.WeightKg : line.PlanWeightKg;
        var weights = details.Lines.Select(PrintWeight).ToArray();
        var weight = weights.Any(value => value.HasValue)
            ? WeightDisplay.FormatTotal(weights.Sum(value => value ?? 0), weights.All(value => value.HasValue)) : "неизвестен";
        AppendField(html, "Вес", weight);
        if (order.DueAt is DateTime due)
            AppendField(html, "Выполнить до", due.ToString("dd.MM.yyyy HH:mm"));
        html.Append("</dl></div>");

        if (!string.IsNullOrWhiteSpace(details.DeliveryDirection))
        {
            html.Append("<dl class=\"delivery\">");
            AppendField(html, "Направление доставки", details.DeliveryDirection);
            html.Append("</dl>");
        }
        if (!string.IsNullOrWhiteSpace(details.Comment))
            html.Append($"<div class=\"comment\"><strong>Комментарий</strong> {HtmlText(details.Comment)}</div>");

        var quantityHeader = showFact ? "Факт" : "План";
        html.Append($$"""
                    </div>
                    <table>
                        <thead><tr><th scope="col">№</th><th scope="col">Артикул</th><th scope="col" class="product">Товар</th>
                            <th scope="col" class="number">{{quantityHeader}}</th><th scope="col">Ед. изм.</th><th scope="col" class="number">Вес</th></tr></thead>
                        <tbody>
            """);
        if (details.Lines.Count == 0)
            html.Append("<tr><td colspan=\"6\">В ордере нет товарных строк.</td></tr>");

        foreach (var line in details.Lines)
        {
            var quantity = showFact ? line.FactQuantity : line.PlanQuantity;
            var product = line.SkuName ?? line.SkuRefKey?.ToString() ?? "Неизвестный товар";
            html.Append($$"""
                <tr><td>{{line.LineNumber}}</td><td>{{HtmlText(line.ArticleNumber)}}</td><td class="product">{{HtmlText(product)}}
                """);
            if (line.Error is { } error)
                html.Append($"<small class=\"row-note\">{HtmlText(error)}</small>");
            html.Append($$"""
                </td><td class="number">{{HtmlText(quantity?.ToString("0.###"))}}</td><td>{{HtmlText(line.Unit)}}</td>
                <td class="number">{{HtmlText(WeightDisplay.Format(PrintWeight(line)))}}</td></tr>
                """);
        }

        return html.Append("""
                        </tbody>
                    </table>
                </main>
                <script>
                    document.getElementById("print").addEventListener("click", () => window.print());
                    if (window === window.top) {
                        window.addEventListener("afterprint", () => {
                            const backUrl = new URLSearchParams(window.location.search).get("backUrl");
                            if (!backUrl)
                                return;

                            try {
                                const boardUrl = new URL(backUrl, window.location.origin);
                                const opener = window.opener;
                                if (boardUrl.origin === window.location.origin && boardUrl.pathname === "/warehouse-queues"
                                    && opener && !opener.closed && opener.location.href === document.referrer) {
                                    opener.location.replace(boardUrl.href);
                                    opener.focus();
                                }
                            } finally {
                                window.close();
                            }
                        }, { once: true });
                        window.addEventListener("load", () => window.print(), { once: true });
                    }
                </script>
            </body>
            </html>
            """).ToString();
    }

    private static void AppendField(StringBuilder html, string label, string? value) =>
        html.Append($"<dt>{HtmlText(label)}</dt><dd>{HtmlText(value)}</dd>");

    private static string HtmlText(string? value) => WebUtility.HtmlEncode(value ?? "—");
}
