using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.Integration.OneS;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.WarehouseQueues;

public sealed class WarehouseQueueCompletionValidationTests
{
    private const string ReviewedVersion = "reviewed-source";

    [Fact]
    public async Task Receipt_preserves_facts_and_reason_names_by_source_line_for_the_same_sku()
    {
        var extra = Value(WarehouseQueueDiscrepancyReason.Create("Излишек", WarehouseQueueReasonApplicability.Receiving));
        var shortage = Value(WarehouseQueueDiscrepancyReason.Create("Недостача", WarehouseQueueReasonApplicability.Both));
        var validator = new ValidateWarehouseQueueCompletion(new ReasonStore(extra, shortage));
        var sku = Guid.NewGuid();
        var package = Guid.NewGuid();
        var order = WorkingOrder(WarehouseQueueOrderKind.Receiving, Line(1, sku, 10),
            Line(4, sku, 3) with { PackageRefKey = package });

        var plan = Value(await validator.ExecuteAsync(order, ReviewedVersion,
            [new(4, 0, shortage.Id), new(1, 12, extra.Id)]));
        Success(extra.Change("Новое название", WarehouseQueueReasonApplicability.Receiving));

        Assert.Equal(ReviewedVersion, plan.SourceVersion);
        Assert.Equal(new[]
        {
            new WarehouseQueueCompletionLine(1, sku, Guid.Empty, 10, 12, extra.Id, "Излишек"),
            new WarehouseQueueCompletionLine(4, sku, package, 3, 0, shortage.Id, "Недостача")
        }, plan.Lines);
    }

    [Fact]
    public async Task Completion_requires_current_version_and_unambiguous_source_line_identity()
    {
        var validator = new ValidateWarehouseQueueCompletion(new ReasonStore());
        var sku = Guid.NewGuid();
        var order = WorkingOrder(WarehouseQueueOrderKind.Receiving, Line(1, sku, 10), Line(4, sku, 3));
        WarehouseQueueLineFact[] facts = [new(1, 10, null), new(4, 3, null)];
        Error(await validator.ExecuteAsync(order, "older-source", facts), OperationErrorType.Conflict);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [facts[0], facts[0]]), OperationErrorType.Invalid);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [facts[0], new(2, 3, null)]), OperationErrorType.Invalid);

        var refKey = Guid.NewGuid();
        var parsed = Value(new ReceivingSourceParser().Parse(refKey,
            $$"""{"value":[{"Ref_Key":"{{refKey:D}}","Товары":[{"Номенклатура_Key":"{{sku:D}}","Количество":10}]}]}"""));
        var sourceLine = Assert.Single(parsed.Lines);
        Assert.Equal(1, sourceLine.LineNumber);
        var ambiguous = order with { Lines = [order.Lines[0] with { HasSourceLineNumber = sourceLine.HasSourceLineNumber }, order.Lines[1]] };
        Error(await validator.ExecuteAsync(ambiguous, ReviewedVersion, facts), OperationErrorType.Conflict);
        var unknownPlan = order with { Lines = [order.Lines[0] with { PlanQuantity = null }, order.Lines[1]] };
        Error(await validator.ExecuteAsync(unknownPlan, ReviewedVersion, facts), OperationErrorType.Conflict);
    }

    [Fact]
    public async Task Shipment_rejects_excess_blank_or_all_zero_facts()
    {
        var validator = new ValidateWarehouseQueueCompletion(new ReasonStore());
        var order = WorkingOrder(WarehouseQueueOrderKind.Shipping, Line(1, Guid.NewGuid(), 10));

        var excess = await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 11, null)]);
        Assert.Contains("превышает план отгрузки", excess.Error?.Message);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, null, null)]), OperationErrorType.Invalid);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 1.0001m, null)]), OperationErrorType.Invalid);
        var zero = await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 0, null)]);
        Assert.Contains("Ордер остаётся в работе", zero.Error?.Message);
    }

    [Fact]
    public async Task Changed_row_requires_a_current_reason_for_that_order_kind()
    {
        var receiving = Value(WarehouseQueueDiscrepancyReason.Create("Причина приёмки", WarehouseQueueReasonApplicability.Receiving));
        var deleted = Value(WarehouseQueueDiscrepancyReason.Create("Удалённая причина", WarehouseQueueReasonApplicability.Shipping));
        Success(deleted.MarkDeleted());
        var validator = new ValidateWarehouseQueueCompletion(new ReasonStore(receiving, deleted));
        var order = WorkingOrder(WarehouseQueueOrderKind.Shipping, Line(1, Guid.NewGuid(), 10));

        Error(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 8, null)]), OperationErrorType.Invalid);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 8, receiving.Id)]), OperationErrorType.Conflict);
        Error(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 8, deleted.Id)]), OperationErrorType.Conflict);
        var unchanged = Value(await validator.ExecuteAsync(order, ReviewedVersion, [new(1, 10, receiving.Id)]));
        Assert.Null(Assert.Single(unchanged.Lines).ReasonId);
    }

    private static WarehouseQueueOrderDetails WorkingOrder(WarehouseQueueOrderKind kind, params WarehouseQueueOrderLine[] lines) =>
        new(new WarehouseQueueOrderSummary(kind, Guid.NewGuid(), Guid.NewGuid(), null, null, null,
            WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working), null, null, null, lines.Length), null, null, lines)
        {
            SourceVersion = ReviewedVersion
        };

    private static WarehouseQueueOrderLine Line(int number, Guid sku, decimal plan) =>
        new(number, sku, Guid.Empty, null, null, plan, null, null, null, null) { HasSourceLineNumber = true };

    private sealed class ReasonStore(params WarehouseQueueDiscrepancyReason[] items) : IWarehouseQueueReasonStore
    {
        public Task<IReadOnlyList<WarehouseQueueDiscrepancyReason>> ListAsync(bool includeDeleted, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WarehouseQueueDiscrepancyReason>>(items.Where(item => includeDeleted || !item.DeletionMark).ToArray());

        public Task AddAsync(WarehouseQueueDiscrepancyReason reason, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult> ChangeAsync(Guid id, long expectedRevision,
            Func<WarehouseQueueDiscrepancyReason, OperationResult> change, CancellationToken ct) => throw new NotSupportedException();
    }
}
