using System.Diagnostics;
using Wms.Common;

namespace Wms.Application.Catalogs;

public interface ICatalogSource<T> where T : class
{
    Task<OperationResult<T>> ReadAsync(string refKey, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<T>>> ReadListAsync(CancellationToken ct);
}

public interface ICatalogStore<T> where T : class
{
    Task<OperationResult> SaveAsync(IReadOnlyCollection<T> items, CancellationToken ct);
}

public sealed class ImportCatalog<T>(ICatalogSource<T> source, ICatalogStore<T> store) where T : class
{
    public async Task<OperationResult> ImportAsync(string refKey, CancellationToken ct = default)
    {
        var result = await source.ReadAsync(refKey, ct);
        return result.IsSuccess ? await store.SaveAsync([result.Value!], ct) : result;
    }

    public async Task<OperationResult> ImportListAsync(CancellationToken ct = default) =>
        await ImportListAndGetAsync(ct);

    internal async Task<OperationResult<IReadOnlyList<T>>> ImportListAndGetAsync(CancellationToken ct)
    {
        using var activity = CatalogImportTracing.Source.StartActivity($"Import {typeof(T).Name} catalog");
        var sourceResult = await source.ReadListAsync(ct);
        if (!sourceResult.IsSuccess)
            return sourceResult;

        var saved = await store.SaveAsync(sourceResult.Value!, ct);
        return saved.IsSuccess ? sourceResult : saved.Error!;
    }
}

internal static class CatalogImportTracing
{
    internal static readonly ActivitySource Source = new("Wms.Application.Catalogs");
}
