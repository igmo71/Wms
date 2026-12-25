using Wms.Application.Authorization;
using Wms.Common;

namespace Wms.Application.Queries;

public sealed record OperatorQueueCounts(int Receiving, int Picking, int Replenishment);

public interface IOperatorQueueStore
{
    Task<OperatorQueueCounts> CountAsync(Guid warehouseId, string userId, CancellationToken ct);
}

public sealed class GetOperatorQueueCounts(IOperatorQueueStore store, WarehousePermission permission)
{
    public async Task<OperationResult<OperatorQueueCounts>> ExecuteAsync(
        Guid warehouseId, string userId, CancellationToken ct = default)
    {
        if (warehouseId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return OperationError.Invalid("Укажите склад и сотрудника.");
        var user = userId.Trim();
        var access = await permission.RequireOperatorAsync(user, ct);
        if (!access.IsSuccess) return access.Error!;
        return await store.CountAsync(warehouseId, user, ct);
    }
}
