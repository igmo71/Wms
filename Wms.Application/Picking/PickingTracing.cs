using System.Diagnostics;

namespace Wms.Application.Picking;

public static class PickingTracing
{
    public static ActivitySource Source { get; } = new("Wms.Picking");
}
