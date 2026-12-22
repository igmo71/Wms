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
        var db = session.Db;
        if (db.Database.CurrentTransaction is null)
            await session.BeginSerializableAsync(ct);

        foreach (var sku in skuIds.Distinct().Order())
            if (!await PickingAssemblyStore.AcquireApplicationLockAsync(db, $"replenishment:{warehouseId:N}:{sku:N}", ct))
                return OperationError.Conflict("Подпитка этого SKU пересчитывается. Повторите операцию.");
        return OperationResult.Success();
    }

    public Task<IReadOnlyList<PickingWorkState>> LoadDemandAsync(ICommandExecutionContext context, Guid warehouseId,
        Guid skuId, CancellationToken ct) =>
        ReadDemandCoreAsync(Session(context).Db, warehouseId, [skuId], ct);

    public async Task<IReadOnlyList<PickingWorkState>> ReadDemandAsync(Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await ReadDemandCoreAsync(db, warehouseId, skuIds.ToArray(), ct);
    }

    public Task<IReadOnlyList<PickingWorkState>> ReadDemandAsync(ICommandExecutionContext session,
        Guid warehouseId, IReadOnlyCollection<Guid> skuIds, CancellationToken ct) =>
        ReadDemandCoreAsync(Session(session).Db, warehouseId, skuIds.ToArray(), ct);

    private static async Task<IReadOnlyList<PickingWorkState>> ReadDemandCoreAsync(ApplicationDbContext db,
        Guid warehouseId, Guid[] skuIds, CancellationToken ct)
    {
        var assemblies = await db.PickingAssemblies.AsNoTracking().Include(x => x.PlanLines)
            .Include(x => x.SourceLinks).ThenInclude(x => x.ShippingOrder)
            .Where(x => x.WarehouseId == warehouseId && x.Status == PickingAssemblyStatus.InProgress
                && x.PlanLines.Any(p => skuIds.Contains(p.StockKeepingUnitId)))
            .AsSplitQuery().ToArrayAsync(ct);
        var assemblyIds = assemblies.Select(x => x.Id).ToArray();
        var entries = await db.PickingEntries.AsNoTracking()
            .Where(x => assemblyIds.Contains(x.PickingAssemblyId) && skuIds.Contains(x.StockKeepingUnitId))
            .ToArrayAsync(ct);
        var byAssembly = entries.ToLookup(x => x.PickingAssemblyId);
        return assemblies.Select(x => new PickingWorkState(x, byAssembly[x.Id].ToArray(), null, [])).ToArray();
    }

    public async Task<ReplenishmentTask?> LoadOpenTaskAsync(ICommandExecutionContext context,
        Guid warehouseId, Guid skuId, CancellationToken ct) =>
        await Session(context).Db.ReplenishmentTasks.Include(x => x.Contributions).Include(x => x.SourceCycles)
            .Where(x => x.WarehouseId == warehouseId && x.StockKeepingUnitId == skuId
                && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress))
            .AsSplitQuery().SingleOrDefaultAsync(ct);

    public async Task<OperationResult> AssignNumberAsync(ICommandExecutionContext context,
        ReplenishmentTask task, CancellationToken ct)
    {
        var db = Session(context).Db;
        if (!await PickingAssemblyStore.AcquireApplicationLockAsync(db, "replenishment-number", ct))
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

    public async Task<ReplenishmentRecheck?> FindNextAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Set<ReplenishmentRecheck>().AsNoTracking()
            .Where(x => x.ProcessedAtUtc == null && x.AvailableAtUtc <= now)
            .OrderBy(x => x.AvailableAtUtc).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
    }

    public Task<ReplenishmentRecheck?> LoadEventAsync(ICommandExecutionContext context, Guid id, CancellationToken ct) =>
        Session(context).Db.Set<ReplenishmentRecheck>().SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task DeferEventAsync(Guid id, DateTimeOffset retryAt, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await db.Set<ReplenishmentRecheck>().Where(x => x.Id == id && x.ProcessedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.AvailableAtUtc, retryAt)
                .SetProperty(x => x.FailedAttempts, x => x.FailedAttempts + 1), ct);
    }

    private async Task LockTaskScopeAsync(CommandExecutionStore.Session session,
        System.Linq.Expressions.Expression<Func<ReplenishmentTask, bool>> predicate, CancellationToken ct)
    {
        var scope = await session.Db.ReplenishmentTasks.AsNoTracking().Where(predicate)
            .Select(x => new { x.WarehouseId, x.StockKeepingUnitId }).SingleOrDefaultAsync(ct);
        if (scope is null)
            return;
        var locked = await LockSkusAsync(session, scope.WarehouseId, [scope.StockKeepingUnitId], ct);
        if (!locked.IsSuccess)
            throw new CommandCommitConflictException(locked.Error!.Message, new TimeoutException());
    }

    private static CommandExecutionStore.Session Session(ICommandExecutionContext context) =>
        context as CommandExecutionStore.Session
        ?? throw new InvalidOperationException("Подпитка требует складскую сессию команды.");
}
