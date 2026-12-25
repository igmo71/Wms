using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record PickingAssemblyChangeState(
    ShippingOrder? Source, PickingAssembly? Assembly, Guid? LinkedAssemblyId);

public sealed record PickingCellSku(Guid Id, string? Code, string? Name,
    bool TracksExpirationDate);

public sealed record PickingWorkState(
    PickingAssembly? Assembly, IReadOnlyList<PickingEntry> Entries,
    StorageLocation? Location, IReadOnlyList<PickingCellSku> CellSkus)
{
    public ShippingOrderQueue PriorityQueue { get; init; } = ShippingOrderQueue.Unknown;
}

public sealed record PickingSelectionReadState(PickingSourceSelection Selection, PickingAssembly Assembly,
    string? SourceJson);

public sealed record PickingCancellationState(
    PickingAssembly? Assembly, IReadOnlyList<PickingEntry> Entries,
    IReadOnlyList<PickingReservation> ActiveReservations,
    IReadOnlyList<StorageLocationLock> PalletHolds,
    IReadOnlyList<ReplenishmentTask> Replenishments, bool HasPendingReplenishmentCycles = false);

public sealed record PickingStartSelection(PickingAssembly? Requested, PickingAssembly? Next,
    IReadOnlyList<PickingRouteStockLocation> Locations);

public sealed record PickingRouteStockLocation(StorageLocation Location, PickingRouteLocation Route);

public sealed record PickingStockChangeState(PickingWorkState Work,
    IReadOnlyList<PickingRouteStockLocation> Locations, IReadOnlyList<PickingRouteReservation> Reservations);

public interface IPickingAssemblyStore
{
    Task<PickingSourceSelection?> LoadSelectionAsync(ICommandExecutionContext session, Guid selectionId,
        Guid assemblyId, CancellationToken ct);
    Task<PickingSelectionReadState?> ReadSelectionAsync(Guid selectionId, Guid assemblyId, Guid requestId,
        string userId, CancellationToken ct);
    Task<Guid?> FindLinkedAssemblyIdAsync(Guid sourceId, CancellationToken ct);
    Task<PickingAssembly?> ReadAssemblyAsync(Guid assemblyId, CancellationToken ct);
    Task<PickingAssembly?> ReadStartStateAsync(Guid assemblyId, CancellationToken ct);
    Task<PickingAssembly?> ReadStartPlanAsync(Guid assemblyId, CancellationToken ct);
    Task<Guid?> FindWarehouseIdAsync(Guid assemblyId, CancellationToken ct);
    Task<ShippingOrder?> ReadSourceAsync(Guid sourceId, CancellationToken ct);
    Task<PickingAssembly?> LoadAssemblyAsync(
        ICommandExecutionContext session, Guid assemblyId, CancellationToken ct);
    Task<PickingAssembly?> LoadStartStateAsync(
        ICommandExecutionContext session, Guid assemblyId, CancellationToken ct);
    Task<OperationResult<PickingStartSelection>> LoadNextReadyStartAsync(
        ICommandExecutionContext session, Guid warehouseId, Guid assemblyId, CancellationToken ct);
    Task<IReadOnlyList<PickingRouteStockLocation>> LockRouteLocationsAsync(
        ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);
    Task<OperationResult<PickingStockChangeState>> LoadStockChangeAsync(ICommandExecutionContext session,
        Guid assemblyId, string locationCode, Guid skuId, CancellationToken ct);
    Task<OperationResult<PickingStockChangeState>> LoadReturnStockAsync(ICommandExecutionContext session,
        Guid assemblyId, Guid entryId, string locationCode, CancellationToken ct);
    Task<IReadOnlyList<PickingWorkState>> LoadRouteOwnersAsync(ICommandExecutionContext session,
        IReadOnlyCollection<Guid> assemblyIds, Guid skuId, CancellationToken ct);
    void RemoveRouteReservation(ICommandExecutionContext session, PickingRouteReservation reservation);
    void AdvanceRouteRevision(ICommandExecutionContext session, Guid assemblyId);
    Task<PickingRouteReservation?> FindRouteReservationAsync(ICommandExecutionContext session,
        Guid assemblyId, StockGroupKey group, CancellationToken ct);
    Task<IReadOnlyList<PickingRouteReservation>> LoadOwnRouteReservationsAsync(
        ICommandExecutionContext session, Guid assemblyId, Guid skuId, CancellationToken ct);
    Task<int> ReleaseAllRouteReservationsAsync(ICommandExecutionContext session,
        Guid assemblyId, IReadOnlyCollection<Guid> postingLocations, CancellationToken ct);
    Task<ShippingOrder?> LoadSourceAsync(
        ICommandExecutionContext session, Guid sourceId, CancellationToken ct);
    Task<bool> AreKnownSkusAsync(ICommandExecutionContext session,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);
    Task<PickingWorkState> ReadWorkAsync(Guid assemblyId, string? locationCode,
        CancellationToken ct);
    Task<PickingWorkState> LoadWorkAsync(ICommandExecutionContext session,
        Guid assemblyId, string? locationCode, bool includeSources, CancellationToken ct,
        IReadOnlyCollection<Guid>? additionalSkuIds = null);
    Task<PickingCancellationState> LoadCancellationAsync(
        ICommandExecutionContext session, Guid assemblyId, CancellationToken ct);
    Task<OperationResult> ReleasePickingHoldAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, Guid assemblyId, CancellationToken ct);
    Task<OperationResult> ValidatePickingClosureStockAsync(
        ICommandExecutionContext session, PickingAssembly assembly,
        IReadOnlyCollection<PickingEntry> entries, CancellationToken ct);
    Task ReleasePickingClosureHoldsAsync(ICommandExecutionContext session,
        Guid assemblyId, CancellationToken ct);
    Task<PickingAssemblyChangeState> LoadAsync(
        ICommandExecutionContext session, Guid? assemblyId, Guid sourceId, CancellationToken ct);
    Task<OperationResult> AssignNumberAsync(
        ICommandExecutionContext session, PickingAssembly assembly, CancellationToken ct);
}

internal static class PickingSourceEligibility
{
    public static OperationResult<IReadOnlyDictionary<Guid, decimal>> Plan(
        ShippingOrder source, Guid? expectedWarehouseId = null)
    {
        if (source.CurrentSourceJson is null || source.LastSourceCheckError is not null)
            return OperationError.Conflict("Документ 1С ещё не прошёл успешную сверку.");
        if (source.Status != ShippingOrderStatus.Prepared || !source.Posted
            || source.DeletionMark)
            return OperationError.Conflict("Для сборки нужен проведённый РО 1С в статусе Подготовлен.");
        if (expectedWarehouseId is Guid warehouseId && source.WarehouseId != warehouseId)
            return OperationError.Conflict("Документ 1С относится к другому складу.");

        var result = new Dictionary<Guid, decimal>();
        foreach (var item in source.Items)
        {
            if (!WarehouseQuantity.IsNonNegative(item.PlanQuantity))
                return OperationError.Conflict("Количество источника не поддерживается.");
            var quantity = result.GetValueOrDefault(item.StockKeepingUnitId) + item.PlanQuantity;
            if (!WarehouseQuantity.IsNonNegative(quantity))
                return OperationError.Conflict("Количество SKU в документе превышает допустимое.");
            result[item.StockKeepingUnitId] = quantity;
        }
        return OperationResult<IReadOnlyDictionary<Guid, decimal>>.Success(result);
    }
}
