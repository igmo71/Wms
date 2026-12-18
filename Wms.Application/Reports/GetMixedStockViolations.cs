using Wms.Application.Authorization;
using Wms.Common;

namespace Wms.Application.Reports;

public sealed record MixedStockViolation(Guid StorageLocationId, string Address, int DistinctSkuCount);

public interface IMixedStockViolationStore
{
    Task<IReadOnlyList<MixedStockViolation>> ReadAsync(Guid warehouseId, CancellationToken ct);
}

public sealed class GetMixedStockViolations(
    IMixedStockViolationStore store,
    WarehousePermission permission)
{
    public async Task<OperationResult<IReadOnlyList<MixedStockViolation>>> ExecuteAsync(
        string? userId, Guid warehouseId, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        if (warehouseId == Guid.Empty)
            return OperationError.Invalid("Выберите склад.");

        var rows = await store.ReadAsync(warehouseId, ct);
        return OperationResult<IReadOnlyList<MixedStockViolation>>.Success(rows);
    }
}
