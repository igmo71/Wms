namespace Wms.Data;

public static class DatabaseObjectNames
{
    public const string PickingAssemblyActiveSourceIndex = "UX_PickingAssemblySourceLinks_ActiveSource";
    public const string PickingReservationsPrimaryKey = "PK_PickingReservations";
    public const string PickingRouteReservationsGroupIndex = "UX_PickingRouteReservations_Group";
    public const string StockShortagesActiveGroupIndex = "UX_StockShortages_ActiveGroup";
    public const string ReplenishmentActiveSourceIndex = "UX_ReplenishmentSourceCycles_ActiveTask";
    public const string ReplenishmentTransferMovementIndex = "UX_ReplenishmentTransfers_Movement";
    public const string WarehouseOpeningImportsWarehouseIndex =
        "IX_WarehouseOpeningImports_WarehouseId";
    public const string StorageLocationsWarehouseCodeIndex =
        "IX_StorageLocations_WarehouseId_Code";
    public const string ZonesWarehouseCodeIndex =
        "IX_Zones_WarehouseId_Code";
    public const string ZonesTransitWarehouseIndex = "UX_Zones_TransitWarehouse";
    public const string OperatorTransitLocationsPrimaryKey = "PK_OperatorTransitLocations";
    public const string OperatorTransitLocationsStorageLocationIndex = "UX_OperatorTransitLocations_StorageLocationId";
    public const string InventoryBalancesBusinessKeyIndex =
        "UX_InventoryBalances_BusinessKey";
    public const string InventoryMovementsTransferLineIndex =
        "UX_InventoryMovements_TransferLine";
    public const string InventoryMovementsOpeningBalanceLineIndex =
        "UX_InventoryMovements_OpeningBalanceLine";
    public const string InventoryMovementsReversedMovementIndex =
        "UX_InventoryMovements_ReversedMovementId";
    public const string InventoryCountItemsGroupIndex =
        "UX_InventoryCountItems_CountId_SkuId_ExpirationDate";
    public const string InventoryTransfersActiveTransitLocationIndex =
        "IX_InventoryTransfers_TransitStorageLocationId";
    public const string StorageLocationLocksPrimaryKey =
        "PK_StorageLocationLocks";
    public const string LicensePlateNumberItemsActiveItemIndex =
        "UX_LicensePlateNumberItems_ActiveReceivingItem";
    public const string ReceivingOrderItemsPrimaryKey = "PK_ReceivingOrderItems";
    public const string ReceivingCycleParticipantIndex =
        "IX_ReceivingOrderParticipants_ReceivingCycleId_UserId";
    public const string ReceivingSourceActiveLinkIndex =
        "IX_ReceivingOrderSourceLinks_ReceivingSourceDocumentId";
}
