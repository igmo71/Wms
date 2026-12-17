namespace Wms.Domain;

public sealed class ReplenishmentContribution
{
    private ReplenishmentContribution() { }

    internal ReplenishmentContribution(Guid taskId, Guid assemblyId)
    {
        ReplenishmentTaskId = taskId;
        PickingAssemblyId = assemblyId;
    }

    public Guid ReplenishmentTaskId { get; private set; }
    public Guid PickingAssemblyId { get; private set; }
    public decimal OrderedQuantity { get; private set; }
    public decimal RemainingQuantity { get; private set; }

    internal void UpdateOrder(decimal quantity)
    {
        OrderedQuantity = quantity;
        RemainingQuantity = quantity;
    }

    internal void ReduceTo(decimal quantity) => RemainingQuantity = Math.Min(RemainingQuantity, quantity);
}
