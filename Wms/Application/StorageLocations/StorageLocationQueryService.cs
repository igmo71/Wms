using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.StorageLocations;

public class StorageLocationQueryService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<OperationResult<IReadOnlyList<string>>> GetForPrintAsync(
        Guid id,
        bool batch,
        CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        var selected = await db.StorageLocations.AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.Zone)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (selected is null)
            return OperationError.NotFound("Складская позиция не найдена.");
        if (selected.DeletionMark || selected.Warehouse?.DeletionMark != false || selected.Zone?.Type == ZoneType.Transit)
            return OperationError.Invalid("Складская позиция недоступна для печати.");

        if (!batch)
        {
            if (selected.IsFolder || selected.Zone?.DeletionMark != false)
                return OperationError.Invalid("Выберите активную ячейку.");
            return OperationResult<IReadOnlyList<string>>.Success(new[] { selected.Code });
        }

        if (!selected.IsFolder)
            return OperationError.Invalid("Для печати набора выберите папку.");
        var codes = await db.StorageLocations.AsNoTracking()
            .Where(x => x.ParentId == id && !x.DeletionMark && !x.IsFolder
                && x.Zone != null && !x.Zone.DeletionMark && x.Zone.Type != ZoneType.Transit)
            .OrderBy(x => x.Code)
            .Select(x => x.Code)
            .ToListAsync(ct);
        if (codes.Count == 0)
            return OperationError.Invalid("В папке нет активных ячеек для печати.");
        if (codes.Count > 120)
            return OperationError.Invalid("Для печати выберите папку не более чем со 120 ячейками.");
        return OperationResult<IReadOnlyList<string>>.Success(codes);
    }

    public async Task<IReadOnlyList<StorageLocation>> GetTreeAsync(
        Guid warehouseId,
        bool includeDeleted,
        CancellationToken ct = default)
    {
        await using ApplicationDbContext dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        IQueryable<StorageLocation> locations = dbContext.StorageLocations
            .AsNoTracking()
            .Include(x => x.Warehouse)
            .Include(x => x.Zone)
            .Include(x => x.ActiveLock)
            .Where(x => x.WarehouseId == warehouseId && (x.Zone == null || x.Zone.Type != ZoneType.Transit));

        if (!includeDeleted)
        {
            locations = locations.Where(x => !x.DeletionMark);
        }

        return await locations.OrderBy(x => x.Code).ToListAsync(ct);
    }
}
