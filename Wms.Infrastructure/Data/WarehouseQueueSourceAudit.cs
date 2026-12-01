using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

internal static class WarehouseQueueSourceAudit
{
    internal static bool IsProcessingStatus(WarehouseQueueOrderKind kind, string? status) =>
        status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Initial)
        || status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working);

    internal static async Task<OperationResult> RecordReturnAsync(ApplicationDbContext db, WarehouseQueueOrderKind kind,
        Guid refKey, Guid warehouseId, string? number, string status, bool wasCompleted,
        DateTimeOffset? previousCheckAtUtc, DateTimeOffset checkedAtUtc, CancellationToken ct)
    {
        var transition = await db.WarehouseQueueTransitions.AsNoTracking()
            .Where(item => item.Kind == kind && item.RefKey == refKey && item.WarehouseId == warehouseId
                && item.ConfirmedAtUtc != null)
            .OrderByDescending(item => item.ConfirmedAtUtc)
            .Select(item => new { item.Id, item.Action, item.CycleNumber, item.ConfirmedAtUtc }).FirstOrDefaultAsync(ct);
        if (transition is null || transition.ConfirmedAtUtc > checkedAtUtc)
            return OperationResult.Success();
        if (previousCheckAtUtc is null || transition.ConfirmedAtUtc > previousCheckAtUtc)
            wasCompleted = transition.Action == WarehouseQueueTransitionAction.Complete;
        if (!wasCompleted)
            return OperationResult.Success();

        var fromStatus = WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Completed);
        var audit = WarehouseAuditEvent.Create(WarehouseQueueTransition.SourceReturnedEventType, checkedAtUtc,
            actorUserId: null, actionSource: "1C", receivingOrderId: null, licensePlateNumberId: null,
            stockKeepingUnitId: null, receivingSourceDocumentId: null,
            beforeValuesJson: JsonSerializer.Serialize(new { Status = fromStatus }),
            afterValuesJson: JsonSerializer.Serialize(new { Status = status, Kind = kind, RefKey = refKey,
                WarehouseId = warehouseId, Number = number, transition.CycleNumber }),
            warehouseQueueTransitionId: transition.Id);
        if (!audit.IsSuccess)
            return audit.Error!;
        db.WarehouseAuditEvents.Add(audit.Value!);
        return OperationResult.Success();
    }
}
