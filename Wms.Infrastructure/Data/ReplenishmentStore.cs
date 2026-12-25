using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed partial class ReplenishmentStore(IDbContextFactory<ApplicationDbContext> factory)
    : IReplenishmentStore
{
    private readonly IDbContextFactory<ApplicationDbContext> contextFactory = factory;
    public async Task<ReplenishmentActiveSourceState> LoadActiveSourceAsync(
        ICommandExecutionContext context, Guid taskId, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        await LockTaskScopeAsync(session, x => x.Id == taskId, ct);
        var task = await session.Db.ReplenishmentTasks
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == taskId, ct);
        var cycle = task?.SourceCycles.SingleOrDefault(x => x.CompletedAtUtc is null);
        var source = cycle is null ? null : await session.Db.StorageLocations
            .Include(x => x.Zone).Include(x => x.Warehouse)
            .Include(x => x.ActiveLock)
            .SingleOrDefaultAsync(x => x.Id == cycle.SourceStorageLocationId, ct);
        return new ReplenishmentActiveSourceState(task, source);
    }

    public async Task<OperationResult> ReleaseSourceHoldAsync(
        ICommandExecutionContext context, Guid warehouseId, Guid locationId,
        Guid taskId, CancellationToken ct)
    {
        var db = (context as CommandExecutionStore.Session)?.Db
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        var locations = await InventoryLocationLock.AcquireAsync(db, [locationId], ct);
        if (!locations.TryGetValue(locationId, out var location)
            || location.WarehouseId != warehouseId)
            return OperationError.NotFound("Исходная ячейка Подпитки не найдена на складе.");
        var hold = await db.StorageLocationLocks.SingleOrDefaultAsync(
            x => x.StorageLocationId == locationId, ct);
        if (hold?.OwnerType != StorageLocationLockOwnerType.ReplenishmentTask
            || hold.OwnerId != taskId)
            return OperationError.Conflict("Исходный поддон больше не удерживается этим заданием.");
        db.StorageLocationLocks.Remove(hold);
        location.AdvanceOperationalRevision();
        context.RegisterWarehouseLocationChange(location.Id);
        return OperationResult.Success();
    }

    public async Task<OperationResult<int>> CompleteWaitingCancellationsAsync(
        ICommandExecutionContext context, Guid cycleId, DateTimeOffset now, CancellationToken ct)
    {
        var session = Session(context);
        var db = session.Db;
        var waiting = db.Set<ReplenishmentCancellationWait>();
        var completedWaits = await waiting.Where(x => x.ReplenishmentSourceCycleId == cycleId).ToArrayAsync(ct);
        if (completedWaits.Length == 0) return 0;
        var ids = completedWaits.Select(x => x.PickingAssemblyId).ToArray();
        if (ids.Any(id => !session.LockedPickingAssemblies.Contains(id)))
            return OperationError.Conflict("Состав сборок, ожидающих возврата поддона, изменился. Повторите операцию.");
        waiting.RemoveRange(completedWaits);
        var assemblies = await db.PickingAssemblies.Include(x => x.SourceLinks).Where(x => ids.Contains(x.Id)
            && x.Status == PickingAssemblyStatus.CancellationPending).ToArrayAsync(ct);
        var stillWaiting = await waiting.Where(x => ids.Contains(x.PickingAssemblyId)
                && x.ReplenishmentSourceCycleId != cycleId && x.Cycle!.CompletedAtUtc == null)
            .Select(x => x.PickingAssemblyId).Distinct().ToArrayAsync(ct);
        var count = 0;
        foreach (var assembly in assemblies.Where(x => x.ActiveSources.Count == 0 && !stillWaiting.Contains(x.Id)))
        {
            var completed = assembly.CompleteCancellation(now, hasActiveReplenishments: false);
            if (!completed.IsSuccess) return completed.Error!;
            count++;
        }
        return count;
    }

    public async Task<ReplenishmentTransferCorrectionState?> LoadTransferCorrectionAsync(
        ICommandExecutionContext context, Guid transferId, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        await LockTaskScopeAsync(session, x => x.SourceCycles.Any(c => c.Transfers.Any(t => t.Id == transferId)), ct,
            transferId: transferId);
        var task = await session.Db.ReplenishmentTasks
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.SourceCycles.Any(c =>
                c.Transfers.Any(t => t.Id == transferId)), ct);
        if (task is null) return null;
        var cycle = task.SourceCycles.Single(x => x.Transfers.Any(t => t.Id == transferId));
        var transfer = cycle.Transfers.Single(x => x.Id == transferId);
        var corrections = await session.Db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.StockCorrection
                && x.RecorderId == transferId && x.PostedAtUtc != null)
            .ToArrayAsync(ct);
        return new ReplenishmentTransferCorrectionState(task, cycle, transfer,
            EffectiveQuantity(task, transfer, cycle, corrections), corrections.Length);
    }

    public async Task<OperationResult> RecordCoveredShortagesAsync(ICommandExecutionContext context,
        ReplenishmentTask task, IReadOnlyCollection<Guid> assemblyIds, CancellationToken ct)
    {
        var db = Session(context).Db;
        var ids = assemblyIds.Distinct().ToArray();
        await db.PickingAssemblies.Include(x => x.PlanLines).Where(x => ids.Contains(x.Id)).LoadAsync(ct);
        var validCount = db.PickingAssemblies.Local.Count(x => ids.Contains(x.Id)
            && x.WarehouseId == task.WarehouseId && x.Status == PickingAssemblyStatus.InProgress
            && x.PlanLines.Any(line => line.StockKeepingUnitId == task.StockKeepingUnitId));
        if (validCount != ids.Length)
            return OperationError.Conflict("Состав сборок, ожидающих Подпитку, изменился.");

        await db.PickingReplenishmentResults.Where(x => ids.Contains(x.PickingAssemblyId)
            && x.StockKeepingUnitId == task.StockKeepingUnitId).LoadAsync(ct);
        var results = db.PickingReplenishmentResults.Local.Where(x => ids.Contains(x.PickingAssemblyId)
            && x.StockKeepingUnitId == task.StockKeepingUnitId).ToDictionary(x => x.PickingAssemblyId);
        foreach (var id in ids)
        {
            if (results.TryGetValue(id, out var result))
                result.RecordTask(task.Id);
            else
                context.Stage(new PickingReplenishmentResult(id, task.StockKeepingUnitId, task.Id));
        }
        return OperationResult.Success();
    }

    public async Task<IReadOnlyList<ReplenishmentTaskSummary>> ReadAssemblyTaskSummariesAsync(
        Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var tasks = await db.ReplenishmentTasks.AsNoTracking().Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations).AsSplitQuery()
            .Where(x => x.Contributions.Any(c => c.PickingAssemblyId == assemblyId)
                || x.SourceCycles.Any(c => c.Transfers.Any(t => t.Allocations.Any(a => a.PickingAssemblyId == assemblyId)))
                || db.PickingReplenishmentResults.Any(r => r.PickingAssemblyId == assemblyId && r.ReplenishmentTaskId == x.Id))
            .OrderByDescending(x => x.OrderedAtUtc).ThenBy(x => x.Id).ToArrayAsync(ct);
        if (tasks.Length == 0) return [];
        var awaitedCycles = (await db.Set<ReplenishmentCancellationWait>().AsNoTracking()
            .Where(x => x.PickingAssemblyId == assemblyId && x.Cycle!.CompletedAtUtc == null)
            .Select(x => x.ReplenishmentSourceCycleId).ToArrayAsync(ct)).ToHashSet();
        var steps = tasks.SelectMany(task => task.SourceCycles.SelectMany(cycle =>
            cycle.Transfers.Select(transfer => new { task, cycle, transfer })))
            .ToArray();
        var transferIds = steps.Select(x => x.transfer.Id).ToArray();
        var locationIds = steps.SelectMany(x => new[]
            { x.cycle.SourceStorageLocationId, x.transfer.DestinationStorageLocationId })
            .Distinct().ToArray();
        var skuIds = tasks.Select(x => x.StockKeepingUnitId).Distinct().ToArray();
        InventoryMovement[] corrections = steps.Length == 0 ? [] : await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.StockCorrection
                && x.RecorderId != null && transferIds.Contains(x.RecorderId.Value)
                && x.PostedAtUtc != null)
            .ToArrayAsync(ct);
        var locations = locationIds.Length == 0 ? new Dictionary<Guid, string>()
            : await db.StorageLocations.AsNoTracking()
            .Where(x => locationIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var skus = await db.StockKeepingUnits.AsNoTracking()
            .Where(x => skuIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.Name ?? x.Code, x.Code })
            .ToDictionaryAsync(x => x.Id, ct);
        var byTransfer = corrections.ToLookup(x => x.RecorderId);
        var transfers = steps.OrderByDescending(x => x.transfer.ConfirmedAtUtc)
            .ThenBy(x => x.transfer.Id)
            .Select(x => new ReplenishmentTransferView(x.transfer.Id,
                x.task.Id, x.task.StockKeepingUnitId,
                skus.GetValueOrDefault(x.task.StockKeepingUnitId)?.Name,
                locations.GetValueOrDefault(x.cycle.SourceStorageLocationId)
                    ?? x.cycle.SourceStorageLocationId.ToString(),
                locations.GetValueOrDefault(x.transfer.DestinationStorageLocationId)
                    ?? x.transfer.DestinationStorageLocationId.ToString(),
                x.transfer.ExpirationDate, x.transfer.Quantity,
                EffectiveQuantity(x.task, x.transfer, x.cycle,
                    byTransfer[x.transfer.Id]),
                x.transfer.ConfirmedBy, x.transfer.ConfirmedAtUtc)
                {
                    SkuCode = skus.GetValueOrDefault(x.task.StockKeepingUnitId)?.Code,
                    InventoryMovementId = x.transfer.InventoryMovementId,
                    AllocatedToAssembly = x.transfer.Allocations
                        .Where(a => a.PickingAssemblyId == assemblyId).Sum(a => a.Quantity)
                })
            .ToLookup(x => x.TaskId);
        return tasks.Select(task => new ReplenishmentTaskSummary(task.Id,
            task.StockKeepingUnitId, skus.GetValueOrDefault(task.StockKeepingUnitId)?.Name,
            task.Status, task.OrderedQuantity, task.TransferredQuantity,
            task.OrderedAtUtc, transfers[task.Id].ToArray())
        {
            SkuCode = skus.GetValueOrDefault(task.StockKeepingUnitId)?.Code,
            AssemblyOrderedQuantity = task.Contributions.SingleOrDefault(c => c.PickingAssemblyId == assemblyId)?.OrderedQuantity ?? 0,
            AssemblyRemainingQuantity = task.Contributions.SingleOrDefault(c => c.PickingAssemblyId == assemblyId)?.RemainingQuantity ?? 0,
            OpenCyclesAwaitedByAssembly = task.SourceCycles.Count(x => awaitedCycles.Contains(x.Id))
        }).ToArray();
    }

    public async Task<ReplenishmentTaskDetail?> ReadTaskAsync(
        Guid taskId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var task = await db.ReplenishmentTasks.AsNoTracking()
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == taskId, ct);
        if (task is null) return null;
        var cycles = task.SourceCycles.OrderBy(x => x.StartedAtUtc).ToArray();
        var transfers = cycles.SelectMany(x => x.Transfers).ToArray();
        var transferIds = transfers.Select(x => x.Id).ToArray();
        var corrections = await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.StockCorrection
                && x.RecorderId != null && transferIds.Contains(x.RecorderId.Value)
                && x.PostedAtUtc != null).ToArrayAsync(ct);
        var correctionLookup = corrections.ToLookup(x => x.RecorderId);
        var locationIds = cycles.Select(x => x.SourceStorageLocationId)
            .Concat(transfers.Select(x => x.DestinationStorageLocationId))
            .Concat(new[] { task.RecommendedSourceStorageLocationId,
                task.RecommendedDestinationStorageLocationId }
                .OfType<Guid>()).Distinct().ToArray();
        var addresses = await db.StorageLocations.AsNoTracking()
            .Where(x => locationIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.Name })
            .ToDictionaryAsync(x => x.Id, ct);
        var codes = addresses.ToDictionary(x => x.Key, x => x.Value.Code);
        var names = addresses.ToDictionary(x => x.Key, x => x.Value.Name);
        var active = cycles.SingleOrDefault(x => x.CompletedAtUtc is null);
        InventoryBalance[] balances = active is null ? [] : await db.InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == task.WarehouseId
                && x.StorageLocationId == active.SourceStorageLocationId
                && x.Quantity > 0).ToArrayAsync(ct);
        StockShortage[] shortages = active is null ? [] : await db.StockShortages.AsNoTracking()
            .Where(x => x.WarehouseId == task.WarehouseId
                && x.StorageLocationId == active.SourceStorageLocationId
                && x.ResolvedAtUtc == null).ToArrayAsync(ct);
        var skuIds = balances.Select(x => x.StockKeepingUnitId)
            .Append(task.StockKeepingUnitId).Distinct().ToArray();
        var skus = await db.StockKeepingUnits.AsNoTracking()
            .Where(x => skuIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.Name ?? x.Code, x.Code })
            .ToDictionaryAsync(x => x.Id, ct);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new ReplenishmentTaskDetail(task.Id, task.Number,
            task.WarehouseId, task.StockKeepingUnitId,
            skus.GetValueOrDefault(task.StockKeepingUnitId)?.Name,
            task.OrderedQuantity, task.TransferredQuantity, task.RemainingQuantity, task.Status,
            task.AssignedTo, task.OrderedAtUtc,
            task.RecommendedSourceStorageLocationId,
            task.RecommendedSourceStorageLocationId is Guid recommendedSourceId
                ? codes.GetValueOrDefault(recommendedSourceId) : null,
            task.RecommendedDestinationStorageLocationId,
            task.RecommendedDestinationStorageLocationId is Guid recommendedDestinationId
                ? codes.GetValueOrDefault(recommendedDestinationId) : null,
            cycles.Select(cycle => new ReplenishmentTaskCycleView(cycle.Id,
                cycle.SourceStorageLocationId,
                codes.GetValueOrDefault(cycle.SourceStorageLocationId)
                    ?? cycle.SourceStorageLocationId.ToString(),
                cycle.StartedAtUtc, cycle.CompletedAtUtc,
                cycle.Transfers.OrderBy(x => x.ConfirmedAtUtc)
                    .Select(transfer => new ReplenishmentTaskTransferView(
                        transfer.Id, transfer.DestinationStorageLocationId,
                        codes.GetValueOrDefault(transfer.DestinationStorageLocationId)
                            ?? transfer.DestinationStorageLocationId.ToString(),
                        transfer.ExpirationDate, transfer.Quantity,
                        EffectiveQuantity(task, transfer, cycle,
                            correctionLookup[transfer.Id]),
                        transfer.ConfirmedAtUtc)
                    { DestinationName = names.GetValueOrDefault(transfer.DestinationStorageLocationId) })
                    .ToArray())
                { SourceName = names.GetValueOrDefault(cycle.SourceStorageLocationId) })
                .ToArray(),
            balances.Where(balance => balance.StockKeepingUnitId != task.StockKeepingUnitId
                || balance.ExpirationDate is null || balance.ExpirationDate >= today)
                .Select(balance => new ReplenishmentSourceStockView(
                balance.StockKeepingUnitId,
                skus.GetValueOrDefault(balance.StockKeepingUnitId)?.Name,
                balance.ExpirationDate, Math.Max(0, balance.Quantity - shortages
                    .Where(x => x.StockKeepingUnitId == balance.StockKeepingUnitId
                        && x.ExpirationDate == balance.ExpirationDate)
                    .Sum(x => x.BlockedQuantity)))
                { SkuCode = skus.GetValueOrDefault(balance.StockKeepingUnitId)?.Code })
                .OrderBy(x => x.SkuId != task.StockKeepingUnitId)
                .ThenBy(x => x.ExpirationDate is null)
                .ThenBy(x => x.ExpirationDate).ToArray())
        {
            SkuCode = skus.GetValueOrDefault(task.StockKeepingUnitId)?.Code,
            RecommendedSourceName = task.RecommendedSourceStorageLocationId is Guid sourceNameId
                ? names.GetValueOrDefault(sourceNameId) : null,
            RecommendedDestinationName = task.RecommendedDestinationStorageLocationId is Guid destinationNameId
                ? names.GetValueOrDefault(destinationNameId) : null
        };
    }

    private static decimal EffectiveQuantity(ReplenishmentTask task,
        ReplenishmentTransfer transfer,
        ReplenishmentSourceCycle cycle, IEnumerable<InventoryMovement> corrections)
    {
        var effective = transfer.Quantity;
        foreach (var movement in corrections)
        {
            if (movement.WarehouseId == task.WarehouseId
                && movement.StockKeepingUnitId == task.StockKeepingUnitId
                && movement.SourceStorageLocationId == cycle.SourceStorageLocationId
                && movement.DestinationStorageLocationId == transfer.DestinationStorageLocationId
                && movement.ExpirationDate == transfer.ExpirationDate)
                effective += movement.Quantity;
            else if (movement.WarehouseId == task.WarehouseId
                && movement.StockKeepingUnitId == task.StockKeepingUnitId
                && movement.SourceStorageLocationId == transfer.DestinationStorageLocationId
                && movement.DestinationStorageLocationId == cycle.SourceStorageLocationId
                && movement.ExpirationDate == transfer.ExpirationDate)
                effective -= movement.Quantity;
            else
                throw new InvalidOperationException("Движение корректировки не соответствует шагу Подпитки.");
        }
        return effective;
    }

    public async Task<ReplenishmentTransferState> LoadForTransferAsync(
        ICommandExecutionContext context, Guid taskId,
        string destinationLocationCode, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        await LockTaskScopeAsync(session, x => x.Id == taskId, ct, destinationLocationCode);
        var db = session.Db;
        var task = await db.ReplenishmentTasks
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers).ThenInclude(x => x.Allocations).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == taskId, ct);
        if (task is null)
            return new ReplenishmentTransferState(null, null, null, new HashSet<Guid>());
        var activeCycle = task.SourceCycles.SingleOrDefault(x => x.CompletedAtUtc is null);
        var source = activeCycle is null ? null : await db.StorageLocations
            .Include(x => x.Zone).Include(x => x.Warehouse)
            .Include(x => x.ActiveLock)
            .SingleOrDefaultAsync(x => x.Id == activeCycle.SourceStorageLocationId, ct);
        var destination = await db.StorageLocations
            .Include(x => x.Zone).Include(x => x.Warehouse)
            .Include(x => x.ActiveLock)
            .SingleOrDefaultAsync(x => x.WarehouseId == task.WarehouseId
                && x.Code == destinationLocationCode, ct);
        var skuIds = destination is null ? new HashSet<Guid>()
            : (await db.InventoryBalances.AsNoTracking()
                .Where(x => x.WarehouseId == task.WarehouseId
                    && x.StorageLocationId == destination.Id && x.Quantity != 0)
                .Select(x => x.StockKeepingUnitId).Distinct().ToArrayAsync(ct))
                .ToHashSet();
        return new ReplenishmentTransferState(task, source, destination, skuIds);
    }

    public async Task<ReplenishmentSourceStartState> LoadForSourceStartAsync(
        ICommandExecutionContext context, Guid taskId, string locationCode,
        CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        await LockTaskScopeAsync(session, x => x.Id == taskId, ct, locationCode);
        var task = await session.Db.ReplenishmentTasks
            .Include(x => x.Contributions).Include(x => x.SourceCycles).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == taskId, ct);
        var location = task is null ? null
            : await session.Db.StorageLocations
                .Include(x => x.Zone).Include(x => x.Warehouse)
                .Include(x => x.ActiveLock)
                .SingleOrDefaultAsync(x => x.WarehouseId == task.WarehouseId
                    && x.Code == locationCode, ct);
        return new ReplenishmentSourceStartState(task, location);
    }

    public async Task<IReadOnlySet<Guid>> ReadReservedLocationIdsAsync(
        ICommandExecutionContext context, Guid warehouseId,
        IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        var db = session.Db;
        if (locationIds.Count == 0) return new HashSet<Guid>();
        var ids = locationIds.ToArray();
        await db.PickingReservations.Where(x => x.WarehouseId == warehouseId
            && ids.Contains(x.StorageLocationId) && x.CompletedAtUtc == null).LoadAsync(ct);
        await db.PickingRouteReservations.Where(x => x.WarehouseId == warehouseId
            && ids.Contains(x.StorageLocationId)).LoadAsync(ct);
        return db.PickingReservations.Local.Where(x => x.WarehouseId == warehouseId
                && ids.Contains(x.StorageLocationId) && x.CompletedAtUtc == null && x.Quantity > 0)
            .Select(x => x.StorageLocationId)
            .Concat(db.PickingRouteReservations.Local.Where(x => x.WarehouseId == warehouseId
                && ids.Contains(x.StorageLocationId) && x.Quantity > 0).Select(x => x.StorageLocationId)).ToHashSet();
    }

    public async Task<IReadOnlyList<ReplenishmentQueueEntry>> ReadQueueAsync(
        Guid warehouseId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var tasks = await db.ReplenishmentTasks.AsNoTracking().Include(x => x.Contributions)
            .Where(x => x.WarehouseId == warehouseId
                && (x.Status == ReplenishmentTaskStatus.Ordered
                    || x.Status == ReplenishmentTaskStatus.InProgress))
            .ToArrayAsync(ct);
        if (tasks.Length == 0) return [];

        var assemblyIds = tasks.SelectMany(x => x.Contributions).Select(x => x.PickingAssemblyId).Distinct().ToArray();
        var skuIds = tasks.Select(x => x.StockKeepingUnitId).Distinct().ToArray();
        var locationIds = tasks.SelectMany(x => new[]
            { x.RecommendedSourceStorageLocationId,
                x.RecommendedDestinationStorageLocationId })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var numbers = await db.PickingAssemblies.AsNoTracking()
            .Where(x => assemblyIds.Contains(x.Id) && x.Status == PickingAssemblyStatus.InProgress)
            .ToDictionaryAsync(x => x.Id, x => x.Number, ct);
        var skus = await db.StockKeepingUnits.AsNoTracking()
            .Where(x => skuIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.Name })
            .ToDictionaryAsync(x => x.Id, ct);
        var addresses = await db.StorageLocations.AsNoTracking()
            .Where(x => locationIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.Name })
            .ToDictionaryAsync(x => x.Id, ct);
        var codes = addresses.ToDictionary(x => x.Key, x => x.Value.Code);
        var names = addresses.ToDictionary(x => x.Key, x => x.Value.Name);
        var currentQueues = await (
            from link in db.PickingAssemblySourceLinks.AsNoTracking()
            join source in db.ShippingOrders.AsNoTracking()
                on link.ShippingOrderId equals source.Id
            where link.DetachedAtUtc == null
                && assemblyIds.Contains(link.PickingAssemblyId)
            select new { link.PickingAssemblyId, source.Queue })
            .ToArrayAsync(ct);
        var queues = currentQueues.ToLookup(x => x.PickingAssemblyId,
            x => x.Queue);

        return tasks.Select(task =>
        {
            skus.TryGetValue(task.StockKeepingUnitId, out var sku);
            var contributors = task.Contributions.Where(x => numbers.ContainsKey(x.PickingAssemblyId))
                .Select(x => x.PickingAssemblyId).ToArray();
            return new ReplenishmentQueueEntry(task.Id, task.Number, contributors.Select(id => numbers[id]).Order().ToArray(),
                task.StockKeepingUnitId, sku?.Code, sku?.Name,
                task.OrderedQuantity, task.TransferredQuantity, task.RemainingQuantity, task.Status,
                task.AssignedTo, task.OrderedAtUtc,
                task.RecommendedSourceStorageLocationId,
                task.RecommendedSourceStorageLocationId is Guid sourceId
                    ? codes.GetValueOrDefault(sourceId) : null,
                task.RecommendedDestinationStorageLocationId,
                task.RecommendedDestinationStorageLocationId is Guid destinationId
                    ? codes.GetValueOrDefault(destinationId) : null,
                task.Contributions.Where(x => x.RemainingQuantity > 0)
                    .SelectMany(x => queues[x.PickingAssemblyId]).ToArray())
            {
                RecommendedSourceName = task.RecommendedSourceStorageLocationId is Guid sourceNameId
                    ? names.GetValueOrDefault(sourceNameId) : null,
                RecommendedDestinationName = task.RecommendedDestinationStorageLocationId is Guid destinationNameId
                    ? names.GetValueOrDefault(destinationNameId) : null
            };
        }).ToArray();
    }

    public async Task<IReadOnlyList<ReplenishmentLocation>> LoadLocationsAsync(
        ICommandExecutionContext context, Guid warehouseId,
        IReadOnlyList<StockAvailability> availability, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        var db = session.Db;
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Остатки для пересчёта подпитки читаются в транзакции команды.");

        return await ReadLocationsCoreAsync(db, warehouseId, availability, ct, session);
    }

    public async Task<IReadOnlyList<ReplenishmentLocation>> ReadLocationsAsync(
        Guid warehouseId, IReadOnlyList<StockAvailability> availability, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadLocationsCoreAsync(db, warehouseId, availability, ct);
    }

    public async Task<IReadOnlyList<ReplenishmentTask>> ReadAssemblyTasksAsync(
        Guid assemblyId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadAssemblyTasksCoreAsync(db, assemblyId, ct);
    }

    public Task<IReadOnlyList<ReplenishmentTask>> ReadAssemblyTasksAsync(
        ICommandExecutionContext session, Guid assemblyId, CancellationToken ct) =>
        ReadAssemblyTasksCoreAsync(Session(session).Db, assemblyId, ct);

    private static async Task<IReadOnlyList<ReplenishmentTask>> ReadAssemblyTasksCoreAsync(
        ApplicationDbContext db, Guid assemblyId, CancellationToken ct)
    {
        await db.ReplenishmentTasks.Include(x => x.Contributions)
            .Where(x => x.Contributions.Any(c => c.PickingAssemblyId == assemblyId)).LoadAsync(ct);
        return db.ReplenishmentTasks.Local.Where(x => x.Contributions.Any(c => c.PickingAssemblyId == assemblyId))
            .OrderBy(x => x.OrderedAtUtc).ThenBy(x => x.Id).ToArray();
    }

    public async Task<IReadOnlyDictionary<Guid, PickingSkuReplenishment>> ReadPickingReplenishmentsAsync(
        Guid assemblyId, Guid warehouseId, IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadPickingReplenishmentsCoreAsync(db, assemblyId, warehouseId, skuIds, ct);
    }

    public Task<IReadOnlyDictionary<Guid, PickingSkuReplenishment>> ReadPickingReplenishmentsAsync(
        ICommandExecutionContext session, Guid assemblyId, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct) =>
        ReadPickingReplenishmentsCoreAsync(Session(session).Db, assemblyId, warehouseId, skuIds, ct);

    private static async Task<IReadOnlyDictionary<Guid, PickingSkuReplenishment>> ReadPickingReplenishmentsCoreAsync(
        ApplicationDbContext db, Guid assemblyId, Guid warehouseId, IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        await db.PickingReplenishmentResults.Where(x => x.PickingAssemblyId == assemblyId).LoadAsync(ct);
        var results = db.PickingReplenishmentResults.Local.Where(x => x.PickingAssemblyId == assemblyId).ToArray();
        var taskIds = results.Select(x => x.ReplenishmentTaskId).ToArray();
        var coveredSkuIds = results.Select(x => x.StockKeepingUnitId).ToArray();
        await db.ReplenishmentTasks.Where(x => taskIds.Contains(x.Id)).LoadAsync(ct);
        var coveredTasks = db.ReplenishmentTasks.Local.Where(x => taskIds.Contains(x.Id)
            && x.WarehouseId == warehouseId).ToDictionary(x => x.Id);
        var skus = await db.StockKeepingUnits.AsNoTracking().Include(x => x.BaseUnitOfMeasure)
            .Where(x => coveredSkuIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var references = results.Where(x => coveredTasks.ContainsKey(x.ReplenishmentTaskId)).ToDictionary(
            x => x.StockKeepingUnitId, x =>
            {
                var task = coveredTasks[x.ReplenishmentTaskId];
                var sku = skus[x.StockKeepingUnitId];
                var unit = sku.BaseUnitOfMeasure;
                return new PickingSkuReplenishment(null, new ReplenishmentTaskReference(task.Id, task.Number, task.Status),
                    sku.Code, sku.Name, string.IsNullOrWhiteSpace(unit?.Description) ? unit?.Name : unit.Description);
            });

        foreach (var batch in skuIds.Concat(references.Keys).Distinct().ToArray().Chunk(500))
        {
            await db.ReplenishmentTasks
                .Where(x => x.WarehouseId == warehouseId && batch.Contains(x.StockKeepingUnitId)
                    && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress))
                .LoadAsync(ct);
            var current = db.ReplenishmentTasks.Local.Where(x => x.WarehouseId == warehouseId
                && batch.Contains(x.StockKeepingUnitId)
                && x.Status is ReplenishmentTaskStatus.Ordered or ReplenishmentTaskStatus.InProgress);
            foreach (var task in current)
            {
                var existing = references.GetValueOrDefault(task.StockKeepingUnitId)
                    ?? new PickingSkuReplenishment(null, null);
                references[task.StockKeepingUnitId] = existing with
                {
                    CurrentTask = new ReplenishmentTaskReference(task.Id, task.Number, task.Status)
                };
            }
        }

        return references;
    }

    private static async Task<IReadOnlyList<ReplenishmentLocation>> ReadLocationsCoreAsync(
        ApplicationDbContext db, Guid warehouseId, IReadOnlyList<StockAvailability> availability,
        CancellationToken ct, CommandExecutionStore.Session? session = null)
    {
        var stock = availability.Where(x => x.Group.WarehouseId == warehouseId).ToArray();
        var stockLocationIds = stock.Where(x => x.AccountingQuantity > 0 || x.ReservedQuantity > 0 || x.BlockedQuantity > 0)
            .Select(x => x.Group.StorageLocationId).Distinct();
        if (session is { StockScopeLocked: true })
            stockLocationIds = stockLocationIds.Concat(session.LockedStockLocations.Keys).Distinct();
        var locationIds = stockLocationIds.ToArray();
        HashSet<Guid>? heldLocations = null;
        var relevantSkusByLocation = stock.Where(x => x.AccountingQuantity > 0)
            .ToLookup(x => x.Group.StorageLocationId, x => x.Group.StockKeepingUnitId);
        var counts = await PickingAssemblyQueryStore.ReadSkuCountsAsync(db, warehouseId, locationIds, ct, session);
        HashSet<Guid>? committed = null;
        if (db.Database.CurrentTransaction is not null)
        {
            var unlocked = locationIds.Where(id => session?.LockedStockLocations.ContainsKey(id) != true).ToArray();
            if (unlocked.Length > 0)
                await db.StorageLocationLocks.Where(x => unlocked.Contains(x.StorageLocationId)).LoadAsync(ct);
            heldLocations = db.StorageLocationLocks.Local.Select(x => x.StorageLocationId).ToHashSet();
            await db.PickingReservations.Where(x => x.WarehouseId == warehouseId
                && locationIds.Contains(x.StorageLocationId) && x.CompletedAtUtc == null).LoadAsync(ct);
            await db.PickingRouteReservations.Where(x => x.WarehouseId == warehouseId
                && locationIds.Contains(x.StorageLocationId)).LoadAsync(ct);
            committed = db.PickingReservations.Local.Where(x => x.CompletedAtUtc == null && x.Quantity > 0)
                .Select(x => x.StorageLocationId)
                .Concat(db.PickingRouteReservations.Local.Where(x => x.Quantity > 0).Select(x => x.StorageLocationId))
                .ToHashSet();
        }

        var warehouseLocations = db.StorageLocations.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && !x.IsFolder);
        var views = new List<ReplenishmentLocation>();
        foreach (var batch in locationIds.Chunk(500))
        {
            var locations = await warehouseLocations.Where(x => batch.Contains(x.Id)).Select(x => new
            {
                x.Id, x.Code, x.Name, x.AllowsMultipleSkus,
                ZoneType = x.Zone == null ? ZoneType.Receiving : x.Zone.Type,
                IsActive = !x.DeletionMark && x.Zone != null && !x.Zone.DeletionMark
                    && x.Warehouse != null && !x.Warehouse.DeletionMark,
                IsHeld = x.ActiveLock != null,
                HasPickingCommitment = x.Zone != null && x.Zone.Type == ZoneType.Reserve
                    && (db.PickingReservations.Any(row => row.StorageLocationId == x.Id && row.CompletedAtUtc == null)
                        || db.PickingRouteReservations.Any(row => row.StorageLocationId == x.Id))
            }).ToArrayAsync(ct);
            views.AddRange(locations.Select(x =>
            {
                var isHeld = heldLocations?.Contains(x.Id) ?? x.IsHeld;
                return new ReplenishmentLocation(x.Id, x.Code, x.ZoneType, x.IsActive, isHeld, x.AllowsMultipleSkus,
                    counts.GetValueOrDefault(x.Id),
                    x.ZoneType == ZoneType.Storage && x.IsActive && !isHeld
                        ? relevantSkusByLocation[x.Id].ToHashSet() : new HashSet<Guid>())
                    { Name = x.Name, HasPickingCommitment = x.ZoneType == ZoneType.Reserve
                        && (committed?.Contains(x.Id) ?? x.HasPickingCommitment) };
            }));
        }
        return views;
    }
}
