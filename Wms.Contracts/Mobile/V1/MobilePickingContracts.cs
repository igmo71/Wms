namespace Wms.Contracts.Mobile.V1;

public enum MobilePickingAssemblyStatus
{
    Draft = 0,
    Preparing = 1,
    InProgress = 2,
    Closed = 3,
    CancellationPending = 4,
    Cancelled = 5
}

public enum MobileShippingExchangeStage
{
    PendingPatch = 0,
    PatchConfirmed = 1,
    PostConfirmed = 2,
    NeedsReview = 3
}

public enum MobileShippingOrderQueue
{
    Unknown = 0,
    LiveQueue = 1,
    CollectByDate = 2,
    OwnDelivery = 3
}

public sealed record MobilePickingListSourceResponse(
    Guid SourceRefKey, string? Number, bool StartConfirmed,
    string? StartError, string? SourceCheckError)
{
    public MobileShippingOrderQueue Queue { get; init; }
    public string? ReceiverName { get; init; }
    public string? DeliveryDirection { get; init; }
    public string? Comment { get; init; }
    public MobileShippingExchangeStage? ExchangeStage { get; init; }
    public string? ExchangeError { get; init; }
}

public sealed record MobilePickingAssemblyListResponse(
    Guid Id, string Number, Guid WarehouseId, MobilePickingAssemblyStatus Status,
    long Revision, string CreatedBy, string ResponsibleUserId,
    string ResponsibleDisplayName, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc, bool HasWarning,
    IReadOnlyList<MobilePickingListSourceResponse> Sources)
{
    public long RouteRevision { get; init; }
}

public sealed record MobilePickingSourceResponse(
    Guid SourceRefKey, string? Number, string Status,
    bool Posted, bool DeletionMark, DateTimeOffset? LastCheckedAtUtc,
    string? LastCheckError, DateTimeOffset? StartConfirmedAtUtc,
    DateTimeOffset? LastStartAttemptAtUtc, string? LastStartError)
{
    public MobileShippingOrderQueue Queue { get; init; }
    public string? ReceiverName { get; init; }
    public MobileShippingExchangeStage? ExchangeStage { get; init; }
    public string? ExchangeError { get; init; }
}

public sealed record MobilePickingPlanLineResponse(
    Guid SourceRefKey, Guid SkuId, string? SkuCode, string? SkuName,
    decimal Quantity);

public sealed record MobilePickingAssemblyResponse(
    Guid Id, string Number, Guid WarehouseId, MobilePickingAssemblyStatus Status,
    long Revision, string CreatedBy, string ResponsibleUserId,
    string ResponsibleDisplayName, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? FirstStartAttemptAtUtc, DateTimeOffset? StartedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    IReadOnlyList<MobilePickingSourceResponse> Sources,
    IReadOnlyList<MobilePickingPlanLineResponse> PlanLines)
{
    public long RouteRevision { get; init; }
}

public sealed record MobilePickingFreeSourceResponse(
    Guid RefKey, string? Number, Guid WarehouseId, string Status);

public sealed record MobilePickingSourceResolutionResponse(
    MobilePickingAssemblyResponse? Assembly,
    MobilePickingFreeSourceResponse? FreeSource);

public sealed record MobilePickingSourceStartResponse(
    Guid SourceRefKey, bool Confirmed, string? Error);

public sealed record MobilePickingStartResponse(
    Guid PickingAssemblyId, MobilePickingAssemblyStatus Status,
    IReadOnlyList<MobilePickingSourceStartResponse> Sources);

public sealed record MobilePickingCommandIdResponse(Guid AssemblyId);

public sealed record MobilePickingExchangeDocumentResponse(
    Guid SourceRefKey, MobileShippingExchangeStage Stage, string? Error);

public sealed record MobilePickingCloseResponse(Guid AssemblyId,
    bool AllConfirmed, IReadOnlyList<MobilePickingExchangeDocumentResponse> Documents);

public sealed record MobilePickingResolveSourceRequest(string Barcode);
public sealed record MobilePickingCreateRequest(
    Guid ClientRequestId, Guid WarehouseId, string Barcode);
public sealed record MobilePickingAttachSourceRequest(
    Guid ClientRequestId, Guid WarehouseId, string Barcode);
public sealed record MobilePickingCommandRequest(
    Guid ClientRequestId, Guid WarehouseId);
public sealed record MobilePickingTakeOverRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision);

public sealed record MobilePickingResourceIdResponse(Guid Id);

public sealed record MobilePickingWorkSkuResponse(
    Guid SkuId, string? Code, string? Name, string? Unit,
    bool TracksExpirationDate, decimal PlannedQuantity,
    decimal ConfirmedQuantity)
{
    public decimal ReceivingAccountingQuantity { get; init; }
}

public sealed record MobilePickingWorkEntryResponse(
    Guid Id, Guid StorageLocationId, string LocationCode,
    Guid SkuId, DateOnly? ExpirationDate, decimal Quantity,
    string ConfirmedBy, DateTimeOffset ConfirmedAtUtc,
    bool FromReserve)
{
    public string? LocationName { get; init; }
}

public sealed record MobilePickingWorkResponse(
    Guid Id, MobilePickingAssemblyStatus Status, long Revision,
    string ResponsibleUserId,
    IReadOnlyList<MobilePickingWorkSkuResponse> Skus,
    IReadOnlyList<MobilePickingWorkEntryResponse> Entries)
{
    public long RouteRevision { get; init; }
}

