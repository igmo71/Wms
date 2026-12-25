using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Replenishment;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed class AllocatePickingStart(
    CommandExecutor executor, IPickingAssemblyStore assemblies, IStockAvailabilityStore stock,
    BuildPickingRoute routeBuilder, TimeProvider clock, PickingSupplyCoordinator supply)
{
    private const string CommandType = "picking.assembly.start.allocate";

    public async Task<OperationResult> ExecuteAsync(StartPickingAssemblyRequest request,
        Guid warehouseId, CancellationToken ct)
    {
        var hash = CommandExecutor.ComputeHash($"{request.PickingAssemblyId:N}:{request.RequestId:N}");
        while (true)
        {
            using var activity = PickingTracing.Source.StartActivity("Allocate next picking assembly");
            activity?.SetTag("RequestedAssemblyId", request.PickingAssemblyId);
            activity?.SetTag("WarehouseId", warehouseId);
            var commandId = Guid.NewGuid();
            var allocated = await executor.ExecuteAsync(CommandType, commandId, hash, request.UserId,
                (session, token) => AllocateNextAsync(session, request, warehouseId, commandId, token),
                ct, commitTracing: PickingTracing.Source);
            if (!allocated.IsSuccess)
            {
                // A concurrent start can have issued this assembly while this request was waiting.
                var current = await assemblies.ReadStartStateAsync(request.PickingAssemblyId, ct);
                return current is { Status: PickingAssemblyStatus.InProgress }
                    && current.ResponsibleUserId == request.UserId.Trim()
                    ? OperationResult.Success() : allocated.Error!;
            }
            activity?.SetTag("AllocatedAssemblyId", allocated.Value);
            if (allocated.Value == request.PickingAssemblyId)
                return OperationResult.Success();
        }
    }

    private async Task<OperationResult<CommandExecutionResult>> AllocateNextAsync(
        ICommandExecutionContext session, StartPickingAssemblyRequest request,
        Guid warehouseId, Guid commandId, CancellationToken ct)
    {
        var selected = await assemblies.LoadNextReadyStartAsync(
            session, warehouseId, request.PickingAssemblyId, ct);
        if (!selected.IsSuccess)
            return selected.Error!;
        var selection = selected.Value!;
        if (selection.Requested is not { IsReadyForAllocation: true } requested
            || requested.ResponsibleUserId != request.UserId.Trim()
            || selection.Next is not { IsReadyForAllocation: true } assembly)
            return OperationError.Conflict("Готовность сборки изменилась. Повторите начало сборки.");

        var remaining = assembly.PlanLines.GroupBy(x => x.StockKeepingUnitId)
            .ToDictionary(x => x.Key, x => x.Sum(line => line.Quantity));
        var skuIds = remaining.Where(x => x.Value > 0).Select(x => x.Key).ToArray();
        foreach (var sku in skuIds.Order())
        {
            var reserved = await supply.ReserveAsync(session, warehouseId, sku, ct);
            if (!reserved.IsSuccess) return reserved.Error!;
        }
        var locations = selection.Locations;
        var byId = locations.ToDictionary(x => x.Location.Id);
        IReadOnlyList<StockAvailability> availability;
        using (var activity = PickingTracing.Source.StartActivity("Read picking stock availability"))
        {
            availability = await stock.ReadSkusAsync(session, warehouseId, skuIds, ct);
            activity?.SetTag("StockGroupCount", availability.Count);
        }
        if (availability.Any(x => x.AccountingQuantity > 0 && !byId.ContainsKey(x.Group.StorageLocationId)))
            return OperationError.Conflict("Состав ячеек с товаром изменился. Повторите начало сборки.");
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        OperationResult<PickingRoute> built;
        using (var activity = PickingTracing.Source.StartActivity("Build reserved picking route"))
        {
            built = routeBuilder.Execute(new PickingRouteRequest(assembly.Id, warehouseId, today,
                remaining, availability, locations.Select(x => x.Route).ToArray()));
            if (built.IsSuccess)
                activity?.SetTag("ReservationCount", built.Value!.Steps.Count);
        }
        if (!built.IsSuccess)
            return built.Error!;
        var route = built.Value!;

        foreach (var step in route.Steps)
        {
            var reservation = PickingRouteReservation.Create(assembly.Id, warehouseId,
                step.StorageLocationId, step.StockKeepingUnitId, step.ExpirationDate, step.Quantity);
            if (!reservation.IsSuccess)
                return reservation.Error!;
            session.Stage(reservation.Value!);
            if (step.DirectPalletPick)
                session.RegisterWarehouseLocationChange(step.StorageLocationId, step.StockKeepingUnitId);
        }
        foreach (var locationId in route.Steps.Select(x => x.StorageLocationId).Distinct())
            byId[locationId].Location.AdvanceOperationalRevision();
        if (route.Steps.Count > 0) assembly.AdvanceRouteRevision();

        var now = clock.GetUtcNow();
        var started = assembly.CompleteStart(now);
        if (!started.IsSuccess)
            return started.Error!;
        foreach (var sku in skuIds.Order())
        {
            var reconciled = await supply.ReconcileAsync(session, warehouseId, sku,
                request.UserId, now, ct);
            if (!reconciled.IsSuccess)
                return reconciled.Error!;
        }
        WarehouseEventPublisher.RecordStockChanged(session, warehouseId, skuIds, CommandType,
            assembly.Id, now, reconciled: true);
        var audit = WarehouseAuditEvent.Create("picking.assembly.start-stock-allocated", now,
            actorUserId: null, actionSource: "picking-start-queue", receivingOrderId: null,
            licensePlateNumberId: null, stockKeepingUnitId: null, receivingSourceDocumentId: null,
            beforeValuesJson: null, afterValuesJson: JsonSerializer.Serialize(new
            {
                ReservationCount = route.Steps.Count, StartRequestId = request.RequestId
            }),
            commandUserId: request.UserId, commandType: CommandType, requestId: commandId,
            pickingAssemblyId: assembly.Id);
        return audit.IsSuccess ? new CommandExecutionResult(assembly.Id, [audit.Value!]) : audit.Error!;
    }
}
