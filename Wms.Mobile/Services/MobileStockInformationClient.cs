using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileStockInformationClient
{
    private readonly MobileApiTransport _transport;

    internal MobileStockInformationClient(MobileApiTransport transport) => _transport = transport;

    public async Task<MobileStockInformationResponse> ReadAsync(Guid warehouseId, string barcode, CancellationToken ct)
    {
        using var response = await _transport.PostAsync(MobileApiRoutes.StockInformation,
            new MobileStockInformationRequest(warehouseId, barcode), ct);
        return await MobileApiTransport.ReadCommandResponseAsync<MobileStockInformationResponse>(response,
            "Сервер вернул некорректные сведения об остатках.", ct);
    }
}
