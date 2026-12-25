using Wms.Application.WarehouseEvents;
using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Replenishment;

public sealed record StartReplenishmentSourceRequest(Guid RequestId,
    Guid ReplenishmentTaskId, string SourceLocationCode, string UserId);

public sealed class StartReplenishmentSource(
    CommandExecutor executor, IReplenishmentStore replenishments,
    IStockAvailabilityStore stock, IStockReservationStore reservations,
    WarehousePermission permission, TimeProvider clock, PickingSupplyCoordinator supply)
{
    private const string CommandType = "replenishment.source.start";

    public Task<OperationResult<Guid>> ExecuteAsync(
        StartReplenishmentSourceRequest request, CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty
            || request.ReplenishmentTaskId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.UserId) || request.UserId.Length > 36)
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Укажите задание, ячейку и подпитчика."));
        var normalized = StorageLocationAddress.Normalize(request.SourceLocationCode);
        if (!normalized.IsSuccess)
            return Task.FromResult<OperationResult<Guid>>(normalized.Error!);
        var code = normalized.Value!;
        var hash = CommandExecutor.ComputeHash($"{request.ReplenishmentTaskId:N}:{code}");
        return executor.ExecuteAsync(CommandType, request.RequestId, hash,
            request.UserId, async (session, token) =>
            {
                var access = await permission.RequireOperatorAsync(request.UserId, token);
                if (!access.IsSuccess) return access.Error!;
                var state = await replenishments.LoadForSourceStartAsync(session,
                    request.ReplenishmentTaskId, code, token);
                var task = state.Task;
                if (task is null)
                    return OperationError.NotFound("Задание Подпитки не найдено.");
                if (task.Status is ReplenishmentTaskStatus.Completed
                    or ReplenishmentTaskStatus.Cancelled
                    || task.RemainingQuantity <= 0
                    || task.SourceCycles.Any(x => x.CompletedAtUtc is null))
                    return OperationError.Conflict(
                        "Задание завершено или сначала нужно вернуть уже снятый поддон.");
                if (task.AssignedTo is not null && task.AssignedTo != request.UserId.Trim())
                    return OperationError.Conflict(
                        "Задание выполняется другим подпитчиком.");
                var location = state.Location;
                if (location is null || location.IsFolder || location.DeletionMark
                    || location.Warehouse?.DeletionMark != false
                    || location.Zone is null || location.Zone.DeletionMark
                    || location.Zone.WarehouseId != task.WarehouseId
                    || location.Zone.Type != ZoneType.Reserve)
                    return OperationError.Conflict(
                        "Для Подпитки нужна активная ячейка Хранения того же склада.");
                if (location.ActiveLock is not null)
                    return OperationError.Conflict(
                        "Ячейка уже удержана другим складским действием.");

                var now = clock.GetUtcNow();
                OperationResult<CommandExecutionResult> NotStarted(string reason)
                {
                    var refreshed = WarehouseAuditEvent.Create("replenishment.source.not-started", now,
                        request.UserId, null, null, null, task.StockKeepingUnitId, null, null,
                        JsonSerializer.Serialize(new { TaskId = task.Id, SourceLocationId = location.Id, Reason = reason }),
                        commandUserId: request.UserId, commandType: CommandType, requestId: request.RequestId);
                    return refreshed.IsSuccess
                        ? new CommandExecutionResult(task.Id, [refreshed.Value!]) : refreshed.Error!;
                }
                var reconciled = await supply.ReconcileAsync(session, task.WarehouseId, task.StockKeepingUnitId,
                    request.UserId, now, token);
                if (!reconciled.IsSuccess) return reconciled.Error!;
                if (task.Status is ReplenishmentTaskStatus.Completed or ReplenishmentTaskStatus.Cancelled
                    || task.RemainingQuantity <= 0)
                    return NotStarted("Потребность в Подпитке закрыта.");
                var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
                var available = await stock.ReadSkuAsync(session, task.WarehouseId,
                    task.StockKeepingUnitId, token);
                var cell = available.Where(x => x.Group.StorageLocationId == location.Id
                    && x.AccountingQuantity > 0).ToArray();
                if (cell.Length == 0 || cell.Any(x => x.ReservedQuantity > 0)
                    || cell.All(x => x.AvailableQuantity <= 0
                        || x.Group.ExpirationDate is DateOnly date && date < today))
                    return NotStarted("В исходной ячейке нет свободного товара нужного SKU и допустимого срока.");

                var locationList = await replenishments.LoadLocationsAsync(session,
                    task.WarehouseId, available, token);
                var locations = locationList.ToDictionary(x => x.Id);
                var reservedCells = await replenishments.ReadReservedLocationIdsAsync(
                    session, task.WarehouseId,
                    locations.Values.Where(x => x.ZoneType == ZoneType.Reserve)
                        .Select(x => x.Id).ToArray(), token);
                if (reservedCells.Contains(location.Id))
                    return NotStarted("В исходной ячейке есть товар, зарезервированный для Отбора.");
                var eligibleCells = available.GroupBy(x => x.Group.StorageLocationId)
                    .Where(group => !reservedCells.Contains(group.Key))
                    .Select(group => group.Key).ToHashSet();
                var sourceGroups = available.Where(x => x.AvailableQuantity > 0
                    && (x.Group.ExpirationDate is null
                        || x.Group.ExpirationDate >= today)
                    && eligibleCells.Contains(x.Group.StorageLocationId)
                    && locations.TryGetValue(x.Group.StorageLocationId, out var candidate)
                    && candidate.IsActive && !candidate.IsHeld
                    && candidate.ZoneType == ZoneType.Reserve).ToArray();
                // Stock still recorded at a completed source cannot block a new
                // source for this task. Other tasks use the warehouse balances.
                var completedSources = task.SourceCycles.Select(x => x.SourceStorageLocationId)
                    .ToHashSet();
                var earliest = sourceGroups.Where(x => x.Group.StorageLocationId == location.Id
                        || !completedSources.Contains(x.Group.StorageLocationId))
                    .OrderBy(x => x.Group.ExpirationDate is null)
                    .ThenBy(x => x.Group.ExpirationDate).FirstOrDefault();
                var chosen = sourceGroups.Where(x => x.Group.StorageLocationId == location.Id)
                    .OrderBy(x => x.Group.ExpirationDate is null)
                    .ThenBy(x => x.Group.ExpirationDate).FirstOrDefault();
                if (chosen is null || earliest is null
                    || chosen.Group.ExpirationDate != earliest.Group.ExpirationDate)
                    return NotStarted("Выбранный источник нарушает очередность сроков годности.");

                var hold = StorageLocationLock.CreateForReplenishment(location.Id,
                    task.Id, now, request.UserId);
                if (!hold.IsSuccess) return hold.Error!;
                var held = await reservations.HoldAsync(session, task.WarehouseId,
                    hold.Value!, token);
                if (!held.IsSuccess) return held.Error!;
                var cycle = task.StartSource(Guid.NewGuid(), location.Id,
                    request.UserId, now);
                if (!cycle.IsSuccess) return cycle.Error!;
                session.Stage(cycle.Value!);

                reconciled = await supply.ReconcileAsync(session, task.WarehouseId, task.StockKeepingUnitId,
                    request.UserId, now, token);
                if (!reconciled.IsSuccess) return reconciled.Error!;
                WarehouseEventPublisher.RecordStockChanged(session, task.WarehouseId, [task.StockKeepingUnitId],
                    CommandType, cycle.Value!.Id, now, reconciled: true);
                var audit = WarehouseAuditEvent.Create(
                    "replenishment.source.started", now, request.UserId,
                    null, null, null, task.StockKeepingUnitId, null, null,
                    JsonSerializer.Serialize(new { TaskId = task.Id,
                        CycleId = cycle.Value!.Id, SourceLocationId = location.Id }),
                    commandUserId: request.UserId, commandType: CommandType,
                    requestId: request.RequestId);
                if (!audit.IsSuccess) return audit.Error!;
                return new CommandExecutionResult(cycle.Value!.Id, [audit.Value!]);
            }, ct);
    }
}
