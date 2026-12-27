using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Commands;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Inventory.Transfers;

public sealed record DirectTransferLine(Guid SkuId, DateOnly? ExpirationDate, decimal Quantity);

public sealed record ConfirmDirectTransfer(Guid WarehouseId, Guid SourceId, string SourceVersion,
    Guid DestinationId, IReadOnlyList<DirectTransferLine> Lines);

public sealed record TransferDestinationRejected(OperationErrorType Type, string Message)
    : OperationError(Type, Message);

public sealed class TransferInventoryCommands(CommandExecutor executor, IInventoryTransferStore store,
    PostInventoryMovement.Handler posting, WarehousePermission permission, TimeProvider clock)
{
    private const string CommandType = "inventory-transfer.confirm";

    public async Task<OperationResult<Guid>> ConfirmAsync(ConfirmDirectTransfer request, CommandContext context,
        CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(context.UserId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        if (request.WarehouseId == Guid.Empty || request.SourceId == Guid.Empty || request.DestinationId == Guid.Empty
            || request.SourceId == request.DestinationId || string.IsNullOrWhiteSpace(request.SourceVersion)
            || request.Lines is not { Count: > 0 } || request.Lines.Any(x =>
                x is null || x.SkuId == Guid.Empty || !WarehouseQuantity.IsPositive(x.Quantity))
            || request.Lines.DistinctBy(x => (x.SkuId, x.ExpirationDate)).Count() != request.Lines.Count)
            return OperationError.Invalid("Выберите разные ячейки и укажите положительное количество для каждой группы товара.");

        var normalized = request with { Lines = request.Lines.OrderBy(x => x.SkuId).ThenBy(x => x.ExpirationDate).ToArray() };
        var hash = CommandExecutor.ComputeHash(JsonSerializer.Serialize(normalized));
        return await executor.ExecuteAsync(CommandType, context.RequestId, hash, context.UserId,
            (session, token) => PostAsync(normalized, context, session, token), ct);
    }

    private async Task<OperationResult<CommandExecutionResult>> PostAsync(ConfirmDirectTransfer request,
        CommandContext context, ICommandExecutionContext session, CancellationToken ct)
    {
        var locations = await store.LockLocationsAsync(session, request.SourceId, request.DestinationId, ct);
        var source = locations.GetValueOrDefault(request.SourceId);
        if (source is null || !TransferSource.IsPhysical(source, request.WarehouseId))
            return OperationError.Invalid("Выберите действующую исходную ячейку Комплектации или Хранения на выбранном складе.");
        if (source.ActiveLock is not null)
            return OperationError.Conflict($"Исходная ячейка {source.DisplayAddress} удерживается другой операцией.");

        var stock = await store.ReadSourceAsync(session, request.WarehouseId, source.Id, ct);
        if (request.SourceVersion != TransferSource.ComputeVersion(request.WarehouseId, source.Id, stock))
            return OperationError.Conflict("Состав или доступный остаток источника изменился. Обновите содержимое ячейки.");
        var quantities = stock.ToDictionary(x => (x.Sku.Id, x.ExpirationDate), x => x.AvailableQuantity);
        if (request.Lines.Any(x => x.Quantity > quantities.GetValueOrDefault((x.SkuId, x.ExpirationDate))))
            return OperationError.Conflict("Количество превышает доступный остаток выбранной группы.");

        var destination = locations.GetValueOrDefault(request.DestinationId);
        if (destination is null || !TransferSource.IsPhysical(destination, request.WarehouseId))
            return new TransferDestinationRejected(OperationErrorType.Invalid,
                "Выберите действующую ячейку назначения Комплектации или Хранения на выбранном складе.");
        if (destination.ActiveLock is not null)
            return new TransferDestinationRejected(OperationErrorType.Conflict,
                $"Ячейка назначения {destination.DisplayAddress} удерживается другой операцией.");

        if (!destination.AllowsMultipleSkus)
        {
            var balances = await store.ReadDestinationAsync(session, request.WarehouseId, destination.Id, ct);
            var result = balances.ToDictionary(x => (x.SkuId, x.ExpirationDate), x => x.Quantity);
            foreach (var line in request.Lines)
            {
                var key = (line.SkuId, line.ExpirationDate);
                result[key] = result.GetValueOrDefault(key) + line.Quantity;
            }

            if (result.Where(x => x.Value != 0).Select(x => x.Key.SkuId).Distinct().Skip(1).Any())
                return new TransferDestinationRejected(OperationErrorType.Conflict,
                    $"В ячейке {destination.DisplayAddress} запрещено хранить несколько SKU.");
        }

        var now = clock.GetUtcNow();
        var created = InventoryTransfer.Create(Guid.NewGuid(), request.WarehouseId, now, context.UserId);
        if (!created.IsSuccess)
            return created.Error!;
        var transfer = created.Value!;
        session.Stage(transfer);

        var movementIds = new List<Guid>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            var movement = InventoryMovement.Create(Guid.NewGuid(), request.WarehouseId, source.Id, destination.Id,
                line.SkuId, line.Quantity, now, RecorderType.InventoryTransfer, transfer.Id, movementIds.Count + 1,
                context.UserId, line.ExpirationDate);
            if (!movement.IsSuccess)
                return movement.Error!;

            var posted = await posting.HandleAsync(new(movement.Value!, InventoryPostingKind.InventoryTransfer, now),
                session, ct);
            if (!posted.IsSuccess)
                return posted.Error!;
            movementIds.Add(movement.Value!.Id);
        }

        var audit = WarehouseAuditEvent.Create(CommandType, now, context.UserId, null, null, null, null, null, null,
            JsonSerializer.Serialize(new
            {
                InventoryTransferId = transfer.Id,
                transfer.Number,
                request.WarehouseId,
                request.SourceId,
                request.DestinationId,
                LineCount = movementIds.Count
            }),
            movementIds, commandUserId: context.UserId, commandType: CommandType, requestId: context.RequestId,
            storageLocationId: destination.Id, inventoryTransferId: transfer.Id);
        return audit.IsSuccess ? new CommandExecutionResult(transfer.Id, [audit.Value!]) : audit.Error!;
    }
}
