using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class PickingAssemblyQueryStore(
    IDbContextFactory<ApplicationDbContext> contextFactory) : IPickingAssemblyQueryStore
{
    public async Task<ICommandExecutionSession> OpenReadSessionAsync(CancellationToken ct)
    {
        var session = new CommandExecutionStore.Session(await contextFactory.CreateDbContextAsync(ct));
        try
        {
            await session.BeginSerializableAsync(ct);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<PickingAssemblyListItem>> ListForOperatorAsync(
        Guid warehouseId, string userId, CancellationToken ct)
        => await ListAsync(warehouseId, userId, ct);

    public Task<IReadOnlyList<PickingAssemblyListItem>> ListForManagerAsync(CancellationToken ct)
        => ListAsync(null, null, ct);

    private async Task<IReadOnlyList<PickingAssemblyListItem>> ListAsync(
        Guid? warehouseId, string? userId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = warehouseId is Guid warehouse
            ? OperatorQueueStore.Picking(db, warehouse, userId!)
            : db.PickingAssemblies;

        // Read visibility, active links and their exchange status in the same statement.
        var assemblies = await query.AsNoTracking().AsSingleQuery()
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
            .Select(x => new
            {
                x.Id, x.Number, x.WarehouseId, x.Status, x.OperationalRevision, x.RouteRevision,
                x.CreatedBy, x.ResponsibleUserId, x.CreatedAtUtc, x.StartedAtUtc,
                Sources = (
                    from link in db.PickingAssemblySourceLinks
                    join target in db.ShippingExchangeTargets
                        on new { link.PickingAssemblyId, link.ShippingOrderId }
                        equals new { target.PickingAssemblyId, target.ShippingOrderId } into targets
                    from target in targets.DefaultIfEmpty()
                    where link.PickingAssemblyId == x.Id && link.DetachedAtUtc == null
                    select new PickingAssemblyListSource(link.ShippingOrderId, link.ShippingOrder!.Number,
                        link.ShippingOrder.Queue, link.StartConfirmedAtUtc != null, link.LastStartError,
                        link.ShippingOrder.LastSourceCheckError)
                    {
                        Comment = link.ShippingOrder.Comment,
                        ExchangeStage = target == null ? null : (ShippingExchangeStage?)target.Stage,
                        ExchangeError = target == null ? null : target.LastError
                    }).ToArray()
            }).ToArrayAsync(ct);
        if (assemblies.Length == 0)
            return [];

        Dictionary<Guid, SourceLabels> sourceLabels = userId is null ? [] : await ReadSourceLabelsAsync(
            db, assemblies.SelectMany(x => x.Sources)
                .Select(x => x.SourceRefKey).Distinct().ToArray(), ct);
        var ids = assemblies.Select(x => x.ResponsibleUserId).Distinct().ToArray();
        var users = await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.DisplayName, x.UserName }).ToArrayAsync(ct);
        var names = users.ToDictionary(x => x.Id,
            x => DisplayName(x.DisplayName, x.UserName, x.Id));
        var warehouseIds = assemblies.Select(x => x.WarehouseId).Distinct().ToArray();
        var warehouseNames = await db.Warehouses.AsNoTracking()
            .Where(x => warehouseIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        return assemblies.Select(x => new PickingAssemblyListItem(
            x.Id, x.Number, x.WarehouseId, x.Status,
            x.OperationalRevision, x.CreatedBy, x.ResponsibleUserId,
            names.GetValueOrDefault(x.ResponsibleUserId, x.ResponsibleUserId),
            x.CreatedAtUtc, x.StartedAtUtc,
            x.Sources.Select(source =>
            {
                var labels = sourceLabels.GetValueOrDefault(source.SourceRefKey);
                return labels is null ? source : source with
                {
                    ReceiverName = labels.ReceiverName,
                    DeliveryDirection = labels.DeliveryDirection
                };
            }).ToArray())
            { WarehouseName = warehouseNames.GetValueOrDefault(x.WarehouseId), RouteRevision = x.RouteRevision })
            .ToArray();
    }

    public async Task<PickingAssemblyOverview?> GetOverviewAsync(Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var header = await (
            from assembly in db.PickingAssemblies.AsNoTracking()
            join user in db.Users.AsNoTracking()
                on assembly.ResponsibleUserId equals user.Id into users
            from user in users.DefaultIfEmpty()
            where assembly.Id == assemblyId
            select new
            {
                assembly.Id, assembly.Number, assembly.WarehouseId, assembly.Status,
                assembly.OperationalRevision, assembly.RouteRevision, assembly.CreatedBy, assembly.ResponsibleUserId,
                assembly.CreatedAtUtc, assembly.FirstStartAttemptAtUtc, assembly.StartedAtUtc,
                assembly.ClosedAtUtc,
                DisplayName = user == null ? null : user.DisplayName,
                UserName = user == null ? null : user.UserName
            }).SingleOrDefaultAsync(ct);
        if (header is null) return null;

        var sources = await (
            from link in db.PickingAssemblySourceLinks.AsNoTracking()
            join target in db.ShippingExchangeTargets.AsNoTracking()
                on new { link.PickingAssemblyId, link.ShippingOrderId }
                equals new { target.PickingAssemblyId, target.ShippingOrderId } into targets
            from target in targets.DefaultIfEmpty()
            where link.PickingAssemblyId == assemblyId && link.DetachedAtUtc == null
            select new PickingAssemblySourceOverview(
                link.ShippingOrderId, link.ShippingOrder!.Number, link.ShippingOrder.Status,
                link.ShippingOrder.Queue,
                link.ShippingOrder.Posted, link.ShippingOrder.DeletionMark,
                link.ShippingOrder.LastSourceCheckAtUtc, link.ShippingOrder.LastSourceCheckError,
                link.StartConfirmedAtUtc, link.LastStartAttemptAtUtc, link.LastStartError,
                target == null ? null : (ShippingExchangeStage?)target.Stage,
                target == null ? null : target.LastError)).ToArrayAsync(ct);
        var sourceLabels = await ReadSourceLabelsAsync(db, sources.Select(x => x.SourceRefKey).ToArray(), ct);
        var plan = await db.PickingAssemblyPlanLines.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId)
            .Select(x => new PickingAssemblyPlanLineView(x.ShippingOrderId,
                x.StockKeepingUnitId, x.StockKeepingUnit!.Code, x.StockKeepingUnit.Name,
                x.Quantity)).ToArrayAsync(ct);
        return new PickingAssemblyOverview(header.Id, header.Number, header.WarehouseId,
            header.Status, header.OperationalRevision, header.CreatedBy,
            header.ResponsibleUserId,
            DisplayName(header.DisplayName, header.UserName, header.ResponsibleUserId),
            header.CreatedAtUtc, header.FirstStartAttemptAtUtc, header.StartedAtUtc,
            header.ClosedAtUtc, sources.Select(source => source with
            {
                ReceiverName = sourceLabels.GetValueOrDefault(source.SourceRefKey)?.ReceiverName
            }).ToArray(), plan) { RouteRevision = header.RouteRevision };
    }

    public async Task<PickingAssemblyView?> GetAsync(Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var assembly = await db.PickingAssemblies.AsNoTracking()
            .Include(x => x.SourceLinks).ThenInclude(x => x.ShippingOrder)
            .Include(x => x.PlanLines).ThenInclude(x => x.StockKeepingUnit)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
        if (assembly is null)
            return null;
        var owner = await db.Users.AsNoTracking()
            .Where(x => x.Id == assembly.ResponsibleUserId)
            .Select(x => new { x.DisplayName, x.UserName })
            .SingleOrDefaultAsync(ct);
        var ownerName = DisplayName(owner?.DisplayName, owner?.UserName,
            assembly.ResponsibleUserId);
        var warehouseName = await db.Warehouses.AsNoTracking()
            .Where(x => x.Id == assembly.WarehouseId)
            .Select(x => x.Name).SingleOrDefaultAsync(ct);
        var sourceIds = assembly.ActiveSources.Select(x => x.ShippingOrderId).ToArray();
        var sourceLabels = await ReadSourceLabelsAsync(db, sourceIds, ct);
        var targets = await db.ShippingExchangeTargets.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId)
            .ToDictionaryAsync(x => x.ShippingOrderId, ct);
        var currentLines = await db.ShippingOrderItems.AsNoTracking()
            .Where(x => sourceIds.Contains(x.ShippingOrderId))
            .Include(x => x.StockKeepingUnit)
            .OrderBy(x => x.LineNumber)
            .Select(x => new { x.ShippingOrderId, Line = new PickingSourceLineView(
                x.LineNumber, x.StockKeepingUnitId, x.StockKeepingUnit!.Code,
                x.StockKeepingUnit.Name, x.PlanQuantity) })
            .ToArrayAsync(ct);

        return new PickingAssemblyView(
            assembly.Id, assembly.Number, assembly.WarehouseId, assembly.Status,
            assembly.OperationalRevision, assembly.CreatedBy,
            assembly.ResponsibleUserId, ownerName, assembly.CreatedAtUtc,
            assembly.FirstStartAttemptAtUtc, assembly.StartedAtUtc, assembly.ClosedAtUtc,
            assembly.ActiveSources.Select(link =>
            {
                var source = link.ShippingOrder;
                return new PickingAssemblySourceView(
                    link.ShippingOrderId, source?.Number,
                    source?.Status ?? ShippingOrderStatus.Unknown,
                    source?.Posted ?? false, source?.DeletionMark ?? false,
                    source?.LastSourceCheckAtUtc, source?.LastSourceCheckError,
                    link.StartConfirmedAtUtc, link.LastStartAttemptAtUtc,
                    link.LastStartError, link.PlanSourceSnapshotJson,
                    source?.CurrentSourceJson)
                {
                    ReceiverId = source?.ReceiverId,
                    ReceiverName = sourceLabels.GetValueOrDefault(link.ShippingOrderId)?.ReceiverName,
                    Queue = source?.Queue,
                    PlannedShippingDate = source?.PlannedShippingDate,
                    ExchangeStage = targets.GetValueOrDefault(link.ShippingOrderId)?.Stage,
                    ExchangeError = targets.GetValueOrDefault(link.ShippingOrderId)?.LastError,
                    ExchangeRevision = targets.GetValueOrDefault(link.ShippingOrderId)?.OperationalRevision,
                    LastReturnError = link.LastReturnError,
                    CurrentLines = currentLines.Where(x => x.ShippingOrderId == link.ShippingOrderId)
                        .Select(x => x.Line).ToArray()
                };
            }).ToArray(),
            assembly.PlanLines.Select(line => new PickingAssemblyPlanLineView(
                line.ShippingOrderId, line.StockKeepingUnitId,
                line.StockKeepingUnit?.Code, line.StockKeepingUnit?.Name,
                line.Quantity)).ToArray()) { WarehouseName = warehouseName, RouteRevision = assembly.RouteRevision };
    }

    private static async Task<Dictionary<Guid, SourceLabels>> ReadSourceLabelsAsync(
        ApplicationDbContext db, Guid[] sourceIds, CancellationToken ct)
    {
        if (sourceIds.Length == 0)
            return [];

        return await db.ShippingOrders.AsNoTracking()
            .Where(x => sourceIds.Contains(x.Id))
            .Select(source => new
            {
                source.Id,
                ReceiverName = source.ReceiverType == PartyType.Partner
                    ? db.Partners.Where(x => x.Id == source.ReceiverId).Select(x => x.Name).FirstOrDefault()
                    : source.ReceiverType == PartyType.Individual
                        ? db.Individuals.Where(x => x.Id == source.ReceiverId).Select(x => x.Name).FirstOrDefault()
                        : source.ReceiverType == PartyType.OrganizationalUnit
                            ? db.OrganizationalUnits.Where(x => x.Id == source.ReceiverId).Select(x => x.Name).FirstOrDefault()
                            : source.ReceiverType == PartyType.Warehouse
                                ? db.Warehouses.Where(x => x.Id == source.ReceiverId).Select(x => x.Name).FirstOrDefault()
                                : null,
                DeliveryDirection = source.DeliveryDirection == null ? null : source.DeliveryDirection.Description
            }).ToDictionaryAsync(x => x.Id, x => new SourceLabels(x.ReceiverName, x.DeliveryDirection), ct);
    }

    private sealed record SourceLabels(string? ReceiverName, string? DeliveryDirection);

    public async Task<PickingReplenishmentReadState?> GetReplenishmentReadStateAsync(
        Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadReplenishmentStateAsync(db, assemblyId, ct);
    }

    public Task<PickingReplenishmentReadState?> GetReplenishmentReadStateAsync(ICommandExecutionContext session,
        Guid assemblyId, CancellationToken ct) =>
        ReadReplenishmentStateAsync(((CommandExecutionStore.Session)session).Db, assemblyId, ct);

    private static Task<PickingReplenishmentReadState?> ReadReplenishmentStateAsync(ApplicationDbContext db,
        Guid assemblyId, CancellationToken ct) =>
        (from assembly in db.PickingAssemblies.AsNoTracking()
                      join closure in db.PickingClosures.AsNoTracking() on assembly.Id equals closure.PickingAssemblyId into closures
                      from closure in closures.DefaultIfEmpty()
                      where assembly.Id == assemblyId
                      select new PickingReplenishmentReadState(assembly.WarehouseId, assembly.Status,
                          assembly.OperationalRevision, assembly.ResponsibleUserId,
                          closure == null ? null : closure.ClosedAtUtc,
                          closure == null ? null : closure.ShortagesSnapshotJson)
                          { RouteRevision = assembly.RouteRevision }).SingleOrDefaultAsync(ct);

    public async Task<PickingWorkView?> GetWorkAsync(Guid assemblyId, CancellationToken ct, DateOnly? today = null)
    {
        await using var session = await OpenReadSessionAsync(ct);
        return await GetWorkAsync(session, assemblyId, today ?? DateOnly.FromDateTime(DateTime.Today), ct);
    }

    public Task<PickingWorkView?> GetWorkAsync(ICommandExecutionContext session, Guid assemblyId,
        DateOnly today, CancellationToken ct)
    {
        var db = (session as CommandExecutionStore.Session)?.Db
            ?? throw new InvalidOperationException("Снимок недостач требует складскую сессию команды.");
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Снимок недостач читается в транзакции закрытия сборки.");
        return GetWorkCoreAsync(db, assemblyId, today, ct);
    }

    private static async Task<PickingWorkView?> GetWorkCoreAsync(ApplicationDbContext db,
        Guid assemblyId, DateOnly today, CancellationToken ct)
    {
        var assembly = await db.PickingAssemblies
            .Include(x => x.PlanLines)
            .SingleOrDefaultAsync(x => x.Id == assemblyId, ct);
        if (assembly is null) return null;
        await db.PickingEntries.Where(x => x.PickingAssemblyId == assemblyId).LoadAsync(ct);
        var currentEntries = db.PickingEntries.Local.Where(x => x.PickingAssemblyId == assemblyId
            && x.Quantity > 0).ToArray();
        var locationIds = currentEntries.Select(x => x.StorageLocationId).Distinct().ToArray();
        var entryLocations = await db.StorageLocations.AsNoTracking().Include(x => x.Zone)
            .Where(x => locationIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var entries = currentEntries.Select(entry =>
        {
            var location = entryLocations[entry.StorageLocationId];
            return new PickingWorkEntryView(entry.Id, entry.StorageLocationId, location.Code,
                entry.StockKeepingUnitId, entry.ExpirationDate, entry.Quantity, entry.ConfirmedBy,
                entry.ConfirmedAtUtc, location.Zone!.Type == ZoneType.Reserve) { LocationName = location.Name };
        }).ToArray();
        var picked = entries.GroupBy(x => x.SkuId)
            .ToDictionary(x => x.Key, x => x.Sum(row => row.Quantity));
        var planned = assembly.PlanLines.GroupBy(x => x.StockKeepingUnitId)
            .ToDictionary(x => x.Key, x => x.Sum(row => row.Quantity));
        var skuIds = planned.Keys.Union(picked.Keys).ToArray();
        var knownSkus = await db.StockKeepingUnits.AsNoTracking()
            .Include(x => x.BaseUnitOfMeasure)
            .Where(x => skuIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var receivingLocations = await db.StorageLocations.AsNoTracking()
            .Where(x => x.WarehouseId == assembly.WarehouseId && x.Zone!.Type == ZoneType.Receiving)
            .Select(x => x.Id).ToArrayAsync(ct);
        await db.InventoryBalances.Where(x => x.WarehouseId == assembly.WarehouseId
            && skuIds.Contains(x.StockKeepingUnitId) && receivingLocations.Contains(x.StorageLocationId)).LoadAsync(ct);
        var receivingStock = db.InventoryBalances.Local.Where(x => x.WarehouseId == assembly.WarehouseId
                && skuIds.Contains(x.StockKeepingUnitId) && receivingLocations.Contains(x.StorageLocationId)
                && (x.ExpirationDate == null || x.ExpirationDate >= today))
            .GroupBy(x => x.StockKeepingUnitId)
            .ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
        var skus = skuIds.Select(skuId =>
            {
                knownSkus.TryGetValue(skuId, out var sku);
                var unit = sku?.BaseUnitOfMeasure;
                return new PickingWorkSkuView(skuId, sku?.Code, sku?.Name,
                    string.IsNullOrWhiteSpace(unit?.Description)
                        ? unit?.Name : unit?.Description,
                    sku?.TracksExpirationDate ?? false,
                    planned.GetValueOrDefault(skuId), picked.GetValueOrDefault(skuId))
                {
                    ReceivingAccountingQuantity = receivingStock.GetValueOrDefault(skuId)
                };
            }).OrderBy(x => x.Name).ThenBy(x => x.Code).ThenBy(x => x.SkuId)
            .ToArray();
        return new PickingWorkView(assembly.Id, assembly.WarehouseId,
            assembly.Status, assembly.OperationalRevision,
            assembly.ResponsibleUserId, skus, entries) { RouteRevision = assembly.RouteRevision };
    }

    public async Task<IReadOnlyList<PickingAllocationView>> GetPostedAllocationsAsync(
        Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.PickingAllocations.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId)
            .OrderBy(x => x.ShippingOrderId).ThenBy(x => x.StockKeepingUnitId)
            .Select(x => new PickingAllocationView(x.ShippingOrderId,
                x.StockKeepingUnitId, x.Quantity)).ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<PickingShortageView>> GetShortagesAsync(
        Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var shortages = await db.StockShortages.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId)
            .OrderByDescending(x => x.ReportedAtUtc).ToArrayAsync(ct);
        if (shortages.Length == 0) return [];
        var locationIds = shortages.Select(x => x.StorageLocationId).Distinct().ToArray();
        var skuIds = shortages.Select(x => x.StockKeepingUnitId).Distinct().ToArray();
        var locations = await db.StorageLocations.AsNoTracking()
            .Where(x => locationIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var skus = await db.StockKeepingUnits.AsNoTracking()
            .Where(x => skuIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.Name ?? x.Code, x.Code })
            .ToDictionaryAsync(x => x.Id, ct);
        var reservations = await db.PickingReservations.AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId
                && x.CompletedAtUtc == null && x.Quantity > 0)
            .Select(x => new { x.StorageLocationId, x.StockKeepingUnitId,
                x.ExpirationDate, x.Quantity }).ToArrayAsync(ct);
        return shortages.Select(x => new PickingShortageView(x.Id,
            x.StockKeepingUnitId, skus.GetValueOrDefault(x.StockKeepingUnitId)?.Name,
            locations.GetValueOrDefault(x.StorageLocationId, x.StorageLocationId.ToString()),
            x.ExpirationDate, x.ExpectedQuantity, x.FoundQuantity,
            reservations.Where(r => r.StorageLocationId == x.StorageLocationId
                && r.StockKeepingUnitId == x.StockKeepingUnitId
                && r.ExpirationDate == x.ExpirationDate).Sum(r => r.Quantity),
            x.BlockedQuantity, x.Comment, x.ReportedBy, x.ReportedAtUtc,
            x.ResolvedAtUtc, x.ResolvedBy, x.ResolutionReason,
            x.CorrectionMovementId)
        { SkuCode = skus.GetValueOrDefault(x.StockKeepingUnitId)?.Code }).ToArray();
    }

    public async Task<IReadOnlyList<PickingRouteLocation>> GetRouteLocationsAsync(
        Guid warehouseId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0) return [];
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadRouteLocationsAsync(db, warehouseId, locationIds, ct);
    }

    public Task<IReadOnlyList<PickingRouteLocation>> GetRouteLocationsAsync(ICommandExecutionContext session,
        Guid warehouseId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct) =>
        ReadRouteLocationsAsync(((CommandExecutionStore.Session)session).Db, warehouseId, locationIds, ct);

    internal static async Task<IReadOnlyList<PickingRouteLocation>> ReadRouteLocationsAsync(
        ApplicationDbContext db, Guid warehouseId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct,
        CommandExecutionStore.Session? session = null)
    {
        var ids = locationIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var counts = await ReadSkuCountsAsync(db, warehouseId, ids, ct, session);
        var locations = session is null
            ? await db.StorageLocations.AsNoTracking().Include(x => x.Zone).Include(x => x.Warehouse)
                .Where(x => x.WarehouseId == warehouseId && ids.Contains(x.Id)).ToArrayAsync(ct)
            : ids.Select(id => session.LockedStockLocations[id]).Where(x => x.WarehouseId == warehouseId).ToArray();
        return locations.Select(x => new PickingRouteLocation(x.Id, x.Code,
            x.Zone?.Type ?? ZoneType.Receiving,
            !x.IsFolder && !x.DeletionMark && x.Zone is { DeletionMark: false }
                && x.Warehouse is { IsAddressed: true },
            counts.GetValueOrDefault(x.Id)) { Name = x.Name }).ToArray();
    }

    internal static async Task<Dictionary<Guid, int>> ReadSkuCountsAsync(ApplicationDbContext db,
        Guid warehouseId, Guid[] ids, CancellationToken ct, CommandExecutionStore.Session? session = null)
    {
        var missing = session is null ? ids : ids.Except(session.LoadedBalanceLocations).ToArray();
        var query = db.InventoryBalances.Where(x => x.WarehouseId == warehouseId
            && missing.Contains(x.StorageLocationId));
        if (db.Database.CurrentTransaction is null)
            return await query.AsNoTracking().Where(x => x.Quantity > 0)
                .GroupBy(x => x.StorageLocationId)
                .Select(x => new { Id = x.Key, Count = x.Select(y => y.StockKeepingUnitId).Distinct().Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        if (missing.Length > 0)
        {
            await query.LoadAsync(ct);
            if (session is not null)
                session.LoadedBalanceLocations.UnionWith(missing.Where(session.LockedStockLocations.ContainsKey));
        }
        var requested = ids.ToHashSet();
        return db.InventoryBalances.Local.Where(x => x.WarehouseId == warehouseId
                && requested.Contains(x.StorageLocationId) && x.Quantity > 0)
            .GroupBy(x => x.StorageLocationId)
            .ToDictionary(x => x.Key, x => x.Select(y => y.StockKeepingUnitId).Distinct().Count());
    }

    private static string DisplayName(string? displayName, string? userName, string id) =>
        !string.IsNullOrWhiteSpace(displayName) ? displayName
        : !string.IsNullOrWhiteSpace(userName) ? userName : id;
}
