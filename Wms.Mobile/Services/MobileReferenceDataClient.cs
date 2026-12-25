using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileReferenceDataClient
{
    private readonly MobileApiTransport _transport;

    internal MobileReferenceDataClient(MobileApiTransport transport)
    {
        _transport = transport;
    }

    public async Task<MobileStorageLocationResponse> ResolveStorageLocationAsync(
        string barcode,
        Guid? expectedWarehouseId = null,
        MobileStorageLocationContext context = MobileStorageLocationContext.AnyOperational,
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.PostAsync(
            MobileApiRoutes.ResolveStorageLocation,
            new MobileResolveStorageLocationRequest(barcode, expectedWarehouseId, context),
            ct);
        return await MobileApiTransport.ReadResponseAsync<MobileStorageLocationResponse>(
            response, "Сервер вернул некорректные сведения о ячейке.", ct).ConfigureAwait(false);
    }

    public async Task<MobileStorageLocationSearchResponse> FindReceivingLocationsAsync(
        Guid warehouseId,
        string? search = null,
        CancellationToken ct = default)
    {
        var route = $"{MobileApiRoutes.ReceivingStorageLocations}?warehouseId={warehouseId:D}";
        if (!string.IsNullOrWhiteSpace(search))
            route += $"&search={Uri.EscapeDataString(search.Trim())}";
        using HttpResponseMessage response = await _transport.GetAsync(route, ct);
        return await MobileApiTransport.ReadResponseAsync<MobileStorageLocationSearchResponse>(
            response, "Сервер вернул некорректный список ячеек приёмки.", ct).ConfigureAwait(false);
    }

    public async Task<MobileSkuResponse> ResolveSkuAsync(
        string barcode,
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.PostAsync(
            MobileApiRoutes.ResolveSku,
            new MobileResolveSkuRequest(barcode),
            ct);
        return await MobileApiTransport.ReadResponseAsync<MobileSkuResponse>(
            response, "Сервер вернул некорректные сведения о товаре.", ct).ConfigureAwait(false);
    }

    public async Task<MobileQueueCountsResponse> GetQueueCountsAsync(Guid warehouseId, CancellationToken ct = default)
    {
        using var response = await _transport.GetAsync($"{MobileApiRoutes.QueueCounts}?warehouseId={warehouseId:D}", ct);
        return await MobileApiTransport.ReadResponseAsync<MobileQueueCountsResponse>(
            response, "Сервер вернул некорректные счётчики очередей.", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MobileWarehouseResponse>> GetWarehousesAsync(
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.GetAsync(MobileApiRoutes.Warehouses, ct);
        return await MobileApiTransport.ReadResponseAsync<List<MobileWarehouseResponse>>(
            response, "Сервер вернул некорректный список складов.", ct).ConfigureAwait(false);
    }
}
