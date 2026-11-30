using Wms.Common;

namespace Wms.Integration.OneS;

public static class ShippingDocumentBarcodeCodec
{
    public static OperationResult<Guid> Decode(string? barcode)
    {
        var decoded = OneSDocumentBarcodeCodec.Decode(barcode);
        if (decoded.IsSuccess)
        {
            return decoded.Value == Guid.Empty
                ? OperationError.Invalid("Штрихкод РО 1С не может быть нулевым.")
                : decoded;
        }

        return string.IsNullOrEmpty(barcode)
            || barcode.Any(character => character is < '0' or > '9')
            ? OperationError.Invalid("Штрихкод РО 1С должен содержать десятичный Ref_Key.")
            : OperationError.Invalid("Штрихкод РО 1С содержит недопустимый Ref_Key.");
    }
}
