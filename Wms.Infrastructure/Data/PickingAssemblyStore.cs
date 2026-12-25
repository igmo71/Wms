using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class PickingAssemblyStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IPickingAssemblyStore
{
    public Task<PickingSourceSelection?> LoadSelectionAsync(ICommandExecutionContext context, Guid selectionId,
        Guid assemblyId, CancellationToken ct) => Session(context).Db.PickingSourceSelections
        .SingleOrDefaultAsync(x => x.Id == selectionId && x.PickingAssemblyId == assemblyId, ct);

    public async Task<PickingSelectionReadState?> ReadSelectionAsync(Guid selectionId, Guid assemblyId, Guid requestId,
        string userId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await (from selection in db.PickingSourceSelections.AsNoTracking()
            join assembly in db.PickingAssemblies.AsNoTracking() on selection.PickingAssemblyId equals assembly.Id
            where selection.Id == selectionId && selection.PickingAssemblyId == assemblyId && selection.UserId == userId
            select new PickingSelectionReadState(selection, assembly, db.WarehouseAuditEvents
                .Where(x => x.RequestId == requestId && x.CommandUserId == userId
                    && x.PickingAssemblyId == assemblyId && x.EventType == SelectPickingSource.SelectedEventType)
                .Select(x => x.AfterValuesJson).FirstOrDefault())).SingleOrDefaultAsync(ct);
    }

    public async Task<PickingAssembly?> ReadAssemblyAsync(Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var assembly = await db.PickingAssemblies.AsNoTracking()
            .Include(x => x.SourceLinks).Include(x => x.PlanLines)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
        await transaction.CommitAsync(ct);
        return assembly;
    }

    public async Task<PickingAssembly?> ReadStartStateAsync(Guid assemblyId, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Read picking start state");
        activity?.SetTag("AssemblyId", assemblyId);
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var addressed = db.Warehouses.Addressed();
        return await db.PickingAssemblies.AsNoTracking().Include(x => x.SourceLinks)
            .SingleOrDefaultAsync(x => x.Id == assemblyId
                && addressed.Any(w => w.Id == x.WarehouseId), ct);
    }

    public async Task<PickingAssembly?> ReadStartPlanAsync(Guid assemblyId, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Read picking start plan");
        activity?.SetTag("AssemblyId", assemblyId);
        return await ReadAssemblyAsync(assemblyId, ct);
    }

    public async Task<Guid?> FindWarehouseIdAsync(Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.PickingAssemblies.Where(x => x.Id == assemblyId)
            .Select(x => (Guid?)x.WarehouseId).SingleOrDefaultAsync(ct);
    }

    public async Task<ShippingOrder?> ReadSourceAsync(Guid sourceId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.ShippingOrders.AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == sourceId, ct);
    }

    public async Task<PickingAssembly?> LoadAssemblyAsync(
        ICommandExecutionContext context, Guid assemblyId, CancellationToken ct)
    {
        var session = Session(context);
        await session.BeginSerializableAsync(ct);
        await WarehouseScopeLock.LockAssembliesAsync(session, [assemblyId], ct);
        return await session.Db.PickingAssemblies
            .Include(x => x.SourceLinks).Include(x => x.PlanLines)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
    }

    public async Task<PickingAssembly?> LoadStartStateAsync(
        ICommandExecutionContext context, Guid assemblyId, CancellationToken ct)
    {
        var session = Session(context);
        await session.BeginSerializableAsync(ct);
        await WarehouseScopeLock.LockAssembliesAsync(session, [assemblyId], ct);
        using var activity = PickingTracing.Source.StartActivity("Load picking start state for update");
        activity?.SetTag("AssemblyId", assemblyId);
        var addressed = session.Db.Warehouses.Addressed();
        return await session.Db.PickingAssemblies.Include(x => x.SourceLinks)
            .SingleOrDefaultAsync(x => x.Id == assemblyId
                && addressed.Any(w => w.Id == x.WarehouseId), ct);
    }

    public async Task<OperationResult<PickingStartSelection>> LoadNextReadyStartAsync(
        ICommandExecutionContext context, Guid warehouseId, Guid assemblyId, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        if (db.Database.CurrentTransaction is null)
            await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        using (var activity = PickingTracing.Source.StartActivity("Acquire picking allocation lock"))
        {
            var acquired = await WarehouseScopeLock.AcquireApplicationAsync(db, $"picking-start:{warehouseId:N}", ct);
            activity?.SetTag("WarehouseId", warehouseId);
            activity?.SetTag("Acquired", acquired);
            if (!acquired)
                return OperationError.Conflict("Не удалось распределить товар; повторите начало сборки.");
        }

        using var selectionActivity = PickingTracing.Source.StartActivity("Select picking assembly for allocation");
        await using var discovery = await contextFactory.CreateDbContextAsync(ct);
        var assemblies = discovery.PickingAssemblies.AsNoTracking().Where(x => x.WarehouseId == warehouseId);
        var requested = await assemblies.Include(x => x.SourceLinks)
            .SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
        if (requested?.IsReadyForAllocation != true)
            return new PickingStartSelection(requested, null, []);

        var sources = await assemblies.AsNoTracking()
            .Where(x => x.Status == PickingAssemblyStatus.Preparing
                && !x.SourceLinks.Any(link => link.DetachedAtUtc == null && link.StartConfirmedAtUtc == null))
            .SelectMany(x => x.SourceLinks.Where(link => link.DetachedAtUtc == null))
            .Select(link => new { link.PickingAssemblyId, link.StartConfirmedAtUtc, Queue = link.ShippingOrder!.Queue })
            .ToArrayAsync(ct);
        var nextId = sources.GroupBy(x => x.PickingAssemblyId)
            .OrderBy(x => x.Min(link => ShippingQueuePriority.Rank(link.Queue)))
            .ThenBy(x => x.Max(link => link.StartConfirmedAtUtc))
            .ThenBy(x => x.Key)
            .Select(x => (Guid?)x.Key).FirstOrDefault();
        if (nextId is not Guid readyId)
            return new PickingStartSelection(requested, null, []);

        var skuIds = await discovery.PickingAssemblyPlanLines.AsNoTracking()
            .Where(x => x.PickingAssemblyId == readyId && x.Quantity > 0)
            .Select(x => x.StockKeepingUnitId).Distinct().ToArrayAsync(ct);
        var scope = await WarehouseScopeLock.AcquireAsync(session, contextFactory, warehouseId,
            skuIds, [], [assemblyId, readyId], ct);
        if (!scope.IsSuccess) return scope.Error!;

        requested = await db.PickingAssemblies.Include(x => x.SourceLinks)
            .SingleOrDefaultAsync(x => x.Id == assemblyId && x.WarehouseId == warehouseId, ct);
        var next = await db.PickingAssemblies.Include(x => x.SourceLinks).Include(x => x.PlanLines)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == readyId && x.WarehouseId == warehouseId, ct);
        if (next is not null && next.PlanLines.Any(x => x.Quantity > 0 && !skuIds.Contains(x.StockKeepingUnitId)))
            return OperationError.Conflict("План сборки изменился. Повторите начало сборки.");
        var locations = await ReadLockedRouteLocationsAsync(session, warehouseId, scope.Value!, ct);
        return new PickingStartSelection(requested, next, locations);
    }

    public async Task<IReadOnlyList<PickingRouteStockLocation>> LockRouteLocationsAsync(
        ICommandExecutionContext context, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        if (skuIds.Count == 0) return [];
        var session = Session(context);
        var scope = await WarehouseScopeLock.AcquireAsync(session, contextFactory, warehouseId, skuIds, [], [], ct);
        if (!scope.IsSuccess) throw ScopeConflict(scope.Error!);
        return await ReadLockedRouteLocationsAsync(session, warehouseId, scope.Value!, ct);
    }

    private static async Task<IReadOnlyList<PickingRouteStockLocation>> ReadLockedRouteLocationsAsync(
        CommandExecutionStore.Session session, Guid warehouseId, IReadOnlyDictionary<Guid, StorageLocation> locked,
        CancellationToken ct)
    {
        var routes = await PickingAssemblyQueryStore.ReadRouteLocationsAsync(session.Db, warehouseId,
            locked.Keys.ToArray(), ct, session);
        return routes.Select(x => new PickingRouteStockLocation(locked[x.Id], x)).ToArray();
    }

    public async Task<OperationResult<PickingStockChangeState>> LoadStockChangeAsync(
        ICommandExecutionContext context, Guid assemblyId, string locationCode, Guid skuId, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        await using var discovery = await contextFactory.CreateDbContextAsync(ct);
        var warehouseId = await discovery.PickingAssemblies.AsNoTracking().Where(x => x.Id == assemblyId)
            .Select(x => (Guid?)x.WarehouseId).SingleOrDefaultAsync(ct);
        if (warehouseId is not Guid warehouse)
            return new PickingStockChangeState(new PickingWorkState(null, [], null, []), [], []);
        var scanned = await FindLocationIdAsync(discovery, warehouse, locationCode, ct);
        if (db.Database.CurrentTransaction is null)
            await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var scope = await WarehouseScopeLock.AcquireAsync(session, contextFactory, warehouse, [skuId],
            scanned is Guid locationId ? [locationId] : [], [assemblyId], ct);
        if (!scope.IsSuccess) return scope.Error!;
        var locked = scope.Value!;
        var locations = await ReadLockedRouteLocationsAsync(session, warehouse, locked, ct);
        var work = await ReadWorkCoreAsync(db, assemblyId, locationCode, ct, locked);
        if (work.Assembly is not null)
            session.LoadedPickingEntries.Add((assemblyId, skuId));
        var reservations = await db.PickingRouteReservations
            .Where(x => x.WarehouseId == warehouse && x.StockKeepingUnitId == skuId).ToArrayAsync(ct);
        if (reservations.Any(x => !locked.ContainsKey(x.StorageLocationId)))
            return OperationError.Conflict("Состав ячеек с закреплением изменился. Повторно сканируйте ячейку.");
        var ownerIds = reservations.Select(x => x.PickingAssemblyId).Distinct().ToArray();
        await db.PickingAssemblies.Where(x => ownerIds.Contains(x.Id)).LoadAsync(ct);
        return new PickingStockChangeState(work, locations, reservations);
    }

    public async Task<IReadOnlyList<PickingWorkState>> LoadRouteOwnersAsync(
        ICommandExecutionContext context, IReadOnlyCollection<Guid> assemblyIds, Guid skuId, CancellationToken ct)
    {
        if (assemblyIds.Count == 0)
            return [];
        var session = Session(context);
        await LoadPlansAsync(session.Db, assemblyIds, ct);
        var owners = session.Db.PickingAssemblies.Local.Where(x => assemblyIds.Contains(x.Id)
            && x.Status == PickingAssemblyStatus.InProgress).ToArray();
        return await ReadDemandOwnersAsync(session, owners, [skuId], ct);
    }

    internal static async Task LoadPlansAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> ids,
        CancellationToken ct, Guid[]? demandSkus = null)
    {
        var missing = ids.ToHashSet();
        foreach (var owner in db.PickingAssemblies.Local)
            if (missing.Contains(owner.Id) && db.Entry(owner).Collection(x => x.PlanLines).IsLoaded)
                missing.Remove(owner.Id);
        if (missing.Count == 0) return;

        var query = db.PickingAssemblies.Where(x => missing.Contains(x.Id));
        if (demandSkus is not null)
            query = query.Where(x => x.PlanLines.Any(p => demandSkus.Contains(p.StockKeepingUnitId)));
        await query.Include(x => x.PlanLines).LoadAsync(ct);
    }

    internal static async Task<IReadOnlyList<PickingWorkState>> ReadDemandOwnersAsync(
        CommandExecutionStore.Session session, PickingAssembly[] owners, Guid[] skuIds, CancellationToken ct)
    {
        if (owners.Length == 0) return [];
        var db = session.Db;
        var ids = owners.Select(x => x.Id).ToHashSet();
        var priorities = session.DemandPriorities;
        var missing = ids.Where(id => !priorities.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            var queues = await db.PickingAssemblySourceLinks
                .Where(x => missing.Contains(x.PickingAssemblyId) && x.DetachedAtUtc == null)
                .Select(x => new { x.PickingAssemblyId, Queue = x.ShippingOrder!.Queue })
                .ToArrayAsync(ct);
            var byOwner = queues.ToLookup(x => x.PickingAssemblyId, x => x.Queue);
            foreach (var id in missing)
                priorities[id] = byOwner[id].DefaultIfEmpty(ShippingOrderQueue.Unknown).MinBy(ShippingQueuePriority.Rank);
        }

        var incomplete = ids.Where(id => skuIds.Any(sku => !session.LoadedPickingEntries.Contains((id, sku)))).ToArray();
        if (incomplete.Length > 0)
        {
            await db.PickingEntries.Where(x => incomplete.Contains(x.PickingAssemblyId)
                && skuIds.Contains(x.StockKeepingUnitId)).LoadAsync(ct);
            foreach (var id in incomplete)
                foreach (var sku in skuIds)
                    session.LoadedPickingEntries.Add((id, sku));
        }
        var entries = db.PickingEntries.Local.Where(x => ids.Contains(x.PickingAssemblyId)
            && skuIds.Contains(x.StockKeepingUnitId)).ToLookup(x => x.PickingAssemblyId);
        return owners.Select(x => new PickingWorkState(x, entries[x.Id].ToArray(), null, [])
        {
            PriorityQueue = priorities[x.Id]
        }).ToArray();
    }

    public async Task<OperationResult<PickingStockChangeState>> LoadReturnStockAsync(
        ICommandExecutionContext context, Guid assemblyId, Guid entryId, string locationCode, CancellationToken ct)
    {
        var skuId = await Session(context).Db.PickingEntries.AsNoTracking()
            .Where(x => x.Id == entryId && x.PickingAssemblyId == assemblyId)
            .Select(x => (Guid?)x.StockKeepingUnitId).SingleOrDefaultAsync(ct);
        if (skuId is not Guid sku)
            return OperationError.NotFound("Запись Отбора не найдена в этой сборке.");
        return await LoadStockChangeAsync(context, assemblyId, locationCode, sku, ct);
    }

    public void RemoveRouteReservation(ICommandExecutionContext context, PickingRouteReservation reservation) =>
        Session(context).Db.PickingRouteReservations.Remove(reservation);

    public void AdvanceRouteRevision(ICommandExecutionContext context, Guid assemblyId) =>
        Session(context).Db.PickingAssemblies.Local.Single(x => x.Id == assemblyId).AdvanceRouteRevision();

    public async Task<PickingRouteReservation?> FindRouteReservationAsync(
        ICommandExecutionContext context, Guid assemblyId, StockGroupKey group, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        if (!session.LoadedStock.Contains((group.WarehouseId, group.StockKeepingUnitId)))
            await db.PickingRouteReservations.Where(x => x.PickingAssemblyId == assemblyId
                && x.WarehouseId == group.WarehouseId && x.StorageLocationId == group.StorageLocationId
                && x.StockKeepingUnitId == group.StockKeepingUnitId && x.ExpirationDate == group.ExpirationDate)
                .LoadAsync(ct);
        return db.PickingRouteReservations.Local.SingleOrDefault(x => x.PickingAssemblyId == assemblyId
            && x.WarehouseId == group.WarehouseId && x.StorageLocationId == group.StorageLocationId
            && x.StockKeepingUnitId == group.StockKeepingUnitId && x.ExpirationDate == group.ExpirationDate);
    }

    public async Task<IReadOnlyList<PickingRouteReservation>> LoadOwnRouteReservationsAsync(
        ICommandExecutionContext context, Guid assemblyId, Guid skuId, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        var owner = db.PickingAssemblies.Local.FindEntry(assemblyId)?.Entity;
        if (owner is null || !session.LoadedStock.Contains((owner.WarehouseId, skuId)))
            await db.PickingRouteReservations.Where(x => x.PickingAssemblyId == assemblyId
                && x.StockKeepingUnitId == skuId).LoadAsync(ct);
        return db.PickingRouteReservations.Local.Where(x => x.PickingAssemblyId == assemblyId
            && x.StockKeepingUnitId == skuId).ToArray();
    }

    public async Task<int> ReleaseAllRouteReservationsAsync(ICommandExecutionContext context,
        Guid assemblyId, IReadOnlyCollection<Guid> postingLocations, CancellationToken ct)
    {
        var db = Session(context).Db;
        await db.PickingRouteReservations.Where(x => x.PickingAssemblyId == assemblyId).LoadAsync(ct);
        var rows = db.PickingRouteReservations.Local.Where(x => x.PickingAssemblyId == assemblyId).ToArray();
        var reservationLocations = rows.Select(x => x.StorageLocationId).Distinct().ToArray();
        var locations = await InventoryLocationLock.AcquireAsync(db, reservationLocations.Concat(postingLocations), ct);
        foreach (var locationId in reservationLocations)
        {
            locations[locationId].AdvanceOperationalRevision();
            context.RegisterWarehouseLocationChange(locationId);
        }
        db.PickingRouteReservations.RemoveRange(rows);
        if (rows.Length > 0) AdvanceRouteRevision(context, assemblyId);
        return rows.Length;
    }

    public Task<ShippingOrder?> LoadSourceAsync(
        ICommandExecutionContext context, Guid sourceId, CancellationToken ct) =>
        Session(context).Db.ShippingOrders.Include(x => x.Items).Include(x => x.BaseItems)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == sourceId, ct);

    public async Task<bool> AreKnownSkusAsync(ICommandExecutionContext context,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        var distinct = skuIds.Distinct().ToArray();
        if (distinct.Length == 0) return true;
        var count = await Session(context).Db.StockKeepingUnits.CountAsync(
            x => distinct.Contains(x.Id) && !x.DeletionMark, ct);
        return count == distinct.Length;
    }

    public async Task<PickingWorkState> ReadWorkAsync(
        Guid assemblyId, string? locationCode, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadWorkCoreAsync(db, assemblyId, locationCode, ct);
    }

    public async Task<PickingWorkState> LoadWorkAsync(
        ICommandExecutionContext context, Guid assemblyId, string? locationCode,
        bool includeSources, CancellationToken ct, IReadOnlyCollection<Guid>? additionalSkuIds = null)
    {
        var session = Session(context);
        var locked = await LockWorkScopeAsync(session, assemblyId, locationCode, additionalSkuIds ?? [], ct);
        return await ReadWorkCoreAsync(session.Db, assemblyId, locationCode, ct, locked, includeSources);
    }

    private async Task<IReadOnlyDictionary<Guid, StorageLocation>> LockWorkScopeAsync(
        CommandExecutionStore.Session session, Guid assemblyId, string? locationCode,
        IReadOnlyCollection<Guid> additionalSkuIds, CancellationToken ct, bool forCancellation = false)
    {
        await using var discovery = await contextFactory.CreateDbContextAsync(ct);
        var scope = await ReadWorkScopeAsync(discovery, assemblyId, locationCode, ct, forCancellation);
        if (scope is null)
            return new Dictionary<Guid, StorageLocation>();

        var skuIds = scope.SkuIds.Concat(additionalSkuIds).Distinct().ToArray();
        var locked = await WarehouseScopeLock.AcquireAsync(session, contextFactory, scope.WarehouseId,
            skuIds, scope.LocationIds, [assemblyId], ct);
        if (!locked.IsSuccess) throw ScopeConflict(locked.Error!);

        var actual = await ReadWorkScopeAsync(session.Db, assemblyId, locationCode, ct, forCancellation);
        if (actual is not null && (actual.WarehouseId != scope.WarehouseId
            || actual.SkuIds.Any(id => !skuIds.Contains(id))
            || actual.LocationIds.Any(id => !locked.Value!.ContainsKey(id))))
            throw ScopeConflict(OperationError.Conflict("Состав складской операции изменился. Повторите операцию."));
        return locked.Value!;
    }

    private static async Task<PickingWorkScope?> ReadWorkScopeAsync(ApplicationDbContext db,
        Guid assemblyId, string? locationCode, CancellationToken ct, bool forCancellation)
    {
        var warehouseId = await db.PickingAssemblies.AsNoTracking().Where(x => x.Id == assemblyId)
            .Select(x => (Guid?)x.WarehouseId).SingleOrDefaultAsync(ct);
        if (warehouseId is not Guid warehouse) return null;

        var skus = await db.PickingAssemblyPlanLines.AsNoTracking().Where(x => x.PickingAssemblyId == assemblyId)
            .Select(x => x.StockKeepingUnitId).ToArrayAsync(ct);
        var groups = await db.PickingRouteReservations.AsNoTracking().Where(x => x.PickingAssemblyId == assemblyId)
            .Select(x => new { x.StorageLocationId, x.StockKeepingUnitId })
            .Union(db.PickingEntries.AsNoTracking().Where(x => x.PickingAssemblyId == assemblyId)
                .Select(x => new { x.StorageLocationId, x.StockKeepingUnitId }))
            .ToArrayAsync(ct);
        var holds = await db.StorageLocationLocks.AsNoTracking()
            .Where(x => x.OwnerType == StorageLocationLockOwnerType.PickingAssembly && x.OwnerId == assemblyId)
            .Select(x => x.StorageLocationId).ToArrayAsync(ct);
        var scanned = locationCode is null ? null : await FindLocationIdAsync(db, warehouse, locationCode, ct);
        var heldOrScanned = scanned is Guid locationId ? holds.Append(locationId).Distinct().ToArray() : holds;
        var cellSkus = heldOrScanned.Length == 0 ? [] : await db.InventoryBalances.AsNoTracking()
            .Where(x => heldOrScanned.Contains(x.StorageLocationId) && x.Quantity > 0)
            .Select(x => x.StockKeepingUnitId).Distinct().ToArrayAsync(ct);

        var skuIds = skus.Concat(groups.Select(x => x.StockKeepingUnitId)).Concat(cellSkus);
        var locationIds = groups.Select(x => x.StorageLocationId).Concat(heldOrScanned);
        if (forCancellation)
        {
            // A transfer can still belong to an open physical cycle after its SKU left the plan.
            var replenishments = ReadCancellationReplenishments(db, assemblyId).AsNoTracking();
            var replenishmentSkus = await replenishments.Select(x => x.StockKeepingUnitId).ToArrayAsync(ct);
            var sourceLocations = await replenishments.SelectMany(x => x.SourceCycles)
                .Where(x => x.CompletedAtUtc == null).Select(x => x.SourceStorageLocationId).ToArrayAsync(ct);
            skuIds = skuIds.Concat(replenishmentSkus);
            locationIds = locationIds.Concat(sourceLocations);
        }
        return new PickingWorkScope(warehouse, skuIds.Distinct().ToArray(), locationIds.Distinct().ToArray());
    }

    private sealed record PickingWorkScope(Guid WarehouseId, Guid[] SkuIds, Guid[] LocationIds);

    private static IQueryable<ReplenishmentTask> ReadCancellationReplenishments(ApplicationDbContext db, Guid assemblyId) =>
        db.ReplenishmentTasks.Where(x => x.Status == ReplenishmentTaskStatus.InProgress
            && (x.Contributions.Any(c => c.PickingAssemblyId == assemblyId && c.RemainingQuantity > 0)
                || x.SourceCycles.Any(c => c.CompletedAtUtc == null && c.Transfers.Any(t =>
                    t.Allocations.Any(a => a.PickingAssemblyId == assemblyId)))
                || db.Set<ReplenishmentCancellationWait>().Any(w => w.PickingAssemblyId == assemblyId
                    && w.Cycle!.CompletedAtUtc == null && w.Cycle.ReplenishmentTaskId == x.Id)));

    public async Task<PickingCancellationState> LoadCancellationAsync(
        ICommandExecutionContext context, Guid assemblyId, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        var locked = await LockWorkScopeAsync(session, assemblyId, null, [], ct, forCancellation: true);
        var work = await ReadWorkCoreAsync(db, assemblyId, null, ct, locked, includeSources: true);
        if (work.Assembly is null)
            return new PickingCancellationState(null, [], [], [], []);
        var reservations = await db.PickingReservations
            .Where(x => x.PickingAssemblyId == assemblyId && x.CompletedAtUtc == null)
            .ToArrayAsync(ct);
        var holds = await db.StorageLocationLocks
            .Where(x => x.OwnerType == StorageLocationLockOwnerType.PickingAssembly
                && x.OwnerId == assemblyId).ToArrayAsync(ct);
        var replenishments = await ReadCancellationReplenishments(db, assemblyId).Include(x => x.Contributions)
            .Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations)
            .AsSplitQuery().ToArrayAsync(ct);
        var waits = await db.Set<ReplenishmentCancellationWait>()
            .AnyAsync(x => x.PickingAssemblyId == assemblyId && x.Cycle!.CompletedAtUtc == null, ct);
        return new PickingCancellationState(work.Assembly, work.Entries, reservations, holds, replenishments, waits);
    }

    public async Task<OperationResult> ReleasePickingHoldAsync(
        ICommandExecutionContext context, Guid warehouseId, Guid locationId,
        Guid assemblyId, CancellationToken ct)
    {
        var db = Session(context).Db;
        var locked = await InventoryLocationLock.AcquireAsync(db, [locationId], ct);
        if (!locked.TryGetValue(locationId, out var location)
            || location.WarehouseId != warehouseId)
            return OperationError.NotFound("Ячейка удержания не найдена на складе.");
        var hold = await db.StorageLocationLocks.SingleOrDefaultAsync(
            x => x.StorageLocationId == locationId, ct);
        if (hold is null || hold.OwnerType != StorageLocationLockOwnerType.PickingAssembly
            || hold.OwnerId != assemblyId)
            return OperationError.Conflict("Удержание поддона не принадлежит этой сборке.");
        if (await db.PickingEntries.AnyAsync(x => x.PickingAssemblyId == assemblyId
            && x.StorageLocationId == locationId && x.Quantity > 0, ct))
            return OperationError.Conflict("Перед возвратом поддона верните подтверждённый Отбор из этой ячейки.");
        db.StorageLocationLocks.Remove(hold);
        location.AdvanceOperationalRevision();
        context.RegisterWarehouseLocationChange(location.Id);
        return OperationResult.Success();
    }

    public async Task<OperationResult> ValidatePickingClosureStockAsync(
        ICommandExecutionContext context, PickingAssembly assembly,
        IReadOnlyCollection<PickingEntry> entries, CancellationToken ct)
    {
        var db = Session(context).Db;
        var active = await db.PickingReservations.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assembly.Id && x.CompletedAtUtc == null)
            .ToArrayAsync(ct);
        var picked = entries.Where(x => x.Quantity > 0).ToArray();
        if (active.Length != picked.Length || picked.Any(entry =>
            !active.Any(reservation => reservation.PickingEntryId == entry.Id
                && reservation.WarehouseId == assembly.WarehouseId
                && reservation.StorageLocationId == entry.StorageLocationId
                && reservation.StockKeepingUnitId == entry.StockKeepingUnitId
                && reservation.ExpirationDate == entry.ExpirationDate
                && reservation.Quantity == entry.Quantity)))
            return OperationError.Conflict("Факт Отбора и его резервы не совпадают.");

        var holds = await db.StorageLocationLocks.AsNoTracking()
            .Where(x => x.OwnerType == Wms.Domain.Enums.StorageLocationLockOwnerType.PickingAssembly
                && x.OwnerId == assembly.Id).ToArrayAsync(ct);
        foreach (var hold in holds)
        {
            var balances = await db.InventoryBalances.AsNoTracking()
                .Where(x => x.WarehouseId == assembly.WarehouseId
                    && x.StorageLocationId == hold.StorageLocationId && x.Quantity > 0)
                .ToArrayAsync(ct);
            var cellPicked = picked.Where(x => x.StorageLocationId == hold.StorageLocationId)
                .GroupBy(x => new { x.StockKeepingUnitId, x.ExpirationDate })
                .ToDictionary(x => (x.Key.StockKeepingUnitId, x.Key.ExpirationDate),
                    x => x.Sum(row => row.Quantity));
            if (balances.Length == 0 || balances.Any(balance =>
                    cellPicked.GetValueOrDefault((balance.StockKeepingUnitId,
                        balance.ExpirationDate)) != balance.Quantity)
                || cellPicked.Count != balances.Length)
                return OperationError.Conflict(
                    "Снятый поддон ещё не отобран полностью или не возвращён в исходную ячейку.");
        }
        return OperationResult.Success();
    }

    public async Task ReleasePickingClosureHoldsAsync(
        ICommandExecutionContext context, Guid assemblyId, CancellationToken ct)
    {
        var db = Session(context).Db;
        var holds = await db.StorageLocationLocks
            .Where(x => x.OwnerType == Wms.Domain.Enums.StorageLocationLockOwnerType.PickingAssembly
                && x.OwnerId == assemblyId).ToArrayAsync(ct);
        foreach (var hold in holds.OrderBy(x => x.StorageLocationId))
        {
            var locations = await InventoryLocationLock.AcquireAsync(db,
                [hold.StorageLocationId], ct);
            locations[hold.StorageLocationId].AdvanceOperationalRevision();
            db.StorageLocationLocks.Remove(hold);
            context.RegisterWarehouseLocationChange(hold.StorageLocationId);
        }
    }

    private static async Task<PickingWorkState> ReadWorkCoreAsync(
        ApplicationDbContext db, Guid assemblyId, string? locationCode,
        CancellationToken ct, IReadOnlyDictionary<Guid, StorageLocation>? lockedLocations = null,
        bool includeSources = false)
    {
        var forCommand = lockedLocations is not null;
        IQueryable<PickingAssembly> assemblies = db.PickingAssemblies.Include(x => x.PlanLines)
            .ThenInclude(x => x.StockKeepingUnit);
        if (includeSources)
            assemblies = assemblies.Include(x => x.SourceLinks).AsSplitQuery();
        if (!forCommand)
            assemblies = assemblies.AsNoTracking();
        var assembly = await assemblies.SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
        if (assembly is null)
            return new PickingWorkState(null, [], null, []);
        var entryQuery = db.PickingEntries.Where(x => x.PickingAssemblyId == assemblyId);
        if (forCommand) await entryQuery.LoadAsync(ct);
        var entries = forCommand
            ? db.PickingEntries.Local.Where(x => x.PickingAssemblyId == assemblyId).ToArray()
            : await entryQuery.AsNoTracking().ToArrayAsync(ct);
        if (locationCode is null)
            return new PickingWorkState(assembly, entries, null, []);
        var locationId = await FindLocationIdAsync(db, assembly.WarehouseId, locationCode, ct);
        if (locationId is null)
            return new PickingWorkState(assembly, entries, null, []);
        StorageLocation? location;
        if (lockedLocations is not null)
            location = lockedLocations.GetValueOrDefault(locationId.Value);
        else
            location = await db.StorageLocations.AsNoTracking()
                .Include(x => x.Zone).Include(x => x.Warehouse).Include(x => x.ActiveLock)
                .SingleOrDefaultAsync(x => x.Id == locationId.Value, ct);
        var cellBalances = db.InventoryBalances.Where(x => x.StorageLocationId == locationId.Value);
        Guid[] skuIds;
        if (forCommand)
        {
            await cellBalances.LoadAsync(ct);
            skuIds = db.InventoryBalances.Local.Where(x => x.StorageLocationId == locationId.Value && x.Quantity > 0)
                .Select(x => x.StockKeepingUnitId).Distinct().ToArray();
        }
        else
            skuIds = await cellBalances.AsNoTracking().Where(x => x.Quantity > 0)
                .Select(x => x.StockKeepingUnitId).Distinct().ToArrayAsync(ct);
        var skus = await db.StockKeepingUnits.AsNoTracking().Where(x => skuIds.Contains(x.Id))
            .Select(x => new PickingCellSku(x.Id, x.Code, x.Name, x.TracksExpirationDate)).ToArrayAsync(ct);
        return new PickingWorkState(assembly, entries, location, skus);
    }

    private static Task<Guid?> FindLocationIdAsync(ApplicationDbContext db,
        Guid warehouseId, string code, CancellationToken ct) =>
        db.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId && x.Code == code)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
    public async Task<Guid?> FindLinkedAssemblyIdAsync(Guid sourceId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.PickingAssemblySourceLinks.AsNoTracking()
            .Where(x => x.ShippingOrderId == sourceId && x.DetachedAtUtc == null)
            .Select(x => (Guid?)x.PickingAssemblyId)
            .SingleOrDefaultAsync(ct);
    }

    public async Task<PickingAssemblyChangeState> LoadAsync(
        ICommandExecutionContext context, Guid? assemblyId, Guid sourceId,
        CancellationToken ct)
    {
        var session = Session(context);
        await session.BeginSerializableAsync(ct);
        var db = session.Db;
        var addressed = db.Warehouses.Addressed();
        var source = await db.ShippingOrders.Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == sourceId
                && addressed.Any(w => w.Id == x.WarehouseId), ct);
        var linkedId = await db.PickingAssemblySourceLinks.AsNoTracking()
            .Where(x => x.ShippingOrderId == sourceId && x.DetachedAtUtc == null)
            .Select(x => (Guid?)x.PickingAssemblyId)
            .SingleOrDefaultAsync(ct);
        var selectedId = assemblyId ?? linkedId;
        if (selectedId is Guid selected)
            await WarehouseScopeLock.LockAssembliesAsync(session, [selected], ct);
        var assembly = selectedId is Guid id
            ? await db.PickingAssemblies.Include(x => x.SourceLinks)
                .Include(x => x.PlanLines).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id
                    && addressed.Any(w => w.Id == x.WarehouseId), ct)
            : null;
        return new PickingAssemblyChangeState(source, assembly, linkedId);
    }

    public async Task<OperationResult> AssignNumberAsync(
        ICommandExecutionContext context, PickingAssembly assembly, CancellationToken ct)
    {
        var db = Session(context).Db;
        if (!await WarehouseScopeLock.AcquireApplicationAsync(db, "picking-assembly-number", ct))
            return OperationError.Conflict("Не удалось выделить номер сборки; повторите создание.");

        var candidate = assembly.CreatedAtUtc.LocalDateTime;
        while (true)
        {
            var number = candidate.ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (!await db.PickingAssemblies.AnyAsync(x => x.Number == number, ct))
                return assembly.AssignNumber(number);
            try
            {
                candidate = candidate.AddSeconds(1);
            }
            catch (ArgumentOutOfRangeException)
            {
                return OperationError.Conflict("Свободный номер сборки не найден.");
            }
        }
    }

    private static CommandCommitConflictException ScopeConflict(OperationError error) =>
        new(error.Message, new InvalidOperationException(error.Message));

    private static CommandExecutionStore.Session Session(ICommandExecutionContext context) =>
        context as CommandExecutionStore.Session
        ?? throw new InvalidOperationException("Для сборки нужен сеанс складской команды.");
}
