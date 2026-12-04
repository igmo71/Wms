using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp;

internal static class StorageLocationDisplay
{
    public static string Format(StorageLocation? location)
    {
        if (location is null)
        {
            return string.Empty;
        }

        return location.Zone?.Type == ZoneType.Transit ? location.Name : location.DisplayAddress;
    }

    public static string FormatOrDash(StorageLocation? location) =>
        location is null ? "—" : Format(location);
}
