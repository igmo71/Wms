namespace Wms.Domain;

public sealed class ReplenishmentTransferAllocation
{
    private ReplenishmentTransferAllocation() { }

    internal ReplenishmentTransferAllocation(Guid transferId, Guid assemblyId, decimal quantity)
    {
        ReplenishmentTransferId = transferId;
        PickingAssemblyId = assemblyId;
        Quantity = quantity;
    }

    public Guid ReplenishmentTransferId { get; private set; }
    public Guid PickingAssemblyId { get; private set; }
    public decimal Quantity { get; private set; }

    internal void Increase(decimal quantity) => Quantity += quantity;
}
