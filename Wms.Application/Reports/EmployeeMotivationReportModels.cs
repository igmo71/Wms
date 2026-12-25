namespace Wms.Application.Reports;

public enum EmployeeMotivationMetric
{
    Receiving,
    Putaway,
    Transfer,
    Picking,
    WeightPicking,
    PalletPicking,
    InventoryCount,
    EmptyInventoryCount,
    PickingKg
}

public enum EmployeeMotivationSort
{
    User,
    Receiving,
    Putaway,
    Transfer,
    Picking,
    WeightPicking,
    PalletPicking,
    InventoryCount,
    EmptyInventoryCount,
    Total,
    PickingKg
}

public enum EmployeeMotivationDocumentKind
{
    ReceivingOrder,
    InventoryTransfer,
    PickingAssembly,
    InventoryCount,
    Replenishment
}

public sealed record EmployeeMotivationPeriod(DateOnly From, DateOnly To, Guid? WarehouseId, string? UserId);

public sealed record EmployeeMotivationFilter(
    DateTimeOffset FromUtc, DateTimeOffset ToUtcExclusive, Guid? WarehouseId, string? UserId);

public sealed record EmployeeMotivationFact(Guid? SkuId, Guid? SourceLocationId, Guid? DestinationLocationId,
    DateOnly? ExpirationDate, decimal? Quantity, DateTimeOffset OccurredAtUtc, string? UserId);

public sealed record EmployeeMotivationOperation(EmployeeMotivationMetric Metric, Guid OperationId, Guid WarehouseId,
    string UserId, DateTimeOffset OccurredAtUtc, EmployeeMotivationDocumentKind DocumentKind, Guid DocumentId)
{
    public string? Reference { get; init; }
    public string? DocumentNumber { get; init; }
    public string? StartedBy { get; init; }
    public double? WeightKg { get; init; }
    public bool HasIncompletePickingHistory { get; init; }
    public IReadOnlyList<EmployeeMotivationFact> Facts { get; init; } = [];
}

public sealed record EmployeeMotivationTotals(IReadOnlyDictionary<EmployeeMotivationMetric, int> Counts,
    double KnownWeightKg, bool IsWeightComplete, bool HasIncompletePickingHistory)
{
    public static EmployeeMotivationTotals Empty { get; } = new(
        new Dictionary<EmployeeMotivationMetric, int>(), 0, true, false);

    public int GetCount(EmployeeMotivationMetric metric) => Counts.GetValueOrDefault(metric);
    public int Total => Counts.Values.Sum();
}

public sealed record EmployeeMotivationUser(string Id, string Name, string? Login);
public sealed record EmployeeMotivationWarehouse(Guid Id, string Name);
public sealed record EmployeeMotivationSummaryRow(EmployeeMotivationUser User, EmployeeMotivationTotals Totals);
public sealed record EmployeeMotivationSummary(IReadOnlyList<EmployeeMotivationSummaryRow> Items, int TotalItems,
    EmployeeMotivationTotals Totals);

public sealed record EmployeeMotivationViewer(string UserId, bool CanOpenWarehouseDocuments);
public sealed record EmployeeMotivationDocument(EmployeeMotivationDocumentKind Kind, Guid Id, string? Number);
public sealed record EmployeeMotivationShippingOrder(Guid Id, string? Number);

public sealed record EmployeeMotivationFactDetail(string? Sku, string? SourceLocation, string? DestinationLocation,
    DateOnly? ExpirationDate, decimal? Quantity, DateTimeOffset OccurredAtUtc, string? UserName)
{
    public string? SkuCode { get; init; }
}

public sealed record EmployeeMotivationDetailRow(DateTimeOffset OccurredAtUtc, string Warehouse,
    string? Reference, EmployeeMotivationDocument? Document, string? StartedBy, string? CompletedBy,
    int Count, double KnownWeightKg, bool IsWeightComplete, IReadOnlyList<EmployeeMotivationFactDetail> Facts,
    IReadOnlyList<EmployeeMotivationShippingOrder> ShippingOrders);

public sealed record EmployeeMotivationDetails(EmployeeMotivationUser User,
    IReadOnlyList<EmployeeMotivationDetailRow> Items, int TotalItems, EmployeeMotivationTotals Totals);

public interface IEmployeeMotivationReportStore
{
    Task<EmployeeMotivationSummary> ReadSummaryAsync(EmployeeMotivationFilter filter, EmployeeMotivationSort sort,
        bool descending, int skip, int take, CancellationToken ct);

    Task<EmployeeMotivationDetails> ReadDetailsAsync(EmployeeMotivationFilter filter, EmployeeMotivationMetric metric,
        EmployeeMotivationViewer viewer, int skip, int take, CancellationToken ct);

    Task<IReadOnlyList<EmployeeMotivationUser>> SearchUsersAsync(EmployeeMotivationFilter filter,
        string? text, CancellationToken ct);

    Task<EmployeeMotivationUser> ReadUserAsync(string userId, CancellationToken ct);
    Task<EmployeeMotivationWarehouse?> ReadWarehouseAsync(Guid warehouseId, CancellationToken ct);
    Task<EmployeeMotivationWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct);
    Task<IReadOnlyList<EmployeeMotivationWarehouse>> SearchWarehousesAsync(string? text, CancellationToken ct);
}
