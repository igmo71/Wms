namespace Wms.Domain;

public sealed class WarehouseEventCalendar
{
    public const string ExpiryKey = "expiry";

    private WarehouseEventCalendar() { }

    public WarehouseEventCalendar(DateOnly localDate)
    {
        Key = ExpiryKey;
        Advance(localDate);
    }

    public string Key { get; private set; } = null!;
    public DateOnly LastLocalDate { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void Advance(DateOnly localDate)
    {
        if (localDate == default)
            throw new ArgumentException("Локальная дата обработки обязательна.", nameof(localDate));
        LastLocalDate = localDate;
    }
}
