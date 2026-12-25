using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Commands;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.StorageLocations;

public interface IStorageLocationSkuMixingStore
{
    Task<StorageLocation?> LockLocationAsync(ICommandExecutionContext session,
        Guid locationId, CancellationToken ct);

    Task<bool> HasMultipleNonzeroSkusAsync(ICommandExecutionContext session,
        Guid warehouseId, Guid locationId, CancellationToken ct);
}

public sealed class SetStorageLocationSkuMixing(CommandExecutor executor, IStorageLocationSkuMixingStore store,
    WarehousePermission permission, TimeProvider clock)
{
    public Task<OperationResult<Guid>> ExecuteAsync(Guid locationId, bool allowed, CommandContext context,
        CancellationToken ct = default)
    {
        const string commandType = "storage-location.set-sku-mixing";
        var hash = CommandExecutor.ComputeHash(JsonSerializer.Serialize(new { locationId, allowed }));
        return executor.ExecuteAsync(commandType, context.RequestId, hash, context.UserId, async (session, token) =>
        {
            var access = await permission.RequireManagerAsync(context.UserId, token);
            if (!access.IsSuccess)
                return access.Error!;

            var location = await store.LockLocationAsync(session, locationId, token);
            if (location is null)
                return OperationError.NotFound("Ячейка не найдена.");
            if (location.IsFolder || location.DeletionMark || location.Warehouse is not { DeletionMark: false }
                || location.Zone is not { DeletionMark: false, Type: ZoneType.Storage or ZoneType.Reserve }
                || location.Zone.WarehouseId != location.WarehouseId)
                return OperationError.Invalid("Выберите активную ячейку Комплектации или Хранения.");
            if (!allowed && await store.HasMultipleNonzeroSkusAsync(session, location.WarehouseId, location.Id, token))
                return OperationError.Conflict("Нельзя запретить смешение, пока в ячейке есть остатки разных SKU.");

            var previous = location.AllowsMultipleSkus;
            location.SetSkuMixing(allowed);
            if (previous != allowed)
                session.RegisterWarehouseLocationChange(location.Id);
            var audit = WarehouseAuditEvent.Create(commandType, clock.GetUtcNow(), context.UserId,
                null, null, null, null, null,
                JsonSerializer.Serialize(new { AllowsMultipleSkus = previous }),
                JsonSerializer.Serialize(new { AllowsMultipleSkus = allowed }), null,
                commandUserId: context.UserId, commandType: commandType, requestId: context.RequestId,
                storageLocationId: location.Id);
            return audit.IsSuccess ? new CommandExecutionResult(location.Id, [audit.Value!]) : audit.Error!;
        }, ct);
    }
}
