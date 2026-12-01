using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain;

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
    IReadOnlyDictionary<Guid, WarehouseQueueMode> modes,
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
            var overview = warehouses.Select(item => new WarehouseQueueWarehouse(
                item.Id, item.Name, ReadMode(item.Id) ?? WarehouseQueueMode.Monitor)).ToArray();
            return new WarehouseQueueWorkspaceInfo(null, overview);
        }

        if (userWarehouse.Warehouse is not { DeletionMark: false } warehouse)
            return OperationError.Conflict("Склад по умолчанию недоступен. Проверьте назначение склада в настройках пользователя.");

        if (ReadMode(warehouse.Id) is not { } mode)
            return OperationError.Conflict("Для вашего склада по умолчанию не настроены складские очереди.");

        var assigned = new WarehouseQueueWarehouse(warehouse.Id, warehouse.Name, mode);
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
        if (owner.DefaultWarehouseId != warehouse.Id || owner.Warehouse is not { DeletionMark: false })
            return OperationError.Conflict("Склад по умолчанию владельца бейджа не совпадает со складом сессии.");

        return warehouse;
    }

    private WarehouseQueueMode? ReadMode(Guid warehouseId) =>
        modes.TryGetValue(warehouseId, out var mode) && mode is (WarehouseQueueMode.Store or WarehouseQueueMode.Monitor)
            ? mode : null;
}
