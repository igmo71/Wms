using Wms.Application.Authorization;
using Wms.Application.Inventory;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record PickingEntryView(PickingWorkView Work, PickingWorkSkuView? Sku,
    IReadOnlyList<PickingSkuLocation> Locations, PickingRouteStep? Next, bool HasGaps);

public sealed record PickingSkuLocation(StockAvailability Stock, PickingFreeStock FreeStock,
    bool CanPickNow, bool FromReserve, bool OfferedForSelection);

public sealed class GetPickingSku(
    IStockAvailabilityStore stock,
    WarehousePermission permission, IPickingAssemblyQueryStore queries, TimeProvider clock,
    BuildPickingRoute routes)
{
    public async Task<OperationResult<PickingEntryView>> ExecuteAsync(
        Guid assemblyId, Guid? skuId, string userId, CancellationToken ct = default)
    {
        if (assemblyId == Guid.Empty || skuId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return OperationError.Invalid("Укажите сборку, SKU и сотрудника.");
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess) return access.Error!;
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        await using var session = await queries.OpenReadSessionAsync(ct);
        var assembly = await queries.GetWorkAsync(session, assemblyId, today, ct);
        if (assembly is null) return OperationError.NotFound("Сборка WMS не найдена.");
        if (assembly.Status != PickingAssemblyStatus.InProgress
            || assembly.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Для Отбора примите начатую сборку на себя.");
        var remaining = assembly.Skus.Where(x => x.PlannedQuantity > x.ConfirmedQuantity)
            .ToDictionary(x => x.SkuId, x => x.PlannedQuantity - x.ConfirmedQuantity);
        if (skuId is null && remaining.Count == 0)
            return new PickingEntryView(assembly, null, [], null, false);
        if (skuId is Guid requested && !assembly.Skus.Any(x => x.SkuId == requested))
            return OperationError.Conflict("SKU отсутствует в плане и факте сборки.");

        // Reuse the same stock and location snapshot for the route and its first SKU.
        var availability = skuId is Guid id
            ? await stock.ReadPickingSkuAsync(session, assembly.WarehouseId, id, ct)
            : await stock.ReadSkusAsync(session, assembly.WarehouseId, remaining.Keys, ct);
        var locations = await queries.GetRouteLocationsAsync(session, assembly.WarehouseId,
            availability.Where(x => x.AccountingQuantity > 0)
                .Select(x => x.Group.StorageLocationId).Distinct().ToArray(), ct);
        PickingRouteStep? next = null;
        var hasGaps = false;
        if (skuId is null)
        {
            var route = routes.ExecuteReserved(new PickingRouteRequest(assemblyId, assembly.WarehouseId,
                today, remaining, availability, locations));
            if (!route.IsSuccess) return route.Error!;
            hasGaps = route.Value!.Gaps.Count > 0;
            next = route.Value.Steps.FirstOrDefault();
            if (next is null) return new PickingEntryView(assembly, null, [], null, hasGaps);
            skuId = next.StockKeepingUnitId;
            availability = availability.Where(x => x.Group.StockKeepingUnitId == skuId
                && x.IsActivePickingLocation).ToArray();
        }
        var sku = assembly.Skus.Single(x => x.SkuId == skuId);
        var choices = GetLocations(assemblyId, remaining.GetValueOrDefault(sku.SkuId), today, availability,
                locations.ToDictionary(x => x.Id))
            .OrderBy(x => x.Stock.Group.ExpirationDate is null)
            .ThenBy(x => x.Stock.Group.ExpirationDate)
            .ThenByDescending(x => x.FreeStock.Quantity)
            .ThenByDescending(x => new PickingAddress(x.Stock.Group.StorageLocationId,
                x.Stock.LocationCode), PickingAddressComparer.Instance)
            .ToArray();
        return new PickingEntryView(assembly, sku, choices, next, hasGaps);
    }

    internal static IEnumerable<PickingSkuLocation> GetLocations(Guid assemblyId,
        decimal remaining, DateOnly today, IReadOnlyList<StockAvailability> availability,
        IReadOnlyDictionary<Guid, PickingRouteLocation> locations)
    {
        var earliest = availability.Where(x => x.AvailableForAssemblyPick(assemblyId) > 0
                && x.Group.ExpirationDate >= today)
            .Min(x => x.Group.ExpirationDate);
        foreach (var group in availability.Where(x => x.AccountingQuantity > 0)
            .GroupBy(x => x.Group.StorageLocationId))
        {
            if (!locations.TryGetValue(group.Key, out var location) || !location.IsActive
                || location.ZoneType is not (ZoneType.Storage or ZoneType.Reserve)) continue;

            var cell = group.ToArray();
            var reserve = location.ZoneType == ZoneType.Reserve;
            var offeredPallet = false;
            if (reserve && remaining > 0 && location.DistinctSkuCount == 1)
            {
                var owned = cell.Any(x => x.Hold is { OwnerType: StorageLocationLockOwnerType.PickingAssembly }
                    && x.Hold.OwnerId == assemblyId);
                offeredPallet = owned || HoldPickingPallet.CheckWholePallet(cell, availability,
                    location.Id, assemblyId, remaining, today) is null;
            }

            foreach (var row in cell)
            {
                var free = PickingFreeStock.ForGroup(row, assemblyId, today);
                var offered = !reserve || (offeredPallet && free.Quantity > 0);
                var canPickNow = offered && remaining > 0 && free.Quantity > 0
                    && !free.HasExpiredStock && row.Group.ExpirationDate == earliest;
                yield return new PickingSkuLocation(row, free, canPickNow, reserve, offered);
            }
        }
    }
}
