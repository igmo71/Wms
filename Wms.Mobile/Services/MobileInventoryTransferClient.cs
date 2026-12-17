using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileInventoryTransferClient
{
    private readonly MobileApiTransport _transport;
    internal PendingTransfer? Pending { get; set; }

    internal MobileInventoryTransferClient(MobileApiTransport transport) => _transport = transport;

    public async Task<MobileInventoryTransferSource> GetSourceAsync(Guid warehouseId, string code, CancellationToken ct = default)
    {
        var route = $"{MobileApiRoutes.InventoryTransfers}/source?warehouseId={warehouseId:D}&locationCode={Uri.EscapeDataString(code)}";
        using var response = await _transport.GetAsync(route, ct);
        return await MobileApiTransport.ReadCommandResponseAsync<MobileInventoryTransferSource>(
            response, "Сервер вернул некорректный состав ячейки.", ct);
    }

    public async Task<MobileInventoryTransferReferenceResponse> ConfirmAsync(MobileConfirmInventoryTransferRequest request,
        CancellationToken ct = default)
    {
        using var response = await _transport.PostAsync($"{MobileApiRoutes.InventoryTransfers}/confirm", request, ct);
        return await MobileApiTransport.ReadCommandResponseAsync<MobileInventoryTransferReferenceResponse>(
            response, "Сервер вернул некорректный результат перемещения.", ct);
    }
}

internal sealed record PendingTransfer(string UserId, MobileConfirmInventoryTransferRequest Request,
    MobileInventoryTransferSource Source, string SourceCode, MobileStorageLocationResponse Destination);