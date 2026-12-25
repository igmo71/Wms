using Wms.Integration.OneS;
using ZXing;
using ZXing.Common;

namespace Wms.WebApp.Barcodes;

internal static class OneSDocumentBarcode
{
    internal static string RenderSvg(Guid refKey, int width, int height)
    {
        var writer = new BarcodeWriterSvg
        {
            Format = BarcodeFormat.CODE_128,
            Options = new EncodingOptions { Width = width, Height = height, Margin = 20, PureBarcode = true }
        };
        var svg = writer.Write(OneSDocumentBarcodeCodec.Encode(refKey)).Content;
        return svg[svg.IndexOf("<svg", StringComparison.Ordinal)..];
    }
}
