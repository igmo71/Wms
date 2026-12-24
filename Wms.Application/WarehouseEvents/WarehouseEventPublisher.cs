using Wms.Application.CommandExecution;
using Wms.Domain;

namespace Wms.Application.WarehouseEvents;

public sealed record WarehouseEventScope(string EventType, Guid WarehouseId, Guid? StockKeepingUnitId);

public sealed record WarehouseEventFact(WarehouseEventScope Scope, Guid? ResourceId, DateTimeOffset OccurredAtUtc);

public static class WarehouseEventPublisher
{
    public const string PickingSupplyHandler = "picking.supply.reconcile";

    public static void RecordStockChanged(ICommandExecutionContext session, Guid warehouseId,
        IEnumerable<Guid> skuIds, string eventType, Guid? resourceId, DateTimeOffset now, bool reconciled = false)
    {
        foreach (var skuId in skuIds.Distinct())
        {
            var scope = new WarehouseEventScope(eventType, warehouseId, skuId);
            session.RegisterWarehouseEvent(new WarehouseEventFact(
                scope, resourceId, now));
            if (reconciled) session.CompleteWarehouseEventProcessing(scope, PickingSupplyHandler, now);
        }
    }

    public static WarehouseEvent Create(WarehouseEventFact fact, string sourceCommandType,
        string sourceUserId, Guid sourceRequestId)
    {
        var scope = fact.Scope;
        if (scope.StockKeepingUnitId is not Guid skuId || skuId == Guid.Empty)
            throw new InvalidOperationException("Для согласования запасов события требуется SKU.");

        return new WarehouseEvent(scope.EventType, scope.WarehouseId, skuId,
            sourceCommandType, sourceUserId, sourceRequestId, fact.ResourceId, fact.OccurredAtUtc,
            [PickingSupplyHandler]);
    }
}
