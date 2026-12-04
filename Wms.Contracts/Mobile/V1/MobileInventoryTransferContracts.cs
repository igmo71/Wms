using System.Text.Json.Serialization;

namespace Wms.Contracts.Mobile.V1;

[JsonConverter(typeof(JsonStringEnumConverter<MobileInventoryTransferMode>))]
public enum MobileInventoryTransferMode { Direct, Transit }

public enum MobileInventoryTransferStatus
{
    Draft = 0,
    InProgress = 1,
    Completed = 2
}

public sealed record MobileInventoryTransferSummaryResponse(
    Guid Id,
    string Number,
    DateTime Date,
    Guid WarehouseId,
    string WarehouseName,
    MobileInventoryTransferStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    MobileInventoryTransferMode Mode);

public sealed record MobileInventoryTransferMovementResponse(
    Guid MovementId,
    Guid StockKeepingUnitId,
    string SkuCode,
    string SkuName,
    string? UnitOfMeasure,
    DateOnly? ExpirationDate,
    decimal Quantity,
    MobileInventoryMovementLocationResponse Source,
    MobileInventoryMovementLocationResponse Destination,
    DateTimeOffset PostedAtUtc);

public sealed record MobileInventoryTransferDetailsResponse(
    MobileInventoryTransferSummaryResponse Transfer,
    IReadOnlyList<MobileInventoryTransferMovementResponse> Movements,
    IReadOnlyList<MobileInventoryTransferSkuBalanceResponse> TransitBalances,
    string? OperatorDisplayName = null);

public sealed record MobileInventoryTransferSkuBalanceResponse(
    Guid StockKeepingUnitId,
    string SkuCode,
    string SkuName,
    string? UnitOfMeasure,
    DateOnly? ExpirationDate,
    decimal Quantity);

public sealed record MobileCreateInventoryTransferRequest(
    Guid ClientRequestId,
    Guid WarehouseId,
    [property: JsonRequired] MobileInventoryTransferMode Mode);

public sealed record MobileInventoryTransferReferenceResponse(Guid TransferId);

public sealed record MobileResolveDirectTransferSkuRequest(
    string Barcode,
    Guid SourceStorageLocationId);

public sealed record MobileDirectTransferSkuResponse(
    Guid Id,
    string Code,
    string Name,
    string? UnitOfMeasure,
    DateOnly? ExpirationDate,
    decimal AvailableQuantity);

public sealed record MobileDirectTransferSkuSearchResponse(
    Guid Id,
    string Code,
    string Name,
    string? UnitOfMeasure,
    DateOnly? ExpirationDate,
    decimal AvailableQuantity,
    bool IsExactMatch);

public sealed record MobileResolveTransitTransferSkuRequest(string Barcode);

public sealed record MobilePickToTransitRequest(
    Guid ClientRequestId,
    Guid SourceStorageLocationId,
    Guid StockKeepingUnitId,
    [property: JsonRequired] DateOnly? ExpirationDate,
    decimal Quantity);

public sealed record MobilePutFromTransitRequest(
    Guid ClientRequestId,
    Guid DestinationStorageLocationId,
    Guid StockKeepingUnitId,
    [property: JsonRequired] DateOnly? ExpirationDate,
    decimal Quantity);

public sealed record MobileTransferMovementResult(
    Guid MovementId,
    Guid TransferId);

public sealed record MobileMoveDirectInventoryTransferRequest(
    Guid ClientRequestId,
    Guid SourceStorageLocationId,
    Guid DestinationStorageLocationId,
    Guid StockKeepingUnitId,
    [property: JsonRequired] DateOnly? ExpirationDate,
    decimal Quantity);

public sealed record MobileInventoryMovementLocationResponse(
    Guid Id,
    string Address,
    string Name);

public sealed record MobileCompleteInventoryTransferRequest(Guid ClientRequestId);

