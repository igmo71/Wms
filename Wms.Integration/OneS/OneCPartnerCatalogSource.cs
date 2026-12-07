using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

internal sealed class OneCPartnerCatalogSource(OneCClient client) : IPartnerCatalogSource
{
    public int BatchSize => Catalog_Партнеры.BatchSize;

    public Task<OperationResult<int>> CountAsync(CancellationToken ct) =>
        client.CountAsync(Catalog_Партнеры.TotalUri,
            "1С вернула некорректный ответ: количество партнёров отсутствует.", ct);

    public Task<OperationResult<Partner>> ReadAsync(string refKey, CancellationToken ct) =>
        client.ReadOneAsync<Catalog_Партнеры, Partner>(
            Catalog_Партнеры.GetUri(refKey), item => item.ToDomain(),
            "1С вернула некорректный ответ: партнёр отсутствует.", ct);

    public Task<OperationResult<IReadOnlyList<Partner>>> ReadBatchAsync(int index, CancellationToken ct) =>
        client.ReadListAsync<Catalog_Партнеры, Partner>(
            Catalog_Партнеры.GetListUri(index), item => item.ToDomain(),
            "1С вернула некорректный ответ: пакет партнёров отсутствует.", ct);
}
