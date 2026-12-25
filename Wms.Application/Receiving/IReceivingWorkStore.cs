using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Receiving;

public sealed record ReceivingWorkSource(ReceivingSourceDocument Source, string? SnapshotJson);

public sealed record ReceivingCycleInputs(
    int Number, ReceivingOrderStatus Status, IReadOnlyList<Guid> RefKeys)
{
    public bool Matches(ReceivingOrder order, IEnumerable<ReceivingSourceDocument> sources) =>
        order.ActiveCycleNumber == Number && order.Status == Status
        && RefKeys.ToHashSet().SetEquals(sources.Select(x => x.RefKey));
}

public interface IReceivingWorkStore
{
    Task<OperationResult<IAsyncDisposable>> AcquireJoinAsync(Guid orderId, CancellationToken ct);
    Task<ReceivingCycleInputs?> LoadCycleInputsAsync(Guid orderId, CancellationToken ct);
    Task<ReceivingOrder?> LoadCycleOrderAsync(ICommandExecutionContext session, Guid orderId,
        CancellationToken ct, Guid? skuId = null, bool includeClosedLpns = false);
    Task<ReceivingOrder?> LoadOrderAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct);
    Task<IReadOnlyList<ReceivingWorkSource>> LoadSourcesAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct);
    Task<IReadOnlyList<ReceivingSourceDocument>> LoadClosingSourcesAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct);
    Task<StorageLocation?> LoadLocationAsync(
        ICommandExecutionContext session, Guid locationId, CancellationToken ct);
    Task<LicensePlateNumber?> LoadLpnAsync(
        ICommandExecutionContext session, string code, CancellationToken ct);
    Task<LicensePlateNumber?> LoadLpnAsync(
        ICommandExecutionContext session, Guid lpnId, CancellationToken ct);
    Task<LicensePlateNumber?> LoadLpnForPutawayAsync(
        ICommandExecutionContext session, Guid lpnId, CancellationToken ct);
    Task<StockKeepingUnit?> LoadSkuAsync(
        ICommandExecutionContext session, Guid skuId, CancellationToken ct);
    void GuardClosingInputs(
        ICommandExecutionContext session, ReceivingOrderItem item, StockKeepingUnit sku);
    void GuardSources(ICommandExecutionContext session, Guid orderId,
        IEnumerable<ReceivingSourceDocument> sources);
    Task<CloseReceivingLpnResult?> LoadClosingResultAsync(
        string userId, Guid requestId, CancellationToken ct);
}
