using Microsoft.AspNetCore.WebUtilities;
using Wms.Application.WarehouseQueues;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.WarehouseQueuePages;

internal static class WarehouseQueueView
{
    private const string BoardPath = "/warehouse-queues";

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

    internal static string PrintUrl(WarehouseQueueOrderSummary order) =>
        $"{BoardPath}/print/{KindValue(order.Kind)}/{order.RefKey:D}";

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

    internal static string QueueLabel(string? type) => type switch
    {
        "ЖиваяОчередь" => "Живая очередь",
        "СобратьКДате" => "Собрать к дате",
        "СобственнаяДоставка" => "Собственная доставка",
        "ПодКлиента" => "Под клиента",
        "СрочноВПродажу" => "Срочно в продажу",
        null or "" => "Очередность не указана",
        _ => type
    };

    private static string KindValue(WarehouseQueueOrderKind kind) =>
        kind == WarehouseQueueOrderKind.Shipping ? "shipping" : "receiving";

    private static string TabValue(WarehouseQueueTab tab) => tab switch
    {
        WarehouseQueueTab.Working => "working",
        WarehouseQueueTab.Completed => "completed",
        _ => "initial"
    };
}
