using Wms.Application.Catalogs;
using Wms.Common;

namespace Wms.Integration.OneS;

internal sealed class OneCCatalogSource<TModel, TItem>(
    OneCClient client,
    Func<string, string> itemUri,
    string listUri,
    Func<TModel, TItem> map,
    string missingItemMessage,
    string missingListMessage) : ICatalogSource<TItem> where TItem : class
{
    public Task<OperationResult<TItem>> ReadAsync(string refKey, CancellationToken ct) =>
        client.ReadOneAsync(itemUri(refKey), map, missingItemMessage, ct);

    public Task<OperationResult<IReadOnlyList<TItem>>> ReadListAsync(CancellationToken ct) =>
        client.ReadListAsync(listUri, map, missingListMessage, ct);
}
