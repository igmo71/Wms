using System.Globalization;
using Wms.Common;

namespace Wms.Domain;

public sealed class InventoryTransfer
{
    private InventoryTransfer()
    {
    }

    public Guid Id { get; private set; }
    public string Number { get; private set; } = null!;
    public DateTime Date { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Warehouse? Warehouse { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public string CreatedBy { get; private set; } = null!;

    public static OperationResult<InventoryTransfer> Create(Guid id, Guid warehouseId,
        DateTimeOffset postedAtUtc, string userId)
    {
        if (id == Guid.Empty || warehouseId == Guid.Empty || postedAtUtc == default
            || string.IsNullOrWhiteSpace(userId) || userId.Trim().Length > 36)
            return OperationError.Invalid("Укажите склад, время и исполнителя перемещения.");

        return new InventoryTransfer
        {
            Id = id,
            Number = postedAtUtc.LocalDateTime.ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture),
            Date = postedAtUtc.LocalDateTime.Date,
            WarehouseId = warehouseId,
            CreatedAtUtc = postedAtUtc,
            CreatedBy = userId.Trim()
        };
    }
}
