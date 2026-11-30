using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public interface IWarehouseQueueReasonStore
{
    Task<IReadOnlyList<WarehouseQueueDiscrepancyReason>> ListAsync(bool includeDeleted, CancellationToken ct);

    Task AddAsync(WarehouseQueueDiscrepancyReason reason, CancellationToken ct);

    Task<OperationResult> ChangeAsync(Guid id, long expectedRevision,
        Func<WarehouseQueueDiscrepancyReason, OperationResult> change, CancellationToken ct);
}

public sealed class WarehouseQueueReasonCatalog(WarehousePermission permission, IWarehouseQueueReasonStore store)
{
    public async Task<OperationResult<IReadOnlyList<WarehouseQueueDiscrepancyReason>>> ListAsync(
        string? userId, bool includeDeleted, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        return OperationResult<IReadOnlyList<WarehouseQueueDiscrepancyReason>>.Success(
            await store.ListAsync(includeDeleted, ct));
    }

    public async Task<OperationResult> SaveAsync(string? userId, Guid? id, long expectedRevision,
        string? name, WarehouseQueueReasonApplicability applicability, CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access;

        if (id is Guid reasonId)
            return await store.ChangeAsync(reasonId, expectedRevision, reason => reason.Change(name, applicability), ct);

        var created = WarehouseQueueDiscrepancyReason.Create(name, applicability);
        if (!created.IsSuccess)
            return created.Error!;

        await store.AddAsync(created.Value!, ct);
        return OperationResult.Success();
    }

    public async Task<OperationResult> MarkDeletedAsync(string? userId, Guid id, long expectedRevision,
        CancellationToken ct = default)
    {
        var access = await permission.RequireManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access;

        return await store.ChangeAsync(id, expectedRevision, reason => reason.MarkDeleted(), ct);
    }
}
