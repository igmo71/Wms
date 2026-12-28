using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public enum WarehouseQueueTab { Initial, Working, Completed }

public static class WarehouseQueueStatus
{
    public static string ForTab(WarehouseQueueOrderKind kind, WarehouseQueueTab tab) => (kind, tab) switch
    {
        (WarehouseQueueOrderKind.Receiving, WarehouseQueueTab.Initial) => "КПоступлению",
        (WarehouseQueueOrderKind.Receiving, WarehouseQueueTab.Working) => "ВРаботе",
        (WarehouseQueueOrderKind.Receiving, WarehouseQueueTab.Completed) => "Принят",
        (WarehouseQueueOrderKind.Shipping, WarehouseQueueTab.Initial) => "Подготовлен",
        (WarehouseQueueOrderKind.Shipping, WarehouseQueueTab.Working) => "КОтбору",
        (WarehouseQueueOrderKind.Shipping, WarehouseQueueTab.Completed) => "Отгружен",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };
}

public sealed record WarehouseQueueOrderSummary(
    WarehouseQueueOrderKind Kind, Guid RefKey, Guid WarehouseId, string? WarehouseName,
    string? Number, DateTime? Date,
    string? Status, string? QueueType, DateTime? DueAt, string? CounterpartyName, int LineCount)
{
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public bool CompletionPending { get; init; }
    public string? Comment { get; init; }
    public string? DeliveryDirection { get; init; }
    public double? KnownWeightKg { get; init; }
    public bool IsWeightComplete { get; init; }
}

public sealed record WarehouseQueueBoard(
    WarehouseQueueWorkspaceInfo Workspace, WarehouseQueueTab Tab, Guid? WarehouseFilter, bool HasStoreTabs,
    IReadOnlyList<WarehouseQueueOrderSummary> Orders);

public sealed record WarehouseQueueOrderLine(
    int LineNumber, Guid? SkuRefKey, Guid? PackageRefKey, string? ArticleNumber, string? SkuName,
    decimal? PlanQuantity, decimal? FactQuantity, string? Unit, double? WeightKg, string? Error)
{
    public string? SkuCode { get; init; }
    public bool HasSourceLineNumber { get; init; }
    public double? PlanWeightKg { get; init; }
    public string? ReasonName { get; init; }
}

public sealed record WarehouseQueueTransitionAudit(Guid TransitionId, string OperatorUserId, string SessionUserId,
    string OperatorName, DateTimeOffset OccurredAtUtc);

public sealed record WarehouseQueueSourceReturn(string Status, DateTimeOffset OccurredAtUtc);

public sealed record WarehouseQueuePlanItem(string Product, Guid? PackageRefKey, decimal? Quantity);

public sealed record WarehouseQueuePlanChange(int LineNumber, WarehouseQueuePlanItem? Before, WarehouseQueuePlanItem? After);

public sealed record WarehouseQueueReasonOption(Guid Id, string Name);

public sealed record WarehouseQueueOrderDetails(
    WarehouseQueueOrderSummary Order, string? Comment, string? DeliveryDirection,
    IReadOnlyList<WarehouseQueueOrderLine> Lines)
{
    public string? SourceVersion { get; init; }
    public int CycleNumber { get; init; } = 1;
    public bool CanStart { get; init; }
    public WarehouseQueueTransitionStage? StartStage { get; init; }
    public string? StartError { get; init; }
    public bool CanComplete { get; init; }
    public WarehouseQueueTransitionStage? CompletionStage { get; init; }
    public string? CompletionError { get; init; }
    public string? PlanReviewError { get; init; }
    public string? RefreshError { get; init; }
    public IReadOnlyList<WarehouseQueuePlanChange> PlanChanges { get; init; } = [];
    public IReadOnlyList<WarehouseQueueReasonOption> ReasonOptions { get; init; } = [];
    public WarehouseQueueTransitionAudit? StartAudit { get; init; }
    public WarehouseQueueTransitionAudit? CompletionAudit { get; init; }
    public IReadOnlyList<WarehouseQueueSourceReturn> SourceReturns { get; init; } = [];
    public double KnownWeightKg => Lines.Sum(line => line.WeightKg ?? 0);
    public bool IsWeightComplete => Lines.All(line => line.WeightKg.HasValue);
}

