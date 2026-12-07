using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.StockKeepingUnits;

public interface IStockKeepingUnitCatalogSource
{
    int BatchSize { get; }
    Task<OperationResult<int>> CountAsync(CancellationToken ct);
    Task<OperationResult<ImportedStockKeepingUnit>> ReadAsync(
        string refKey, IReadOnlyDictionary<Guid, UnitOfMeasure> units, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<ImportedStockKeepingUnit>>> ReadBatchAsync(
        int index, IReadOnlyDictionary<Guid, UnitOfMeasure> units, CancellationToken ct);
}

public sealed record ImportedStockKeepingUnit(StockKeepingUnit Item, bool InvalidWeight, bool InvalidVolume);

public sealed record StockKeepingUnitImportSummary(int InvalidWeightCount, int InvalidVolumeCount)
{
    public bool HasWarnings => InvalidWeightCount > 0 || InvalidVolumeCount > 0;
}

public sealed class ImportStockKeepingUnits(
    IStockKeepingUnitCatalogSource source,
    ImportCatalog<UnitOfMeasure> unitImport,
    ICatalogStore<StockKeepingUnit> store)
{
    public async Task<OperationResult> ImportAsync(string refKey, CancellationToken ct = default)
    {
        var units = await unitImport.ImportListAndGetAsync(ct);
        if (!units.IsSuccess)
            return units;

        var result = await source.ReadAsync(refKey, units.Value!.ToDictionary(unit => unit.Id), ct);
        return result.IsSuccess ? await store.SaveAsync([result.Value!.Item], ct) : result;
    }

    public async Task<OperationResult<StockKeepingUnitImportSummary>> ImportListAsync(CancellationToken ct = default)
    {
        using var activity = CatalogImportTracing.Source.StartActivity("Import StockKeepingUnit catalog");
        var units = await unitImport.ImportListAndGetAsync(ct);
        if (!units.IsSuccess)
            return units.Error!;

        var unitsById = units.Value!.ToDictionary(unit => unit.Id);
        var count = await source.CountAsync(ct);
        if (!count.IsSuccess)
            return count.Error!;

        var batches = await CatalogImportBatches.ProcessAsync(
            count.Value, source.BatchSize,
            (index, token) => ImportBatchAsync(index, unitsById, token),
            "Не удалось полностью обновить SKU.", ct);
        if (!batches.IsSuccess)
            return batches.Error!;

        return new StockKeepingUnitImportSummary(
            batches.Value!.Sum(batch => batch.InvalidWeightCount),
            batches.Value!.Sum(batch => batch.InvalidVolumeCount));
    }

    private async Task<OperationResult<StockKeepingUnitImportSummary>> ImportBatchAsync(
        int index, IReadOnlyDictionary<Guid, UnitOfMeasure> units, CancellationToken ct)
    {
        var result = await source.ReadBatchAsync(index, units, ct);
        if (!result.IsSuccess)
            return result.Error!;

        var items = result.Value!;
        var saved = await store.SaveAsync(items.Select(item => item.Item).ToArray(), ct);
        if (!saved.IsSuccess)
            return saved.Error!;

        return new StockKeepingUnitImportSummary(
            items.Count(item => item.InvalidWeight), items.Count(item => item.InvalidVolume));
    }
}
