using Wms.Application.SkuBarcodes;
using Wms.Common;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

public sealed class ImportOneCSkuBarcodes
{
    private readonly OneCClient client;
    private readonly SynchronizeSkuBarcodes synchronize;

    internal ImportOneCSkuBarcodes(OneCClient client, SynchronizeSkuBarcodes synchronize)
    {
        this.client = client;
        this.synchronize = synchronize;
    }

    public Task<OperationResult<SkuBarcodeSynchronizationResult>> ImportAsync(string refKey, CancellationToken ct = default)
    {
        if (!Guid.TryParse(refKey, out var skuId))
            return Task.FromResult<OperationResult<SkuBarcodeSynchronizationResult>>(
                OperationError.Invalid("Некорректный идентификатор SKU в уведомлении 1С."));

        return synchronize.ExecuteAsync(skuId,
            token => ReadAsync(InformationRegister_ШтрихкодыНоменклатуры.GetUri(skuId.ToString("D")),
                "1С вернула некорректный ответ: штрихкоды SKU отсутствуют.", token), ct);
    }

    public Task<OperationResult<SkuBarcodeSynchronizationResult>> ImportListAsync(CancellationToken ct = default) =>
        synchronize.ExecuteAsync(null,
            token => ReadAsync(InformationRegister_ШтрихкодыНоменклатуры.GetListUri,
                "1С вернула некорректный ответ: список штрихкодов отсутствует.", token), ct);

    private Task<OperationResult<IReadOnlyList<SkuBarcodeSourceItem>>> ReadAsync(
        string uri, string missingMessage, CancellationToken ct) =>
        client.ReadListAsync<InformationRegister_ШтрихкодыНоменклатуры, SkuBarcodeSourceItem>(
            uri, item => new SkuBarcodeSourceItem(item.Номенклатура_Key, item.Штрихкод), missingMessage, ct);
}
