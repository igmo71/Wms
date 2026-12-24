using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseEvents;

public interface IWarehouseEventStore
{
    Task<WarehouseEventProcessing?> FindNextAsync(DateTimeOffset now, CancellationToken ct);
    Task<OperationResult> LockDeliveryAsync(ICommandExecutionContext session, Guid eventId, string handlerKey, CancellationToken ct);
    Task<WarehouseEventProcessing?> LoadDeliveryAsync(ICommandExecutionContext session, Guid eventId, string handlerKey, CancellationToken ct);
    Task DeferAsync(WarehouseEventProcessing candidate, DateTimeOffset retryAt, string error, CancellationToken ct);
    Task<int> CleanupAsync(DateTimeOffset completedBefore, int batchSize, CancellationToken ct);
    Task<OperationResult<int>> AdvanceExpiryCalendarAsync(TimeProvider clock, CancellationToken ct);
}

public interface IWarehouseEventHandler
{
    string Key { get; }
    Task<OperationResult> LockScopeAsync(ICommandExecutionContext session, WarehouseEvent entry, CancellationToken ct);
    Task<OperationResult> ExecuteAsync(ICommandExecutionContext session, WarehouseEvent entry,
        string actor, DateTimeOffset now, CancellationToken ct);
}
