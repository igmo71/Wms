using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.Commands;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Tests.Infrastructure;

internal static class TestSupport
{
    private static long _receivingOrderNumberSequence;
    private static long _pickingAssemblyNumberSequence;

    public static CommandContext Command(string user = "test-user") => new(Guid.NewGuid(), user);

    public static T Value<T>(OperationResult<T> result)
    {
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    public static void Success(OperationResult result) => Assert.True(result.IsSuccess, result.Error?.Message);

    public static void AssignTestReceivingOrderNumber(ReceivingOrder order) =>
        Success(order.AssignNumber(new DateTime(2099, 1, 1)
            .AddSeconds(Interlocked.Increment(ref _receivingOrderNumberSequence))
            .ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture)));

    public static PickingAssembly PickingAssembly(Guid warehouseId, string userId = "test-user")
    {
        var assembly = Value(Wms.Domain.PickingAssembly.CreateNew(
            warehouseId, userId, DateTimeOffset.UtcNow));
        Success(assembly.AssignNumber(new DateTime(2098, 1, 1)
            .AddSeconds(Interlocked.Increment(ref _pickingAssemblyNumberSequence))
            .ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture)));
        return assembly;
    }

    public static void Error(OperationResult result, OperationErrorType type) => Assert.Equal(type, result.Error?.Type);

    public static Warehouse AddressedWarehouse(Guid id, string name)
    {
        var warehouse = new Warehouse { Id = id, Name = name };
        Success(warehouse.ConfigureOperations(true, WarehouseType.Addressed));
        return warehouse;
    }

    public static Zone Zone(Guid warehouseId, string code, ZoneType type) =>
        Value(Wms.Domain.Zone.Create(Guid.NewGuid(), warehouseId, code, code, type));

    public static StorageLocation Location(Guid warehouseId, Zone zone, int number,
        bool allowsMultipleSkus = false) =>
        Value(StorageLocation.Create(
            Guid.NewGuid(), warehouseId, zone.Id, null, $"{zone.Code}{number}",
            Value(StorageLocationDetails.Create("Test location", false,
                LocationDimensions.Empty, LocationCoordinates.Empty, null, allowsMultipleSkus))));

    public static InventoryBalance Balance(Guid warehouseId, Guid locationId, Guid skuId, decimal quantity) =>
        Value(InventoryBalance.Create(Guid.NewGuid(), warehouseId, locationId, skuId, quantity, DateTimeOffset.UtcNow));
}

internal sealed class PickingReads(Func<CancellationToken, Task>? afterHeader = null) : DbCommandInterceptor
{
    public List<string> Commands { get; } = [];

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command.CommandText);
        if (Commands.Count == 2 && afterHeader is not null)
            await afterHeader(cancellationToken);
        return result;
    }
}

internal sealed class ReceiptSaveBarrier : SaveChangesInterceptor
{
    private int _arrivals;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries<CommandReceipt>().Any(x => x.State == EntityState.Added))
        {
            if (Interlocked.Increment(ref _arrivals) == 2)
                _ready.TrySetResult();
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
        return result;
    }
}
