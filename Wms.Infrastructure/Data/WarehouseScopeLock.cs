using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

internal static class WarehouseScopeLock
{
    internal static async Task<bool> AcquireApplicationAsync(ApplicationDbContext db, string resource, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Блокировка требует транзакцию команды.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resourceName,
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 10000;
            SELECT @result;
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resourceName";
        parameter.Value = resource;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) >= 0;
    }

    internal static async Task<OperationResult> AcquireSkusAsync(CommandExecutionStore.Session session,
        Guid warehouseId, IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        await session.BeginSerializableAsync(ct);
        var keys = skuIds.Distinct().Order().Select(sku => (warehouseId, sku)).ToArray();
        var newKeys = keys.Where(x => !session.LockedStockPairs.Contains(x)).ToArray();
        if (newKeys.Length > 0 && (session.LockedStockPairs.Count > 0
            || session.StockScopeLocked || session.LockedPickingAssemblies.Count > 0))
            return OperationError.Conflict("Состав SKU складской операции изменился. Повторите операцию.");
        foreach (var key in newKeys)
        {
            if (!await AcquireApplicationAsync(session.Db, $"warehouse-stock:{key.warehouseId:N}:{key.sku:N}", ct))
                return OperationError.Conflict("Запасы этого SKU изменяются. Повторите операцию.");
            session.LockedStockPairs.Add(key);
        }
        return OperationResult.Success();
    }

    internal static async Task<OperationResult<IReadOnlyDictionary<Guid, StorageLocation>>> AcquireAsync(
        CommandExecutionStore.Session session, IDbContextFactory<ApplicationDbContext> contextFactory,
        Guid warehouseId, IReadOnlyCollection<Guid> skuIds, IReadOnlyCollection<Guid> additionalLocationIds,
        IReadOnlyCollection<Guid> additionalAssemblyIds, CancellationToken ct)
    {
        var pairs = await AcquireSkusAsync(session, warehouseId, skuIds, ct);
        if (!pairs.IsSuccess) return pairs.Error!;

        if (!session.StockScopeLocked)
        {
            // Discover the scope without retaining read locks ahead of the ordered write anchors.
            await using var discovery = await contextFactory.CreateDbContextAsync(ct);
            var locationIds = (await ReadLocationIdsAsync(discovery, warehouseId, skuIds, ct))
                .Concat(additionalLocationIds).Distinct().ToArray();
            var owners = (await ReadAssemblyIdsAsync(discovery, warehouseId, skuIds, ct))
                .Concat(additionalAssemblyIds).Distinct().ToArray();
            var locations = await InventoryLocationLock.AcquireAsync(session.Db, locationIds, ct);
            foreach (var (id, location) in locations)
                session.LockedStockLocations.Add(id, location);
            await LockAssembliesAsync(session, owners, ct);
            session.StockScopeLocked = true;
        }

        var actualLocationIds = (await ReadLocationIdsAsync(session.Db, warehouseId, skuIds, ct))
            .Concat(additionalLocationIds).Distinct().ToArray();
        if (actualLocationIds.Any(id => !session.LockedStockLocations.ContainsKey(id)))
            return OperationError.Conflict("Состав ячеек с товаром изменился. Повторите операцию.");

        var actualOwners = (await ReadAssemblyIdsAsync(session.Db, warehouseId, skuIds, ct))
            .Concat(additionalAssemblyIds);
        if (actualOwners.Any(id => !session.LockedPickingAssemblies.Contains(id)))
            return OperationError.Conflict("Состав сборок с потребностью изменился. Повторите операцию.");

        return OperationResult<IReadOnlyDictionary<Guid, StorageLocation>>.Success(
            session.LockedStockLocations);
    }

    internal static async Task LockAssembliesAsync(CommandExecutionStore.Session session,
        IEnumerable<Guid> assemblyIds, CancellationToken ct)
    {
        await session.BeginSerializableAsync(ct);
        var newIds = assemblyIds.Distinct().Order().Where(id => !session.LockedPickingAssemblies.Contains(id)).ToArray();
        if (newIds.Length > 0 && session.LockedPickingAssemblies.Count > 0)
            throw new CommandCommitConflictException("Состав сборок складской операции изменился. Повторите операцию.",
                new InvalidOperationException("Область блокировок сборок изменилась."));
        foreach (var id in newIds)
        {
            await session.Db.PickingAssemblies.FromSqlInterpolated(
                    $"SELECT * FROM [PickingAssemblies] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            session.LockedPickingAssemblies.Add(id);
        }
    }

    private static async Task<Guid[]> ReadLocationIdsAsync(ApplicationDbContext db, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        if (skuIds.Count == 0) return [];
        return await db.InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && skuIds.Contains(x.StockKeepingUnitId) && x.Quantity > 0)
            .Select(x => x.StorageLocationId)
            .Union(db.PickingRouteReservations.AsNoTracking()
                .Where(x => x.WarehouseId == warehouseId && skuIds.Contains(x.StockKeepingUnitId))
                .Select(x => x.StorageLocationId))
            .Union(db.PickingReservations.AsNoTracking().Where(x => x.WarehouseId == warehouseId
                && skuIds.Contains(x.StockKeepingUnitId) && x.CompletedAtUtc == null)
                .Select(x => x.StorageLocationId))
            .Union(db.StockShortages.AsNoTracking().Where(x => x.WarehouseId == warehouseId
                && skuIds.Contains(x.StockKeepingUnitId) && x.ResolvedAtUtc == null)
                .Select(x => x.StorageLocationId))
            .ToArrayAsync(ct);
    }

    private static async Task<Guid[]> ReadAssemblyIdsAsync(ApplicationDbContext db, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct)
    {
        if (skuIds.Count == 0) return [];
        return await db.PickingAssemblies.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId
                && (x.Status == PickingAssemblyStatus.InProgress || x.Status == PickingAssemblyStatus.CancellationPending)
                && x.PlanLines.Any(p => skuIds.Contains(p.StockKeepingUnitId)))
            .Select(x => x.Id)
            .Union(db.PickingRouteReservations.AsNoTracking()
                .Where(x => x.WarehouseId == warehouseId && skuIds.Contains(x.StockKeepingUnitId))
                .Select(x => x.PickingAssemblyId))
            .ToArrayAsync(ct);
    }
}
