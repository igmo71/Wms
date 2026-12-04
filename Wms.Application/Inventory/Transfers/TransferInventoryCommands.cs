using System.Globalization;
using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Commands;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Inventory.Transfers;

public sealed record MoveDirectTransferCommand(Guid TransferId, Guid SourceLocationId, Guid DestinationLocationId,
    Guid SkuId, DateOnly? ExpirationDate, decimal Quantity);

public sealed record TransitTransferMovementCommand(Guid TransferId, Guid LocationId, Guid SkuId,
    DateOnly? ExpirationDate, decimal Quantity);

public sealed class TransferInventoryCommands(CommandExecutor executor, IInventoryTransferStore store,
    PostInventoryMovement.Handler posting, WarehousePermission permission, TimeProvider clock)
{
    public Task<OperationResult<Guid>> CreateDirectAsync(Guid warehouseId, CommandContext context,
        CancellationToken ct = default) =>
        ExecuteAsync("create-direct", warehouseId.ToString("N"), context, async (session, now, token) =>
        {
            if (!await store.IsActiveWarehouseAsync(session, warehouseId, token))
                return OperationError.NotFound("Действующий склад не найден.");

            return CreateDraft(session, warehouseId, null, context.UserId, now);
        }, ct);

    public Task<OperationResult<Guid>> OpenTransitAsync(Guid warehouseId, CommandContext context,
        CancellationToken ct = default) =>
        ExecuteAsync("open-transit", warehouseId.ToString("N"), context, async (session, now, token) =>
        {
            if (await store.LockActiveWarehouseAsync(session, warehouseId, token) is null)
                return OperationError.NotFound("Действующий склад не найден.");

            var assignment = await store.FindTransitAssignmentAsync(session, warehouseId, context.UserId, token);
            if (assignment is null)
            {
                var created = await CreateTransitAssignmentAsync(session, warehouseId, context.UserId, token);
                if (!created.IsSuccess)
                    return created.Error!;
                return CreateDraft(session, warehouseId, created.Value!.StorageLocationId, context.UserId, now);
            }

            var activeId = await store.FindActiveTransitTransferIdAsync(session, assignment.StorageLocationId, token);
            if (activeId is Guid id)
            {
                var active = await store.LockTransferAsync(session, id, token);
                if (active is { Status: InventoryTransferStatus.Draft or InventoryTransferStatus.InProgress })
                {
                    if (active.WarehouseId != warehouseId || active.CreatedBy != context.UserId)
                        return OperationError.Conflict("Транзитная ячейка занята другим перемещением.");
                    return DocumentEffect(active, resumed: true);
                }
            }

            if (await store.HasTransitStockAsync(session, warehouseId, assignment.StorageLocationId, token))
                return OperationError.Conflict("Транзитная ячейка содержит остаток ранее открытого перемещения.");

            return CreateDraft(session, warehouseId, assignment.StorageLocationId, context.UserId, now);
        }, ct);

    public Task<OperationResult<Guid>> MoveDirectAsync(MoveDirectTransferCommand command,
        CommandContext context, CancellationToken ct = default, bool allowTransitDocument = false)
    {
        var expiration = command.ExpirationDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "null";
        var payload = FormattableString.Invariant($"{command.TransferId:N}|{command.SourceLocationId:N}|{command.DestinationLocationId:N}|{command.SkuId:N}|{expiration}|{command.Quantity:G29}");
        return ChangeAsync("move-direct", command.TransferId, payload, context,
            async (session, transfer, now, token) =>
            {
                if (transfer.TransitStorageLocationId is not null && !allowTransitDocument)
                    return OperationError.Invalid("Выберите документ прямого перемещения.");

                var route = transfer.CreateDirectRoute(command.SourceLocationId, command.DestinationLocationId);
                if (!route.IsSuccess)
                    return route.Error!;

                return await PostAsync(session, transfer, route.Value!, command.SkuId, command.ExpirationDate,
                    command.Quantity, context.UserId, now, null, token);
            }, ct);
    }

    public Task<OperationResult<Guid>> LoadTransitAsync(TransitTransferMovementCommand command, CommandContext context,
        CancellationToken ct = default) => MoveTransitAsync(command, context, load: true, ct);

    public Task<OperationResult<Guid>> UnloadTransitAsync(TransitTransferMovementCommand command, CommandContext context,
        CancellationToken ct = default) => MoveTransitAsync(command, context, load: false, ct);

    public Task<OperationResult<Guid>> CompleteAsync(Guid transferId, CommandContext context,
        CancellationToken ct = default) =>
        ChangeAsync("complete", transferId, transferId.ToString("N"), context, async (session, transfer, now, token) =>
        {
            if (transfer.TransitStorageLocationId is Guid transitId
                && await store.HasTransitStockAsync(session, transfer.WarehouseId, transitId, token))
                return OperationError.Conflict("Перед завершением полностью разгрузите транзит.");

            var result = transfer.Complete(now, context.UserId);
            return result.IsSuccess ? DocumentEffect(transfer) : result.Error!;
        }, ct);

    public Task<OperationResult<Guid>> DeleteDraftAsync(Guid transferId, CommandContext context,
        CancellationToken ct = default) =>
        ChangeAsync("delete-draft", transferId, transferId.ToString("N"), context, async (session, transfer, _, token) =>
        {
            var result = transfer.ValidateDeletion();
            if (!result.IsSuccess)
                return result.Error!;
            if (transfer.TransitStorageLocationId is Guid transitId
                && await store.HasTransitStockAsync(session, transfer.WarehouseId, transitId, token))
                return OperationError.Conflict("Черновик можно удалить только с пустым транзитом.");

            store.RemoveDraft(session, transfer);
            return DocumentEffect(transfer);
        }, ct);

    private Task<OperationResult<Guid>> MoveTransitAsync(TransitTransferMovementCommand command, CommandContext context,
        bool load, CancellationToken ct)
    {
        var expiration = command.ExpirationDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "null";
        var payload = FormattableString.Invariant($"{command.TransferId:N}|{command.LocationId:N}|{command.SkuId:N}|{expiration}|{command.Quantity:G29}");
        return ChangeAsync(load ? "load-transit" : "unload-transit", command.TransferId, payload, context,
            async (session, transfer, now, token) =>
            {
                var route = load ? transfer.CreatePickRoute(command.LocationId) : transfer.CreatePutRoute(command.LocationId);
                if (!route.IsSuccess)
                    return route.Error!;

                return await PostAsync(session, transfer, route.Value!, command.SkuId, command.ExpirationDate,
                    command.Quantity, context.UserId, now, transfer.TransitStorageLocationId, token);
            }, ct);
    }

    private async Task<OperationResult<OperatorTransitLocation>> CreateTransitAssignmentAsync(
        ICommandExecutionContext session, Guid warehouseId, string userId, CancellationToken ct)
    {
        var zone = await store.FindTransitZoneAsync(session, warehouseId, ct);
        if (zone is null)
        {
            var created = Zone.Create(Guid.NewGuid(), warehouseId, OperatorTransitLocation.SystemZoneCode,
                "Транзит", ZoneType.Transit);
            if (!created.IsSuccess)
                return created.Error!;
            zone = created.Value!;
            session.Stage(zone);
        }
        if (zone.DeletionMark || zone.Code != OperatorTransitLocation.SystemZoneCode)
            return OperationError.Conflict("Системная зона Транзит недоступна на выбранном складе.");

        var details = StorageLocationDetails.Create("Транзит", false, LocationDimensions.Empty,
            LocationCoordinates.Empty, null, allowsMultipleSkus: true);
        if (!details.IsSuccess)
            return details.Error!;

        var locationId = Guid.NewGuid();
        var location = StorageLocation.Create(locationId, warehouseId, zone.Id, null, locationId.ToString("N"), details.Value!);
        if (!location.IsSuccess)
            return location.Error!;
        var assignment = OperatorTransitLocation.Create(zone, location.Value!, userId);
        if (!assignment.IsSuccess)
            return assignment.Error!;

        session.Stage(location.Value!);
        session.Stage(assignment.Value!);
        return assignment;
    }

    private static OperationResult<TransferEffect> CreateDraft(ICommandExecutionContext session, Guid warehouseId,
        Guid? transitLocationId, string userId, DateTimeOffset now)
    {
        var created = InventoryTransfer.Create(Guid.NewGuid(),
            now.LocalDateTime.ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture), now.LocalDateTime.Date,
            warehouseId, transitLocationId, now, userId);
        if (!created.IsSuccess)
            return created.Error!;

        var transfer = created.Value!;
        session.Stage(transfer);
        return DocumentEffect(transfer);
    }

    private async Task<OperationResult<TransferEffect>> PostAsync(ICommandExecutionContext session,
        InventoryTransfer transfer, InventoryTransferRoute route, Guid skuId, DateOnly? expirationDate,
        decimal quantity, string userId, DateTimeOffset now, Guid? transitLocationId, CancellationToken ct)
    {
        if (!WarehouseQuantity.IsPositive(quantity))
            return OperationError.Invalid("Укажите положительное количество с точностью до трёх знаков.");
        if (!await store.IsActiveSkuAsync(session, skuId, ct))
            return OperationError.NotFound("Действующий SKU не найден.");

        var line = await store.GetNextMovementLineAsync(session, transfer.Id, ct);
        var recorded = transfer.RecordMovement(now, userId);
        if (!recorded.IsSuccess)
            return recorded.Error!;

        var created = InventoryMovement.Create(Guid.NewGuid(), transfer.WarehouseId, route.SourceStorageLocationId,
            route.DestinationStorageLocationId, skuId, quantity, now, RecorderType.InventoryTransfer, transfer.Id,
            line, userId, expirationDate);
        if (!created.IsSuccess)
            return created.Error!;

        var movement = created.Value!;
        var result = await posting.HandleAsync(new(movement, InventoryPostingKind.InventoryTransfer, now,
            TransferTransitLocationId: transitLocationId), session, ct);
        if (!result.IsSuccess)
            return result.Error!;

        return new TransferEffect(movement.Id, transfer.Id, new
        {
            transfer.WarehouseId, route.SourceStorageLocationId, route.DestinationStorageLocationId,
            SkuId = skuId, ExpirationDate = expirationDate, Quantity = quantity, LineNumber = line
        }, movement.Id, skuId, route.DestinationStorageLocationId);
    }

    private Task<OperationResult<Guid>> ChangeAsync(string action, Guid transferId, string payload,
        CommandContext context, Func<ICommandExecutionContext, InventoryTransfer, DateTimeOffset,
            CancellationToken, Task<OperationResult<TransferEffect>>> change, CancellationToken ct) =>
        ExecuteAsync(action, payload, context, async (session, now, token) =>
        {
            var transfer = await store.LockTransferAsync(session, transferId, token);
            if (transfer is null)
                return OperationError.NotFound("Перемещение не найдено.");
            if (transfer.TransitStorageLocationId is Guid transitId)
            {
                if (transfer.CreatedBy != context.UserId)
                    return OperationError.NotFound("Перемещение не найдено.");
                var assignment = await store.FindTransitAssignmentAsync(session, transfer.WarehouseId, context.UserId, token);
                if (assignment?.StorageLocationId != transitId)
                    return OperationError.Conflict("Документ не связан с транзитной ячейкой оператора на этом складе.");
            }

            return await change(session, transfer, now, token);
        }, ct);

    private Task<OperationResult<Guid>> ExecuteAsync(string action, string payload, CommandContext context,
        Func<ICommandExecutionContext, DateTimeOffset, CancellationToken, Task<OperationResult<TransferEffect>>> execute,
        CancellationToken ct)
    {
        var commandType = $"inventory-transfer.{action}";
        return executor.ExecuteAsync(commandType, context.RequestId, CommandExecutor.ComputeHash(payload), context.UserId,
            async (session, token) =>
            {
                var access = await permission.RequireOperatorAsync(context.UserId, token);
                if (!access.IsSuccess)
                    return access.Error!;

                var now = clock.GetUtcNow();
                var result = await execute(session, now, token);
                if (!result.IsSuccess)
                    return result.Error!;

                var effect = result.Value!;
                var audit = WarehouseAuditEvent.Create(commandType, now, context.UserId, null, null, null,
                    effect.SkuId, null, null,
                    JsonSerializer.Serialize(new { InventoryTransferId = effect.TransferId, effect.Details }),
                    effect.MovementId is Guid movementId ? [movementId] : null,
                    commandUserId: context.UserId, commandType: commandType, requestId: context.RequestId,
                    storageLocationId: effect.LocationId, inventoryTransferId: effect.TransferId);
                if (!audit.IsSuccess)
                    return audit.Error!;

                return new CommandExecutionResult(effect.ResourceId, [audit.Value!]);
            }, ct);
    }

    private static TransferEffect DocumentEffect(InventoryTransfer transfer, bool resumed = false) =>
        new(transfer.Id, transfer.Id, new
        {
            transfer.WarehouseId, transfer.Number, transfer.Status, transfer.TransitStorageLocationId, Resumed = resumed
        });

    private sealed record TransferEffect(Guid ResourceId, Guid TransferId, object Details,
        Guid? MovementId = null, Guid? SkuId = null, Guid? LocationId = null);
}
