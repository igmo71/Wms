using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed partial class ReplenishmentStore : IReplenishmentDispatchStore
{
    public async Task<OperationResult> LockSkusAsync(ICommandExecutionContext context, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
        var scope = await WarehouseScopeLock.AcquireAsync(session, contextFactory, warehouseId, skuIds, [], [], ct);
        return scope.IsSuccess ? OperationResult.Success() : scope.Error!;
    }

    public Task<IReadOnlyList<PickingWorkState>> LoadDemandAsync(ICommandExecutionContext context, Guid warehouseId,
        Guid skuId, CancellationToken ct) =>
        ReadCommandDemandAsync(Session(context), warehouseId, [skuId], ct);

    public Task<IReadOnlyList<PickingWorkState>> ReadDemandAsync(ICommandExecutionContext context, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct) =>
        ReadCommandDemandAsync(Session(context), warehouseId, skuIds.ToArray(), ct);

    private static async Task<IReadOnlyList<PickingWorkState>> ReadCommandDemandAsync(
        CommandExecutionStore.Session session, Guid warehouseId, Guid[] skuIds, CancellationToken ct)
    {
        var db = session.Db;
        if (session.StockScopeLocked && skuIds.All(id => session.LockedStockPairs.Contains((warehouseId, id))))
        {
            var missing = skuIds.Where(id => !session.LoadedDemand.Contains((warehouseId, id))).ToArray();
            if (missing.Length > 0)
            {
                await PickingAssemblyStore.LoadPlansAsync(db, session.LockedPickingAssemblies, ct, missing);
                foreach (var id in missing)
                    session.LoadedDemand.Add((warehouseId, id));
            }
        }
        else
        {
            var trackedIds = db.PickingAssemblies.Local.Where(x => x.WarehouseId == warehouseId)
                .Select(x => x.Id).ToArray();
            await db.PickingAssemblies.Include(x => x.PlanLines)
                .Where(x => x.WarehouseId == warehouseId && (trackedIds.Contains(x.Id)
                    || x.Status == PickingAssemblyStatus.InProgress
                    && x.PlanLines.Any(p => skuIds.Contains(p.StockKeepingUnitId))))
                .LoadAsync(ct);
        }
        // CompleteStart, cancellation and plan changes can change membership without another SQL read.
        var owners = db.PickingAssemblies.Local.Where(x => x.WarehouseId == warehouseId
            && x.Status == PickingAssemblyStatus.InProgress
            && x.PlanLines.Any(p => skuIds.Contains(p.StockKeepingUnitId))).ToArray();
        return await PickingAssemblyStore.ReadDemandOwnersAsync(session, owners, skuIds, ct);
    }

    public async Task<ReplenishmentTask?> LoadOpenTaskAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid skuId, CancellationToken ct)
    {
        var db = Session(context).Db;
        var persisted = await db.ReplenishmentTasks.Include(x => x.Contributions).Include(x => x.SourceCycles)
            .Where(x => x.WarehouseId == warehouseId && x.StockKeepingUnitId == skuId
                && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress))
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        return persisted ?? db.ReplenishmentTasks.Local.SingleOrDefault(x => x.WarehouseId == warehouseId
            && x.StockKeepingUnitId == skuId
            && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress));
    }

    public async Task<OperationResult> AssignNumberAsync(ICommandExecutionContext context,
        ReplenishmentTask task, CancellationToken ct)
    {
        var db = Session(context).Db;
        if (!await WarehouseScopeLock.AcquireApplicationAsync(db, "replenishment-number", ct))
            return OperationError.Conflict("Не удалось выделить номер Подпитки; повторите создание.");

        var candidate = task.OrderedAtUtc.LocalDateTime;
        while (true)
        {
            var number = candidate.ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (!db.ReplenishmentTasks.Local.Any(x => x.Number == number)
                && !await db.ReplenishmentTasks.AnyAsync(x => x.Number == number, ct))
                return task.AssignNumber(number);
            try
            {
                candidate = candidate.AddSeconds(1);
            }
            catch (ArgumentOutOfRangeException)
            {
                return OperationError.Conflict("Свободный номер Подпитки не найден.");
            }
        }
    }

    private async Task LockTaskScopeAsync(CommandExecutionStore.Session session,
        System.Linq.Expressions.Expression<Func<ReplenishmentTask, bool>> predicate, CancellationToken ct,
        string? scannedLocationCode = null, Guid? transferId = null)
    {
        await using var discovery = await contextFactory.CreateDbContextAsync(ct);
        var scope = await discovery.ReplenishmentTasks.AsNoTracking().Where(predicate)
            .Select(x => new { x.Id, x.WarehouseId, x.StockKeepingUnitId }).SingleOrDefaultAsync(ct);
        if (scope is null)
            return;
        var pairs = await WarehouseScopeLock.AcquireSkusAsync(session, scope.WarehouseId, [scope.StockKeepingUnitId], ct);
        if (!pairs.IsSuccess)
            throw new CommandCommitConflictException(pairs.Error!.Message, new TimeoutException());

        var cycles = await discovery.ReplenishmentSourceCycles.AsNoTracking()
            .Where(x => x.ReplenishmentTaskId == scope.Id && (x.CompletedAtUtc == null
                || transferId != null && x.Transfers.Any(t => t.Id == transferId)))
            .Select(x => new { x.Id, x.SourceStorageLocationId }).ToArrayAsync(ct);
        var locations = cycles.Select(x => x.SourceStorageLocationId).ToList();
        if (scannedLocationCode is not null)
        {
            var scanned = await discovery.StorageLocations.AsNoTracking()
                .Where(x => x.WarehouseId == scope.WarehouseId && x.Code == scannedLocationCode)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            if (scanned is Guid id) locations.Add(id);
        }
        if (transferId is Guid transfer)
        {
            var destination = await discovery.ReplenishmentTransfers.AsNoTracking().Where(x => x.Id == transfer)
                .Select(x => (Guid?)x.DestinationStorageLocationId).SingleOrDefaultAsync(ct);
            if (destination is Guid id) locations.Add(id);
        }
        var cycleIds = cycles.Select(x => x.Id).ToArray();
        var waitingOwners = cycleIds.Length == 0 ? [] : await discovery.Set<ReplenishmentCancellationWait>()
            .Where(x => cycleIds.Contains(x.ReplenishmentSourceCycleId)).Select(x => x.PickingAssemblyId)
            .Distinct().ToArrayAsync(ct);
        var locked = await WarehouseScopeLock.AcquireAsync(session, contextFactory, scope.WarehouseId,
            [scope.StockKeepingUnitId], locations, waitingOwners, ct);
        if (!locked.IsSuccess)
            throw new CommandCommitConflictException(locked.Error!.Message, new TimeoutException());
    }

    private static CommandExecutionStore.Session Session(ICommandExecutionContext context) =>
        context as CommandExecutionStore.Session
        ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
}
