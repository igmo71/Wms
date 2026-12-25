using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.WarehouseQueues;

public enum WarehouseQueueMode
{
    Store = 1,
    Monitor = 2
}

public sealed record WarehouseQueueWarehouse(Guid Id, string? Name, WarehouseQueueMode Mode);

public sealed record WarehouseQueueWorkspaceInfo(
    WarehouseQueueWarehouse? DefaultWarehouse, IReadOnlyList<WarehouseQueueWarehouse> Warehouses)
{
    public bool CanReadWarehouse(Guid? warehouseId) => Warehouses.Any(warehouse => warehouse.Id == warehouseId);
}

public sealed record WarehouseQueueUserWarehouse(Guid? DefaultWarehouseId, Warehouse? Warehouse,
    DateTimeOffset? LockoutEnd = null);

public interface IWarehouseQueueWorkspaceStore
{
    Task<WarehouseQueueUserWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct);
    Task<IReadOnlyList<Warehouse>> ReadActiveWarehousesAsync(CancellationToken ct);
}

public sealed class WarehouseQueueWorkspace(
    WarehousePermission permission,
    IWarehouseQueueWorkspaceStore store,
    TimeProvider clock)
{
    public async Task<OperationResult<WarehouseQueueWorkspaceInfo>> ResolveAsync(
        string? userId,
        CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var userWarehouse = await store.ReadDefaultWarehouseAsync(userId!, ct);
        if (userWarehouse is null)
            return OperationError.NotFound("Учётная запись пользователя не найдена.");

        if (userWarehouse.DefaultWarehouseId is null)
        {
            var warehouses = await store.ReadActiveWarehousesAsync(ct);
            var overview = warehouses.Where(x => x.IsAvailable).Select(MapWarehouse).ToArray();
            return new WarehouseQueueWorkspaceInfo(null, overview);
        }

        if (userWarehouse.Warehouse is not { IsAvailable: true } warehouse)
            return OperationError.Conflict("Склад по умолчанию недоступен. Проверьте назначение склада в настройках пользователя.");

        var assigned = MapWarehouse(warehouse);
        return new WarehouseQueueWorkspaceInfo(assigned, [assigned]);
    }

    public async Task<OperationResult<WarehouseQueueWarehouse>> AuthorizeStoreTransitionAsync(string? sessionUserId,
        Guid badgeUserId, Guid warehouseId, CancellationToken ct = default)
    {
        if (badgeUserId == Guid.Empty || warehouseId == Guid.Empty)
            return OperationError.Invalid("Укажите склад ордера и отсканируйте бейдж сотрудника.");

        var workspace = await ResolveAsync(sessionUserId, ct);
        if (!workspace.IsSuccess)
            return workspace.Error!;
        if (workspace.Value!.DefaultWarehouse is not { Mode: WarehouseQueueMode.Store } warehouse)
            return OperationError.Conflict("Для перехода нужен склад сессии в режиме магазина.");
        if (warehouse.Id != warehouseId)
            return OperationError.Conflict("Склад ордера не совпадает со складом сессии.");

        var operatorId = badgeUserId.ToString("D");
        var owner = await store.ReadDefaultWarehouseAsync(operatorId, ct);
        if (owner is null || owner.LockoutEnd > clock.GetUtcNow()
            || !(await permission.RequireOperatorAsync(operatorId, ct)).IsSuccess)
            return OperationError.Conflict("Бейдж должен принадлежать активному пользователю с ролью Operator.");
        if (owner.DefaultWarehouseId is null)
            return OperationError.Conflict("Владельцу бейджа не назначен склад по умолчанию.");
        if (owner.DefaultWarehouseId != warehouse.Id || owner.Warehouse is not { IsAvailable: true, Type: WarehouseType.Store })
            return OperationError.Conflict("Склад по умолчанию владельца бейджа не совпадает со складом сессии.");

        return warehouse;
    }

    private static WarehouseQueueWarehouse MapWarehouse(Warehouse warehouse) =>
        new(warehouse.Id, warehouse.Name,
            warehouse.Type == WarehouseType.Store ? WarehouseQueueMode.Store : WarehouseQueueMode.Monitor);
}
