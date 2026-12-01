using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public sealed record StartWarehouseQueueOrderRequest(Guid RequestId, string SessionUserId, Guid BadgeUserId,
    WarehouseQueueOrderKind Kind, Guid RefKey, Guid WarehouseId, string SourceVersion, int CycleNumber = 1);

public sealed class StartWarehouseQueueOrder(WarehouseQueueWorkspace workspace, IWarehouseQueueQueryStore orders,
    IWarehouseQueueTransitionStore transitions, WarehouseQueueOrderExchange exchange)
{
    public async Task<OperationResult<WarehouseQueueExchangeResult>> ExecuteAsync(
        StartWarehouseQueueOrderRequest request, CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty || request.RefKey == Guid.Empty || request.CycleNumber < 1
            || string.IsNullOrWhiteSpace(request.SessionUserId) || request.SessionUserId.Length > 36
            || string.IsNullOrWhiteSpace(request.SourceVersion) || request.SourceVersion.Length != 64
            || !Enum.IsDefined(request.Kind))
            return OperationError.Invalid("Откройте ордер и отсканируйте бейдж для взятия в работу.");

        var access = await workspace.AuthorizeStoreTransitionAsync(request.SessionUserId, request.BadgeUserId,
            request.WarehouseId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        var warehouse = access.Value!;
        var attempt = await transitions.ReadAsync(request.Kind, request.RefKey,
            request.CycleNumber, WarehouseQueueTransitionAction.Start, ct);
        if (attempt is not null && attempt.WarehouseId != warehouse.Id)
            return OperationError.Conflict("Сохранённая попытка перехода относится к другому складу.");

        string reviewedSource;
        if (attempt is not null && attempt.SessionUserId == request.SessionUserId && attempt.RequestId == request.RequestId)
        {
            reviewedSource = attempt.ReviewedSourceJson;
            if (CommandExecutor.ComputeHash(reviewedSource) != request.SourceVersion)
                return OperationError.Conflict("Этот идентификатор запроса уже использован с другой версией ордера.");
        }
        else
        {
            var stored = await orders.FindDocumentAsync(warehouse, request.Kind, request.RefKey, ct);
            if (stored is null)
                return OperationError.NotFound("Проведённый ордер не найден на складе сессии.");
            if (stored.Version != request.SourceVersion)
                return OperationError.Conflict("Ордер 1С изменился после открытия карточки. Откройте его заново.");
            if (attempt is null && stored.Status != WarehouseQueueStatus.ForTab(request.Kind, WarehouseQueueTab.Initial))
                return OperationError.Conflict("Взять в работу можно ордер в начальном статусе.");
            reviewedSource = attempt?.ReviewedSourceJson ?? stored.DocumentJson;
        }

        return await exchange.ExecuteAsync(new WarehouseQueueExchangeRequest(request.Kind, request.RefKey,
            warehouse.Id, request.SessionUserId, request.BadgeUserId.ToString("D"), request.RequestId, reviewedSource,
            CycleNumber: request.CycleNumber), ct);
    }
}
