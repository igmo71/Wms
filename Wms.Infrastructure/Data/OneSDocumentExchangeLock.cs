using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wms.Common;

namespace Wms.Data;

internal static class OneSDocumentExchangeLock
{
    internal static Task<OperationResult<IAsyncDisposable>> AcquireAsync(
        IDbContextFactory<ApplicationDbContext> contextFactory, Guid refKey, string busyMessage, CancellationToken ct) =>
        AcquireSessionAsync(contextFactory, $"wms:shipping:{refKey:N}", busyMessage, ct);

    internal static async Task<OperationResult<IAsyncDisposable>> AcquireSessionAsync(
        IDbContextFactory<ApplicationDbContext> contextFactory, string resource, string busyMessage, CancellationToken ct,
        int timeoutMs = 0)
    {
        var db = await contextFactory.CreateDbContextAsync(ct);
        try
        {
            await db.Database.OpenConnectionAsync(ct);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = @resource,
                    @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @timeout;
                SELECT @result;
                """;
            command.Parameters.Add(new SqlParameter("@resource", resource));
            command.Parameters.Add(new SqlParameter("@timeout", timeoutMs));
            var result = (int)(await command.ExecuteScalarAsync(ct)
                ?? throw new InvalidOperationException("Блокировка обмена с 1С не вернула результат."));
            if (result < 0)
            {
                await db.DisposeAsync();
                return OperationError.Conflict(busyMessage);
            }

            return OperationResult<IAsyncDisposable>.Success(new Lease(db, resource));
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private sealed class Lease(ApplicationDbContext db, string resource) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
                command.Parameters.Add(new SqlParameter("@resource", resource));
                await command.ExecuteNonQueryAsync();
            }
            finally
            {
                await db.DisposeAsync();
            }
        }
    }
}
