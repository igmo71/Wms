namespace Wms.Domain;

public sealed class ReplenishmentCancellationWait
{
    private ReplenishmentCancellationWait() { }

    public ReplenishmentCancellationWait(Guid assemblyId, Guid cycleId)
    {
        PickingAssemblyId = assemblyId;
        ReplenishmentSourceCycleId = cycleId;
    }

    public Guid PickingAssemblyId { get; private set; }
    public Guid ReplenishmentSourceCycleId { get; private set; }
    public ReplenishmentSourceCycle? Cycle { get; private set; }
}
