using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using Wms.Domain;

namespace Wms.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<DeliveryDirection> DeliveryDirections => Set<DeliveryDirection>();
    public DbSet<Individual> Individuals => Set<Individual>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<InventoryCount> InventoryCounts => Set<InventoryCount>();
    public DbSet<InventoryCountItem> InventoryCountItems => Set<InventoryCountItem>();
    public DbSet<InventoryMovement> InventoryMovements => Set<InventoryMovement>();
    public DbSet<InventoryTurnover> InventoryTurnovers => Set<InventoryTurnover>();
    public DbSet<CommandReceipt> CommandReceipts => Set<CommandReceipt>();
    public DbSet<WarehouseAuditEvent> WarehouseAuditEvents => Set<WarehouseAuditEvent>();
    public DbSet<OneCNotification> OneCNotifications => Set<OneCNotification>();
    public DbSet<WarehouseEvent> WarehouseEvents => Set<WarehouseEvent>();
    public DbSet<WarehouseEventProcessing> WarehouseEventProcessings => Set<WarehouseEventProcessing>();
    public DbSet<WarehouseEventCalendar> WarehouseEventCalendars => Set<WarehouseEventCalendar>();
    public DbSet<WarehouseOpeningImport> WarehouseOpeningImports => Set<WarehouseOpeningImport>();
    public DbSet<LicensePlateNumber> LicensePlateNumbers => Set<LicensePlateNumber>();
    public DbSet<LicensePlateNumberItem> LicensePlateNumberItems => Set<LicensePlateNumberItem>();
    public DbSet<LicensePlateNumberPutaway> LicensePlateNumberPutaways => Set<LicensePlateNumberPutaway>();
    public DbSet<LicensePlateNumberBatch> LicensePlateNumberBatches => Set<LicensePlateNumberBatch>();
    public DbSet<OrganizationalUnit> OrganizationalUnits => Set<OrganizationalUnit>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<ReceivingOrder> ReceivingOrders => Set<ReceivingOrder>();
    public DbSet<ReceivingOrderItem> ReceivingOrderItems => Set<ReceivingOrderItem>();
    public DbSet<ReceivingOrderParticipant> ReceivingOrderParticipants => Set<ReceivingOrderParticipant>();
    public DbSet<ReceivingSourceDocument> ReceivingSourceDocuments => Set<ReceivingSourceDocument>();
    public DbSet<ReceivingSourceVersion> ReceivingSourceVersions => Set<ReceivingSourceVersion>();
    public DbSet<ReceivingSourceLineProjection> ReceivingSourceLineProjections => Set<ReceivingSourceLineProjection>();
    public DbSet<ReceivingOrderSourceLink> ReceivingOrderSourceLinks => Set<ReceivingOrderSourceLink>();
    public DbSet<ReceivingCycle> ReceivingCycles => Set<ReceivingCycle>();
    public DbSet<ReceivingCycleSourceVersion> ReceivingCycleSourceVersions => Set<ReceivingCycleSourceVersion>();
    public DbSet<ShippingOrder> ShippingOrders => Set<ShippingOrder>();
    public DbSet<ShippingOrderBaseItem> ShippingOrderBaseItems => Set<ShippingOrderBaseItem>();
    public DbSet<ShippingOrderItem> ShippingOrderItems => Set<ShippingOrderItem>();
    public DbSet<PickingAssembly> PickingAssemblies => Set<PickingAssembly>();
    public DbSet<PickingSourceSelection> PickingSourceSelections => Set<PickingSourceSelection>();
    public DbSet<PickingAssemblySourceLink> PickingAssemblySourceLinks => Set<PickingAssemblySourceLink>();
    public DbSet<PickingAssemblyPlanLine> PickingAssemblyPlanLines => Set<PickingAssemblyPlanLine>();
    public DbSet<PickingEntry> PickingEntries => Set<PickingEntry>();
    public DbSet<PickingAllocation> PickingAllocations => Set<PickingAllocation>();
    public DbSet<PickingClosure> PickingClosures => Set<PickingClosure>();
    public DbSet<ShippingExchangeTarget> ShippingExchangeTargets => Set<ShippingExchangeTarget>();
    public DbSet<SkuBarcode> SkuBarcodes => Set<SkuBarcode>();
    public DbSet<StockKeepingUnit> StockKeepingUnits => Set<StockKeepingUnit>();
    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();
    public DbSet<StorageLocationLock> StorageLocationLocks => Set<StorageLocationLock>();
    public DbSet<PickingReservation> PickingReservations => Set<PickingReservation>();
    public DbSet<PickingRouteReservation> PickingRouteReservations => Set<PickingRouteReservation>();
    public DbSet<StockShortage> StockShortages => Set<StockShortage>();
    public DbSet<ReplenishmentTask> ReplenishmentTasks => Set<ReplenishmentTask>();
    public DbSet<PickingReplenishmentResult> PickingReplenishmentResults => Set<PickingReplenishmentResult>();
    public DbSet<ReplenishmentSourceCycle> ReplenishmentSourceCycles => Set<ReplenishmentSourceCycle>();
    public DbSet<ReplenishmentTransfer> ReplenishmentTransfers => Set<ReplenishmentTransfer>();
    public DbSet<InventoryTransfer> InventoryTransfers => Set<InventoryTransfer>();
    public DbSet<UnitOfMeasure> UnitsOfMeasure => Set<UnitOfMeasure>();
    public DbSet<WarehouseQueueTransition> WarehouseQueueTransitions => Set<WarehouseQueueTransition>();
    public DbSet<WarehouseQueueDiscrepancyReason> WarehouseQueueDiscrepancyReasons => Set<WarehouseQueueDiscrepancyReason>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Zone> Zones => Set<Zone>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasSequence<long>("LicensePlateNumberSequence").StartsAt(1).IncrementsBy(1)
            .HasMin(1).HasMax(999999999999).IsCyclic(false);

        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
    }
}
