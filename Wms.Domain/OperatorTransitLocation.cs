using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Domain;

public sealed class OperatorTransitLocation
{
    public const string SystemZoneCode = "TRANSIT";
    public const int MaximumUserIdLength = 36;

    private OperatorTransitLocation()
    {
    }

    public Guid WarehouseId { get; private set; }
    public string UserId { get; private set; } = null!;
    public Guid StorageLocationId { get; private set; }

    public static OperationResult<OperatorTransitLocation> Create(
        Zone zone, StorageLocation location, string userId)
    {
        if (zone.Type != ZoneType.Transit || zone.DeletionMark
            || location.IsFolder || location.DeletionMark
            || location.ZoneId != zone.Id || location.WarehouseId != zone.WarehouseId)
            return OperationError.Invalid("Для назначения нужна действующая транзитная ячейка.");
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > MaximumUserIdLength)
            return OperationError.Invalid("Укажите сотрудника для назначения транзитной ячейки.");

        return new OperatorTransitLocation
        {
            WarehouseId = location.WarehouseId,
            UserId = userId,
            StorageLocationId = location.Id
        };
    }
}
