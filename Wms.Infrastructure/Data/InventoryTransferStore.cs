using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory.Transfers;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class InventoryTransferStore : IInventoryTransferStore
{
    public Task<bool> IsActiveWarehouseAsync(ICommandExecutionContext context, Guid warehouseId, CancellationToken ct) =>
        Db(context).Warehouses.AnyAsync(x => x.Id == warehouseId && !x.DeletionMark, ct);

    public Task<Warehouse?> LockActiveWarehouseAsync(
        ICommandExecutionContext context, Guid warehouseId, CancellationToken ct) =>
        LockRowAsync(context, db => db.Warehouses.FromSqlInterpolated(
            $"SELECT * FROM [Warehouses] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {warehouseId} AND [DeletionMark] = 0"), ct);

    public Task<InventoryTransfer?> LockTransferAsync(
        ICommandExecutionContext context, Guid transferId, CancellationToken ct) =>
        LockRowAsync(context, db => db.InventoryTransfers.FromSqlInterpolated(
            $"SELECT * FROM [InventoryTransfers] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {transferId}"), ct);

    public Task<Guid?> FindActiveTransitTransferIdAsync(ICommandExecutionContext context, Guid locationId, CancellationToken ct) =>
        Db(context).InventoryTransfers.AsNoTracking()
            .Where(x => x.TransitStorageLocationId == locationId
                && (x.Status == InventoryTransferStatus.Draft || x.Status == InventoryTransferStatus.InProgress))
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

    public Task<OperatorTransitLocation?> FindTransitAssignmentAsync(ICommandExecutionContext context, Guid warehouseId,
        string userId, CancellationToken ct) =>
        Db(context).OperatorTransitLocations.AsNoTracking().SingleOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.UserId == userId, ct);

    public Task<Zone?> FindTransitZoneAsync(ICommandExecutionContext context, Guid warehouseId, CancellationToken ct) =>
        Db(context).Zones.SingleOrDefaultAsync(x => x.WarehouseId == warehouseId && x.Type == ZoneType.Transit, ct);

    public Task<bool> HasTransitStockAsync(ICommandExecutionContext context, Guid warehouseId, Guid locationId,
        CancellationToken ct) => Db(context).InventoryBalances.AnyAsync(x => x.WarehouseId == warehouseId
            && x.StorageLocationId == locationId && x.Quantity != 0, ct);

    public Task<bool> IsActiveSkuAsync(ICommandExecutionContext context, Guid skuId, CancellationToken ct) =>
        Db(context).StockKeepingUnits.AnyAsync(x => x.Id == skuId && !x.DeletionMark, ct);

    public async Task<int> GetNextMovementLineAsync(ICommandExecutionContext context, Guid transferId, CancellationToken ct) =>
        (await Db(context).InventoryMovements
            .Where(x => x.RecorderType == RecorderType.InventoryTransfer && x.RecorderId == transferId)
            .MaxAsync(x => x.RecorderLineNumber, ct) ?? 0) + 1;

    public void RemoveDraft(ICommandExecutionContext context, InventoryTransfer transfer) =>
        Db(context).InventoryTransfers.Remove(transfer);

    private static async Task<TEntity?> LockRowAsync<TEntity>(ICommandExecutionContext context,
        Func<ApplicationDbContext, IQueryable<TEntity>> query, CancellationToken ct) where TEntity : class
    {
        var db = Db(context);
        try
        {
            if (db.Database.CurrentTransaction is null)
                await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            return await query(db).SingleOrDefaultAsync(ct);
        }
        catch (SqlException exception) when (exception.Number == 1205)
        {
            throw new CommandCommitConflictException("Состояние перемещения изменилось. Повторите операцию.", exception);
        }
    }

    private static ApplicationDbContext Db(ICommandExecutionContext context) =>
        context is CommandExecutionStore.Session session ? session.Db
            : throw new InvalidOperationException("Перемещение должно использовать сессию команды.");
}
