using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

internal sealed class WarehouseQueueQueryStore(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IReceivingSourceParser receivingParser,
    IShippingStoredSnapshotParser shippingParser) : IWarehouseQueueQueryStore
{
    public async Task<IReadOnlyList<WarehouseQueueOrderSummary>> ListAsync(
        IReadOnlyList<WarehouseQueueWarehouse> warehouses, WarehouseQueueOrderKind kind, WarehouseQueueTab tab,
        string? number, CancellationToken ct)
    {
        if (warehouses.Count == 0)
            return [];

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var status = WarehouseQueueStatus.ForTab(kind, tab);
        Dictionary<(Guid RefKey, Guid WarehouseId), DateTimeOffset?> completionTimes = [];
        if (tab != WarehouseQueueTab.Initial)
        {
            var warehouseIds = warehouses.Select(warehouse => warehouse.Id).ToArray();
            completionTimes = await db.WarehouseQueueTransitions.AsNoTracking()
                .Where(item => item.Kind == kind && item.Action == WarehouseQueueTransitionAction.Complete
                    && warehouseIds.Contains(item.WarehouseId)
                    && !db.WarehouseQueueTransitions.Any(later => later.Kind == item.Kind && later.RefKey == item.RefKey
                        && later.CycleNumber > item.CycleNumber))
                .Select(item => new { item.RefKey, item.WarehouseId, item.ConfirmedAtUtc })
                .ToDictionaryAsync(item => (item.RefKey, item.WarehouseId), item => item.ConfirmedAtUtc, ct);
        }

        var hideLinkedReceivingOrdersOnMonitor = tab == WarehouseQueueTab.Initial
            && warehouses.Any(warehouse => warehouse.Mode == WarehouseQueueMode.Monitor);
        var orders = await ReadOrdersAsync(db, warehouses.ToDictionary(warehouse => warehouse.Id), kind, null, ct,
            IsVisible, hideLinkedReceivingOrdersOnMonitor);
        var visible = orders.Select(order =>
        {
            var summary = order.Summary;
            return completionTimes.TryGetValue((summary.RefKey, summary.WarehouseId), out var at)
                ? order with { Summary = summary with { CompletedAtUtc = at, CompletionPending = at is null } }
                : order;
        });

        var selected = tab == WarehouseQueueTab.Completed
            ? visible.OrderByDescending(order => order.Summary.CompletedAtUtc?.LocalDateTime ?? order.Summary.Date)
                .ThenByDescending(order => order.Summary.RefKey).Take(50).ToArray()
            : visible.OrderBy(order => kind == WarehouseQueueOrderKind.Shipping && order.Summary.QueueType == "ЖиваяОчередь"
                    ? order.Summary.Date ?? DateTime.MaxValue
                    : order.Summary.DueAt ?? DateTime.MaxValue)
                .ThenBy(order => order.Summary.Date ?? DateTime.MaxValue)
                .ThenBy(order => order.Summary.RefKey).ToArray();

        if (selected.Length == 0)
            return [];

        var skuIds = selected.SelectMany(order => order.Lines).Select(line => line.SkuRefKey).OfType<Guid>().Distinct().ToArray();
        var skus = await db.StockKeepingUnits.AsNoTracking().Where(sku => skuIds.Contains(sku.Id))
            .ToDictionaryAsync(sku => sku.Id, ct);
        var partyNames = await ReadPartyNamesAsync(db, selected, ct);
        var deliveryDirectionNames = await ReadDeliveryDirectionNamesAsync(db, selected, ct);
        return selected.Select(order =>
        {
            var weights = order.Lines.Select(line => LineWeight(line.Fact ?? line.Plan, line.PackageRefKey,
                line.SkuRefKey is Guid id ? skus.GetValueOrDefault(id) : null)).ToArray();
            return WithDisplayNames(order, partyNames, deliveryDirectionNames) with
            {
                Comment = order.Comment,
                KnownWeightKg = weights.Any(weight => weight.HasValue) ? weights.Sum() : null,
                IsWeightComplete = weights.All(weight => weight.HasValue)
            };
        }).ToArray();

        bool IsVisible(WarehouseQueueOrderSummary order)
        {
            if (!string.IsNullOrEmpty(number) && order.Number?.Contains(number, StringComparison.OrdinalIgnoreCase) != true)
                return false;

            var completionPending = completionTimes.TryGetValue((order.RefKey, order.WarehouseId), out var at) && at is null;
            return completionPending
                ? tab == WarehouseQueueTab.Working && (order.Status == status
                    || order.Status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Completed))
                : order.Status == status;
        }
    }

    public async Task<WarehouseQueueOrderDetails?> FindAsync(
        WarehouseQueueWorkspaceInfo workspace, WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct)
    {
        if (workspace.Warehouses.Count == 0)
            return null;

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var orders = await ReadOrdersAsync(db, workspace.Warehouses.ToDictionary(warehouse => warehouse.Id), kind, refKey, ct);
        if (orders.SingleOrDefault() is not { } order)
            return null;

        var isStoreSession = workspace.DefaultWarehouse is { Mode: WarehouseQueueMode.Store } assignedWarehouse
            && assignedWarehouse.Id == order.Summary.WarehouseId;
        var initial = order.Summary.Status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Initial);
        var working = order.Summary.Status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working);
        var completed = order.Summary.Status == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Completed);
        TransitionRead[] transitions = isStoreSession || completed
            ? await db.WarehouseQueueTransitions.AsNoTracking()
                .Where(item => item.Kind == kind && item.RefKey == refKey
                    && item.WarehouseId == order.Summary.WarehouseId
                    && (isStoreSession || item.ConfirmedAtUtc != null))
                .OrderByDescending(item => item.CycleNumber).ThenByDescending(item => item.Action).Take(2)
                .Select(item => new TransitionRead(item.Id, item.CycleNumber, item.Action, item.Stage, item.LastError,
                    item.ConfirmedAtUtc, item.OperatorUserId, item.SessionUserId,
                    working && item.Action == WarehouseQueueTransitionAction.Start ? item.ConfirmedSourceJson : null,
                    item.Action == WarehouseQueueTransitionAction.Complete ? item.TargetJson : null,
                    item.PatchRequestedAtUtc, item.PatchConfirmedAtUtc, item.PostRequestedAtUtc))
                .ToArrayAsync(ct)
            : [];
        var cycleNumber = transitions.FirstOrDefault()?.CycleNumber ?? 1;
        var start = transitions.SingleOrDefault(item => item.CycleNumber == cycleNumber
            && item.Action == WarehouseQueueTransitionAction.Start);
        var completion = transitions.SingleOrDefault(item => item.CycleNumber == cycleNumber
            && item.Action == WarehouseQueueTransitionAction.Complete);
        if (isStoreSession && (initial || working)
            && (completion?.Stage == WarehouseQueueTransitionStage.Confirmed
                || completion is null && start is { Stage: WarehouseQueueTransitionStage.Confirmed }
                    && await db.WarehouseAuditEvents.AnyAsync(item => item.WarehouseQueueTransitionId == start.Id
                        && item.EventType == WarehouseQueueTransition.SourceReturnedEventType, ct)))
        {
            cycleNumber++;
            start = null;
            completion = null;
        }
        var newCompletion = isStoreSession && working && completion is null
            && (start is null || start.Stage == WarehouseQueueTransitionStage.Confirmed);
        (StoredLine? Before, StoredLine? After)[] changes = [];
        string? reviewError = null;
        if (newCompletion && start?.PrintedJson is { } printedJson)
        {
            var comparison = ComparePrintedPlan(kind, refKey, printedJson, order.Lines);
            changes = comparison.Value ?? [];
            reviewError = comparison.Error?.Message;
        }
        var savedTarget = completion?.CompletionTargetJson is { } targetJson
            ? WarehouseQueueCompletionTarget.Read(targetJson)
            : null;
        var savedPlan = completed || completion?.ConfirmedAtUtc is null ? savedTarget?.Value?.Plan : null;
        var sourceLines = savedPlan is null ? order.Lines : savedPlan.Lines.Select(line => new StoredLine(
            line.LineNumber, line.SkuRefKey, line.PackageRefKey, line.PlanQuantity, line.FactQuantity, null, true)
            { ReasonName = line.ReasonName }).ToArray();

        var partyNames = await ReadPartyNamesAsync(db, orders, ct);
        var deliveryDirectionNames = await ReadDeliveryDirectionNamesAsync(db, orders, ct);

        var skuIds = sourceLines.Select(line => line.SkuRefKey)
            .Concat(changes.SelectMany(change => new[] { change.Before?.SkuRefKey, change.After?.SkuRefKey }))
            .OfType<Guid>().Distinct().ToArray();
        var skus = await db.StockKeepingUnits.AsNoTracking().Include(sku => sku.BaseUnitOfMeasure)
            .Where(sku => skuIds.Contains(sku.Id)).ToDictionaryAsync(sku => sku.Id, ct);
        var lines = sourceLines.OrderBy(line => line.Number).Select(line =>
        {
            var sku = line.SkuRefKey is Guid id ? skus.GetValueOrDefault(id) : null;
            var unit = line.PackageRefKey == Guid.Empty ? sku?.BaseUnitOfMeasure : null;
            var unitLabel = unit?.Description;
            if (string.IsNullOrWhiteSpace(unitLabel))
                unitLabel = unit?.Name;
            var planWeightKg = LineWeight(line.Plan, line.PackageRefKey, sku);
            var weightKg = line.Fact is { } fact ? LineWeight(fact, line.PackageRefKey, sku) : planWeightKg;
            return new WarehouseQueueOrderLine(line.Number, line.SkuRefKey, line.PackageRefKey,
                sku?.ArticleNumber, sku?.Name, line.Plan, line.Fact,
                string.IsNullOrWhiteSpace(unitLabel) ? null : unitLabel,
                weightKg, line.Error)
            {
                SkuCode = sku?.Code,
                HasSourceLineNumber = line.HasSourceLineNumber,
                PlanWeightKg = planWeightKg,
                ReasonName = line.ReasonName
            };
        }).ToArray();

        var applicable = kind == WarehouseQueueOrderKind.Receiving
            ? WarehouseQueueReasonApplicability.Receiving : WarehouseQueueReasonApplicability.Shipping;
        WarehouseQueueReasonOption[] reasons = newCompletion && reviewError is null
            ? await db.WarehouseQueueDiscrepancyReasons.AsNoTracking()
                .Where(reason => !reason.DeletionMark && (reason.Applicability == applicable
                    || reason.Applicability == WarehouseQueueReasonApplicability.Both))
                .OrderBy(reason => reason.Name).ThenBy(reason => reason.Id)
                .Select(reason => new WarehouseQueueReasonOption(reason.Id, reason.Name)).ToArrayAsync(ct)
            : [];
        var actors = completed ? await ReadAuditNamesAsync(db, transitions, ct) : null;
        WarehouseQueueSourceReturn[] sourceReturns = isStoreSession && transitions.Length > 0
            ? await ReadSourceReturnsAsync(db, kind, refKey, order.Summary.WarehouseId, ct) : [];
        var summary = WithDisplayNames(order, partyNames, deliveryDirectionNames) with
        {
            CompletedAtUtc = completed ? completion?.ConfirmedAtUtc : null,
            LineCount = lines.Length
        };
        return new WarehouseQueueOrderDetails(summary, order.Comment, summary.DeliveryDirection, lines)
        {
            SourceVersion = order.Document?.Version,
            CycleNumber = cycleNumber,
            CanStart = isStoreSession && order.Document is not null && completion is null
                && (start is null ? initial
                    : start.Stage != WarehouseQueueTransitionStage.Confirmed && (initial || working)
                        && (start.Stage != WarehouseQueueTransitionStage.NeedsReview
                            || start.CanRecheckPatch)),
            StartStage = isStoreSession ? start?.Stage : null,
            StartError = isStoreSession ? start?.LastError : null,
            CanComplete = isStoreSession && order.Document is not null
                && (newCompletion && reviewError is null || savedPlan is not null
                    && completion is not null && completion.Stage != WarehouseQueueTransitionStage.Confirmed
                    && (completion.Stage != WarehouseQueueTransitionStage.NeedsReview || completed && completion.CanRecheckPatch)),
            CompletionStage = completion?.Stage,
            CompletionError = completion?.LastError ?? savedTarget?.Error?.Message,
            PlanReviewError = reviewError,
            PlanChanges = changes.Select(change => new WarehouseQueuePlanChange(
                (change.After ?? change.Before)!.Number, PlanItem(change.Before, skus), PlanItem(change.After, skus))).ToArray(),
            ReasonOptions = reasons,
            StartAudit = actors is not null ? ReadAudit(start, actors) : null,
            CompletionAudit = actors is not null ? ReadAudit(completion, actors) : null,
            SourceReturns = sourceReturns
        };
    }

    private static async Task<WarehouseQueueSourceReturn[]> ReadSourceReturnsAsync(ApplicationDbContext db,
        WarehouseQueueOrderKind kind, Guid refKey, Guid warehouseId, CancellationToken ct)
    {
        var events = await (from audit in db.WarehouseAuditEvents.AsNoTracking()
                            join transition in db.WarehouseQueueTransitions.AsNoTracking()
                                on audit.WarehouseQueueTransitionId equals (Guid?)transition.Id
                            where audit.EventType == WarehouseQueueTransition.SourceReturnedEventType
                                && transition.Kind == kind && transition.RefKey == refKey && transition.WarehouseId == warehouseId
                            orderby audit.OccurredAtUtc descending
                            select new { audit.OccurredAtUtc, audit.AfterValuesJson }).ToArrayAsync(ct);
        return events.Select(item =>
        {
            using var json = JsonDocument.Parse(item.AfterValuesJson!);
            return new WarehouseQueueSourceReturn(json.RootElement.GetProperty("Status").GetString()!, item.OccurredAtUtc);
        }).ToArray();
    }

    public async Task<WarehouseQueueStoredDocument?> FindDocumentAsync(WarehouseQueueWarehouse warehouse,
        WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var orders = await ReadOrdersAsync(db, new Dictionary<Guid, WarehouseQueueWarehouse> { [warehouse.Id] = warehouse },
            kind, refKey, ct);
        return orders.SingleOrDefault()?.Document;
    }

    internal async Task<bool> HasWorkingOrdersAsync(ApplicationDbContext db, Warehouse store, CancellationToken ct)
    {
        var warehouses = new Dictionary<Guid, WarehouseQueueWarehouse>
        {
            [store.Id] = new(store.Id, store.Name, WarehouseQueueMode.Store)
        };
        foreach (var kind in Enum.GetValues<WarehouseQueueOrderKind>())
        {
            var working = WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working);
            var orders = await ReadOrdersAsync(db, warehouses, kind, null, ct, order => order.Status == working);
            if (orders.Count != 0) return true;
        }

        return false;
    }

    private async Task<List<StoredOrder>> ReadOrdersAsync(
        ApplicationDbContext db, IReadOnlyDictionary<Guid, WarehouseQueueWarehouse> warehouses,
        WarehouseQueueOrderKind kind, Guid? refKey, CancellationToken ct, Func<WarehouseQueueOrderSummary, bool>? include = null,
        bool hideLinkedReceivingOrdersOnMonitor = false)
    {
        var orders = new List<StoredOrder>();
        var confirmed = db.WarehouseQueueTransitions.AsNoTracking()
            .Where(item => item.Kind == kind && item.ConfirmedAtUtc != null);
        if (kind == WarehouseQueueOrderKind.Receiving)
        {
            var snapshots = from document in db.ReceivingSourceDocuments.AsNoTracking()
                            join version in db.ReceivingSourceVersions.AsNoTracking()
                                on document.LastSuccessfulVersionId equals (Guid?)version.Id
                            where version.ReceivingSourceDocumentId == document.Id
                                && (refKey == null || document.RefKey == refKey)
                            select new
                            {
                                document.RefKey,
                                version.SnapshotJson,
                                HasActiveAddressLink = hideLinkedReceivingOrdersOnMonitor
                                    && db.ReceivingOrderSourceLinks.Any(link => link.ReceivingSourceDocumentId == document.Id
                                        && link.DetachedAtUtc == null),
                                ConfirmedJson = confirmed.Where(item => item.RefKey == document.RefKey
                                        && item.ConfirmedAtUtc > document.LastSuccessfulCheckAtUtc)
                                    .OrderByDescending(item => item.ConfirmedAtUtc).ThenByDescending(item => item.Action)
                                    .Select(item => item.ConfirmedSourceJson).FirstOrDefault()
                            };
            await foreach (var snapshot in snapshots.AsAsyncEnumerable().WithCancellation(ct))
            {
                var jsonResponse = snapshot.ConfirmedJson is { } confirmedJson
                    ? "{\"value\":[" + confirmedJson + "]}"
                    : snapshot.SnapshotJson;
                var source = receivingParser.Parse(snapshot.RefKey, jsonResponse).Value;
                if (source is null || source.Posted != true || source.DeletionMark != false
                    || source.WarehouseId is not Guid warehouseId || !warehouses.TryGetValue(warehouseId, out var warehouse)
                    || warehouse.Mode == WarehouseQueueMode.Monitor && snapshot.HasActiveAddressLink)
                    continue;

                var date = DateTime.TryParse(source.Date, CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var documentDate) ? documentDate : (DateTime?)null;
                var summary = new WarehouseQueueOrderSummary(kind, source.RefKey, warehouse.Id, warehouse.Name, source.Number, date,
                    source.RawStatus, NormalizeQueue(source.RawQueue), null, null, source.Lines.Count);
                if (include?.Invoke(summary) == false)
                    continue;
                var completed = source.RawStatus == WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Completed);
                var lines = source.Lines.Select(line => ReadReceivingLine(line, completed)).ToArray();
                var document = refKey.HasValue && source.DocumentJson is { } json
                    ? new WarehouseQueueStoredDocument(summary.Status, json) : null;
                orders.Add(new StoredOrder(summary, ResolveSender(source), source.Comment, null, lines, document));
            }
            return orders;
        }

        var warehouseIds = warehouses.Keys.ToArray();
        var shippingSnapshots = db.ShippingOrders.AsNoTracking()
            .Where(order => warehouseIds.Contains(order.WarehouseId) && order.CurrentSourceJson != null
                && (refKey == null || order.Id == refKey))
            .Select(order => new
            {
                order.Id,
                order.CurrentSourceJson,
                ConfirmedJson = confirmed.Where(item => item.RefKey == order.Id && item.WarehouseId == order.WarehouseId
                        && (order.LastSourceCheckAtUtc == null || item.ConfirmedAtUtc > order.LastSourceCheckAtUtc
                            || order.LastSourceCheckError != null && order.CurrentSourceJson == item.ReviewedSourceJson))
                    .OrderByDescending(item => item.ConfirmedAtUtc).ThenByDescending(item => item.Action)
                    .Select(item => item.ConfirmedSourceJson).FirstOrDefault()
            });
        await foreach (var snapshot in shippingSnapshots.AsAsyncEnumerable().WithCancellation(ct))
        {
            var source = shippingParser.Parse(snapshot.Id, (snapshot.ConfirmedJson ?? snapshot.CurrentSourceJson)!).Value;
            if (source is null || source.Posted != true || source.DeletionMark != false
                || source.WarehouseId is not Guid warehouseId || !warehouses.TryGetValue(warehouseId, out var warehouse))
                continue;

            var items = source.Items.Where(line => line.IsRegular);
            var summary = new WarehouseQueueOrderSummary(kind, source.RefKey, warehouse.Id, warehouse.Name, source.Number, source.Date,
                source.RawStatus, NormalizeQueue(source.RawQueue), source.PlannedShippingDate, null, items.Count());
            if (include?.Invoke(summary) == false)
                continue;
            var party = source.ReceiverId is Guid id && id != Guid.Empty && source.ReceiverType is PartyType type
                ? new PartyReference(id, type) : (PartyReference?)null;
            var completed = source.Status == ShippingOrderStatus.Shipped;
            var lines = items.Select(line => ReadShippingLine(line, completed)).ToArray();
            var document = refKey.HasValue ? new WarehouseQueueStoredDocument(summary.Status, source.RawDocumentJson) : null;
            orders.Add(new StoredOrder(summary, party, source.Comment, source.DeliveryDirectionId, lines, document));
        }
        return orders;
    }

    private OperationResult<(StoredLine? Before, StoredLine? After)[]> ComparePrintedPlan(
        WarehouseQueueOrderKind kind, Guid refKey, string printedJson, IReadOnlyList<StoredLine> current)
    {
        StoredLine[] before;
        if (kind == WarehouseQueueOrderKind.Receiving)
        {
            var read = receivingParser.Parse(refKey, "{\"value\":[" + printedJson + "]}");
            if (!read.IsSuccess)
                return read.Error!;
            before = read.Value!.Lines.Select(line => ReadReceivingLine(line, completed: false)).ToArray();
        }
        else
        {
            var read = shippingParser.Parse(refKey, printedJson);
            if (!read.IsSuccess)
                return read.Error!;
            before = read.Value!.Items.Where(line => line.IsRegular)
                .Select(line => ReadShippingLine(line, completed: false)).ToArray();
        }

        if (before.Select(line => line.Number).Distinct().Count() != before.Length
            || current.Select(line => line.Number).Distinct().Count() != current.Count)
            return OperationError.Conflict("В плане 1С повторяются номера строк. Проверьте ордер в 1С.");
        var printed = before.ToDictionary(line => line.Number);
        var actual = current.ToDictionary(line => line.Number);
        return printed.Keys.Union(actual.Keys).Order()
            .Select(number => (Before: printed.GetValueOrDefault(number), After: actual.GetValueOrDefault(number)))
            .Where(change => change.Before != change.After).ToArray();
    }

    private static WarehouseQueuePlanItem? PlanItem(StoredLine? line, IReadOnlyDictionary<Guid, StockKeepingUnit> skus) =>
        line is null ? null : new WarehouseQueuePlanItem(
            line.SkuRefKey is Guid id ? skus.GetValueOrDefault(id)?.Name ?? id.ToString() : "Неизвестный товар",
            line.PackageRefKey, line.Plan);

    private static async Task<Dictionary<string, string>> ReadAuditNamesAsync(ApplicationDbContext db,
        IReadOnlyList<TransitionRead> transitions, CancellationToken ct)
    {
        var ids = transitions.Where(item => item.ConfirmedAtUtc != null).Select(item => item.OperatorUserId).Distinct().ToArray();
        if (ids.Length == 0)
            return new Dictionary<string, string>();
        return await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.GetDisplayName(), ct);
    }

    private static WarehouseQueueTransitionAudit? ReadAudit(TransitionRead? item, IReadOnlyDictionary<string, string> names) =>
        item is { ConfirmedAtUtc: { } at }
            ? new WarehouseQueueTransitionAudit(item.Id, item.OperatorUserId, item.SessionUserId,
                names.GetValueOrDefault(item.OperatorUserId) ?? item.OperatorUserId, at)
            : null;

    private static StoredLine ReadReceivingLine(ReceivingSourceLine line, bool completed) => new(
        line.LineNumber, line.SkuRefKey, line.PackageRefKey, completed ? null : line.Quantity,
        completed ? line.Quantity : null, line.Error, line.HasSourceLineNumber);

    private static StoredLine ReadShippingLine(ShippingSourceItem line, bool completed)
    {
        var quantity = line.PackageQuantity == line.Quantity ? line.PackageQuantity : null;
        decimal? fact = completed && quantity.HasValue ? line.Action switch
        {
            ShippingOrderAction.Ship => quantity,
            ShippingOrderAction.DoNotShip => 0m,
            _ => null
        } : null;
        var error = quantity is null ? "Количество и количество упаковок 1С не определены или не совпадают."
            : completed && fact is null ? "Фактическое действие строки 1С не определено." : null;
        return new StoredLine(line.LineNumber, line.StockKeepingUnitId, line.PackageRefKey,
            completed ? null : quantity, fact, error, HasSourceLineNumber: true);
    }

    private static double? LineWeight(decimal? quantity, Guid? packageRefKey, StockKeepingUnit? sku) =>
        quantity == 0 ? 0 : quantity is decimal amount && packageRefKey == Guid.Empty
            ? WeightCalculation.CalculateKg(amount, sku) : null;

    private static string? NormalizeQueue(string? queue) => string.IsNullOrWhiteSpace(queue) ? null : queue.Trim();

    private static PartyReference? ResolveSender(ParsedReceivingSource source)
    {
        if (!Guid.TryParse(source.Sender, out var id) || id == Guid.Empty)
            return null;
        return source.SenderType switch
        {
            "StandardODATA.Catalog_Склады" => new PartyReference(id, PartyType.Warehouse),
            "StandardODATA.Catalog_Партнеры" => new PartyReference(id, PartyType.Partner),
            "StandardODATA.Catalog_ФизическиеЛица" => new PartyReference(id, PartyType.Individual),
            "StandardODATA.Catalog_СтруктураПредприятия" => new PartyReference(id, PartyType.OrganizationalUnit),
            _ => null
        };
    }

    private static async Task<Dictionary<PartyReference, string>> ReadPartyNamesAsync(
        ApplicationDbContext db, IEnumerable<StoredOrder> orders, CancellationToken ct)
    {
        var result = new Dictionary<PartyReference, string>();
        foreach (var group in orders.Select(order => order.Party).OfType<PartyReference>().GroupBy(party => party.Type))
        {
            var ids = group.Select(party => party.Id).Distinct().ToArray();
            var parties = group.Key switch
            {
                PartyType.Warehouse => db.Warehouses.AsNoTracking().Where(party => ids.Contains(party.Id))
                    .Select(party => new PartyInfo(party.Id, PartyType.Warehouse, party.Name ?? "")),
                PartyType.Partner => db.Partners.AsNoTracking().Where(party => ids.Contains(party.Id))
                    .Select(party => new PartyInfo(party.Id, PartyType.Partner, party.Name ?? "")),
                PartyType.Individual => db.Individuals.AsNoTracking().Where(party => ids.Contains(party.Id))
                    .Select(party => new PartyInfo(party.Id, PartyType.Individual, party.Name ?? "")),
                PartyType.OrganizationalUnit => db.OrganizationalUnits.AsNoTracking().Where(party => ids.Contains(party.Id))
                    .Select(party => new PartyInfo(party.Id, PartyType.OrganizationalUnit, party.Name ?? "")),
                _ => throw new ArgumentOutOfRangeException(nameof(orders))
            };
            foreach (var party in await parties.ToArrayAsync(ct))
                result.Add(new PartyReference(party.Id, party.Type), party.Name);
        }
        return result;
    }

    private static async Task<Dictionary<Guid, string?>> ReadDeliveryDirectionNamesAsync(
        ApplicationDbContext db, IEnumerable<StoredOrder> orders, CancellationToken ct)
    {
        var ids = orders.Select(order => order.DeliveryDirectionId).OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0)
            return [];

        return await db.DeliveryDirections.AsNoTracking().Where(direction => ids.Contains(direction.Id))
            .Select(direction => new { direction.Id, direction.Description })
            .ToDictionaryAsync(direction => direction.Id, direction => direction.Description, ct);
    }

    private static WarehouseQueueOrderSummary WithDisplayNames(StoredOrder order,
        IReadOnlyDictionary<PartyReference, string> partyNames, IReadOnlyDictionary<Guid, string?> deliveryDirectionNames) =>
        order.Summary with
        {
            CounterpartyName = order.Party is { } party ? partyNames.GetValueOrDefault(party) : order.Summary.CounterpartyName,
            DeliveryDirection = order.DeliveryDirectionId is Guid directionId
                ? deliveryDirectionNames.GetValueOrDefault(directionId) : null
        };

    private sealed record TransitionRead(Guid Id, int CycleNumber, WarehouseQueueTransitionAction Action, WarehouseQueueTransitionStage Stage,
        string? LastError, DateTimeOffset? ConfirmedAtUtc, string OperatorUserId, string SessionUserId,
        string? PrintedJson, string? CompletionTargetJson, DateTimeOffset? PatchRequestedAtUtc,
        DateTimeOffset? PatchConfirmedAtUtc, DateTimeOffset? PostRequestedAtUtc)
    {
        public bool CanRecheckPatch => WarehouseQueueTransition.CanRecheckRequestedPatch(Stage,
            PatchRequestedAtUtc, PatchConfirmedAtUtc, PostRequestedAtUtc);
    }

    private sealed record StoredOrder(WarehouseQueueOrderSummary Summary, PartyReference? Party,
        string? Comment, Guid? DeliveryDirectionId, IReadOnlyList<StoredLine> Lines, WarehouseQueueStoredDocument? Document);

    private sealed record StoredLine(int Number, Guid? SkuRefKey, Guid? PackageRefKey,
        decimal? Plan, decimal? Fact, string? Error, bool HasSourceLineNumber)
    {
        public string? ReasonName { get; init; }
    }
}
