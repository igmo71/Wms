using Microsoft.AspNetCore.WebUtilities;
using MudBlazor;
using Wms.Application.WarehouseQueues;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.WarehouseQueuePages;

internal static class WarehouseQueueView
{
    private const string BoardPath = "/warehouse-queues";

    private static readonly QueueColumn Unspecified = new(null, "Очередность не указана",
        ShippingOrderQueue.Unknown.GetIcon());

    private static readonly QueueColumn[] ReceivingColumns =
    [
        new("ПодКлиента", "Под клиента", Icons.Material.Filled.Person),
        new("СрочноВПродажу", "Срочно в продажу", Icons.Material.Filled.FlashOn),
        new("Просрочено", "Просрочено", Icons.Material.Filled.Warning),
        Unspecified
    ];

    private static readonly QueueColumn[] ShippingColumns =
    [
        new("ЖиваяОчередь", "Живая очередь", ShippingOrderQueue.LiveQueue.GetIcon()),
        new("СобратьКДате", "Собрать к дате", ShippingOrderQueue.CollectByDate.GetIcon()),
        new("СобственнаяДоставка", "Собственная доставка", ShippingOrderQueue.OwnDelivery.GetIcon()),
        Unspecified
    ];

    internal sealed record QueueColumn(string? Type, string Label, string Icon);

    internal static string BoardUrl(WarehouseQueueOrderKind kind, WarehouseQueueTab tab, string? number, Guid? warehouseId) =>
        QueryHelpers.AddQueryString(BoardPath, new Dictionary<string, string?>
        {
            ["kind"] = KindValue(kind),
            ["tab"] = TabValue(tab),
            ["warehouse"] = warehouseId?.ToString("D"),
            ["number"] = string.IsNullOrWhiteSpace(number) ? null : number
        });

    internal static string OrderUrl(WarehouseQueueOrderKind kind, Guid refKey,
        WarehouseQueueOrderKind boardKind, WarehouseQueueTab tab, string? number, Guid? warehouseId) =>
        QueryHelpers.AddQueryString($"{BoardPath}/{KindValue(kind)}/{refKey:D}",
            new Dictionary<string, string?>
            {
                ["boardKind"] = KindValue(boardKind),
                ["tab"] = TabValue(tab),
                ["warehouse"] = warehouseId?.ToString("D"),
                ["number"] = string.IsNullOrWhiteSpace(number) ? null : number
            });

    internal static string PrintUrl(WarehouseQueueOrderSummary order, string? backUrl = null) =>
        QueryHelpers.AddQueryString($"{BoardPath}/print/{KindValue(order.Kind)}/{order.RefKey:D}",
            new Dictionary<string, string?> { ["backUrl"] = backUrl });

    internal static string OrderTitle(WarehouseQueueOrderSummary order)
    {
        var kind = order.Kind == WarehouseQueueOrderKind.Receiving ? "Приходный ордер" : "Расходный ордер";
        return $"{kind} № {order.Number ?? order.RefKey.ToString()}";
    }

    internal static WarehouseQueueOrderKind? ParseKind(string? value) => value switch
    {
        "receiving" => WarehouseQueueOrderKind.Receiving,
        "shipping" => WarehouseQueueOrderKind.Shipping,
        _ => null
    };

    internal static WarehouseQueueTab ParseTab(string? value) => value switch
    {
        "working" => WarehouseQueueTab.Working,
        "completed" => WarehouseQueueTab.Completed,
        _ => WarehouseQueueTab.Initial
    };

    internal static string TabLabel(WarehouseQueueOrderKind kind, WarehouseQueueTab tab) =>
        StatusLabel(WarehouseQueueStatus.ForTab(kind, tab));

    internal static string StatusLabel(string? status) => status switch
    {
        "КПоступлению" => "К поступлению",
        "ВРаботе" => "В работе",
        "ТребуетсяОбработка" => "Требуется обработка",
        "КОтбору" => "К отбору",
        "КПроверке" => "К проверке",
        "ВПроцессеПроверки" => "В процессе проверки",
        "КОтгрузке" => "К отгрузке",
        null or "" => "Неизвестный статус",
        _ => status
    };

    internal static WarehouseQueueTab? StatusTab(string? status) => status switch
    {
        "КПоступлению" or "Подготовлен" or "КПроверке" or "КОтгрузке" => WarehouseQueueTab.Initial,
        "ВРаботе" or "КОтбору" or "ВПроцессеПроверки" or "Проверен" => WarehouseQueueTab.Working,
        "Принят" or "Отгружен" => WarehouseQueueTab.Completed,
        _ => null
    };

    internal static IReadOnlyList<QueueColumn> QueueColumns(WarehouseQueueOrderKind kind) =>
        kind == WarehouseQueueOrderKind.Receiving ? ReceivingColumns : ShippingColumns;

    internal static string QueueIcon(WarehouseQueueOrderKind kind, string? type) =>
        QueueColumns(kind).FirstOrDefault(column => column.Type == type)?.Icon ?? Unspecified.Icon;

    internal static string QueueLabel(string? type) => string.IsNullOrEmpty(type)
        ? Unspecified.Label
        : ReceivingColumns.Concat(ShippingColumns).FirstOrDefault(column => column.Type == type)?.Label ?? type;

    private static string KindValue(WarehouseQueueOrderKind kind) =>
        kind == WarehouseQueueOrderKind.Shipping ? "shipping" : "receiving";

    private static string TabValue(WarehouseQueueTab tab) => tab switch
    {
        WarehouseQueueTab.Working => "working",
        WarehouseQueueTab.Completed => "completed",
        _ => "initial"
    };
}
