using Microsoft.EntityFrameworkCore;
using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

internal sealed class CatalogStore(IDbContextFactory<ApplicationDbContext> contextFactory) :
    ICatalogStore<DeliveryDirection>, ICatalogStore<Partner>, ICatalogStore<Individual>,
    ICatalogStore<OrganizationalUnit>, ICatalogStore<UnitOfMeasure>
{
    async Task<OperationResult> ICatalogStore<DeliveryDirection>.SaveAsync(
        IReadOnlyCollection<DeliveryDirection> items, CancellationToken ct)
    {
        foreach (var item in items)
            await SaveEntitiesAsync([item], direction => direction.Id, ct);

        return OperationResult.Success();
    }

    Task<OperationResult> ICatalogStore<Partner>.SaveAsync(
        IReadOnlyCollection<Partner> items, CancellationToken ct) =>
        SaveEntitiesAsync(items, item => item.Id, ct);

    Task<OperationResult> ICatalogStore<Individual>.SaveAsync(
        IReadOnlyCollection<Individual> items, CancellationToken ct) =>
        SaveEntitiesAsync(items, item => item.Id, ct);

    Task<OperationResult> ICatalogStore<OrganizationalUnit>.SaveAsync(
        IReadOnlyCollection<OrganizationalUnit> items, CancellationToken ct) =>
        SaveEntitiesAsync(items, item => item.Id, ct);

    Task<OperationResult> ICatalogStore<UnitOfMeasure>.SaveAsync(
        IReadOnlyCollection<UnitOfMeasure> items, CancellationToken ct) =>
        SaveEntitiesAsync(items, item => item.Id, ct);

    private async Task<OperationResult> SaveEntitiesAsync<T>(
        IReadOnlyCollection<T> items, System.Linq.Expressions.Expression<Func<T, Guid>> keySelector,
        CancellationToken ct) where T : class
    {
        if (items.Count == 0)
            return OperationResult.Success();

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var catalog = db.Set<T>();
        var key = keySelector.Compile();
        var incomingIds = items.Select(key).ToArray();
        var existing = await catalog.Select(keySelector)
            .Where(id => incomingIds.Contains(id))
            .ToHashSetAsync(ct);

        foreach (var item in items)
        {
            if (existing.Contains(key(item)))
                catalog.Update(item);
            else
                catalog.Add(item);
        }

        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }
}
