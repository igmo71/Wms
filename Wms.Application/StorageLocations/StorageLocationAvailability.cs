using Wms.Common;
using Wms.Domain;

namespace Wms.Application.StorageLocations;

public static class StorageLocationAvailability
{
    public static OperationError LockedConflict(StorageLocation location) =>
        OperationError.Conflict(
            $"Ячейка {GetAddress(location)} заблокирована: {location.ActiveLock!.Reason}");

    public static string GetAddress(StorageLocation location) =>
        location.DisplayAddress;
}
