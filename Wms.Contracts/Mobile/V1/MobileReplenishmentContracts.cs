namespace Wms.Contracts.Mobile.V1;

public enum MobileReplenishmentTaskStatus
{
    Ordered = 0,
    InProgress = 1,
    Completed = 2,
    Cancelled = 3
}

public sealed record MobileReplenishmentDeficitResponse(Guid SkuId, decimal Quantity);

public sealed record MobilePickingReplenishmentTaskResponse(Guid Id, string Number, Guid SkuId, decimal OrderedQuantity,
    decimal RemainingQuantity, MobileReplenishmentTaskStatus Status);

public sealed record MobileReplenishmentTaskReferenceResponse(Guid Id, string Number, MobileReplenishmentTaskStatus Status);

public sealed record MobilePickingSkuReplenishmentResponse(
    MobileReplenishmentTaskReferenceResponse? CurrentTask, MobileReplenishmentTaskReferenceResponse? CoveredTask,
    string? SkuCode, string? SkuName, string? Unit);

public sealed record MobilePickingReplenishmentsResponse(
    Guid PickingAssemblyId, long Revision,
    IReadOnlyList<MobileReplenishmentDeficitResponse> Deficits,
    IReadOnlyList<MobilePickingReplenishmentTaskResponse> Tasks,
    MobilePickingWorkResponse Work, IReadOnlyDictionary<Guid, decimal> PickableBySku)
{
    public DateTimeOffset? SnapshotAtUtc { get; init; }
    public long RouteRevision { get; init; }
    public IReadOnlyDictionary<Guid, decimal> ShortageBySku { get; init; } = new Dictionary<Guid, decimal>();
    public IReadOnlyDictionary<Guid, MobilePickingSkuStockResponse> StockBySku { get; init; } =
        new Dictionary<Guid, MobilePickingSkuStockResponse>();
    public IReadOnlyDictionary<Guid, MobilePickingSkuReplenishmentResponse> ReplenishmentBySku { get; init; } =
        new Dictionary<Guid, MobilePickingSkuReplenishmentResponse>();
}

public sealed record MobilePickingSkuStockResponse(MobilePickingFreeStockResponse Storage,
    MobilePickingFreeStockResponse Reserve)
{
    public decimal FreeStorageQuantity { get; init; }
}

public sealed record MobileReplenishmentQueueItemResponse(
    Guid Id, string Number, IReadOnlyList<string> AssemblyNumbers,
    Guid SkuId, string? SkuCode, string? SkuName,
    decimal OrderedQuantity, decimal TransferredQuantity, decimal RemainingQuantity,
    MobileReplenishmentTaskStatus Status, string? AssigneeDisplayName,
    DateTimeOffset OrderedAtUtc, string PriorityQueue,
    Guid? RecommendedSourceLocationId, string? RecommendedSourceCode,
    Guid? RecommendedDestinationLocationId, string? RecommendedDestinationCode)
{
    public string? RecommendedSourceName { get; init; }
    public string? RecommendedDestinationName { get; init; }
}

public sealed record MobileReplenishmentTransferResponse(
    Guid Id, Guid DestinationLocationId, string DestinationCode,
    DateOnly? ExpirationDate, decimal OriginalQuantity,
    decimal EffectiveQuantity, DateTimeOffset ConfirmedAtUtc)
{
    public string? DestinationName { get; init; }
}

public sealed record MobileReplenishmentSourceCycleResponse(
    Guid Id, Guid SourceLocationId, string SourceCode,
    DateTimeOffset StartedAtUtc, DateTimeOffset? CompletedAtUtc,
    IReadOnlyList<MobileReplenishmentTransferResponse> Transfers)
{
    public string? SourceName { get; init; }
}

public sealed record MobileReplenishmentSourceStockResponse(
    Guid SkuId, string? SkuName, DateOnly? ExpirationDate, decimal AvailableQuantity)
{
    public string? SkuCode { get; init; }
}

public sealed record MobileReplenishmentTaskResponse(
    Guid Id, string Number, Guid WarehouseId,
    Guid SkuId, string? SkuName, decimal OrderedQuantity,
    decimal TransferredQuantity, decimal RemainingQuantity, MobileReplenishmentTaskStatus Status,
    string? AssignedTo, DateTimeOffset OrderedAtUtc,
    Guid? RecommendedSourceLocationId, string? RecommendedSourceCode,
    Guid? RecommendedDestinationLocationId, string? RecommendedDestinationCode,
    IReadOnlyList<MobileReplenishmentSourceCycleResponse> Cycles,
    IReadOnlyList<MobileReplenishmentSourceStockResponse> ActiveSourceStock)
{
    public string? SkuCode { get; init; }
    public string? RecommendedSourceName { get; init; }
    public string? RecommendedDestinationName { get; init; }
}

public sealed record MobileReplenishmentResourceIdResponse(Guid Id);
public sealed record MobileReplenishmentStartSourceResponse(Guid TaskId, bool Started, Guid? SourceCycleId);

public sealed record MobileReplenishmentStartSourceRequest(
    Guid ClientRequestId, Guid WarehouseId, string SourceLocationCode);

public sealed record MobileReplenishmentTransferRequest(
    Guid ClientRequestId, Guid WarehouseId, Guid SourceCycleId,
    string DestinationLocationCode, Guid SkuId,
    DateOnly? ExpirationDate, decimal Quantity);

public sealed record MobileReplenishmentCompleteSourceRequest(
    Guid ClientRequestId, Guid WarehouseId, Guid SourceCycleId,
    string ScannedSourceLocationCode);
