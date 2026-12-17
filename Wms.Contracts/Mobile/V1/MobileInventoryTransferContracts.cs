namespace Wms.Contracts.Mobile.V1;

public sealed record MobileInventoryTransferStockGroup(Guid SkuId, string SkuName, string? SkuCode,
    string? BaseUnit, DateOnly? ExpirationDate, decimal AccountingQuantity, decimal AvailableQuantity);

public sealed record MobileInventoryTransferSource(Guid LocationId, string Address, string Version,
    IReadOnlyList<MobileInventoryTransferStockGroup> Groups);

public sealed record MobileInventoryTransferLine(Guid SkuId, DateOnly? ExpirationDate, decimal Quantity);

public sealed record MobileConfirmInventoryTransferRequest(Guid ClientRequestId, Guid WarehouseId,
    Guid SourceId, string SourceVersion, Guid DestinationId, IReadOnlyList<MobileInventoryTransferLine> Lines);

public sealed record MobileInventoryTransferReferenceResponse(Guid TransferId, string Number);
