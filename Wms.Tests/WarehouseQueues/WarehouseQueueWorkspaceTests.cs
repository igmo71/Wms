using Wms.Application.Authorization;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;
using Xunit;

namespace Wms.Tests.WarehouseQueues;

public sealed class WarehouseQueueWorkspaceTests
{
    [Fact]
    public async Task Unassigned_operator_sees_only_available_warehouses_with_their_own_modes()
    {
        var shop = new Warehouse { Id = Guid.NewGuid(), Name = "Магазин" };
        var depot = new Warehouse { Id = Guid.NewGuid(), Name = "Склад" };
        var inactive = new Warehouse { Id = Guid.NewGuid() };
        var deleted = new Warehouse { Id = Guid.NewGuid(), DeletionMark = true };
        Assert.True(shop.ConfigureOperations(true, WarehouseType.Store).IsSuccess);
        Assert.True(depot.ConfigureOperations(true, WarehouseType.Addressed).IsSuccess);
        Assert.True(deleted.ConfigureOperations(true, WarehouseType.Store).IsSuccess);
        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(new OperatorPermission()),
            new WorkspaceStore(new WarehouseQueueUserWarehouse(null, null), [shop, depot, inactive, deleted]),
            TimeProvider.System);

        var result = await workspace.ResolveAsync("operator");

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Null(result.Value!.DefaultWarehouse);
        Assert.Equal(2, result.Value.Warehouses.Count);
        Assert.Equal(WarehouseQueueMode.Store, Assert.Single(result.Value.Warehouses, warehouse => warehouse.Id == shop.Id).Mode);
        Assert.Equal(WarehouseQueueMode.Monitor, Assert.Single(result.Value.Warehouses, warehouse => warehouse.Id == depot.Id).Mode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unavailable_assigned_warehouse_does_not_grant_an_overview(bool deleted)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), DeletionMark = deleted };
        Assert.True(warehouse.ConfigureOperations(deleted, WarehouseType.Store).IsSuccess);
        var assignment = new WarehouseQueueUserWarehouse(warehouse.Id, warehouse);

        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(new OperatorPermission()),
            new WorkspaceStore(assignment), TimeProvider.System);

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
