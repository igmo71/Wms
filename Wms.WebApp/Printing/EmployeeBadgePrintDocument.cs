using System.Net;
using ZXing;
using ZXing.Common;

namespace Wms.WebApp.Printing;

internal static class EmployeeBadgePrintDocument
{
    internal static string Render(string employeeName, Guid badgeId)
    {
        var writer = new BarcodeWriterSvg
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = 290, Height = 290, Margin = 4, PureBarcode = true }
        };
        var svg = writer.Write(badgeId.ToString("D")).Content;
        svg = svg[svg.IndexOf("<svg", StringComparison.Ordinal)..];

        return $$"""
            <!doctype html>
            <html lang="ru">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Бейдж сотрудника</title>
                <style>
                    * { box-sizing: border-box; }
                    body { margin: 0; background: #eee; color: #111; font: 12pt/1.25 Arial, sans-serif; }
                    .actions { padding: 0.75rem; text-align: center; }
                    button { padding: 0.5rem 1.25rem; font: inherit; cursor: pointer; }
                    .badge { display: grid; grid-template-columns: minmax(0, 1fr) 29mm; align-items: center; gap: 3mm;
                        width: 86mm; max-width: 100%; min-height: 54mm; margin: 0 auto; padding: 4mm;
                        border: 0.2mm dashed #777; background: #fff; break-inside: avoid; }
                    .name { font-weight: 700; overflow-wrap: anywhere; }
                    .badge svg { display: block; width: 29mm; height: 29mm; background: #fff; }
                    @page { size: A4 portrait; margin: 12mm; }
                    @media print {
                        body { background: #fff; }
                        .actions { display: none; }
                        .badge { margin: 0; }
                    }
                </style>
            </head>
            <body>
                <div class="actions"><button id="print" type="button">Печать</button></div>
                <main class="badge">
                    <div class="name">{{WebUtility.HtmlEncode(employeeName)}}</div>
                    <div role="img" aria-label="QR-код сотрудника">{{svg}}</div>
                </main>
                <script>
                    document.getElementById("print").addEventListener("click", () => window.print());
                    window.addEventListener("load", () => window.print(), { once: true });
                </script>
            </body>
            </html>
            """;
    }
}
