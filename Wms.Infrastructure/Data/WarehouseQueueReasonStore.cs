using Microsoft.EntityFrameworkCore;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

internal sealed class WarehouseQueueReasonStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IWarehouseQueueReasonStore
{
    public async Task<IReadOnlyList<WarehouseQueueDiscrepancyReason>> ListAsync(bool includeDeleted, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.WarehouseQueueDiscrepancyReasons.AsNoTracking()
            .Where(reason => includeDeleted || !reason.DeletionMark)
            .OrderBy(reason => reason.Name).ThenBy(reason => reason.Id)
            .ToArrayAsync(ct);
    }

    public async Task AddAsync(WarehouseQueueDiscrepancyReason reason, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.WarehouseQueueDiscrepancyReasons.Add(reason);
        await db.SaveChangesAsync(ct);
    }

    public async Task<OperationResult> ChangeAsync(Guid id, long expectedRevision,
        Func<WarehouseQueueDiscrepancyReason, OperationResult> change, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var reason = await db.WarehouseQueueDiscrepancyReasons.SingleOrDefaultAsync(item => item.Id == id, ct);
        if (reason is null)
            return OperationError.NotFound("Причина расхождения не найдена.");
        if (reason.OperationalRevision != expectedRevision)
            return OperationError.Conflict("Причина уже изменена. Откройте её заново.");

        var result = change(reason);
        if (!result.IsSuccess)
            return result;

        try
        {
            await db.SaveChangesAsync(ct);
            return OperationResult.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return OperationError.Conflict("Причина уже изменена. Откройте её заново.");
        }
    }
}
