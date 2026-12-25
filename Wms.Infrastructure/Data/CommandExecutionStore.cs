using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Wms.Application.CommandExecution;
using Wms.Application.WarehouseEvents;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Infrastructure.Data;

namespace Wms.Data;

public sealed class CommandExecutionStore(IDbContextFactory<ApplicationDbContext> dbContextFactory)
    : ICommandExecutionStore
{
    public async Task<CommandReceiptSnapshot?> FindReceiptAsync(
        string userId, string commandType, Guid requestId, CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        return await db.CommandReceipts.AsNoTracking()
            .Where(x => x.UserId == userId && x.CommandType == commandType && x.RequestId == requestId)
            .Select(x => new CommandReceiptSnapshot(
                x.UserId, x.CommandType, x.RequestId, x.RequestHash, x.ResultResourceId))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<ICommandExecutionSession> OpenSessionAsync(CancellationToken ct) =>
        new Session(await dbContextFactory.CreateDbContextAsync(ct));

    public bool IsConcurrencyConflict(Exception exception) => Session.IsKnownConflict(exception);

    internal sealed class Session(ApplicationDbContext db) : ICommandExecutionSession
    {
        private readonly Dictionary<WarehouseEventScope, RegisteredWarehouseEvent> _warehouseEvents = [];
        private readonly HashSet<(Guid WarehouseId, Guid SkuId)> _warehouseStockChanges = [];
        private readonly HashSet<(Guid LocationId, Guid? ExcludingSkuId)> _warehouseLocationChanges = [];

        internal ApplicationDbContext Db => db;
        internal ReceivingWorkStore.SourceGuard? ReceivingSources { get; set; }
        internal HashSet<(Guid WarehouseId, Guid SkuId)> LockedStockPairs { get; } = [];
        internal Dictionary<Guid, StorageLocation> LockedStockLocations { get; } = [];
        internal HashSet<Guid> LockedPickingAssemblies { get; } = [];
        internal bool StockScopeLocked { get; set; }

        // Coverage of complete reads only. Quantities and active owners come from the current EF state.
        internal HashSet<(Guid WarehouseId, Guid SkuId)> LoadedStock { get; } = [];
        internal HashSet<(Guid WarehouseId, Guid SkuId)> LoadedDemand { get; } = [];
        internal HashSet<Guid> LoadedBalanceLocations { get; } = [];
        internal HashSet<(Guid AssemblyId, Guid SkuId)> LoadedPickingEntries { get; } = [];
        internal Dictionary<Guid, ShippingOrderQueue> DemandPriorities { get; } = [];

        internal async Task BeginSerializableAsync(CancellationToken ct)
        {
            if (db.Database.CurrentTransaction is null)
                await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        }

        public void Stage<TEntity>(TEntity entity) where TEntity : class => db.Add(entity);

        public void RegisterWarehouseEvent(WarehouseEventFact fact) =>
            _warehouseEvents[fact.Scope] = new RegisteredWarehouseEvent(fact);

        public void RegisterWarehouseStockChange(Guid warehouseId, Guid skuId) =>
            _warehouseStockChanges.Add((warehouseId, skuId));

        public void RegisterWarehouseLocationChange(Guid locationId, Guid? excludingSkuId = null) =>
            _warehouseLocationChanges.Add((locationId, excludingSkuId));

        public void CompleteWarehouseEventProcessing(WarehouseEventScope scope, string handlerKey, DateTimeOffset now)
        {
            if (!_warehouseEvents.TryGetValue(scope, out var registered))
                throw new InvalidOperationException("Складское событие не было зарегистрировано в команде.");

            registered.Completed[handlerKey] = now;
        }

        public async Task CommitAsync(
            CommandReceiptSnapshot receipt,
            IReadOnlyCollection<WarehouseAuditEvent> auditEvents,
            CancellationToken ct)
        {
            if (_warehouseLocationChanges.Count > 0)
            {
                var locationIds = _warehouseLocationChanges.Select(x => x.LocationId).Distinct().ToArray();
                var affected = await StockAvailabilityStore.ReadAffectedLocationSkusAsync(db, locationIds, ct);
                var changesByLocation = _warehouseLocationChanges.ToLookup(x => x.LocationId);
                _warehouseStockChanges.UnionWith(affected.Where(x =>
                        changesByLocation[x.LocationId].Any(change => change.ExcludingSkuId != x.SkuId))
                    .Select(x => (x.WarehouseId, x.SkuId)));
            }
            if (_warehouseStockChanges.Count > 0)
            {
                var now = auditEvents.First().OccurredAtUtc;
                foreach (var pair in _warehouseStockChanges)
                {
                    var scope = new WarehouseEventScope(receipt.CommandType, pair.WarehouseId, pair.SkuId);
                    // A synchronous reconciliation may already have completed this command's fact.
                    _warehouseEvents.TryAdd(scope, new RegisteredWarehouseEvent(
                        new WarehouseEventFact(scope, receipt.ResultResourceId, now)));
                }
            }
            foreach (var registered in _warehouseEvents.Values)
            {
                var entry = WarehouseEventPublisher.Create(registered.Fact, receipt.CommandType,
                    receipt.UserId, receipt.RequestId);
                foreach (var (handlerKey, completedAt) in registered.Completed)
                    entry.Processings.Single(x => x.HandlerKey == handlerKey).Complete(completedAt);
                db.WarehouseEvents.Add(entry);
            }

            db.CommandReceipts.Add(new CommandReceipt
            {
                UserId = receipt.UserId,
                CommandType = receipt.CommandType,
                RequestId = receipt.RequestId,
                RequestHash = receipt.RequestHash,
                ResultResourceId = receipt.ResultResourceId,
                CompletedAtUtc = DateTimeOffset.UtcNow
            });
            db.WarehouseAuditEvents.AddRange(auditEvents);
            // SaveChanges uses one database transaction for the staged effect, audit and receipt.
            try
            {
                await GuardWarehouseModesAsync(ct);
                if (ReceivingSources is not null && db.Database.CurrentTransaction is null)
                    await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);
                if (ReceivingSources is not null)
                    await ReceivingSources.ValidateAsync(db, ct);
                if (db.Database.CurrentTransaction is { } transaction)
                    await transaction.CommitAsync(ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (db.Database.CurrentTransaction is { } transaction)
                    await transaction.RollbackAsync(ct);
                if (IsKnownConflict(exception))
                    throw new CommandCommitConflictException(
                        "Складское состояние изменилось. Обновите данные и повторите операцию.", exception);
                throw;
            }
        }

        private async Task GuardWarehouseModesAsync(CancellationToken ct)
        {
            // Validate actual owners in the transaction that persists the operation and its receipt.
            var warehouses = new HashSet<(Guid Id, WarehouseType Type)>();
            foreach (var entry in db.ChangeTracker.Entries())
            {
                if (entry.State == EntityState.Unchanged) continue;
                if (entry.Entity is WarehouseQueueTransition transition)
                {
                    warehouses.Add((transition.WarehouseId, WarehouseType.Store));
                    continue;
                }

                Guid? id = entry.Entity switch
                {
                    InventoryMovement movement => movement.WarehouseId,
                    InventoryCount count => count.WarehouseId,
                    InventoryTransfer transfer => transfer.WarehouseId,
                    PickingAssembly assembly => assembly.WarehouseId,
                    PickingEntry pick => pick.WarehouseId,
                    ReceivingOrder order => order.WarehouseId,
                    StockShortage shortage => shortage.WarehouseId,
                    ReplenishmentTask task => task.WarehouseId,
                    WarehouseOpeningImport import => import.WarehouseId,
                    _ => null
                };
                if (id.HasValue) warehouses.Add((id.Value, WarehouseType.Addressed));
            }

            if (warehouses.Count == 0) return;
            if (db.Database.CurrentTransaction is null)
                await db.Database.BeginTransactionAsync(ct);
            foreach (var (id, type) in warehouses.OrderBy(x => x.Id))
            {
                if (!await db.Warehouses.FromSqlInterpolated(
                        $"SELECT * FROM [Warehouses] WITH (HOLDLOCK) WHERE [Id] = {id}")
                    .AnyAsync(x => x.IsActive && !x.DeletionMark && x.Type == type, ct))
                    throw new CommandCommitConflictException(
                        "Склад недоступен для этой операции. Обновите данные.",
                        new InvalidOperationException($"Warehouse {id} is not active in mode {type}."));
            }
        }

        public ValueTask DisposeAsync() => db.DisposeAsync();

        private sealed record RegisteredWarehouseEvent(WarehouseEventFact Fact)
        {
            public Dictionary<string, DateTimeOffset> Completed { get; } = new(StringComparer.Ordinal);
        }

        internal static bool IsKnownConflict(Exception exception)
        {
            for (Exception? current = exception; current is not null; current = current.InnerException)
            {
                if (current is DbUpdateConcurrencyException)
                    return true;
                if (current is SqlException { Number: 1205 })
                    return true;
                if (current is SqlException { Number: 2601 or 2627 } sql
                    && (sql.Message.Contains(DatabaseObjectNames.WarehouseOpeningImportsWarehouseIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.StorageLocationsWarehouseCodeIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ZonesWarehouseCodeIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.InventoryBalancesBusinessKeyIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.InventoryMovementsTransferLineIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.InventoryCountItemsGroupIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.InventoryMovementsOpeningBalanceLineIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.InventoryMovementsReversedMovementIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReceivingOrderItemsPrimaryKey,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReceivingCycleParticipantIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReceivingSourceActiveLinkIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.PickingAssemblyActiveSourceIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.StorageLocationLocksPrimaryKey,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.PickingReservationsPrimaryKey,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.PickingRouteReservationsGroupIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.StockShortagesActiveGroupIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReplenishmentOpenIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReplenishmentNumberIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.WarehouseEventFactIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.WarehouseEventProcessingPrimaryKey,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReplenishmentActiveSourceIndex,
                            StringComparison.Ordinal)
                        || sql.Message.Contains(DatabaseObjectNames.ReplenishmentTransferMovementIndex,
                            StringComparison.Ordinal)))
                    return true;
            }

            return false;
        }
    }
}
