using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.WarehouseQueues;

[Collection(SqlDatabaseCollection.Name)]
public sealed class WarehouseQueueTransitionStorageTests(SqlDatabase database)
{
    [Fact]
    public async Task The_same_ref_key_is_locked_for_queue_and_shipping_exchange()
    {
        var refKey = Guid.NewGuid();
        var queues = new WarehouseQueueTransitionStore(database);
        var shipping = new ShippingExchangeStore(database);

        await using (var queueLease = Value(await queues.AcquireAsync(refKey, CancellationToken.None)))
        {
            Error(await shipping.AcquireAsync(refKey, CancellationToken.None), OperationErrorType.Conflict);
        }

        await using var shippingLease = Value(await shipping.AcquireAsync(refKey, CancellationToken.None));
        Error(await queues.AcquireAsync(refKey, CancellationToken.None), OperationErrorType.Conflict);
    }

    [Fact]
    public async Task Confirmation_requires_recorded_post_and_the_confirmation_command()
    {
        var ct = CancellationToken.None;
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Магазин" };
        Success(warehouse.ConfigureOperations(true, WarehouseType.Store));
        await using (var seed = database.CreateDbContext())
        {
            seed.Warehouses.Add(warehouse);
            await seed.SaveChangesAsync(ct);
        }

        var refKey = Guid.NewGuid();
        var sessionUserId = Guid.NewGuid().ToString("D");
        var operatorUserId = Guid.NewGuid().ToString("D");
        var atUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        const string reviewed = "{\"Статус\":\"КПоступлению\",\"Posted\":true}";
        const string confirmed = "{\"Статус\":\"ВРаботе\",\"Posted\":true}";
        var intent = new WarehouseQueueTransitionIntent(WarehouseQueueOrderKind.Receiving, refKey, warehouse.Id,
            WarehouseQueueTransitionAction.Start, sessionUserId, operatorUserId, Guid.NewGuid(),
            CommandExecutor.ComputeHash(reviewed), reviewed, confirmed);
        var store = new WarehouseQueueTransitionStore(database);
        var attempt = Value(await store.SaveIntentAsync(Value(WarehouseQueueTransition.Create(intent, atUtc)), ct));

        var complete = intent with { Action = WarehouseQueueTransitionAction.Complete, RequestId = Guid.NewGuid() };
        Error(await store.SaveIntentAsync(Value(WarehouseQueueTransition.Create(complete, atUtc)), ct), OperationErrorType.Conflict);

        Func<WarehouseQueueTransition, OperationResult>[] steps =
        [
            transition => transition.RequestPatch(atUtc),
            transition => transition.ConfirmPatch(atUtc),
            transition => transition.RequestPost(atUtc)
        ];
        foreach (var step in steps)
            attempt = Value(await store.SaveProgressAsync(attempt.Id, attempt.OperationalRevision, step, ct));

        var confirm = new ConfirmWarehouseQueueTransition(store, new CommandExecutor(new CommandExecutionStore(database)), TimeProvider.System);
        Error(await confirm.ExecuteAsync(attempt, confirmed, ct), OperationErrorType.Conflict);
        attempt = Value(await store.SaveProgressAsync(attempt.Id, attempt.OperationalRevision,
            transition => transition.AcceptPost(204, atUtc), ct));

        Error(await store.SaveProgressAsync(attempt.Id, attempt.OperationalRevision,
            transition => transition.Confirm(confirmed, atUtc), ct), OperationErrorType.Invalid);

        var saved = await store.ReadAsync(attempt.Kind, refKey, attempt.CycleNumber, attempt.Action, ct);
        Assert.NotNull(saved);
        Assert.Equal(WarehouseQueueTransitionStage.PostAccepted, saved.Stage);
        Assert.Equal(reviewed, saved.ReviewedSourceJson);
        Assert.Null(saved.ConfirmedSourceJson);

        await using var db = database.CreateDbContext();
        Assert.False(await db.WarehouseAuditEvents.AnyAsync(item => item.WarehouseQueueTransitionId == attempt.Id, ct));
    }
}
