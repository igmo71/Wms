using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Wms.Data;

public sealed class ApplicationUserQueryService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<(string DisplayName, string Email)[]> GetLoginAccountsAsync(
        bool warehouseWorkOnly = false, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var query = dbContext.Users
            .AsNoTracking()
            .Where(user => user.EmailConfirmed && user.Email != null && user.Email != ""
                && (!user.LockoutEnabled || user.LockoutEnd != DateTimeOffset.MaxValue));
        if (warehouseWorkOnly)
        {
            query = query.Where(user => (from membership in dbContext.UserRoles
                join role in dbContext.Roles on membership.RoleId equals role.Id
                where membership.UserId == user.Id
                    && (role.Name == ApplicationRoles.Operator || role.Name == ApplicationRoles.Manager)
                select membership).Any());
        }

        var accounts = await query
            .Select(user => new { user.DisplayName, Email = user.Email! })
            .ToListAsync(ct);

        var nameComparer = StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), ignoreCase: true);
        return accounts
            .Select(account => (DisplayName: string.IsNullOrWhiteSpace(account.DisplayName)
                ? "Имя не указано"
                : account.DisplayName, account.Email))
            .OrderBy(account => account.DisplayName, nameComparer)
            .ThenBy(account => account.Email, StringComparer.OrdinalIgnoreCase)
            .ThenBy(account => account.Email, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<IReadOnlyDictionary<string, string>> GetUserNamesAsync(
        IEnumerable<string?> userIds,
        CancellationToken ct = default)
    {
        var ids = userIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct()
            .ToArray();

        if (ids.Length == 0)
            return new Dictionary<string, string>();

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        return await dbContext.Users
            .AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(
                x => x.Id,
                x => string.IsNullOrWhiteSpace(x.DisplayName)
                    ? x.UserName ?? x.Id
                    : x.DisplayName,
                ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(
        IEnumerable<string?> userIds,
        CancellationToken ct = default)
    {
        var ids = userIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct()
            .ToArray();

        if (ids.Length == 0)
            return new Dictionary<string, string>();

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        return await dbContext.Users
            .AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(
                x => x.Id,
                x => string.IsNullOrWhiteSpace(x.DisplayName)
                    ? "Имя не указано"
                    : x.DisplayName,
                ct);
    }
}
