using System.Data;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Inventory.Transfers;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class InventoryTransferQueryStore(IDbContextFactory<ApplicationDbContext> factory)
    : IInventoryTransferQueryStore
{
    public async Task<ListResult<InventoryTransfer>> ListAsync(TransferInventoryListQuery request, TransferViewer viewer,
        CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var transfers = Visible(db, db.InventoryTransfers.AsNoTracking(), viewer).Include(x => x.Warehouse).AsQueryable();
        if (request.WarehouseId is Guid warehouseId)
            transfers = transfers.Where(x => x.WarehouseId == warehouseId);
        if (request.Status is InventoryTransferStatus status)
            transfers = transfers.Where(x => x.Status == status);
        if (request.ActiveOnly)
            transfers = transfers.Where(x => x.Status != InventoryTransferStatus.Completed);
        if (!string.IsNullOrWhiteSpace(request.OperatorSearch))
        {
            var search = request.OperatorSearch.Trim();
            transfers = transfers.Where(x => x.CreatedBy == search || db.Users.Any(user => user.Id == x.CreatedBy
                && (user.DisplayName.Contains(search) || user.UserName != null && user.UserName.Contains(search))));
        }
        if (request.DateFrom is DateTime from)
            transfers = transfers.Where(x => x.Date >= from.Date);
        if (request.DateTo is DateTime to)
            transfers = transfers.Where(x => x.Date <= to.Date);
        if (!string.IsNullOrWhiteSpace(request.SearchString))
        {
            var search = request.SearchString.Trim();
            transfers = transfers.Where(x => x.Number.Contains(search));
        }

        var total = await transfers.CountAsync(ct);
        var sorted = request.SortBy switch
        {
            "Number" => request.SortDescending
                ? transfers.OrderByDescending(x => x.Number) : transfers.OrderBy(x => x.Number),
            "Date" => request.SortDescending
                ? transfers.OrderByDescending(x => x.Date) : transfers.OrderBy(x => x.Date),
            "Warehouse" or "Warehouse.Name" => request.SortDescending
                ? transfers.OrderByDescending(x => x.Warehouse!.Name) : transfers.OrderBy(x => x.Warehouse!.Name),
            "Status" => request.SortDescending
                ? transfers.OrderByDescending(x => x.Status) : transfers.OrderBy(x => x.Status),
            "CreatedAtUtc" => request.SortDescending
                ? transfers.OrderByDescending(x => x.CreatedAtUtc) : transfers.OrderBy(x => x.CreatedAtUtc),
            "CompletedAtUtc" => request.SortDescending
                ? transfers.OrderByDescending(x => x.CompletedAtUtc) : transfers.OrderBy(x => x.CompletedAtUtc),
            _ => transfers.OrderByDescending(x => x.CreatedAtUtc)
        };

        return new ListResult<InventoryTransfer>
        {
            Items = await sorted.ThenBy(x => x.Id).Skip(Math.Max(request.Skip, 0))
                .Take(Math.Clamp(request.Take, 1, 200)).ToListAsync(ct),
            TotalItems = total
        };
    }

    public async Task<TransferInventoryDetails?> GetDetailsAsync(Guid transferId, TransferViewer viewer, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var transfer = await ReadLockedTransfer(db, transferId, viewer).Include(x => x.Warehouse)
            .Include(x => x.TransitStorageLocation).ThenInclude(x => x!.Zone).SingleOrDefaultAsync(ct);
        if (transfer is null)
            return null;

        var movements = await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.InventoryTransfer && x.RecorderId == transferId
                && x.PostedAtUtc != null)
            .Include(x => x.SourceStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.DestinationStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.StockKeepingUnit).ThenInclude(x => x!.BaseUnitOfMeasure)
            .OrderBy(x => x.RecorderLineNumber).ToListAsync(ct);
        IReadOnlyList<TransferStockGroup> transit = [];
        if (transfer.Status != InventoryTransferStatus.Completed && transfer.TransitStorageLocationId is Guid locationId)
        {
            var balances = await db.InventoryBalances.AsNoTracking().Where(x => x.WarehouseId == transfer.WarehouseId
                    && x.StorageLocationId == locationId && x.Quantity != 0)
                .Include(x => x.StockKeepingUnit).ThenInclude(x => x!.BaseUnitOfMeasure)
                .OrderBy(x => x.StockKeepingUnit!.Name).ThenBy(x => x.StockKeepingUnit!.Code)
                .ThenBy(x => x.ExpirationDate == null).ThenBy(x => x.ExpirationDate)
                .ToListAsync(ct);
            transit = balances.Select(x => new TransferStockGroup(x.StockKeepingUnit!, x.ExpirationDate, x.Quantity, false))
                .ToArray();
        }

        await transaction.CommitAsync(ct);
        var userIds = movements.Select(x => x.ConfirmedBy).Concat([transfer.CreatedBy, transfer.StartedBy, transfer.CompletedBy])
            .OfType<string>().Distinct().ToArray();
        var users = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.Id)).ToListAsync(ct);
        return new TransferInventoryDetails(transfer, movements, transit, users.ToDictionary(x => x.Id, x => x.GetDisplayName()));
    }

    public async Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetPhysicalSourceGroupsAsync(Guid transferId,
        Guid locationId, TransferViewer viewer, Guid? skuId, string? search, int limit, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var transfer = await Visible(db, db.InventoryTransfers.AsNoTracking(), viewer)
            .SingleOrDefaultAsync(x => x.Id == transferId, ct);
        if (transfer is null)
            return OperationError.NotFound("Перемещение не найдено.");
        if (transfer.Status == InventoryTransferStatus.Completed)
            return OperationError.Conflict("Завершённое перемещение нельзя изменить.");

        var warehouseId = transfer.WarehouseId;
        var isPhysicalSource = await db.StorageLocations.AnyAsync(x => x.Id == locationId
            && x.WarehouseId == warehouseId && !x.Warehouse!.DeletionMark && !x.IsFolder && !x.DeletionMark
            && x.Zone!.WarehouseId == warehouseId && !x.Zone.DeletionMark
            && (x.Zone.Type == ZoneType.Storage || x.Zone.Type == ZoneType.Reserve), ct);
        if (!isPhysicalSource)
            return OperationError.Invalid("Выберите действующую ячейку Комплектации или Хранения на складе перемещения.");

        return await GetAvailableGroupsAsync(db, warehouseId, locationId, skuId, search, limit, physical: true, ct);
    }

    public async Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetTransitSourceGroupsAsync(Guid transferId,
        TransferViewer viewer, Guid? skuId, string? search, int limit, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var transfer = await ReadLockedTransfer(db, transferId, viewer).SingleOrDefaultAsync(ct);
        if (transfer is null)
            return OperationError.NotFound("Перемещение не найдено.");
        if (transfer.Status == InventoryTransferStatus.Completed || transfer.TransitStorageLocationId is not Guid transitId)
            return OperationError.Conflict("Выберите открытое комплексное перемещение.");

        var groups = await GetAvailableGroupsAsync(db, transfer.WarehouseId, transitId, skuId, search, limit, physical: false, ct);
        await transaction.CommitAsync(ct);
        return groups;
    }

    private static IQueryable<InventoryTransfer> ReadLockedTransfer(ApplicationDbContext db, Guid transferId,
        TransferViewer viewer) => Visible(db, db.InventoryTransfers.FromSqlInterpolated(
            $"SELECT * FROM [InventoryTransfers] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {transferId}").AsNoTracking(), viewer);

    internal static IQueryable<InventoryTransfer> Visible(ApplicationDbContext db, IQueryable<InventoryTransfer> transfers,
        TransferViewer viewer) => viewer.CanReadOtherOperators ? transfers : transfers.Where(x =>
        x.TransitStorageLocationId == null || x.CreatedBy == viewer.UserId && db.OperatorTransitLocations.Any(assignment =>
            assignment.WarehouseId == x.WarehouseId && assignment.UserId == viewer.UserId
            && assignment.StorageLocationId == x.TransitStorageLocationId));

    private static async Task<TransferStockGroup[]> GetAvailableGroupsAsync(ApplicationDbContext db, Guid warehouseId,
        Guid locationId, Guid? skuId, string? search, int limit, bool physical, CancellationToken ct)
    {
        var term = search?.Trim() ?? string.Empty;
        var candidates = await db.StockKeepingUnits.AsNoTracking().Include(x => x.BaseUnitOfMeasure)
            .Where(sku => !sku.DeletionMark && (skuId == null || sku.Id == skuId)
                && db.InventoryBalances.Any(balance => balance.WarehouseId == warehouseId
                    && balance.StorageLocationId == locationId && balance.StockKeepingUnitId == sku.Id
                    && balance.Quantity > 0))
            .Select(sku => new
            {
                Sku = sku,
                IsExactMatch = term != "" && (sku.Code == term
                    || db.SkuBarcodes.Any(barcode => barcode.SkuId == sku.Id && barcode.Value == term))
            })
            .Where(x => term == "" || x.IsExactMatch || x.Sku.Name != null && x.Sku.Name.Contains(term)
                || x.Sku.Code != null && x.Sku.Code.Contains(term))
            .OrderByDescending(x => x.IsExactMatch).ThenBy(x => x.Sku.Name).ThenBy(x => x.Sku.Code)
            .ThenBy(x => x.Sku.Id).ToArrayAsync(ct);
        var stock = await StockAvailabilityStore.ReadSkusAsync(db, warehouseId, candidates.Select(x => x.Sku.Id).ToArray(),
            ct, locationId);
        var available = stock.Where(x => (!physical || x.IsActivePickingLocation) && x.AvailableQuantity > 0)
            .ToLookup(x => x.Group.StockKeepingUnitId);

        return candidates.Where(x => available.Contains(x.Sku.Id)).Take(Math.Clamp(limit, 1, 200))
            .SelectMany(x => available[x.Sku.Id].OrderBy(g => g.Group.ExpirationDate is null)
                .ThenBy(g => g.Group.ExpirationDate)
                .Select(g => new TransferStockGroup(x.Sku, g.Group.ExpirationDate, g.AvailableQuantity, x.IsExactMatch)))
            .ToArray();
    }
}
