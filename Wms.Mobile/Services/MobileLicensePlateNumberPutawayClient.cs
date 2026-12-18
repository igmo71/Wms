using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileLicensePlateNumberPutawayClient
{
    private readonly MobileApiTransport transport;
    internal MobileLicensePlateNumberPutawayClient(MobileApiTransport transport) => this.transport = transport;
    private static string Route => MobileApiRoutes.LicensePlateNumberPutaway;

    public Task<MobileReceivingPutawayResponse> ResolveAsync(string code,
        CancellationToken ct = default) =>
        GetAsync(
            $"{Route}/resolve?code={Uri.EscapeDataString(code.Trim())}", ct);

    public Task<MobileReceivingPutawayResponse> GetAsync(Guid lpnId,
        CancellationToken ct = default) =>
        GetAsync($"{Route}/{lpnId:D}", ct);

    public async Task<MobileReceivingCommandIdResponse> PutawayAsync(
        Guid lpnId, Guid itemId, decimal quantity, Guid locationId,
        Guid requestId, CancellationToken ct = default)
    {
        using var response = await transport.PostAsync($"{Route}/{lpnId:D}/putaways",
            new MobileReceivingPutawayRequest(requestId, itemId, locationId, quantity), ct);
        return await MobileApiTransport.ReadCommandResponseAsync<MobileReceivingCommandIdResponse>(
            response, "Сервер вернул некорректный результат размещения.", ct);
    }

    private async Task<MobileReceivingPutawayResponse> GetAsync(string route, CancellationToken ct)
    {
        using var response = await transport.GetAsync(route, ct);
        var result = await MobileApiTransport.ReadCommandResponseAsync<MobileReceivingPutawayResponse>(
            response, "Сервер вернул некорректный LPN.", ct);
        if (result.Lpn is null || result.Recommendations is null)
            throw MobileApiTransport.InvalidResponse(response, "Сервер вернул некорректный LPN.");
        return result;
    }
}
