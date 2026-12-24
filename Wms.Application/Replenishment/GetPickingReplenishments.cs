using System.Text.Json;
using System.Text.Json.Serialization;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Replenishment;

public sealed record PickingReplenishmentTaskView(Guid Id, string Number, Guid StockKeepingUnitId, decimal OrderedQuantity,
    decimal RemainingQuantity, ReplenishmentTaskStatus Status);

public sealed record ReplenishmentTaskReference(Guid Id, string Number, ReplenishmentTaskStatus Status);

public sealed record PickingSkuReplenishment(ReplenishmentTaskReference? CurrentTask,
    ReplenishmentTaskReference? CoveredTask, string? SkuCode = null, string? SkuName = null, string? Unit = null);

public sealed record ReplenishmentDeficit(Guid StockKeepingUnitId, decimal Quantity);

public sealed record PickingReplenishmentsView(
    Guid PickingAssemblyId, Guid WarehouseId, long Revision,
    IReadOnlyList<ReplenishmentDeficit> Deficits, IReadOnlyList<PickingReplenishmentTaskView> Tasks,
    PickingWorkView Work, IReadOnlyDictionary<Guid, decimal> PickableBySku,
    IReadOnlyDictionary<Guid, PickingSkuStock> StockBySku,
    IReadOnlyDictionary<Guid, PickingSkuReplenishment> ReplenishmentBySku)
{
    public DateTimeOffset? SnapshotAtUtc { get; init; }
    public long RouteRevision => Work.RouteRevision;
    public IReadOnlyDictionary<Guid, decimal> ShortageBySku { get; init; } = new Dictionary<Guid, decimal>();
    [JsonIgnore] public PickingRoute? Route { get; init; }
    [JsonIgnore] public IReadOnlyDictionary<(Guid LocationId, Guid SkuId), PickingFreeStock>? StockByCell { get; init; }
}

public sealed record PickingSkuStock(PickingFreeStock Storage, PickingFreeStock Reserve, decimal FreeStorageQuantity);

