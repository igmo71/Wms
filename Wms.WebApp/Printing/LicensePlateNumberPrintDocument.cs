using System.Net;
using System.Text;
using Wms.Domain;
using ZXing;
using ZXing.Common;

namespace Wms.WebApp.Printing;

public static class LicensePlateNumberPrintDocument
{
    public static string Render(IReadOnlyList<LicensePlateNumber> labels, bool roll)
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="ru"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            """);
        html.Append(roll ? "<title>Этикетки LPN — 100 × 50 мм</title>" : "<title>Этикетки LPN — A4</title>");
        html.Append("""
            <style>
            *{box-sizing:border-box}body{margin:0;background:#eee;color:#000;font-family:Arial,sans-serif}
            header{padding:16px;text-align:center}button{padding:10px 24px;font-size:16px;cursor:pointer}
            .sheet{margin:12px auto;background:white}
            .label{text-align:center;break-inside:avoid}
            .barcode svg{display:block;width:84mm;height:25mm;margin:auto}
            .code{font:700 17pt monospace;margin-top:2mm}
            @media print{body{background:white}header{display:none}.sheet{margin:0;break-after:page}.sheet:last-child{break-after:auto}}
            """);
        html.Append(roll ? RollLayout : A4Layout);
        html.Append("""
            </style></head><body onafterprint="window.close()"><header><h1>Этикетки LPN</h1>
            """);
        html.Append(roll
            ? "<p>Выберите принтер этикеток и формат 100 × 50 мм. Масштаб 100%, без полей и колонтитулов.</p>"
            : "<p>А4, книжная ориентация, масштаб 100%, без полей и колонтитулов. 10 этикеток на листе.</p>");
        html.Append("""
            <p>Повторная печать использует те же коды. Не наклеивайте копии одного кода на разные LPN.</p>
            <button onclick="window.print()">Печать</button></header>
            """);
        var writer = new BarcodeWriterSvg
        {
            Format = BarcodeFormat.CODE_128,
            Options = new EncodingOptions
            {
                // Render the roll barcode at 8 dots/mm for its 84 × 25 mm box.
                Width = roll ? 672 : 840,
                Height = roll ? 200 : 250,
                Margin = 20,
                PureBarcode = true
            }
        };
        foreach (var page in labels.Chunk(roll ? 1 : 10))
        {
            html.Append("<section class=\"sheet\">");
            foreach (var label in page)
            {
                var svg = writer.Write(label.Code).Content;
                // Embed only the SVG element, without an XML declaration or document type inside HTML.
                svg = svg[svg.IndexOf("<svg", StringComparison.Ordinal)..];
                html.Append("<article class=\"label\">");
                if (!roll)
                    html.Append("<div class=\"caption\">WMS · LPN</div>");

                html.Append("<div class=\"barcode\">").Append(svg)
                    .Append("</div><div class=\"code\">").Append(WebUtility.HtmlEncode(label.Code))
                    .Append("</div></article>");
            }
            html.Append("</section>");
        }
        return html.Append("</body></html>").ToString();
    }

    private const string A4Layout = """
        .sheet{width:210mm;height:297mm;padding:10mm;
            display:grid;grid-template-columns:repeat(2,95mm);grid-template-rows:repeat(5,55mm);align-content:start}
        .label{padding:5mm;border:0.2mm dashed #bbb;overflow:hidden}
        .caption{font-size:9pt;margin-bottom:2mm}
        @page{size:A4 portrait;margin:0}
        """;

    private const string RollLayout = """
        .sheet{width:100mm}
        .label{height:50mm;display:flex;flex-direction:column;align-items:center;justify-content:center}
        .barcode svg{shape-rendering:crispEdges}
        @page{size:100mm 50mm;margin:0}
        @media print{
            .sheet{width:100%}
            /* Leave room for page size rounding while keeping the content centered at 25 mm. */
            .label{height:48mm;padding-top:2mm}
        }
        """;
}
