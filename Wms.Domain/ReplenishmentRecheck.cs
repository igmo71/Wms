namespace Wms.Domain;

public sealed class ReplenishmentRecheck
{
    private ReplenishmentRecheck() { }

    public ReplenishmentRecheck(Guid warehouseId, Guid skuId, string fact, string userId, Guid requestId,
        Guid resourceId, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        WarehouseId = warehouseId;
        StockKeepingUnitId = skuId;
        Fact = fact;
        CommandUserId = userId.Trim();
        RequestId = requestId;
        ResourceId = resourceId;
        CreatedAtUtc = AvailableAtUtc = now;
    }

    public Guid Id { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid StockKeepingUnitId { get; private set; }
    public string Fact { get; private set; } = null!;
    public string CommandUserId { get; private set; } = null!;
    public Guid RequestId { get; private set; }
    public Guid ResourceId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset AvailableAtUtc { get; private set; }
    public DateTimeOffset? ProcessedAtUtc { get; private set; }
    public int FailedAttempts { get; private set; }

    public void Complete(DateTimeOffset now) => ProcessedAtUtc = now;
}
