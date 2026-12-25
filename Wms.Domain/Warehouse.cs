using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Domain;

public class Warehouse
{
    private readonly List<Zone> _zones = [];
    private readonly List<StorageLocation> _storageLocations = [];

    public Guid Id { get; set; }
    public string? Name { get; set; }
    public bool DeletionMark { get; set; }
    public bool IsActive { get; private set; }
    public WarehouseType? Type { get; private set; }

    public bool IsAvailable => IsActive && !DeletionMark && Type is not null;
    public bool IsAddressed => IsAvailable && Type == WarehouseType.Addressed;

    public IReadOnlyCollection<Zone> Zones => _zones;
    public IReadOnlyCollection<StorageLocation> StorageLocations => _storageLocations;

    public OperationResult ConfigureOperations(bool isActive, WarehouseType? type)
    {
        if (type is { } value && !Enum.IsDefined(value))
            return OperationError.Invalid("Неизвестный тип склада.");
        if (isActive && type is null)
            return OperationError.Invalid("Для активации укажите тип склада.");

        IsActive = isActive;
        Type = type;
        return OperationResult.Success();
    }
}
