using Microsoft.EntityFrameworkCore;
using Wms.Common;

namespace Wms.Data;

public static class ApplicationPersistence
{
    internal static async Task<OperationResult> SaveChangesAndCommitAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var saved = await SaveChangesAsync(db, ct);
        if (saved.IsSuccess && db.Database.CurrentTransaction is { } transaction)
            await transaction.CommitAsync(ct);
        return saved;
    }

    public static async Task<OperationResult> SaveChangesAsync(
        ApplicationDbContext dbContext,
        CancellationToken ct)
    {
        try
        {
            await dbContext.SaveChangesAsync(ct);
            return OperationResult.Success();
        }
        catch (DbUpdateException exception)
            when (PersistenceConflictClassifier.TryClassify(exception, out var error))
        {
            return error;
        }
    }
}
