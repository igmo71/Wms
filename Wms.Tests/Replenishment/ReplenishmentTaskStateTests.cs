using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Tests.Replenishment;

public sealed class ReplenishmentTaskStateTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid AssemblyId = Guid.NewGuid();
    private const string Worker = "operator";

    [Fact]
    public void Transfer_above_order_keeps_source_held_until_return()
    {
        var task = Order(10);
        var sourceId = Guid.NewGuid();
        var cycle = task.StartSource(Guid.NewGuid(), sourceId, Worker, StartedAt).Value!;

        var transfer = task.ConfirmTransfer(Guid.NewGuid(), cycle.Id, Guid.NewGuid(),
            new DateOnly(2027, 1, 1), 15, Guid.NewGuid(), Worker, StartedAt.AddMinutes(1));

        Assert.True(transfer.IsSuccess);
        Assert.True(task.Allocate(transfer.Value!, AssemblyId, 10).IsSuccess);
        var late = Guid.NewGuid();
        Assert.True(task.AllocateSurplus(transfer.Value!, late, 5).IsSuccess);
        Assert.Single(task.Contributions);
        Assert.Equal(15m, transfer.Value!.Allocations.Sum(x => x.Quantity));
        Assert.Equal(0m, task.RemainingQuantity);
        Assert.Equal(10m, task.OrderedQuantity);
        Assert.Equal(15m, task.TransferredQuantity);
        Assert.Equal(ReplenishmentTaskStatus.InProgress, task.Status);
        Assert.Null(cycle.CompletedAtUtc);
        Assert.False(task.Cancel(Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.False(task.CompleteSource(cycle.Id, Guid.NewGuid(),
            Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.Null(cycle.CompletedAtUtc);

        Assert.True(task.CompleteSource(cycle.Id, sourceId,
            Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.Equal(ReplenishmentTaskStatus.Completed, task.Status);
        Assert.Equal(transfer.Value!.ExpirationDate, Assert.Single(cycle.Transfers).ExpirationDate);
    }

    [Fact]
    public void Partial_task_keeps_posted_transfers_and_contributors_while_changing_source()
    {
        var task = Order(10);
        var sourceId = Guid.NewGuid();
        var firstCycle = task.StartSource(Guid.NewGuid(), sourceId, Worker, StartedAt).Value!;
        var step = task.ConfirmTransfer(Guid.NewGuid(), firstCycle.Id, Guid.NewGuid(), null,
            8, Guid.NewGuid(), Worker, StartedAt.AddMinutes(1));
        Assert.True(step.IsSuccess);
        Assert.True(task.Allocate(step.Value!, AssemblyId, 8).IsSuccess);

        Assert.False(task.UpdateOrder(new Dictionary<Guid, decimal> { [Guid.NewGuid()] = 2 },
            null, null, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.False(task.StartSource(Guid.NewGuid(), Guid.NewGuid(),
            Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.True(task.CompleteSource(firstCycle.Id, sourceId,
            Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.Equal(ReplenishmentTaskStatus.InProgress, task.Status);
        Assert.Equal(2m, task.RemainingQuantity);

        var secondCycle = task.StartSource(Guid.NewGuid(), Guid.NewGuid(),
            Worker, StartedAt.AddMinutes(3));
        Assert.True(secondCycle.IsSuccess);
        Assert.Equal(8m, task.TransferredQuantity);
        Assert.Null(Assert.Single(firstCycle.Transfers).ExpirationDate);
    }

    [Fact]
    public void Rejected_or_duplicate_transfer_keeps_progress()
    {
        var task = Order(10);
        var cycle = task.StartSource(Guid.NewGuid(), Guid.NewGuid(), Worker, StartedAt).Value!;
        var transferId = Guid.NewGuid();
        var movementId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();

        Assert.False(task.ConfirmTransfer(transferId, cycle.Id, destinationId, null,
            0, movementId, Worker, StartedAt.AddMinutes(1)).IsSuccess);
        Assert.Empty(cycle.Transfers);
        Assert.Equal(0m, task.TransferredQuantity);

        Assert.True(task.ConfirmTransfer(transferId, cycle.Id, destinationId, null,
            4, movementId, Worker, StartedAt.AddMinutes(1)).IsSuccess);
        Assert.False(task.ConfirmTransfer(transferId, cycle.Id, destinationId, null,
            4, movementId, Worker, StartedAt.AddMinutes(2)).IsSuccess);
        Assert.Single(cycle.Transfers);
        Assert.Equal(4m, task.TransferredQuantity);
    }

    private static ReplenishmentTask Order(decimal quantity)
    {
        var task = ReplenishmentTask.Order(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new Dictionary<Guid, decimal> { [AssemblyId] = quantity }, null, null, Worker, StartedAt).Value!;
        ReplenishmentTestScenario.AssignTestNumber(task);
        return task;
    }
}