public sealed record MobilePickingFreeStockResponse(decimal Quantity, bool HasExpiredStock);

public sealed record MobilePickingRouteStepResponse(
    Guid StorageLocationId, string LocationCode, Guid SkuId,
    DateOnly? ExpirationDate, decimal Quantity, bool DirectPalletPick)
{
    public string? LocationName { get; init; }
    public MobilePickingFreeStockResponse? CellAvailability { get; init; }
}

public sealed record MobilePickingRouteGapResponse(
    Guid SkuId, DateOnly? ExpirationDate, decimal Quantity);

public sealed record MobilePickingRouteResponse(
    long Revision, IReadOnlyList<MobilePickingRouteStepResponse> Steps,
    IReadOnlyList<MobilePickingRouteGapResponse> Gaps,
    MobilePickingReplenishmentsResponse Replenishments)
{
    public long RouteRevision { get; init; }
    public int TotalSkuCount { get; init; }
    public int FullyPickedSkuCount { get; init; }
}

public sealed record MobilePickingAvailabilityResponse(
    Guid StorageLocationId, string LocationCode, DateOnly? ExpirationDate,
    decimal AccountingQuantity, decimal AvailableQuantity,
    decimal ReservedQuantity, decimal BlockedQuantity, bool Held)
{
    public string? LocationName { get; init; }
    public bool CanPickNow { get; init; }
    public bool FromReserve { get; init; }
    public bool HasExpiredStock { get; init; }
    public bool? OfferedForSelection { get; init; }
}

public sealed record MobilePickingEntryResponse(
    Guid AssemblyId, Guid WarehouseId, string ResponsibleUserId, long Revision, long RouteRevision,
    MobilePickingWorkSkuResponse? Sku, IReadOnlyList<MobilePickingAvailabilityResponse> Locations,
    IReadOnlyList<MobilePickingWorkEntryResponse> Entries, MobilePickingRouteStepResponse? Next,
    bool HasGaps, bool AllPicked)
{
    public int TotalSkuCount { get; init; }
    public int FullyPickedSkuCount { get; init; }
}

public sealed record MobilePickingScanSourceRequest(
    Guid WarehouseId, Guid SkuId, string LocationCode,
    Guid? ScannedSkuId = null, DateOnly? ExpirationDate = null,
    bool DateGroupSelected = false, bool FromRouteTap = false);

public sealed record MobilePickingScannedSourceResponse(
    Guid StorageLocationId, string LocationCode, Guid SkuId,
    DateOnly? ExpirationDate, decimal AccountingQuantity,
    decimal AvailableQuantity, decimal SuggestedQuantity,
    decimal ReservedQuantity, decimal BlockedQuantity,
    bool RequiresVisualExpiryCheck)
{
    public string? LocationName { get; init; }
    public bool FromReserve { get; init; }
    public bool FromRouteTap { get; init; }
    public bool PalletHeld { get; init; }
    public decimal ExpectedPhysicalQuantity { get; init; }
    public decimal MaximumQuantity { get; init; }
}

public sealed record MobilePickingSelectSourceRequest(Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string LocationCode, Guid SkuId, DateOnly? ExpirationDate, decimal? DesiredQuantity = null, Guid? ScannedSkuId = null,
    bool DateGroupSelected = true, bool FromRouteTap = false);

public enum MobilePickingSourceSelectionState { Active, Consumed, Superseded }

public sealed record MobilePickingSourceSelectionResponse(Guid SelectionId, MobilePickingSourceSelectionState State,
    long Revision, long RouteRevision, MobilePickingScannedSourceResponse Source, decimal SelectedQuantity);

public sealed record MobilePickingHoldPalletRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string LocationCode, Guid SkuId, bool FromRouteTap = false, DateOnly? ExpirationDate = null);

public sealed record MobilePickingReturnPalletRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string ScannedLocationCode);

public sealed record MobilePickingConfirmRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string ScannedLocationCode, Guid SkuId, DateOnly? ExpirationDate,
    decimal Quantity, Guid SelectionId, Guid? ScannedSkuId = null);

public sealed record MobilePickingReduceRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string ScannedLocationCode, decimal Quantity,
    bool PhysicalReturnConfirmed, string? Explanation = null);

public sealed record MobilePickingShortageRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision,
    string ScannedLocationCode, Guid SkuId, DateOnly? ExpirationDate,
    decimal ExpectedQuantity, decimal FoundQuantity, Guid SelectionId,
    string? Comment = null);

public sealed record MobilePickingClosureCheckRequest(Guid ClientRequestId, Guid WarehouseId);

public sealed record MobilePickingClosureCoverageRow(Guid SkuId,
    decimal RemainingQuantity, decimal PickableQuantity, decimal ShortageQuantity);

public sealed record MobilePickingClosureCheckResponse(
    long Revision, long RouteRevision, bool FactMatchesPlan, bool CanOperatorClose,
    string? CoverageHash, IReadOnlyList<MobilePickingClosureCoverageRow> CoverageRows,
    IReadOnlyList<string> HardBlocks, IReadOnlyList<string> ManagerIssues);

public sealed record MobilePickingCloseRequest(
    Guid ClientRequestId, Guid WarehouseId, long ExpectedRevision, string? ReviewedCoverageHash = null);
