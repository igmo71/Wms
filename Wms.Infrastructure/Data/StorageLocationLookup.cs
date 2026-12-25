using Microsoft.EntityFrameworkCore;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class StorageLocationLookup(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<IReadOnlyList<StorageLocation>> FindAvailableReceivingAsync(
        Guid warehouseId,
        string? search,
        CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        var locations = db.StorageLocations.AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.Zone)
            .Where(x => x.WarehouseId == warehouseId
                && !x.DeletionMark && !x.IsFolder && x.ActiveLock == null
                && x.Warehouse != null && x.Warehouse.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed
                && x.Zone != null && !x.Zone.DeletionMark
                && x.Zone.Type == ZoneType.Receiving);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalizedCode = StorageLocationAddress.Normalize(term);
            var codeTerm = normalizedCode.IsSuccess ? normalizedCode.Value! : term;
            locations = locations.Where(x => x.Code.Contains(codeTerm) || x.Name.Contains(term));
        }

        return await locations.OrderBy(x => x.Code).Take(51).ToListAsync(ct);
    }

    public async Task<OperationResult<StorageLocation>> ResolveBarcodeAsync(
        string? barcode,
        Guid? expectedWarehouseId,
        ZoneType? expectedZoneType,
        CancellationToken ct = default)
    {
        OperationResult<string> address = StorageLocationAddress.Normalize(barcode);
        if (!address.IsSuccess)
            return OperationError.Invalid("Штрихкод ячейки не распознан.");

        var code = address.Value!;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        var addressed = dbContext.Warehouses.Addressed();
        var locations = await dbContext.StorageLocations
            .AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.Zone)
            .Include(x => x.ActiveLock)
            .Where(x => x.Code == code
                && addressed.Any(w => w.Id == x.WarehouseId)
                && (expectedWarehouseId == null || x.WarehouseId == expectedWarehouseId))
            .Take(2)
            .ToListAsync(ct);

        if (locations.Count > 1)
            return OperationError.Conflict("Этот адрес есть на нескольких складах. Выберите склад.");

        var location = locations.SingleOrDefault();

        if (location is null)
        {
            return OperationError.NotFound("Ячейка не найдена.");
        }

        if (location.DeletionMark
            || location.Warehouse is null
            || !location.Warehouse.IsAddressed
            || location.Zone is null
            || location.Zone.DeletionMark)
        {
            return OperationError.Invalid("Ячейка недоступна.");
        }

        if (location.IsFolder)
        {
            return OperationError.Invalid("Отсканированная позиция является группой, а не ячейкой.");
        }

        if (expectedWarehouseId is Guid warehouseId
            && location.WarehouseId != warehouseId)
        {
            return OperationError.Invalid("Ячейка принадлежит другому складу.");
        }

        if (expectedZoneType is ZoneType zoneType
            && location.Zone.Type != zoneType)
        {
            return OperationError.Invalid("Ячейка не подходит для текущей операции.");
        }

        if (location.ActiveLock is not null)
        {
            return StorageLocationAvailability.LockedConflict(location);
        }

        return location;
    }

    public async Task<ListResult<StorageLocation>> ListAsync(
        StorageLocationListQuery query,
        CancellationToken ct = default)
    {
        await using ApplicationDbContext dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        IQueryable<StorageLocation> locations = dbContext.StorageLocations
            .AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.Zone)
            .Include(x => x.ActiveLock);

        if (query.ExcludeDeleted)
        {
            locations = locations.Where(x => !x.DeletionMark);
        }

        if (query.ExcludeFolders)
        {
            locations = locations.Where(x => !x.IsFolder);
        }

        if (query.ExcludeLocked)
        {
            locations = locations.Where(x => x.ActiveLock == null);
        }

        if (query.WarehouseId is Guid warehouseId)
        {
            locations = locations.Where(x => x.WarehouseId == warehouseId);
        }

        if (query.ZoneId is Guid zoneId)
        {
            locations = locations.Where(x => x.ZoneId == zoneId);
        }

        if (query.ZoneType is ZoneType zoneType)
        {
            locations = locations.Where(x => x.Zone!.Type == zoneType);
        }

        if (query.PhysicalTransferCells)
            locations = locations.Where(x => !x.IsFolder && !x.DeletionMark && x.Warehouse!.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed
                && x.Zone != null && !x.Zone.DeletionMark && x.Zone.WarehouseId == x.WarehouseId
                && (x.Zone.Type == ZoneType.Storage || x.Zone.Type == ZoneType.Reserve));

        if (!string.IsNullOrWhiteSpace(query.SearchString))
        {
            locations = locations.Where(x => x.Name!.Contains(query.SearchString)
                || x.Code!.Contains(query.SearchString));
        }

        var totalItems = await locations.CountAsync(ct);
        locations = query.SortBy switch
        {
            "Name" => query.SortDescending
                ? locations.OrderByDescending(x => x.Name)
                : locations.OrderBy(x => x.Name),
            "Code" => query.SortDescending
                ? locations.OrderByDescending(x => x.Code)
                : locations.OrderBy(x => x.Code),
            _ => locations.OrderBy(x => x.Code)
        };

        return new ListResult<StorageLocation>
        {
            Items = await locations.Skip(query.Skip).Take(query.Take).ToListAsync(ct),
            TotalItems = totalItems
        };
    }
}
