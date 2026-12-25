using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class WarehouseQueueTransitionStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IWarehouseQueueTransitionStore
{
    public async Task<OperationResult<IAsyncDisposable>> AcquireAsync(Guid refKey, CancellationToken ct)
    {
        if (refKey == Guid.Empty)
            return OperationError.Invalid("Укажите ордер 1С для обмена.");

        return await OneSDocumentExchangeLock.AcquireAsync(contextFactory, refKey,
            "Обмен по этому ордеру уже выполняется. Повторите позже.", ct);
    }

    public async Task<WarehouseQueueTransition?> ReadAsync(WarehouseQueueOrderKind kind, Guid refKey,
        int cycleNumber, WarehouseQueueTransitionAction action, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.WarehouseQueueTransitions.AsNoTracking().SingleOrDefaultAsync(
            transition => transition.Kind == kind && transition.RefKey == refKey
                && transition.CycleNumber == cycleNumber && transition.Action == action, ct);
    }

    public async Task<WarehouseQueueTransition?> ReadLatestAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.WarehouseQueueTransitions.AsNoTracking()
            .Where(transition => transition.Kind == kind && transition.RefKey == refKey)
            .OrderByDescending(transition => transition.CycleNumber).ThenByDescending(transition => transition.Action)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<bool> HasSourceReturnAsync(Guid transitionId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.WarehouseAuditEvents.AnyAsync(item => item.WarehouseQueueTransitionId == transitionId
            && item.EventType == WarehouseQueueTransition.SourceReturnedEventType, ct);
    }

    public async Task<bool> IsActiveStoreAsync(Guid warehouseId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Warehouses.AnyAsync(x => x.Id == warehouseId && x.IsActive
            && !x.DeletionMark && x.Type == WarehouseType.Store, ct);
    }

    public async Task<bool> HasActiveAddressLinkAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return kind == WarehouseQueueOrderKind.Receiving
            ? await db.ReceivingOrderSourceLinks.AnyAsync(link => link.DetachedAtUtc == null
                && link.ReceivingSourceDocument!.RefKey == refKey, ct)
            : await db.PickingAssemblySourceLinks.AnyAsync(link => link.DetachedAtUtc == null
                && link.ShippingOrderId == refKey, ct);
    }

    public async Task<OperationResult<WarehouseQueueTransition>> SaveIntentAsync(
        WarehouseQueueTransition transition, CancellationToken ct)
    {
        if (transition.Stage != WarehouseQueueTransitionStage.IntentSaved || transition.OperationalRevision != 0)
            return OperationError.Invalid("Для новой попытки нужен исходный план перехода.");

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Warehouses.FromSqlInterpolated(
                $"SELECT * FROM [Warehouses] WITH (HOLDLOCK) WHERE [Id] = {transition.WarehouseId}")
            .AnyAsync(x => x.IsActive && !x.DeletionMark && x.Type == WarehouseType.Store, ct))
            return OperationError.Conflict("Переход разрешён только для действующего магазина.");

        db.WarehouseQueueTransitions.Add(transition);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return transition;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return OperationError.Conflict("Запрос или попытка перехода ордера уже сохранены.");
        }
    }

    public async Task<OperationResult<WarehouseQueueTransition>> SaveProgressAsync(Guid transitionId, long expectedRevision,
        Func<WarehouseQueueTransition, OperationResult> update, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var transition = await db.WarehouseQueueTransitions.SingleOrDefaultAsync(item => item.Id == transitionId, ct);
        if (transition is null)
            return OperationError.NotFound("Попытка перехода складского ордера не найдена.");
        if (transition.OperationalRevision != expectedRevision || transition.Stage == WarehouseQueueTransitionStage.Confirmed)
            return OperationError.Conflict("Состояние перехода изменилось. Обновите ордер.");

        var result = update(transition);
        if (!result.IsSuccess)
            return result.Error!;
        if (transition.Stage == WarehouseQueueTransitionStage.Confirmed)
            return OperationError.Invalid("Сохраняйте подтверждённый переход вместе с аудитом и квитанцией.");

        try
        {
            await db.SaveChangesAsync(ct);
            return transition;
        }
        catch (DbUpdateConcurrencyException)
        {
            return OperationError.Conflict("Состояние перехода изменилось. Обновите ордер.");
        }
    }

    public Task<WarehouseQueueTransition?> LoadForConfirmationAsync(
        ICommandExecutionContext context, Guid transitionId, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Подтверждение перехода требует складскую сессию команды.");
        return session.Db.WarehouseQueueTransitions.SingleOrDefaultAsync(transition => transition.Id == transitionId, ct);
    }
}
