namespace Wms.Domain;

public sealed class WarehouseEventProcessing
{
    private WarehouseEventProcessing() { }

    internal WarehouseEventProcessing(Guid eventId, string handlerKey, DateTimeOffset availableAtUtc)
    {
        WarehouseEventId = eventId;
        HandlerKey = handlerKey;
        AvailableAtUtc = availableAtUtc;
    }

    public Guid WarehouseEventId { get; private set; }
    public WarehouseEvent WarehouseEvent { get; private set; } = null!;
    public string HandlerKey { get; private set; } = null!;
    public DateTimeOffset AvailableAtUtc { get; private set; }
    public DateTimeOffset? ProcessedAtUtc { get; private set; }
    public long FailedAttempts { get; private set; }
    public string? LastError { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void Complete(DateTimeOffset now)
    {
        if (now == default)
            throw new ArgumentException("Время обработки события обязательно.", nameof(now));
        ProcessedAtUtc ??= now;
    }
}
