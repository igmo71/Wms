using Microsoft.EntityFrameworkCore;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class StorageLocationLockCommandService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<OperationResult> LockManuallyAsync(
        Guid storageLocationId,
        string? reason,
        string userId,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        var location = (await InventoryLocationLock.AcquireAsync(dbContext, [storageLocationId], ct))
            .GetValueOrDefault(storageLocationId);

        if (location is null)
        {
            return OperationError.NotFound($"Складская позиция '{storageLocationId}' не найдена.");
        }

        if (location.DeletionMark
            || location.IsFolder
            || location.Warehouse is null
            || location.Warehouse.DeletionMark
            || location.Zone is null
            || location.Zone.DeletionMark)
        {
            return OperationError.Invalid(
                "Заблокировать можно только активную операционную складскую позицию.");
        }

        if (location.ActiveLock is not null)
        {
            return StorageLocationAvailability.LockedConflict(location);
        }

        var lockResult = StorageLocationLock.CreateManual(
            location.Id,
            reason,
            DateTimeOffset.UtcNow,
            userId);
        if (!lockResult.IsSuccess)
        {
            return lockResult.Error!;
        }

        location.AdvanceOperationalRevision();
        dbContext.StorageLocationLocks.Add(lockResult.Value!);
        await WarehouseEventStore.StageLocationFactsAsync(dbContext, "storage-location.manual-lock",
            location.Id, [location.Id], ct, userId.Trim());
        return await ApplicationPersistence.SaveChangesAndCommitAsync(dbContext, ct);
    }

    public async Task<OperationResult> UnlockManualAsync(
        Guid storageLocationId,
        string userId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || userId.Trim().Length > 36)
        {
            return OperationError.Invalid("Не удалось определить текущего пользователя.");
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        var location = (await InventoryLocationLock.AcquireAsync(dbContext, [storageLocationId], ct))
            .GetValueOrDefault(storageLocationId);

        if (location is null)
        {
            return OperationError.NotFound($"Складская позиция '{storageLocationId}' не найдена.");
        }

        if (location.ActiveLock is null)
        {
            return OperationError.Conflict(
                $"Ячейка {StorageLocationAvailability.GetAddress(location)} не заблокирована.");
        }

        if (location.ActiveLock.OwnerType != StorageLocationLockOwnerType.Manual)
        {
            return OperationError.Conflict(
                $"Ячейка {StorageLocationAvailability.GetAddress(location)} заблокирована документом и освобождается только его завершением или отменой.");
        }

        location.AdvanceOperationalRevision();
        dbContext.StorageLocationLocks.Remove(location.ActiveLock);
        await WarehouseEventStore.StageLocationFactsAsync(dbContext, "storage-location.manual-unlock",
            location.Id, [location.Id], ct, userId.Trim());
        return await ApplicationPersistence.SaveChangesAndCommitAsync(dbContext, ct);
    }
}
