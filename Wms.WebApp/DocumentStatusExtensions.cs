using MudBlazor;
using Wms.Domain.Enums;

namespace Wms.WebApp;

internal static class DocumentStatusExtensions
{
    public static string GetDisplayText(this OrderSynchronizationLevel level) => level switch
    {
        OrderSynchronizationLevel.Synchronized => "Синхронизирован",
        OrderSynchronizationLevel.RequiresOperatorDecision => "Требует решения оператора",
        OrderSynchronizationLevel.Blocking => "Работа заблокирована",
        _ => "Неизвестно"
    };

    public static string GetIcon(this OrderSynchronizationLevel level) => level switch
    {
        OrderSynchronizationLevel.Synchronized => Icons.Material.Filled.CheckCircle,
        OrderSynchronizationLevel.RequiresOperatorDecision => Icons.Material.Filled.Warning,
        OrderSynchronizationLevel.Blocking => Icons.Material.Filled.Error,
        _ => Icons.Material.Filled.HelpOutline
    };

    public static Color GetColor(this OrderSynchronizationLevel level) => level switch
    {
        OrderSynchronizationLevel.Synchronized => Color.Success,
        OrderSynchronizationLevel.RequiresOperatorDecision => Color.Warning,
        OrderSynchronizationLevel.Blocking => Color.Error,
        _ => Color.Default
    };

    public static string GetIcon(this ShippingOrderQueue queue) => queue switch
    {
        ShippingOrderQueue.LiveQueue => Icons.Material.Filled.People,
        ShippingOrderQueue.CollectByDate => Icons.Material.Filled.Event,
        ShippingOrderQueue.OwnDelivery => Icons.Material.Filled.LocalShipping,
        _ => Icons.Material.Filled.HelpOutline
    };
}
