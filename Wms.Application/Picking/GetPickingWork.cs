using Wms.Application.Authorization;
using Wms.Application.Inventory;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed class GetPickingWork(
    IPickingAssemblyQueryStore store, WarehousePermission permission)
{
    public async Task<OperationResult<PickingWorkView>> ExecuteAsync(
        Guid assemblyId, string userId, CancellationToken ct = default)
    {
        if (assemblyId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return OperationError.Invalid("Укажите сборку и сотрудника.");
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess) return access.Error!;
        var work = await store.GetWorkAsync(assemblyId, ct);
        return work is null
            ? OperationError.NotFound("Сборка WMS не найдена.")
            : work;
    }
}

public sealed record PickingRouteView(long Revision,
    IReadOnlyList<PickingRouteStep> Steps,
    IReadOnlyList<PickingRouteGap> Gaps, PickingWorkView Work,
    IReadOnlyDictionary<(Guid LocationId, Guid SkuId), PickingFreeStock> StockByCell,
    PickingReplenishmentsView Replenishments)
{
    public long RouteRevision => Work.RouteRevision;
}

public sealed class GetPickingRoute(GetPickingReplenishments replenishments)
{
    public async Task<OperationResult<PickingRouteView>> ExecuteAsync(
        Guid assemblyId, string userId, Guid? previousLocationId = null,
        Guid? nextLocationId = null, CancellationToken ct = default)
    {
        var loaded = await replenishments.ExecuteAsync(assemblyId, userId, ct, previousLocationId, nextLocationId);
        if (!loaded.IsSuccess) return loaded.Error!;
        var view = loaded.Value!;
        var work = view.Work;
        if (work.Status != PickingAssemblyStatus.InProgress
            || work.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Для маршрута примите начатую сборку на себя.");
        var workingRoute = view.Route!;
        return new PickingRouteView(work.Revision, workingRoute.Steps, workingRoute.Gaps,
            work, view.StockByCell!, view);
    }
}
