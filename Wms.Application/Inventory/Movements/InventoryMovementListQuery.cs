using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Inventory.Movements;

public class InventoryMovementListQuery : ListQuery
{
    public bool InternalTransfersOnly { get; set; }
    public RecorderType? RecorderType { get; set; }
    public string? DocumentSearchString { get; set; }
    public Guid? WarehouseId { get; set; }
    public Guid? StorageLocationId { get; set; }
    public Guid? StockKeepingUnitId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
}
