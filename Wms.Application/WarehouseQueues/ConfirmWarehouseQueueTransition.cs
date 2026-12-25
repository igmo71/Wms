using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public interface IWarehouseQueueTransitionStore
{
    Task<OperationResult<IAsyncDisposable>> AcquireAsync(Guid refKey, CancellationToken ct);

    Task<WarehouseQueueTransition?> ReadAsync(WarehouseQueueOrderKind kind, Guid refKey,
        int cycleNumber, WarehouseQueueTransitionAction action, CancellationToken ct);

    Task<WarehouseQueueTransition?> ReadLatestAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct);

    Task<bool> HasSourceReturnAsync(Guid transitionId, CancellationToken ct);

    Task<bool> IsActiveStoreAsync(Guid warehouseId, CancellationToken ct);

    Task<bool> HasActiveAddressLinkAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct);

    Task<OperationResult<WarehouseQueueTransition>> SaveIntentAsync(WarehouseQueueTransition transition, CancellationToken ct);

    Task<OperationResult<WarehouseQueueTransition>> SaveProgressAsync(Guid transitionId, long expectedRevision,
        Func<WarehouseQueueTransition, OperationResult> update, CancellationToken ct);

    Task<WarehouseQueueTransition?> LoadForConfirmationAsync(
        ICommandExecutionContext context, Guid transitionId, CancellationToken ct);
}

public sealed class ConfirmWarehouseQueueTransition(IWarehouseQueueTransitionStore store, CommandExecutor executor, TimeProvider clock)
{
    public Task<OperationResult<Guid>> ExecuteAsync(WarehouseQueueTransition attempt,
        string confirmedSourceJson, CancellationToken ct)
    {
        var isStart = attempt.Action == WarehouseQueueTransitionAction.Start;
        var commandType = isStart ? "warehouse-queue.start" : "warehouse-queue.complete";
        return executor.ExecuteAsync(commandType, attempt.RequestId, attempt.RequestHash, attempt.SessionUserId,
            async (session, operationCt) =>
            {
                var transition = await store.LoadForConfirmationAsync(session, attempt.Id, operationCt);
                if (transition is null)
                    return OperationError.NotFound("Попытка перехода складского ордера не найдена.");
                if (transition.OperationalRevision != attempt.OperationalRevision)
                    return OperationError.Conflict("Состояние перехода изменилось. Обновите ордер.");

                int? discrepancyCount = null;
                if (!isStart)
                {
                    var target = WarehouseQueueCompletionTarget.Read(transition.TargetJson);
                    if (!target.IsSuccess)
                        return target.Error!;
                    discrepancyCount = target.Value!.Plan.Lines.Count(line => line.PlanQuantity != line.FactQuantity);
                }

                var now = clock.GetUtcNow();
                var confirmed = transition.Confirm(confirmedSourceJson, now);
                if (!confirmed.IsSuccess)
                    return confirmed.Error!;

                var beforeStatus = WarehouseQueueStatus.ForTab(transition.Kind,
                    isStart ? WarehouseQueueTab.Initial : WarehouseQueueTab.Working);
                var afterStatus = WarehouseQueueStatus.ForTab(transition.Kind,
                    isStart ? WarehouseQueueTab.Working : WarehouseQueueTab.Completed);
                var audit = WarehouseAuditEvent.Create(commandType + ".confirmed", now, transition.OperatorUserId,
                    actionSource: null, receivingOrderId: null, licensePlateNumberId: null, stockKeepingUnitId: null,
                    receivingSourceDocumentId: null,
                    beforeValuesJson: JsonSerializer.Serialize(new { Status = beforeStatus }),
                    afterValuesJson: JsonSerializer.Serialize(new { Status = afterStatus, transition.Kind,
                        transition.RefKey, transition.WarehouseId, transition.CycleNumber, transition.PostStatusCode,
                        DiscrepancyCount = discrepancyCount }),
                    commandUserId: transition.SessionUserId, commandType: commandType, requestId: transition.RequestId,
                    warehouseQueueTransitionId: transition.Id);
                if (!audit.IsSuccess)
                    return audit.Error!;

                return new CommandExecutionResult(transition.Id, [audit.Value!]);
            }, ct);
    }
}
