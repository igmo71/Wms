namespace Wms.Contracts.Mobile.V1;

public static class MobileApiRoutes
{
    public const string Base = "/api/mobile/v1";
    public const string LoginAccounts = Base + "/auth/accounts";
    public const string Login = Base + "/auth/login";
    public const string Refresh = Base + "/auth/refresh";
    public const string Me = Base + "/me";
    public const string ResolveStorageLocation = Base + "/barcodes/storage-location/resolve";
    public const string ReceivingStorageLocations = Base + "/storage-locations/receiving";
    public const string ResolveSku = Base + "/barcodes/sku/resolve";
    public const string Warehouses = Base + "/warehouses";
    public const string QueueCounts = Base + "/queue-counts";
    public const string InventoryTransfers = Base + "/inventory-transfers";
    public const string InventoryCounts = Base + "/inventory-counts";
    public const string StockInformation = Base + "/stock-information";
    public const string StockCorrections = Base + "/stock-corrections";
    public const string ReceivingOrders = Base + "/receiving-orders";
    public const string LicensePlateNumberPutaway = Base + "/lpn-putaway";
    public const string PickingAssemblies = Base + "/picking-assemblies";
    public const string ReplenishmentTasks = Base + "/replenishment-tasks";
    public const string StockAvailability = Base + "/stock-availability";
}

public static class MobileDiagnosticHeaders
{
    public const string RequestServerDuration = "X-Wms-Measure-Duration";
    public const string ServerDurationMilliseconds = "X-Wms-Server-Duration-Ms";
}

public static class MobileSkuSearchLimits
{
    public const int VisibleResultCount = 30;
    public const int FetchCount = VisibleResultCount + 1;
}

public static class MobileProblemCodes
{
    public const string InvalidCommand = "invalid_command";
    public const string ResourceNotFound = "resource_not_found";
    public const string RequestConflict = "request_conflict";
    public const string CommandFailed = "command_failed";
    public const string TransferDestinationRejected = "transfer_destination_rejected";
}
public enum MobileOrderSynchronizationLevel
{
    Synchronized = 0,
    RequiresOperatorDecision = 1,
    Blocking = 2
}

public sealed record MobileOrderSynchronizationResponse(
    MobileOrderSynchronizationLevel Level,
    bool IsFresh,
    IReadOnlyList<string> ChangedFields,
    bool CommentChanged,
    string? OneCComment,
    string? VerificationError,
    string? Fingerprint = null,
    bool RequiresManager = false,
    MobileOrderSynchronizationLevel? SourceLevel = null);

