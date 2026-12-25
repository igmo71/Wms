using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Data.Configurations;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed record StockInformation(
    StockInformationResult? Cell, StockInformationResult? Sku, bool SkuBarcodeAmbiguous);

public sealed record StockInformationResult(
    string Code, string Name, string? Unit, IReadOnlyList<StockInformationRow> Rows);

public sealed record StockInformationRow(Guid Id, string Code, string Name, string? Unit, decimal Quantity);

public sealed class StockInformationQueryService(IDbContextFactory<ApplicationDbContext> contextFactory)
{
    public async Task<OperationResult<StockInformation>> ReadAsync(
        Guid warehouseId, string? barcode, CancellationToken ct)
    {
        var value = barcode?.Trim();
        if (warehouseId == Guid.Empty || string.IsNullOrEmpty(value))
            return OperationError.Invalid("Выберите склад и отсканируйте штрихкод.");

        var address = StorageLocationAddress.Normalize(value);
        var canBeSkuBarcode = value.Length <= DefaultConfiguration.Code;
        if (!address.IsSuccess && !canBeSkuBarcode)
            return OperationError.Invalid("Штрихкод не распознан.");

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        if (!await db.Warehouses.AnyAsync(x => x.Id == warehouseId && x.IsActive && !x.DeletionMark && x.Type == WarehouseType.Addressed, ct))
            return OperationError.NotFound("Склад недоступен. Выберите другой склад.");

        var locations = db.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId
            && !x.DeletionMark && !x.IsFolder && x.Zone != null && !x.Zone.DeletionMark
            && x.Zone.WarehouseId == warehouseId);
        var location = address.IsSuccess
            ? await locations.Where(x => x.Code == address.Value)
                .Select(x => new { x.Id, x.Code, x.Name }).SingleOrDefaultAsync(ct)
            : null;

        var skuMatches = await db.SkuBarcodes.AsNoTracking().Where(x => canBeSkuBarcode && x.Value == value)
            .Select(x => new
            {
                Id = x.SkuId,
                Code = x.Sku!.Code ?? string.Empty,
                Name = x.Sku.Name ?? string.Empty,
                Unit = x.Sku.BaseUnitOfMeasure == null ? null : x.Sku.BaseUnitOfMeasure.Name
            }).Take(2).ToArrayAsync(ct);

        if (location is null && skuMatches.Length == 0)
            return OperationError.NotFound("Ячейка на выбранном складе и SKU с этим штрихкодом не найдены.");
        if (location is null && skuMatches.Length > 1)
            return OperationError.Conflict("Штрихкод соответствует нескольким SKU.");

        var balances = db.InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.Quantity != 0);

        StockInformationResult? cellResult = null;
        if (location is not null)
        {
            var rows = await balances.Where(x => x.StorageLocationId == location.Id)
                .GroupBy(x => new
                {
                    x.StockKeepingUnitId,
                    Code = x.StockKeepingUnit!.Code ?? string.Empty,
                    Name = x.StockKeepingUnit.Name ?? string.Empty,
                    Unit = x.StockKeepingUnit.BaseUnitOfMeasure == null ? null : x.StockKeepingUnit.BaseUnitOfMeasure.Name
                })
                .OrderBy(x => x.Key.Name).ThenBy(x => x.Key.Code).ThenBy(x => x.Key.StockKeepingUnitId)
                .Select(x => new StockInformationRow(x.Key.StockKeepingUnitId, x.Key.Code, x.Key.Name,
                    x.Key.Unit, x.Sum(row => row.Quantity)))
                .ToArrayAsync(ct);
            cellResult = new StockInformationResult(StorageLocationAddress.Format(location.Code), location.Name, null, rows);
        }

        StockInformationResult? skuResult = null;
        if (skuMatches.Length == 1)
        {
            var sku = skuMatches[0];
            var rows = await (from balance in balances
                              join cell in locations on balance.StorageLocationId equals cell.Id
                              where balance.StockKeepingUnitId == sku.Id
                              group balance by new { cell.Id, cell.Code, cell.Name } into stock
                              orderby stock.Key.Code
                              select new StockInformationRow(stock.Key.Id, stock.Key.Code,
                                  stock.Key.Name, null,
                                  stock.Sum(x => x.Quantity))).ToArrayAsync(ct);
            skuResult = new StockInformationResult(sku.Code, sku.Name, sku.Unit,
                rows.Select(row => row with { Code = StorageLocationAddress.Format(row.Code) }).ToArray());
        }

        return new StockInformation(cellResult, skuResult, skuMatches.Length > 1);
    }
}
