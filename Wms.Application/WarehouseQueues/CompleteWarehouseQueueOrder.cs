using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public sealed record CompleteWarehouseQueueOrderRequest(Guid RequestId, string SessionUserId, Guid BadgeUserId,
    WarehouseQueueOrderKind Kind, Guid RefKey, Guid WarehouseId, string? SourceVersion,
    IReadOnlyList<WarehouseQueueLineFact>? Facts, string? ReconciledSourceVersion = null, int CycleNumber = 1);

public sealed class CompleteWarehouseQueueOrder(WarehouseQueueWorkspace workspace, IWarehouseQueueQueryStore orders,
    IWarehouseQueueTransitionStore transitions,
    ValidateWarehouseQueueCompletion validate, WarehouseQueueOrderExchange exchange)
{
    public async Task<OperationResult<WarehouseQueueExchangeResult>> ExecuteAsync(
        CompleteWarehouseQueueOrderRequest request, CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty || request.RefKey == Guid.Empty || request.CycleNumber < 1
            || string.IsNullOrWhiteSpace(request.SessionUserId) || request.SessionUserId.Length > 36
            || !Enum.IsDefined(request.Kind) || (request.Facts is not null && request.SourceVersion is not { Length: 64 }))
            return OperationError.Invalid("Откройте рабочий ордер и отсканируйте бейдж для завершения.");

        var access = await workspace.AuthorizeStoreTransitionAsync(request.SessionUserId, request.BadgeUserId,
            request.WarehouseId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        var warehouse = access.Value!;

        var attempt = await transitions.ReadAsync(request.Kind, request.RefKey,
            request.CycleNumber, WarehouseQueueTransitionAction.Complete, ct);
        if (attempt is not null)
        {
            if (attempt.WarehouseId != warehouse.Id)
                return OperationError.Conflict("Сохранённая попытка завершения относится к другому складу.");
            var target = WarehouseQueueCompletionTarget.Read(attempt.TargetJson);
            if (!target.IsSuccess)
                return target.Error!;
            var plan = target.Value!.Plan;
            if (request.Facts is { } submitted
                && (request.SourceVersion != plan.SourceVersion || !MatchesSavedFact(submitted, plan.Lines)))
                return OperationError.Conflict("Завершение ордера уже начато с другим фактом.");
            return await ExchangeAsync(request, warehouse.Id, attempt.ReviewedSourceJson, plan, ct);
        }
        if (request.Facts is null)
            return OperationError.Conflict("Сохранённая попытка завершения ордера не найдена.");

        var start = await transitions.ReadAsync(request.Kind, request.RefKey,
            request.CycleNumber, WarehouseQueueTransitionAction.Start, ct);
        if (start is { Stage: not WarehouseQueueTransitionStage.Confirmed })
            return OperationError.Conflict("Сначала подтвердите взятие ордера в работу.");

        var stored = await orders.FindDocumentAsync(warehouse, request.Kind, request.RefKey, ct);
        if (stored is null)
            return OperationError.NotFound("Проведённый ордер не найден на складе сессии.");
        var card = await orders.FindAsync(new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]),
            request.Kind, request.RefKey, ct);
        if (card is null || card.CycleNumber != request.CycleNumber
            || stored.Version != request.SourceVersion || card.SourceVersion != stored.Version)
            return OperationError.Conflict("Ордер 1С изменился. Сверьте актуальный план и факт.");
        if (request.ReconciledSourceVersion is not null && request.ReconciledSourceVersion != stored.Version)
            return OperationError.Conflict("Ордер 1С изменился после подтверждения сверки.");
        if (card.PlanReviewError is { } reviewError)
            return OperationError.Conflict(reviewError);
        if (card.PlanChanges.Count > 0 && request.ReconciledSourceVersion != stored.Version)
            return OperationError.Conflict("План 1С изменился после печати. Подтвердите сверку актуальной версии ордера.");

        var validated = await validate.ExecuteAsync(card, request.SourceVersion, request.Facts, ct);
        return validated.IsSuccess
            ? await ExchangeAsync(request, warehouse.Id, stored.DocumentJson, validated.Value!, ct)
            : validated.Error!;
    }

    private Task<OperationResult<WarehouseQueueExchangeResult>> ExchangeAsync(CompleteWarehouseQueueOrderRequest request,
        Guid warehouseId, string reviewedJson, WarehouseQueueCompletionPlan plan, CancellationToken ct) =>
        exchange.ExecuteAsync(new WarehouseQueueExchangeRequest(request.Kind, request.RefKey,
            warehouseId, request.SessionUserId, request.BadgeUserId.ToString("D"), request.RequestId, reviewedJson, plan,
            request.CycleNumber), ct);

    private static bool MatchesSavedFact(IReadOnlyList<WarehouseQueueLineFact> submitted,
        IReadOnlyList<WarehouseQueueCompletionLine> saved)
    {
        if (submitted.Count != saved.Count)
            return false;
        var savedByLine = saved.ToDictionary(line => line.LineNumber);
        return submitted.All(line => line is not null && savedByLine.Remove(line.LineNumber, out var expected)
            && line.Quantity == expected.FactQuantity
            && (expected.PlanQuantity == expected.FactQuantity || line.ReasonId == expected.ReasonId));
    }
}
