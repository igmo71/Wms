namespace Wms.Domain;

public sealed class PickingReplenishmentResult
{
    private PickingReplenishmentResult() { }

    public PickingReplenishmentResult(Guid pickingAssemblyId, Guid stockKeepingUnitId, Guid replenishmentTaskId)
    {
        PickingAssemblyId = pickingAssemblyId;
        StockKeepingUnitId = stockKeepingUnitId;
        ReplenishmentTaskId = replenishmentTaskId;
    }

    public Guid PickingAssemblyId { get; private set; }
    public Guid StockKeepingUnitId { get; private set; }
    public Guid ReplenishmentTaskId { get; private set; }

    public void RecordTask(Guid replenishmentTaskId) => ReplenishmentTaskId = replenishmentTaskId;
}
