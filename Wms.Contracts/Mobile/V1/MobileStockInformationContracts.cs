namespace Wms.Contracts.Mobile.V1;

public sealed record MobileStockInformationRequest(Guid WarehouseId, string Barcode);

public sealed record MobileStockInformationResponse(
    MobileStockInformationResult? Cell, MobileStockInformationResult? Sku, bool SkuBarcodeAmbiguous);

public sealed record MobileStockInformationResult(
    string Code, string Name, string? Unit, IReadOnlyList<MobileStockInformationRow> Rows);

public sealed record MobileStockInformationRow(string Code, string Name, string? Unit, decimal Quantity);
