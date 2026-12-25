using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Replenishment;

public sealed record ReplenishmentLocation(Guid Id, string Code, ZoneType ZoneType, bool IsActive, bool IsHeld,
    bool AllowsMultipleSkus, int DistinctSkuCount, IReadOnlySet<Guid> RelevantSkuIds)
{
    public string? Name { get; init; }
    public bool HasPickingCommitment { get; init; }
}

public sealed record ReplenishmentSourceStartState(
    ReplenishmentTask? Task, StorageLocation? Location);

public sealed record ReplenishmentTransferState(
    ReplenishmentTask? Task, StorageLocation? Source,
    StorageLocation? Destination,
    IReadOnlySet<Guid> DestinationSkuIds);

public sealed record ReplenishmentActiveSourceState(
    ReplenishmentTask? Task, StorageLocation? Source);

public sealed record ReplenishmentTransferCorrectionState(
    ReplenishmentTask Task, ReplenishmentSourceCycle Cycle,
    ReplenishmentTransfer Transfer, decimal EffectiveQuantity,
    int CorrectionCount);

public sealed record ReplenishmentTransferView(
    Guid Id, Guid TaskId, Guid StockKeepingUnitId, string? SkuName,
    string SourceLocationCode, string DestinationLocationCode,
    DateOnly? ExpirationDate, decimal OriginalQuantity,
    decimal EffectiveQuantity, string ConfirmedBy, DateTimeOffset ConfirmedAtUtc)
{
    public string? SkuCode { get; init; }
    public Guid InventoryMovementId { get; init; }
    public decimal AllocatedToAssembly { get; init; }
}

public sealed record ReplenishmentTaskSummary(
    Guid Id, Guid StockKeepingUnitId, string? SkuName,
    ReplenishmentTaskStatus Status, decimal OrderedQuantity,
    decimal TransferredQuantity, DateTimeOffset OrderedAtUtc,
    IReadOnlyList<ReplenishmentTransferView> Transfers)
{
    public string? SkuCode { get; init; }
    public decimal AssemblyOrderedQuantity { get; init; }
    public decimal AssemblyRemainingQuantity { get; init; }
    public int OpenCyclesAwaitedByAssembly { get; init; }
}

public sealed record ReplenishmentTaskTransferView(
    Guid Id, Guid DestinationLocationId, string DestinationCode,
    DateOnly? ExpirationDate, decimal Quantity, decimal EffectiveQuantity,
    DateTimeOffset ConfirmedAtUtc)
{
    public string? DestinationName { get; init; }
}

public sealed record ReplenishmentTaskCycleView(
    Guid Id, Guid SourceLocationId, string SourceCode,
    DateTimeOffset StartedAtUtc, DateTimeOffset? CompletedAtUtc,
    IReadOnlyList<ReplenishmentTaskTransferView> Transfers)
{
    public string? SourceName { get; init; }
}

public sealed record ReplenishmentSourceStockView(
    Guid SkuId, string? SkuName, DateOnly? ExpirationDate, decimal AvailableQuantity)
{
    public string? SkuCode { get; init; }
}

public sealed record ReplenishmentTaskDetail(
    Guid Id, string Number, Guid WarehouseId,
    Guid StockKeepingUnitId, string? SkuName, decimal OrderedQuantity,
    decimal TransferredQuantity, decimal RemainingQuantity, ReplenishmentTaskStatus Status,
    string? AssignedTo, DateTimeOffset OrderedAtUtc,
    Guid? RecommendedSourceLocationId, string? RecommendedSourceCode,
    Guid? RecommendedDestinationLocationId, string? RecommendedDestinationCode,
    IReadOnlyList<ReplenishmentTaskCycleView> Cycles,
    IReadOnlyList<ReplenishmentSourceStockView> ActiveSourceStock)
{
    public string? SkuCode { get; init; }
    public string? RecommendedSourceName { get; init; }
    public string? RecommendedDestinationName { get; init; }
}

public sealed record ReplenishmentQueueEntry(
    Guid Id, string Number, IReadOnlyList<string> AssemblyNumbers,
    Guid StockKeepingUnitId, string? SkuCode, string? SkuName,
    decimal OrderedQuantity, decimal TransferredQuantity, decimal RemainingQuantity,
    ReplenishmentTaskStatus Status, string? AssignedTo,
    DateTimeOffset OrderedAtUtc, Guid? RecommendedSourceLocationId,
    string? RecommendedSourceCode, Guid? RecommendedDestinationLocationId,
    string? RecommendedDestinationCode,
    IReadOnlyList<ShippingOrderQueue> SourceQueues)
{
    public string? RecommendedSourceName { get; init; }
    public string? RecommendedDestinationName { get; init; }
}

public interface IReplenishmentStore
{
    Task<ReplenishmentSourceStartState> LoadForSourceStartAsync(
        ICommandExecutionContext session, Guid taskId, string locationCode,
        CancellationToken ct);

    Task<ReplenishmentTransferState> LoadForTransferAsync(
        ICommandExecutionContext session, Guid taskId,
        string destinationLocationCode, CancellationToken ct);

    Task<ReplenishmentActiveSourceState> LoadActiveSourceAsync(
        ICommandExecutionContext session, Guid taskId, CancellationToken ct);

    Task<OperationResult> ReleaseSourceHoldAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, Guid taskId, CancellationToken ct);

    Task<OperationResult<int>> CompleteWaitingCancellationsAsync(
        ICommandExecutionContext session, Guid cycleId, DateTimeOffset now, CancellationToken ct);

    Task<ReplenishmentTransferCorrectionState?> LoadTransferCorrectionAsync(
        ICommandExecutionContext session, Guid transferId, CancellationToken ct);

    Task<OperationResult> RecordCoveredShortagesAsync(ICommandExecutionContext session,
        ReplenishmentTask task, IReadOnlyCollection<Guid> assemblyIds, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentTaskSummary>> ReadAssemblyTaskSummariesAsync(
        Guid assemblyId, CancellationToken ct);

    Task<ReplenishmentTaskDetail?> ReadTaskAsync(Guid taskId, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentLocation>> ReadLocationsAsync(Guid warehouseId,
        IReadOnlyList<StockAvailability> availability, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentTask>> ReadAssemblyTasksAsync(
        Guid assemblyId, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentTask>> ReadAssemblyTasksAsync(
        ICommandExecutionContext session, Guid assemblyId, CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, PickingSkuReplenishment>> ReadPickingReplenishmentsAsync(
        Guid assemblyId, Guid warehouseId, IReadOnlyCollection<Guid> skuIds, CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, PickingSkuReplenishment>> ReadPickingReplenishmentsAsync(
        ICommandExecutionContext session, Guid assemblyId, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);

    Task<IReadOnlySet<Guid>> ReadReservedLocationIdsAsync(
        ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> locationIds, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentQueueEntry>> ReadQueueAsync(
        Guid warehouseId, CancellationToken ct);

    Task<IReadOnlyList<ReplenishmentLocation>> LoadLocationsAsync(
        ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyList<StockAvailability> availability, CancellationToken ct);
}
