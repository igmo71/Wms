using System.Data;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Infrastructure.Data;

namespace Wms.Data;

public sealed class WarehouseEventStore(IDbContextFactory<ApplicationDbContext> contextFactory) : IWarehouseEventStore
{
    internal static void StageFacts(ApplicationDbContext db, string eventType, Guid? resourceId,
        IEnumerable<(Guid WarehouseId, Guid SkuId)> pairs, DateTimeOffset now, string actor)
    {
        var operationId = Guid.NewGuid();
        foreach (var (warehouseId, skuId) in pairs.Distinct())
        {
            var scope = new WarehouseEventScope(eventType, warehouseId, skuId);
            db.WarehouseEvents.Add(WarehouseEventPublisher.Create(new WarehouseEventFact(scope, resourceId ?? operationId, now),
                eventType, actor, operationId));
        }
    }

    internal static async Task StageLocationFactsAsync(ApplicationDbContext db, string eventType, Guid resourceId,
        Guid[] locationIds, CancellationToken ct, string actor = "warehouse-catalog")
    {
        var affected = await StockAvailabilityStore.ReadAffectedLocationSkusAsync(db, locationIds, ct);
        StageFacts(db, eventType, resourceId, affected.Select(x => (x.WarehouseId, x.SkuId)),
            DateTimeOffset.UtcNow, actor);
    }

    public async Task<WarehouseEventProcessing?> FindNextAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.WarehouseEventProcessings.AsNoTracking().Include(x => x.WarehouseEvent)
            .Where(x => x.ProcessedAtUtc == null && x.AvailableAtUtc <= now)
            .OrderBy(x => x.AvailableAtUtc).ThenBy(x => x.WarehouseEventId).ThenBy(x => x.HandlerKey)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<OperationResult> LockDeliveryAsync(ICommandExecutionContext context, Guid eventId,
        string handlerKey, CancellationToken ct)
    {
        var session = Session(context);
        await session.BeginSerializableAsync(ct);
        return await WarehouseScopeLock.AcquireApplicationAsync(session.Db, $"warehouse-event:{eventId:N}:{handlerKey}", ct)
            ? OperationResult.Success()
            : OperationError.Conflict("Событие уже обрабатывается. Повторите операцию.");
    }

    public Task<WarehouseEventProcessing?> LoadDeliveryAsync(ICommandExecutionContext context, Guid eventId,
        string handlerKey, CancellationToken ct) =>
        Session(context).Db.WarehouseEventProcessings.Include(x => x.WarehouseEvent)
            .SingleOrDefaultAsync(x => x.WarehouseEventId == eventId && x.HandlerKey == handlerKey, ct);

    public async Task DeferAsync(WarehouseEventProcessing candidate, DateTimeOffset retryAt, string error, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var boundedError = error.Length <= 1024 ? error : error[..1024];
        await db.WarehouseEventProcessings.Where(x => x.WarehouseEventId == candidate.WarehouseEventId
                && x.HandlerKey == candidate.HandlerKey && x.ProcessedAtUtc == null && x.RowVersion == candidate.RowVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.AvailableAtUtc, retryAt)
                .SetProperty(x => x.FailedAttempts, x => x.FailedAttempts == long.MaxValue ? x.FailedAttempts : x.FailedAttempts + 1)
                .SetProperty(x => x.LastError, boundedError), ct);
    }

    public async Task<int> CleanupAsync(DateTimeOffset completedBefore, int batchSize, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var completed = db.WarehouseEvents.Where(x => x.Processings.Any()
            && !x.Processings.Any(p => p.ProcessedAtUtc == null || p.ProcessedAtUtc >= completedBefore));
        var ids = await completed.OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id)
            .Select(x => x.Id).Take(batchSize).ToArrayAsync(ct);
        if (ids.Length == 0) return 0;
        return await completed.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
    }

    public async Task<OperationResult<int>> AdvanceExpiryCalendarAsync(TimeProvider clock, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await WarehouseScopeLock.AcquireApplicationAsync(db, "warehouse-calendar:expiry", ct))
            return OperationError.Conflict("Календарь сроков годности уже обновляется.");

        var now = clock.GetUtcNow();
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, clock.LocalTimeZone).DateTime);
        var cursor = await db.WarehouseEventCalendars.SingleOrDefaultAsync(x => x.Key == WarehouseEventCalendar.ExpiryKey, ct);
        if (cursor is null)
        {
            db.WarehouseEventCalendars.Add(new WarehouseEventCalendar(localDate));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return 0;
        }
        if (cursor.LastLocalDate == localDate) return 0;

        var from = cursor.LastLocalDate < localDate ? cursor.LastLocalDate : localDate;
        var until = cursor.LastLocalDate > localDate ? cursor.LastLocalDate : localDate;
        var cells = db.StorageLocations.AsNoTracking().Where(x => !x.IsFolder && !x.DeletionMark
                && x.Zone != null && !x.Zone.DeletionMark && x.Warehouse != null && x.Warehouse.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed
                && (x.Zone.Type == ZoneType.Storage || x.Zone.Type == ZoneType.Reserve))
            .Select(x => x.Id);
        var affected = await db.InventoryBalances.AsNoTracking()
            .Where(x => x.Quantity > 0 && x.ExpirationDate >= from && x.ExpirationDate < until
                && cells.Contains(x.StorageLocationId))
            .Select(x => new { x.WarehouseId, SkuId = x.StockKeepingUnitId })
            .Union(db.PickingReservations.AsNoTracking()
                .Where(x => x.CompletedAtUtc == null && x.ExpirationDate >= from && x.ExpirationDate < until
                    && cells.Contains(x.StorageLocationId))
                .Select(x => new { x.WarehouseId, SkuId = x.StockKeepingUnitId }))
            .Union(db.PickingRouteReservations.AsNoTracking()
                .Where(x => x.ExpirationDate >= from && x.ExpirationDate < until && cells.Contains(x.StorageLocationId))
                .Select(x => new { x.WarehouseId, SkuId = x.StockKeepingUnitId }))
            .Union(db.StockShortages.AsNoTracking()
                .Where(x => x.ResolvedAtUtc == null && x.ExpirationDate >= from && x.ExpirationDate < until
                    && cells.Contains(x.StorageLocationId))
                .Select(x => new { x.WarehouseId, SkuId = x.StockKeepingUnitId }))
            .ToArrayAsync(ct);

        cursor.Advance(localDate);
        StageFacts(db, "warehouse.stock.expiry-date.changed", null,
            affected.Select(x => (x.WarehouseId, x.SkuId)), now, ProcessWarehouseEvent.Actor);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return affected.Length;
    }

    private static CommandExecutionStore.Session Session(ICommandExecutionContext context) =>
        context as CommandExecutionStore.Session
        ?? throw new InvalidOperationException("Обработка события требует складскую сессию команды.");
}
