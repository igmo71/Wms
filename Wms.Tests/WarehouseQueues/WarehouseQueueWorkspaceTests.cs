using Wms.Application.Authorization;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Xunit;

namespace Wms.Tests.WarehouseQueues;

public sealed class WarehouseQueueWorkspaceTests
{
    [Fact]
    public async Task Unassigned_operator_gets_warehouse_overview_with_monitor_fallback()
    {
        var shop = new Warehouse { Id = Guid.NewGuid(), Name = "Магазин" };
        var depot = new Warehouse { Id = Guid.NewGuid(), Name = "Склад" };
        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(new OperatorPermission()),
            new WorkspaceStore(new WarehouseQueueUserWarehouse(null, null), [shop, depot]),
            new Dictionary<Guid, WarehouseQueueMode> { [shop.Id] = WarehouseQueueMode.Store }, TimeProvider.System);

        var result = await workspace.ResolveAsync("operator");

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Null(result.Value!.DefaultWarehouse);
        Assert.Equal(WarehouseQueueMode.Store, Assert.Single(result.Value.Warehouses, warehouse => warehouse.Id == shop.Id).Mode);
        Assert.Equal(WarehouseQueueMode.Monitor, Assert.Single(result.Value.Warehouses, warehouse => warehouse.Id == depot.Id).Mode);
    }

    [Fact]
    public async Task Deleted_assigned_warehouse_does_not_grant_an_overview()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), DeletionMark = true };
        var assignment = new WarehouseQueueUserWarehouse(warehouse.Id, warehouse);

        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(new OperatorPermission()),
            new WorkspaceStore(assignment), new Dictionary<Guid, WarehouseQueueMode>(), TimeProvider.System);

        var result = await workspace.ResolveAsync("operator");

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorType.Conflict, result.Error?.Type);
    }

    private sealed class WorkspaceStore(WarehouseQueueUserWarehouse assignment, IReadOnlyList<Warehouse>? warehouses = null)
        : IWarehouseQueueWorkspaceStore
    {
        public Task<WarehouseQueueUserWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct) =>
            Task.FromResult<WarehouseQueueUserWarehouse?>(assignment);

        public Task<IReadOnlyList<Warehouse>> ReadActiveWarehousesAsync(CancellationToken ct) =>
            Task.FromResult(warehouses ?? throw new InvalidOperationException("The assigned warehouse must constrain access."));
    }

    private sealed class OperatorPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(true);
    }
}
