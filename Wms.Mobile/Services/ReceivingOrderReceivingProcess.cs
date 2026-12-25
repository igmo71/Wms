using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class ReceivingOrderReceivingProcess(MobileReceivingOrderClient client)
    : MobileCommandProcess<MobileReceivingWorkOrderResponse>
{
    public const string CompleteOrderLabel = "Завершить приемку";

    public Guid? LastResourceId { get; private set; }
    public MobileReceivingCloseResultResponse? LastCloseResult { get; private set; }

    public Task<MobileReceivingWorkOrderResponse> CreateAsync(Guid sourceRefKey) =>
        StartAsync("Создать ордер", null, async id =>
            (await client.CreateOrderAsync(id, [sourceRefKey])).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> JoinAsync(Guid orderId, Guid? locationId) =>
        StartAsync("Присоединиться к приёмке", orderId, async id =>
            (await client.JoinAsync(orderId, locationId, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> CompleteOrderAsync(Guid orderId) =>
        StartAsync(CompleteOrderLabel, orderId, async id =>
            (await client.CompleteOrderAsync(orderId, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> OpenLpnAsync(MobileReceivingWorkOrderResponse order, string code) =>
        StartAsync("Открыть LPN", order.Id, async id =>
            (await client.OpenLpnAsync(order.Id, code, id)).ResourceId, order);

    public Task<MobileReceivingWorkOrderResponse> AddSkuAsync(Guid orderId, Guid skuId) =>
        StartAsync("Добавить SKU", orderId, async id =>
            (await client.AddSkuAsync(orderId, skuId, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> AddSkuBarcodeAsync(
        Guid orderId, Guid skuId, string barcode) =>
        StartAsync("Добавить штрихкод", orderId, async id =>
            (await client.AddSkuBarcodeAsync(orderId, skuId, barcode, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> ConfirmZeroAsync(Guid orderId, Guid skuId) =>
        StartAsync("Проверено: 0", orderId, async id =>
            (await client.ConfirmZeroAsync(orderId, skuId, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> AttachSourceAsync(
        Guid orderId, string barcode) =>
        StartAsync("Добавить источник", orderId, async id =>
            (await client.AttachSourceAsync(orderId, barcode, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> DetachSourceAsync(
        Guid orderId, Guid sourceRefKey) =>
        StartAsync("Открепить источник", orderId, async id =>
            (await client.DetachSourceAsync(orderId, sourceRefKey, id)).ResourceId);

    public Task<MobileReceivingWorkOrderResponse> EditLpnAsync(
        MobileReceivingWorkOrderResponse order, Guid lpnId, Guid skuId, decimal quantity, DateOnly? expirationDate,
        long expectedRevision) =>
        StartAsync("Сохранить LPN", order.Id, async id =>
            (await client.EditLpnAsync(order.Id, lpnId, skuId, quantity, expirationDate, expectedRevision, id)).ResourceId, order);

    public Task<MobileReceivingWorkOrderResponse> CancelLpnAsync(
        MobileReceivingWorkOrderResponse order, Guid lpnId, long expectedRevision) =>
        StartAsync("Отменить LPN", order.Id, async id =>
            (await client.CancelLpnAsync(order.Id, lpnId, expectedRevision, id)).ResourceId, order);

    public Task<MobileReceivingWorkOrderResponse> ClearLpnItemAsync(
        MobileReceivingWorkOrderResponse order, Guid lpnId, long expectedRevision) =>
        StartAsync("Убрать SKU", order.Id, async id =>
            (await client.ClearLpnItemAsync(order.Id, lpnId, expectedRevision, id)).ResourceId, order);

    public Task<MobileReceivingWorkOrderResponse> CloseLpnAsync(
        MobileReceivingWorkOrderResponse order, Guid lpnId, long expectedRevision) =>
        StartAsync("Закрыть LPN", order.Id, async id =>
        {
            LastCloseResult = await client.CloseLpnAsync(
                order.Id, lpnId, expectedRevision, id);
            return LastCloseResult.LpnId;
        }, order);

    private Task<MobileReceivingWorkOrderResponse> StartAsync(
        string label, Guid? orderId, Func<Guid, Task<Guid>> execute,
        MobileReceivingWorkOrderResponse? current = null)
    {
        EnsureReady();
        LastResourceId = null;
        LastCloseResult = null;
        return BeginCommandAsync(label, async id =>
        {
            var resourceId = await execute(id);
            LastResourceId = resourceId;
            return orderId ?? resourceId;
        }, id => current is null ? client.GetAsync(id) : client.RefreshProgressAsync(current));
    }
}
