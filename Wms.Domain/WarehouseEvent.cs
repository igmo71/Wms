namespace Wms.Domain;

public sealed class WarehouseEvent
{
    private readonly List<WarehouseEventProcessing> _processings = [];

    private WarehouseEvent() { }

    public WarehouseEvent(string eventType, Guid warehouseId, Guid? stockKeepingUnitId,
        string sourceCommandType, string sourceUserId, Guid sourceRequestId,
        Guid? resourceId, DateTimeOffset occurredAtUtc, IReadOnlyCollection<string> handlerKeys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceCommandType);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceUserId);
        ArgumentNullException.ThrowIfNull(handlerKeys);
        if (eventType.Trim().Length > 100 || sourceCommandType.Trim().Length > 100
            || sourceUserId.Trim().Length > 36 || warehouseId == Guid.Empty
            || stockKeepingUnitId == Guid.Empty || sourceRequestId == Guid.Empty
            || resourceId == Guid.Empty || occurredAtUtc == default
            || handlerKeys.Count == 0 || handlerKeys.Any(x => string.IsNullOrWhiteSpace(x)
                || x.Trim().Length > 80))
            throw new ArgumentException("Недопустимый факт складского события.");

        var handlers = handlerKeys.Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (handlers.Length != handlerKeys.Count)
            throw new ArgumentException("Обработчики складского события должны быть уникальны.", nameof(handlerKeys));

        Id = Guid.NewGuid();
        EventType = eventType.Trim();
        WarehouseId = warehouseId;
        StockKeepingUnitId = stockKeepingUnitId;
        SourceCommandType = sourceCommandType.Trim();
        SourceUserId = sourceUserId.Trim();
        SourceRequestId = sourceRequestId;
        ResourceId = resourceId;
        OccurredAtUtc = occurredAtUtc;
        foreach (var handler in handlers)
            _processings.Add(new WarehouseEventProcessing(Id, handler, occurredAtUtc));
    }

    public Guid Id { get; private set; }
    public string EventType { get; private set; } = null!;
    public Guid WarehouseId { get; private set; }
    public Guid? StockKeepingUnitId { get; private set; }
    public string SourceCommandType { get; private set; } = null!;
    public string SourceUserId { get; private set; } = null!;
    public Guid SourceRequestId { get; private set; }
    public Guid? ResourceId { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
    public IReadOnlyCollection<WarehouseEventProcessing> Processings => _processings;
}
