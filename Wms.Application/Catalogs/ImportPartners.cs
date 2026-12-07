using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Catalogs;

public interface IPartnerCatalogSource
{
    int BatchSize { get; }
    Task<OperationResult<int>> CountAsync(CancellationToken ct);
    Task<OperationResult<Partner>> ReadAsync(string refKey, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<Partner>>> ReadBatchAsync(int index, CancellationToken ct);
}

public sealed class ImportPartners(IPartnerCatalogSource source, ICatalogStore<Partner> store)
{
    public async Task<OperationResult> ImportAsync(string refKey, CancellationToken ct = default)
    {
        var result = await source.ReadAsync(refKey, ct);
        return result.IsSuccess ? await store.SaveAsync([result.Value!], ct) : result;
    }

    public async Task<OperationResult> ImportListAsync(CancellationToken ct = default)
    {
        using var activity = CatalogImportTracing.Source.StartActivity("Import Partner catalog");
        var count = await source.CountAsync(ct);
        if (!count.IsSuccess)
            return count;

        return await CatalogImportBatches.ProcessAsync(
            count.Value, source.BatchSize, ImportBatchAsync, "Не удалось полностью обновить партнёров.", ct);
    }

    private async Task<OperationResult<int>> ImportBatchAsync(int index, CancellationToken ct)
    {
        var result = await source.ReadBatchAsync(index, ct);
        if (!result.IsSuccess)
            return result.Error!;

        var items = result.Value!;
        var saved = await store.SaveAsync(items, ct);
        return saved.IsSuccess ? items.Count : saved.Error!;
    }
}
