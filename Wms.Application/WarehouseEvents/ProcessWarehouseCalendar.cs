using Wms.Common;

namespace Wms.Application.WarehouseEvents;

public sealed class ProcessWarehouseCalendar(IWarehouseEventStore events, TimeProvider clock)
{
    public Task<OperationResult<int>> ExecuteAsync(CancellationToken ct) =>
        events.AdvanceExpiryCalendarAsync(clock, ct);
}
