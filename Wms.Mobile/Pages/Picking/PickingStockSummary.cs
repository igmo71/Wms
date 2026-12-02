using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public readonly record struct PickingStockSummary(decimal RouteGap, decimal? FreeQuantity)
{
    private decimal Shortage => FreeQuantity is decimal free ? Math.Max(0, RouteGap - free) : 0;

    public bool HasFreeStock => RouteGap > 0 && FreeQuantity is > 0;
    public string FreeStockText => $"Свободный остаток {FreeQuantity:0.###}";
    public bool HasShortage => Shortage > 0;
    public string ShortageText => $"Не хватает {Shortage:0.###}";

    public static PickingStockSummary ForSku(
        MobilePickingReplenishmentsResponse? list, MobilePickingWorkSkuResponse sku)
    {
        if (list is null) return default;
        var reserved = list.PickableBySku.GetValueOrDefault(sku.SkuId);
        var free = list.StockBySku.GetValueOrDefault(sku.SkuId)?.FreeStorageQuantity;
        return new(Math.Max(0, sku.PlannedQuantity - sku.ConfirmedQuantity - reserved), free);
    }

    public static int? CountShortages(MobilePickingReplenishmentsResponse? list) =>
        list?.Work.Skus.Count(sku => ForSku(list, sku).HasShortage);
}