public sealed class GetPickingReplenishments(IPickingAssemblyQueryStore assemblies, WarehousePermission permission,
    BuildPickingRoute routeBuilder, IStockAvailabilityStore stock, IReplenishmentStore store,
    TimeProvider clock, ReplenishmentDispatcher dispatcher)
{
    internal sealed record ClosureCoverage(long RouteRevision, IReadOnlyList<PickingClosureCoverageRow> Rows, string? Hash);

    private sealed record ClosureSnapshot(int Version, PickingReplenishmentsView View,
        IReadOnlyList<PickingClosureCoverageRow>? CoverageRows = null, string? CoverageHash = null);

    public async Task<OperationResult<PickingReplenishmentsView>> ExecuteAsync(
        Guid assemblyId, string userId, CancellationToken ct = default,
        Guid? previousLocationId = null, Guid? nextLocationId = null)
    {
        if (assemblyId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return OperationError.Invalid("Укажите сборку и сотрудника.");
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess) return access.Error!;
        await using var session = await assemblies.OpenReadSessionAsync(ct);
        var header = await assemblies.GetReplenishmentReadStateAsync(session, assemblyId, ct);
        if (header is null) return OperationError.NotFound("Сборка WMS не найдена.");
        if (header.Status == PickingAssemblyStatus.Closed)
            return ReadClosedSnapshot(assemblyId, header);
        if (header.Status != PickingAssemblyStatus.InProgress || header.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Статус подпитки доступен исполнителю начатой сборки.");

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var work = await assemblies.GetWorkAsync(session, assemblyId, today, ct);
        if (work is null) return OperationError.NotFound("Сборка WMS не найдена.");
        if (work.Status != PickingAssemblyStatus.InProgress || work.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Статус подпитки доступен исполнителю начатой сборки.");
        return await ReadViewAsync(work, today, ct, session, previousLocationId, nextLocationId);
    }

    internal async Task<OperationResult<ClosureCoverage>> ReadClosureCoverageAsync(Guid assemblyId,
        long expectedRevision, CancellationToken ct)
    {
        await using var session = await assemblies.OpenReadSessionAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var view = await ReadClosureViewAsync(session, assemblyId, expectedRevision, today, ct);
        return view.IsSuccess ? Coverage(view.Value!) : view.Error!;
    }

    internal async Task<OperationResult<string>> CaptureClosureSnapshotAsync(ICommandExecutionContext session,
        Guid assemblyId, long expectedRevision, string? reviewedCoverageHash, DateTimeOffset closedAtUtc, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(closedAtUtc, clock.LocalTimeZone).DateTime);
        var view = await ReadClosureViewAsync(session, assemblyId, expectedRevision, today, ct);
        if (!view.IsSuccess) return view.Error!;
        var coverage = Coverage(view.Value!);
        if (coverage.Hash is not null && !string.Equals(coverage.Hash, reviewedCoverageHash, StringComparison.OrdinalIgnoreCase))
            return OperationError.Conflict("Обеспеченность сборки изменилась или ещё не проверена. Повторите проверку закрытия.");
        return JsonSerializer.Serialize(new ClosureSnapshot(3, view.Value!, coverage.Rows, coverage.Hash));
    }

    private async Task<OperationResult<PickingReplenishmentsView>> ReadClosureViewAsync(ICommandExecutionContext session,
        Guid assemblyId, long expectedRevision, DateOnly today, CancellationToken ct)
    {
        var work = await assemblies.GetWorkAsync(session, assemblyId, today, ct);
        if (work is null || work.Status != PickingAssemblyStatus.InProgress || work.Revision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась во время проверки. Повторите сверку.");
        return await ReadViewAsync(work, today, ct, session);
    }

    private static ClosureCoverage Coverage(PickingReplenishmentsView view)
    {
        var rows = view.Work.Skus.Where(x => x.PlannedQuantity > x.ConfirmedQuantity)
            .OrderBy(x => x.SkuId)
            .Select(x => new PickingClosureCoverageRow(x.SkuId, x.PlannedQuantity - x.ConfirmedQuantity,
                view.PickableBySku[x.SkuId], view.ShortageBySku[x.SkuId]))
            .ToArray();
        var hash = rows.Length == 0 ? null : CommandExecutor.ComputeHash(string.Join("\n", rows.Select(row =>
            FormattableString.Invariant($"{row.StockKeepingUnitId:N}|{row.RemainingQuantity:F3}|{row.PickableQuantity:F3}|{row.ShortageQuantity:F3}"))));
        return new ClosureCoverage(view.RouteRevision, rows, hash);
    }

    private static OperationResult<PickingReplenishmentsView> ReadClosedSnapshot(Guid assemblyId,
        PickingReplenishmentReadState header)
    {
        if (header.ClosedAtUtc is not { } closedAtUtc || string.IsNullOrWhiteSpace(header.ShortagesSnapshotJson))
            return OperationError.Conflict("Снимок недостач при закрытии сборки отсутствует.");
        try
        {
            var snapshot = JsonSerializer.Deserialize<ClosureSnapshot>(header.ShortagesSnapshotJson);
            var view = snapshot?.View;
            if (snapshot?.Version is not (2 or 3) || view is null || view.PickingAssemblyId != assemblyId
                || view.WarehouseId != header.WarehouseId || view.Work is null || view.Work.Id != assemblyId
                || view.Work.WarehouseId != header.WarehouseId || view.Work.Status != PickingAssemblyStatus.InProgress
                || view.Work.Revision != view.Revision || view.Work.Skus is null || view.Work.Entries is null
                || view.Deficits is null || view.Tasks is null || view.PickableBySku is null
                || view.StockBySku is null || view.ReplenishmentBySku is null)
                return OperationError.Conflict("Не удалось прочитать снимок недостач при закрытии сборки.");
            return view with
            {
                Revision = header.Revision,
                Work = view.Work with { Status = PickingAssemblyStatus.Closed, Revision = header.Revision,
                    RouteRevision = header.RouteRevision },
                SnapshotAtUtc = closedAtUtc
            };
        }
        catch (JsonException)
        {
            return OperationError.Conflict("Не удалось прочитать снимок недостач при закрытии сборки.");
        }
    }

    private async Task<OperationResult<PickingReplenishmentsView>> ReadViewAsync(PickingWorkView work,
        DateOnly today, CancellationToken ct, ICommandExecutionContext session,
        Guid? previousLocationId = null, Guid? nextLocationId = null)
    {
        var assemblyId = work.Id;
        var remaining = work.Skus.Where(x => x.PlannedQuantity > x.ConfirmedQuantity)
            .ToDictionary(x => x.SkuId, x => x.PlannedQuantity - x.ConfirmedQuantity);
        var skuIds = work.Skus.Select(x => x.SkuId).ToArray();
        var availability = await stock.ReadSkusAsync(session, work.WarehouseId, skuIds, ct);
        var tasks = await store.ReadAssemblyTasksAsync(session, assemblyId, ct);
        var replenishments = await store.ReadPickingReplenishmentsAsync(session, assemblyId, work.WarehouseId, skuIds, ct);
        var locations = await store.LoadLocationsAsync(session, work.WarehouseId, availability, ct);
        var locationById = locations.ToDictionary(x => x.Id);
        var route = routeBuilder.ExecuteReserved(new PickingRouteRequest(assemblyId, work.WarehouseId, today,
            remaining, availability, locations.Select(x =>
                new PickingRouteLocation(x.Id, x.Code, x.ZoneType, x.IsActive, x.DistinctSkuCount)
                { Name = x.Name }).ToArray(), previousLocationId, nextLocationId));
        if (!route.IsSuccess) return route.Error!;

        var stepsBySku = route.Value!.Steps.ToLookup(x => x.StockKeepingUnitId);
        var demand = work.Skus.ToDictionary(x => x.SkuId, x => new PickingDemand(
            remaining.GetValueOrDefault(x.SkuId),
            availability.Where(group => group.Group.StockKeepingUnitId == x.SkuId).Sum(group => group.RouteReservedFor(assemblyId)),
            stepsBySku[x.SkuId].Sum(step => step.Quantity)));
        var reserved = demand.ToDictionary(x => x.Key, x => x.Value.Pickable);
        var expiredBySku = availability.Where(x => x.Group.ExpirationDate < today && x.RouteReservedFor(assemblyId) > 0)
            .ToLookup(x => x.Group.StockKeepingUnitId);
        var stockBySku = work.Skus.ToDictionary(x => x.SkuId, x =>
        {
            var steps = stepsBySku[x.SkuId].ToLookup(step => step.DirectPalletPick);
            var expiredZones = expiredBySku[x.SkuId]
                .Select(group => locationById.GetValueOrDefault(group.Group.StorageLocationId)?.ZoneType).ToHashSet();
            return new PickingSkuStock(
                new PickingFreeStock(steps[false].Sum(step => step.Quantity), expiredZones.Contains(ZoneType.Storage)),
                new PickingFreeStock(steps[true].Sum(step => step.Quantity), expiredZones.Contains(ZoneType.Reserve)),
                availability.Where(group => group.Group.StockKeepingUnitId == x.SkuId
                    && (group.Group.ExpirationDate is null || group.Group.ExpirationDate >= today)
                    && locationById.GetValueOrDefault(group.Group.StorageLocationId) is
                        { IsActive: true, ZoneType: ZoneType.Storage }).Sum(group => group.AvailableQuantity));
        });

        var taskViews = tasks.Select(task =>
        {
            var contribution = task.Contributions.Single(x => x.PickingAssemblyId == assemblyId);
            return new PickingReplenishmentTaskView(task.Id, task.Number, task.StockKeepingUnitId, contribution.OrderedQuantity,
                contribution.RemainingQuantity, task.Status);
        }).ToArray();
        var ordered = taskViews.Where(x => x.Status is ReplenishmentTaskStatus.Ordered or ReplenishmentTaskStatus.InProgress)
            .ToLookup(x => x.StockKeepingUnitId, x => x.RemainingQuantity);
        var shortage = demand.ToDictionary(x => x.Key, x => x.Value.Shortage);
        var planned = await dispatcher.ReadPlanningNeedsAsync(session, assemblyId, work.WarehouseId,
            today, remaining.Keys, availability, locations, ct);
        if (!planned.IsSuccess) return planned.Error!;
        var deficits = planned.Value!.Select(x => new ReplenishmentDeficit(x.Key,
                Math.Max(0, x.Value - ordered[x.Key].Sum())))
            .Where(x => x.Quantity > 0).ToArray();
        var expiredCells = expiredBySku.SelectMany(x => x)
            .Select(x => (x.Group.StorageLocationId, x.Group.StockKeepingUnitId)).ToHashSet();
        var stockByCell = route.Value.Steps.GroupBy(x => (x.StorageLocationId, x.StockKeepingUnitId))
            .ToDictionary(x => x.Key, x => new PickingFreeStock(x.Sum(step => step.Quantity), expiredCells.Contains(x.Key)));
        return new PickingReplenishmentsView(assemblyId, work.WarehouseId, work.Revision, deficits,
            taskViews, work, reserved, stockBySku, replenishments)
        { ShortageBySku = shortage, Route = route.Value, StockByCell = stockByCell };
    }
}