public sealed record WarehouseQueueStoredDocument(string? Status, string DocumentJson)
{
    public string Version => CommandExecutor.ComputeHash(DocumentJson);
}

public interface IWarehouseQueueQueryStore
{
    Task<IReadOnlyList<WarehouseQueueOrderSummary>> ListAsync(
        IReadOnlyList<WarehouseQueueWarehouse> warehouses, WarehouseQueueOrderKind kind, WarehouseQueueTab tab,
        string? number, CancellationToken ct);

    Task<WarehouseQueueOrderDetails?> FindAsync(
        WarehouseQueueWorkspaceInfo workspace, WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct);

    Task<WarehouseQueueStoredDocument?> FindDocumentAsync(WarehouseQueueWarehouse warehouse,
        WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct);
}

public sealed class GetWarehouseQueueOrders(WarehouseQueueWorkspace workspace, IWarehouseQueueQueryStore store,
    SynchronizeReceivingSource receiving, SynchronizeShippingSource shipping)
{
    public async Task<OperationResult<WarehouseQueueBoard>> ListAsync(
        string? userId, WarehouseQueueOrderKind kind, WarehouseQueueTab tab, string? number = null,
        Guid? warehouseId = null, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(tab))
            return OperationError.Invalid("Укажите вид и вкладку складских ордеров.");

        var access = await workspace.ResolveAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        var workplace = access.Value!;
        var filter = workplace.DefaultWarehouse is null && workplace.CanReadWarehouse(warehouseId) ? warehouseId : null;
        var selected = filter is Guid id
            ? workplace.Warehouses.Where(warehouse => warehouse.Id == id).ToArray()
            : workplace.Warehouses;
        var hasStoreTabs = selected.Any(warehouse => warehouse.Mode == WarehouseQueueMode.Store);
        var visibleTab = hasStoreTabs ? tab : WarehouseQueueTab.Initial;
        var visibleWarehouses = visibleTab == WarehouseQueueTab.Initial
            ? selected : selected.Where(warehouse => warehouse.Mode == WarehouseQueueMode.Store).ToArray();
        var orders = await store.ListAsync(visibleWarehouses, kind, visibleTab, number?.Trim(), ct);
        return new WarehouseQueueBoard(workplace, visibleTab, filter, hasStoreTabs, orders);
    }

    public async Task<OperationResult<WarehouseQueueOrderDetails>> FindAsync(
        string? userId, WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct = default,
        bool refreshWorkingSource = false)
    {
        if (!Enum.IsDefined(kind) || refKey == Guid.Empty)
            return OperationError.Invalid("Укажите вид и идентификатор складского ордера.");

        var access = await workspace.ResolveAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var workplace = access.Value!;
        var order = await store.FindAsync(workplace, kind, refKey, ct);
        if (order is null)
            return OperationError.NotFound("Ордер не найден среди доступных проведённых ордеров.");
        if (refreshWorkingSource && workplace.DefaultWarehouse is { Mode: WarehouseQueueMode.Store } assigned
            && assigned.Id == order.Order.WarehouseId && order.CompletionStage is null
            && order.Order.Status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working))
        {
            OperationResult refreshed = kind == WarehouseQueueOrderKind.Receiving
                ? await receiving.ExecuteAsync(refKey, ct)
                : await shipping.ExecuteAsync(refKey, ct);
            if (!refreshed.IsSuccess)
                return order with { RefreshError = refreshed.Error!.Message };
            order = await store.FindAsync(workplace, kind, refKey, ct);
            if (order is null)
                return OperationError.NotFound("Ордер изменился в 1С и больше недоступен на складе сессии.");
        }

        return order;
    }
}
