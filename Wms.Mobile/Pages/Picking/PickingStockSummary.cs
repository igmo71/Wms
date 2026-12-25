using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public readonly record struct PickingStockSummary(decimal RouteGap, decimal? FreeQuantity)
{
    private decimal Shortage => RouteGap;

    public bool HasFreeStock => RouteGap > 0 && FreeQuantity is > 0;
    public string FreeStockText => $"Свободный остаток {FreeQuantity:0.###}";
    public bool HasShortage => Shortage > 0;
    public string ShortageText => $"Не хватает {Shortage:0.###}";

    public static PickingStockSummary ForSku(
        MobilePickingReplenishmentsResponse? list, MobilePickingWorkSkuResponse sku)
    {
        if (list is null) return default;
        var free = list.StockBySku.GetValueOrDefault(sku.SkuId)?.FreeStorageQuantity;
        return new(list.ShortageBySku.GetValueOrDefault(sku.SkuId), free);
    }

    public static int? CountShortages(MobilePickingReplenishmentsResponse? list) =>
        list?.Work.Skus.Count(sku => ForSku(list, sku).HasShortage);
}
