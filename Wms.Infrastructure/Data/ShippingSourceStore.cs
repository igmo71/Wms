using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Picking;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class ShippingSourceStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IShippingSourceStore
{
    public Task<OperationResult<IAsyncDisposable>> AcquireAsync(Guid refKey, CancellationToken ct) =>
        OneSDocumentExchangeLock.AcquireAsync(contextFactory, refKey,
            "Сверка этого ордера 1С уже выполняется. Повторите позже.", ct);

    public async Task<OperationResult<Guid>> SaveAsync(
        ShippingOrderImportSnapshot source, string rawDocumentJson,
        IReadOnlyDictionary<Guid, decimal> planBySku,
        DateTimeOffset checkedAtUtc, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Save shipping source projection");
        activity?.SetTag("RefKey", source.Id);
        activity?.SetTag("ShippingLineCount", source.Items.Count);
        activity?.SetTag("BasisLineCount", source.BaseItems.Count);
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, ct);

        var skuIds = source.Items.Select(x => x.StockKeepingUnitId)
            .Concat(source.BaseItems.Select(x => x.StockKeepingUnitId))
            .Distinct().ToArray();
        var knownSkuIds = await db.StockKeepingUnits.AsNoTracking()
            .Where(x => skuIds.Contains(x.Id)).Select(x => x.Id).ToArrayAsync(ct);
        if (knownSkuIds.Length != skuIds.Length)
            return OperationError.NotFound("Один или несколько SKU расходного документа 1С отсутствуют в WMS.");

        ShippingOrder? order;
        using (PickingTracing.Source.StartActivity("Load shipping order and lines"))
        {
            order = await db.ShippingOrders
                .Include(x => x.Items).Include(x => x.BaseItems)
                .AsSplitQuery()
                .SingleOrDefaultAsync(x => x.Id == source.Id, ct);
        }
        var oldQueue = order?.Queue;
        const WarehouseQueueOrderKind queueKind = WarehouseQueueOrderKind.Shipping;
        var queueTab = source.Status switch
        {
            ShippingOrderStatus.Prepared => WarehouseQueueTab.Initial,
            ShippingOrderStatus.ReadyForPicking => WarehouseQueueTab.Working,
            _ => (WarehouseQueueTab?)null
        };
        if (queueTab is { } processingTab)
        {
            var returned = await WarehouseQueueSourceAudit.RecordReturnAsync(db, queueKind, source.Id, source.WarehouseId,
                source.Number, WarehouseQueueStatus.ForTab(queueKind, processingTab), order?.Status == ShippingOrderStatus.Shipped,
                order?.LastSourceCheckAtUtc, checkedAtUtc, ct);
            if (!returned.IsSuccess)
                return returned.Error!;
        }
        if (order is null)
        {
            var created = ShippingOrder.Create(source, checkedAtUtc);
            if (!created.IsSuccess)
                return created.Error!;
            order = created.Value!;
            db.ShippingOrders.Add(order);
        }
        else
        {
            var applied = order.ApplyCurrentSource(source, checkedAtUtc);
            if (!applied.IsSuccess)
                return applied.Error!;
        }

        var recorded = order.RecordSourceCheck(rawDocumentJson, null, checkedAtUtc);
        if (!recorded.IsSuccess)
            return recorded.Error!;

        var link = await db.PickingAssemblySourceLinks.AsNoTracking()
            .Where(x => x.ShippingOrderId == source.Id && x.DetachedAtUtc == null)
            .Select(x => new { x.PickingAssemblyId })
            .SingleOrDefaultAsync(ct);
        if (link is not null)
        {
            if (oldQueue is { } queue && queue != order.Queue)
            {
                var affected = await db.PickingAssemblies.AsNoTracking()
                    .Where(x => x.Id == link.PickingAssemblyId && x.Status == PickingAssemblyStatus.InProgress)
                    .SelectMany(x => x.PlanLines.Where(line => line.Quantity > 0),
                        (assembly, line) => new { assembly.WarehouseId, SkuId = line.StockKeepingUnitId })
                    .Distinct().ToArrayAsync(ct);
                WarehouseEventStore.StageFacts(db, "picking.source.priority.changed", order.Id,
                    affected.Select(x => (x.WarehouseId, x.SkuId)), checkedAtUtc, "shipping-source-sync");
            }
            using var draftActivity = PickingTracing.Source.StartActivity("Check for picking draft refresh");
            draftActivity?.SetTag("AssemblyId", link.PickingAssemblyId);
            var assembly = await db.PickingAssemblies
                .Include(x => x.SourceLinks).Include(x => x.PlanLines)
                .AsSplitQuery()
                .SingleOrDefaultAsync(x => x.Id == link.PickingAssemblyId
                    && x.Status == PickingAssemblyStatus.Draft && x.WarehouseId == source.WarehouseId, ct);
            draftActivity?.SetTag("FoundDraft", assembly is not null);
            if (assembly is not null)
            {
                var existingSkuIds = assembly.PlanLines
                    .Where(x => x.ShippingOrderId == source.Id)
                    .Select(x => x.StockKeepingUnitId).ToHashSet();
                var refreshed = assembly.RefreshDraftSourcePlan(
                    source.Id, rawDocumentJson, planBySku);
                if (!refreshed.IsSuccess)
                    return refreshed.Error!;
                db.PickingAssemblyPlanLines.AddRange(assembly.PlanLines.Where(x =>
                    x.ShippingOrderId == source.Id
                    && !existingSkuIds.Contains(x.StockKeepingUnitId)));
            }
        }

        using (PickingTracing.Source.StartActivity("Commit shipping source projection"))
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        activity?.SetStatus(ActivityStatusCode.Ok);
        return source.Id;
    }

    public async Task RecordFailureAsync(Guid refKey, string? rawDocumentJson,
        string error, DateTimeOffset checkedAtUtc, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var order = await db.ShippingOrders.SingleOrDefaultAsync(x => x.Id == refKey, ct);
        if (order is null)
            return;

        var recorded = order.RecordSourceCheck(rawDocumentJson,
            error.Length <= 2000 ? error : error[..2000], checkedAtUtc);
        if (recorded.IsSuccess)
            await db.SaveChangesAsync(ct);
    }
}
