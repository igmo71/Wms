using Wms.Application.Picking;
using Wms.Contracts.Mobile.V1;

namespace Wms.WebApi.Mobile;

internal static partial class MobilePickingEndpoints
{
    internal static MobilePickingEntryResponse MapCard(PickingEntryView entry)
    {
        var work = entry.Work;
        var (picked, total) = CountSkuProgress(work);
        return new MobilePickingEntryResponse(work.Id, work.WarehouseId,
            work.ResponsibleUserId, work.Revision, work.RouteRevision,
            entry.Sku is { } sku ? MapSku(sku) : null,
            entry.Locations.Select(row =>
            {
                var x = row.Stock;
                return new MobilePickingAvailabilityResponse(
                    x.Group.StorageLocationId, x.LocationCode,
                    x.Group.ExpirationDate, x.AccountingQuantity,
                    row.FreeStock.Quantity, x.ReservedQuantity,
                    x.BlockedQuantity, x.Hold is not null)
                {
                    LocationName = x.LocationName,
                    CanPickNow = row.CanPickNow,
                    FromReserve = row.FromReserve,
                    HasExpiredStock = row.FreeStock.HasExpiredStock,
                    OfferedForSelection = row.OfferedForSelection
                };
            }).ToArray(),
            work.Entries.Where(x => x.SkuId == entry.Sku?.SkuId).Select(MapEntry).ToArray(),
            entry.Next is { } step ? MapStep(step) : null, entry.HasGaps,
            work.Skus.All(x => x.ConfirmedQuantity >= x.PlannedQuantity))
        {
            TotalSkuCount = total,
            FullyPickedSkuCount = picked
        };
    }

    private static (int Picked, int Total) CountSkuProgress(PickingWorkView work)
    {
        var plannedSkus = work.Skus.Where(x => x.PlannedQuantity > 0).ToArray();
        return (plannedSkus.Count(x => x.ConfirmedQuantity >= x.PlannedQuantity), plannedSkus.Length);
    }

    private static MobilePickingWorkSkuResponse MapSku(PickingWorkSkuView x) =>
        new(x.SkuId, x.Code, x.Name, x.Unit, x.TracksExpirationDate, x.PlannedQuantity, x.ConfirmedQuantity)
        { ReceivingAccountingQuantity = x.ReceivingAccountingQuantity };

    private static MobilePickingWorkEntryResponse MapEntry(PickingWorkEntryView x) =>
        new(x.Id, x.StorageLocationId, x.LocationCode, x.SkuId, x.ExpirationDate, x.Quantity,
            x.ConfirmedBy, x.ConfirmedAtUtc, x.FromReserve) { LocationName = x.LocationName };

    private static MobilePickingRouteStepResponse MapStep(PickingRouteStep x) =>
        new(x.StorageLocationId, x.LocationCode, x.StockKeepingUnitId, x.ExpirationDate,
            x.Quantity, x.DirectPalletPick) { LocationName = x.LocationName };

    internal static MobilePickingSourceSelectionResponse MapSelection(PickingSourceSelectionView view) =>
        new MobilePickingSourceSelectionResponse(view.SelectionId,
            (MobilePickingSourceSelectionState)view.State, view.Revision, view.RouteRevision,
            MapPickingSource(view.Source), view.SelectedQuantity);

    private static MobilePickingScannedSourceResponse MapPickingSource(PickingSourceView source) =>
        new(
            source.StorageLocationId, source.LocationCode,
            source.StockKeepingUnitId, source.ExpirationDate,
            source.AccountingQuantity, source.AvailableQuantity,
            source.SuggestedQuantity, source.ReservedQuantity,
            source.BlockedQuantity, source.RequiresVisualExpiryCheck)
        {
            LocationName = source.LocationName,
            FromReserve = source.FromReserve,
            FromRouteTap = source.FromRouteTap,
            PalletHeld = source.PalletHeld,
            ExpectedPhysicalQuantity = source.ExpectedPhysicalQuantity,
            MaximumQuantity = source.MaximumQuantity
        };
}
