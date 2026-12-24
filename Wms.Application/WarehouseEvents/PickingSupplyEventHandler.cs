using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseEvents;

public sealed class PickingSupplyEventHandler(PickingSupplyCoordinator dispatcher) : IWarehouseEventHandler
{
    public string Key => WarehouseEventPublisher.PickingSupplyHandler;

    public Task<OperationResult> LockScopeAsync(ICommandExecutionContext session, WarehouseEvent entry, CancellationToken ct) =>
        entry.StockKeepingUnitId is Guid skuId
            ? dispatcher.LockSkusAsync(session, entry.WarehouseId, [skuId], ct)
            : Task.FromResult<OperationResult>(OperationError.Invalid("Для пересчёта запасов события необходим SKU."));

    public Task<OperationResult> ExecuteAsync(ICommandExecutionContext session, WarehouseEvent entry,
        string actor, DateTimeOffset now, CancellationToken ct) =>
        dispatcher.ReconcileAsync(session, entry.WarehouseId, entry.StockKeepingUnitId!.Value, actor, now, ct);
}
