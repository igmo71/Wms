using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.WarehouseQueues;

[Collection(SqlDatabaseCollection.Name)]
public sealed class WarehouseQueueExchangeSafetyTests(SqlDatabase database)
{
    [Theory]
    [InlineData(WarehouseQueueOrderKind.Receiving, "Document_ПриходныйОрдерНаТовары")]
    [InlineData(WarehouseQueueOrderKind.Shipping, "Document_РасходныйОрдерНаТовары")]
    public async Task Start_writes_once_and_replays_without_prompting_for_print(WarehouseQueueOrderKind kind, string resource)
    {
        using var scenario = await CreateAsync(kind);
        await SaveQueueProjectionAsync(scenario.Request, "УТ-00000001", DateTimeOffset.UtcNow);
        await using var provider = CreateQueueServices();
        await using var scope = provider.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IWarehouseQueueQueryStore>();
        var warehouse = new WarehouseQueueWarehouse(scenario.Request.WarehouseId, "Магазин", WarehouseQueueMode.Store);
        var workspace = new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]);
        var card = Assert.IsType<WarehouseQueueOrderDetails>(
            await queries.FindAsync(workspace, kind, scenario.Request.RefKey, default));
        Assert.True(card.CanStart);
        var request = CommandRequest(scenario.Request);
        Assert.Equal(card.SourceVersion, request.SourceVersion);
        var store = new Warehouse { Id = warehouse.Id };
        var users = new OperatorDirectory(request.SessionUserId, scenario.Request.OperatorUserId, store);
        var command = StartCommand(scenario, users, queries, store);

        var started = Value(await command.ExecuteAsync(request));
        Assert.Equal(WarehouseQueueTransitionStage.Confirmed, started.Stage);
        Assert.True(started.ConfirmedNow);
        var replay = Value(await command.ExecuteAsync(request));
        Assert.Equal(started.TransitionId, replay.TransitionId);
        Assert.False(replay.ConfirmedNow);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Patch, HttpMethod.Post },
            scenario.Transport.Calls.Select(call => call.Method));
        Assert.All(scenario.Transport.Calls, call => Assert.Contains(resource, call.Path));
        var target = WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working);
        Assert.Equal($$"""{"Статус":"{{target}}"}""", scenario.Transport.Calls[1].Body);
        Assert.EndsWith("/Post?$format=json", scenario.Transport.Calls[2].Path, StringComparison.Ordinal);
        Assert.Empty(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Initial, null, default));
        var working = Assert.Single(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Working, null, default));
        Assert.Equal(scenario.Request.RefKey, working.RefKey);
        Assert.Equal(target, (await queries.FindAsync(workspace, kind, working.RefKey, default))?.Order.Status);

        await SaveQueueProjectionAsync(scenario.Request, "УТ-00000002", DateTimeOffset.UtcNow.AddSeconds(1));
        var latest = Assert.Single(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Initial, null, default));
        Assert.Equal("УТ-00000002", latest.Number);
        await AssertConfirmedWithoutStockAsync(scenario.Request, started.TransitionId);
    }

    [Fact]
    public async Task Receiving_monitor_shows_only_unlinked_initial_orders()
    {
        const WarehouseQueueOrderKind kind = WarehouseQueueOrderKind.Receiving;
        using var scenario = await CreateAsync(kind, warehouseType: WarehouseType.Addressed);
        var request = scenario.Request;
        var now = DateTimeOffset.UtcNow;
        await SaveQueueProjectionAsync(request, "УТ-00000001", now);
        await using var provider = CreateQueueServices();
        await using var scope = provider.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IWarehouseQueueQueryStore>();
        var warehouse = new WarehouseQueueWarehouse(request.WarehouseId, "Склад", WarehouseQueueMode.Monitor);
        var workspace = new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]);

        Assert.Equal(request.RefKey, Assert.Single(await ListAsync()).RefKey);

        await using var db = database.CreateDbContext();
        var source = await db.ReceivingSourceDocuments.SingleAsync(item => item.RefKey == request.RefKey);
        var addressOrder = Value(ReceivingOrder.CreateNew(warehouse.Id, now));
        AssignTestReceivingOrderNumber(addressOrder);
        var link = Value(ReceivingOrderSourceLink.Create(addressOrder.Id, source.Id, now));
        db.AddRange(addressOrder, link);
        await db.SaveChangesAsync();

        Assert.Empty(await ListAsync());
        var card = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(workspace, kind, request.RefKey, default));
        Assert.Equal(request.RefKey, card.Order.RefKey);

        Success(link.Detach(now.AddSeconds(1)));
        await db.SaveChangesAsync();

        Assert.Equal(request.RefKey, Assert.Single(await ListAsync()).RefKey);

        var working = JsonNode.Parse(request.ReviewedSourceJson)!.AsObject();
        working["Статус"] = WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working);
        await SaveQueueProjectionAsync(request with { ReviewedSourceJson = working.ToJsonString() },
            "УТ-00000001", now.AddSeconds(2));

        Assert.Empty(await ListAsync());

        Task<IReadOnlyList<WarehouseQueueOrderSummary>> ListAsync() =>
            queries.ListAsync([warehouse], kind, WarehouseQueueTab.Initial, null, default);
    }

    private async Task SaveQueueProjectionAsync(WarehouseQueueExchangeRequest request,
        string number, DateTimeOffset checkedAt)
    {
        var document = JsonNode.Parse(request.ReviewedSourceJson)!.AsObject();
        document["Number"] = number;
        var json = document.ToJsonString();
        if (request.Kind == WarehouseQueueOrderKind.Receiving)
        {
            var parser = new ReceivingSourceParser();
            var response = "{\"value\":[" + json + "]}";
            var parsed = Value(parser.Parse(request.RefKey, response));
            Value(await new ReceivingSourceStore(database, parser).SaveSuccessfulAsync(parsed, response,
                CommandExecutor.ComputeHash(response), checkedAt, null, default));
            return;
        }

        var source = Value(new ShippingStoredSnapshotParser().Parse(request.RefKey, json));
        var skuId = source.Items.Single().StockKeepingUnitId!.Value;
        await using (var db = database.CreateDbContext())
        {
            if (!await db.StockKeepingUnits.AnyAsync(sku => sku.Id == skuId))
            {
                db.StockKeepingUnits.Add(new StockKeepingUnit { Id = skuId, Name = "Товар" });
                await db.SaveChangesAsync();
            }
        }

        Value(await new ShippingSourceStore(database).SaveAsync(new ShippingOrderImportSnapshot(
            request.RefKey, false, true, number, checkedAt.UtcDateTime, request.WarehouseId, null,
            ShippingOrderStatus.Prepared, ShippingOrderQueue.Unknown, null, null,
            WarehouseOperation.CustomerShipment, request.WarehouseId, PartyType.Warehouse,
            [new ShippingOrderItemImportSnapshot(1, skuId, 3, 3, ShippingOrderAction.PickUp)], []),
            json, new Dictionary<Guid, decimal> { [skuId] = 3 }, checkedAt, default));
    }

    private ServiceProvider CreateQueueServices()
    {
        var services = new ServiceCollection();
        services.AddApplicationDbContext(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = database.ConnectionString }).Build());
        services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(database);
        services.AddSingleton<IReceivingSourceParser, ReceivingSourceParser>();
        services.AddSingleton<IShippingStoredSnapshotParser, ShippingStoredSnapshotParser>();
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("КПоступлению")]
    [InlineData("ВРаботе")]
    public async Task Returned_receipt_gets_a_new_cycle_and_keeps_the_old_receipt(string returnedStatus)
    {
        const WarehouseQueueOrderKind kind = WarehouseQueueOrderKind.Receiving;
        using var scenario = await CreateAsync(kind);
        var original = scenario.Request;
        await SaveQueueProjectionAsync(original, "УТ-00000001", DateTimeOffset.UtcNow);
        Assert.True(Value(await scenario.Exchange.ExecuteAsync(original)).ConfirmedNow);
        var working = scenario.Transport.SetStatus("ВРаботе");
        var firstRequest = Finish(working, 1);
        var first = Value(await scenario.Exchange.ExecuteAsync(firstRequest));
        Assert.True(first.ConfirmedNow);

        var returned = original with { ReviewedSourceJson = scenario.Transport.SetStatus(returnedStatus) };
        await SaveQueueProjectionAsync(returned, "УТ-00000001", DateTimeOffset.UtcNow);
        await SaveQueueProjectionAsync(returned, "УТ-00000001", DateTimeOffset.UtcNow);
        await using var provider = CreateQueueServices();
        await using var scope = provider.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IWarehouseQueueQueryStore>();
        var warehouse = new WarehouseQueueWarehouse(original.WarehouseId, "Магазин", WarehouseQueueMode.Store);
        var workplace = new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]);
        var card = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(workplace, kind, original.RefKey, default));
        Assert.Equal(2, card.CycleNumber);
        Assert.Equal(returnedStatus, Assert.Single(card.SourceReturns).Status);
        Assert.Equal(returnedStatus == "КПоступлению", card.CanStart);
        Assert.Equal(returnedStatus == "ВРаботе", card.CanComplete);

        var callCount = scenario.Transport.Calls.Count;
        var replay = Value(await scenario.Exchange.ExecuteAsync(firstRequest));
        Assert.Equal(first.TransitionId, replay.TransitionId);
        Assert.False(replay.ConfirmedNow);
        Assert.Equal(callCount, scenario.Transport.Calls.Count);

        if (card.CanStart)
        {
            var start = Value(await scenario.Exchange.ExecuteAsync(returned with { CycleNumber = 2, RequestId = Guid.NewGuid() }));
            Assert.True(start.ConfirmedNow);
        }
        var secondRequest = Finish(scenario.Transport.SetStatus("ВРаботе"), 2);
        var second = Value(await scenario.Exchange.ExecuteAsync(secondRequest));
        Assert.True(second.ConfirmedNow);
        Assert.NotEqual(first.TransitionId, second.TransitionId);
        var completed = Assert.Single(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Completed, null, default));
        Assert.Equal(original.RefKey, completed.RefKey);
        await AssertConfirmedWithoutStockAsync(firstRequest, first.TransitionId);
        await AssertConfirmedWithoutStockAsync(secondRequest, second.TransitionId);

        WarehouseQueueExchangeRequest Finish(string snapshot, int cycle) => original with
        {
            ReviewedSourceJson = snapshot,
            RequestId = Guid.NewGuid(),
            CycleNumber = cycle,
            Completion = new WarehouseQueueCompletionPlan(CommandExecutor.ComputeHash(snapshot),
                [new WarehouseQueueCompletionLine(1,
                    Guid.Parse(JsonNode.Parse(snapshot)!["Товары"]![0]!["Номенклатура_Key"]!.GetValue<string>()),
                    Guid.Empty, 3, 3, null, null)])
        };
    }

    [Fact]
    public async Task Completion_requires_current_reconciliation_and_resumes_with_original_fact_and_reason()
    {
        const WarehouseQueueOrderKind kind = WarehouseQueueOrderKind.Receiving;
        using var scenario = await CreateAsync(kind);
        var original = scenario.Request;
        await SaveQueueProjectionAsync(original, "УТ-00000001", DateTimeOffset.UtcNow);
        var started = Value(await scenario.Exchange.ExecuteAsync(original));
        Assert.True(started.ConfirmedNow);

        var working = JsonNode.Parse(original.ReviewedSourceJson)!.AsObject();
        working["Статус"] = "ВРаботе";
        working["Товары"]![0]!["Количество"] = 4;
        working["Товары"]![0]!["КоличествоУпаковок"] = 4;
        scenario.Transport.ChangeFirstQuantity(4);
        await SaveQueueProjectionAsync(original with { ReviewedSourceJson = working.ToJsonString() },
            "УТ-00000001", DateTimeOffset.UtcNow);

        await using var provider = CreateQueueServices();
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queries = services.GetRequiredService<IWarehouseQueueQueryStore>();
        var reasons = services.GetRequiredService<IWarehouseQueueReasonStore>();
        var reason = Value(WarehouseQueueDiscrepancyReason.Create("Излишек при приёмке", WarehouseQueueReasonApplicability.Receiving));
        await reasons.AddAsync(reason, default);

        var assigned = new Warehouse { Id = original.WarehouseId };
        Success(assigned.ConfigureOperations(true, WarehouseType.Store));
        var users = new OperatorDirectory(original.SessionUserId, original.OperatorUserId, assigned);
        var warehouse = new WarehouseQueueWarehouse(assigned.Id, assigned.Name, WarehouseQueueMode.Store);
        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(users), users,
            TimeProvider.System);
        var workplace = new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]);
        var command = new CompleteWarehouseQueueOrder(workspace, queries, new WarehouseQueueTransitionStore(database),
            new ValidateWarehouseQueueCompletion(reasons), scenario.Exchange);
        var shown = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(workplace, kind, original.RefKey, default));
        var change = Assert.Single(shown.PlanChanges);
        Assert.Equal(3m, change.Before?.Quantity);
        Assert.Equal(4m, change.After?.Quantity);
        Assert.Contains(shown.ReasonOptions, option => option.Id == reason.Id);
        var request = new CompleteWarehouseQueueOrderRequest(Guid.NewGuid(), original.SessionUserId,
            Guid.Parse(original.OperatorUserId), kind, original.RefKey, warehouse.Id, shown.SourceVersion,
            [new WarehouseQueueLineFact(1, 5, reason.Id)]);

        Assert.Contains("Подтвердите сверку", (await command.ExecuteAsync(request)).Error?.Message);
        request = request with { ReconciledSourceVersion = shown.SourceVersion };
        scenario.Transport.ChangeFirstQuantity(6);
        Error(await command.ExecuteAsync(request), OperationErrorType.Conflict);
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Patch));
        scenario.Transport.ChangeFirstQuantity(4);

        scenario.Transport.RejectNextPost = true;
        var interrupted = Value(await command.ExecuteAsync(request));
        Assert.Equal(WarehouseQueueTransitionStage.PatchConfirmed, interrupted.Stage);
        var afterPatch = working.DeepClone().AsObject();
        afterPatch["Статус"] = "Принят";
        afterPatch["Товары"]![0]!["Количество"] = 5;
        afterPatch["Товары"]![0]!["КоличествоУпаковок"] = 5;
        await SaveQueueProjectionAsync(original with { ReviewedSourceJson = afterPatch.ToJsonString() },
            "УТ-00000001", DateTimeOffset.UtcNow);
        Assert.Empty(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Completed, null, default));
        Assert.True(Assert.Single(await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Working, null, default)).CompletionPending);
        var pending = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(workplace, kind, original.RefKey, default));
        Assert.True(pending.CanComplete);
        Assert.Equal(WarehouseQueueTransitionStage.PatchConfirmed, pending.CompletionStage);
        Assert.Equal(5m, Assert.Single(pending.Lines).FactQuantity);
        Success(await reasons.ChangeAsync(reason.Id, reason.OperationalRevision,
            item => item.Change("Новое название", WarehouseQueueReasonApplicability.Receiving), default));
        Success(await reasons.ChangeAsync(reason.Id, reason.OperationalRevision + 1, item => item.MarkDeleted(), default));

        var nextBadge = Guid.NewGuid();
        users.Operators.Add(nextBadge.ToString("D"));
        users.Assign(nextBadge.ToString("D"), assigned);
        var resumed = Value(await command.ExecuteAsync(request with
        {
            RequestId = Guid.NewGuid(), BadgeUserId = nextBadge, Facts = null,
            SourceVersion = null, ReconciledSourceVersion = null
        }));
        Assert.Equal(interrupted.TransitionId, resumed.TransitionId);
        Assert.True(resumed.ConfirmedNow);
        Assert.Equal(2, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(3, scenario.Transport.Count(HttpMethod.Post));
        Assert.False(Value(await command.ExecuteAsync(request)).ConfirmedNow);

        var details = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(workplace, kind, original.RefKey, default));
        var line = Assert.Single(details.Lines);
        Assert.Equal(4m, line.PlanQuantity);
        Assert.Equal(5m, line.FactQuantity);
        Assert.Equal(reason.Name, line.ReasonName);
        var audit = Assert.IsType<WarehouseQueueTransitionAudit>(details.CompletionAudit);
        Assert.Equal(resumed.TransitionId, audit.TransitionId);
        Assert.Equal(original.OperatorUserId, audit.OperatorUserId);

        var externallyCompleted = JsonNode.Parse(original.ReviewedSourceJson)!.AsObject();
        var externalRefKey = Guid.NewGuid();
        externallyCompleted["Ref_Key"] = externalRefKey.ToString("D");
        externallyCompleted["Статус"] = "Принят";
        externallyCompleted["Date"] = DateTime.Now.AddDays(-1).ToString("s");
        await SaveQueueProjectionAsync(original with { RefKey = externalRefKey, ReviewedSourceJson = externallyCompleted.ToJsonString() },
            "УТ-00000002", DateTimeOffset.UtcNow);
        var completed = await queries.ListAsync([warehouse], kind, WarehouseQueueTab.Completed, null, default);
        Assert.Equal(new[] { original.RefKey, externalRefKey }, completed.Select(order => order.RefKey));
        Assert.Equal(audit.OccurredAtUtc, completed[0].CompletedAtUtc);
        await AssertConfirmedWithoutStockAsync(original with { RequestId = request.RequestId }, resumed.TransitionId);
    }

    public enum Interruption
    {
        UnpostedGet, UnpostedPatch, ChangedPatch, LostPatch, LostPost, RejectedPost, WrongAction, ExtraPatchRowField,
        PatchHeaderOnlyDifference, BadGatewayAfterPost, GatewayTimeoutAfterPost
    }

    [Theory]
    [InlineData(WarehouseQueueOrderKind.Receiving, false, null)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, null)]
    [InlineData(WarehouseQueueOrderKind.Shipping, true, null)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.WrongAction)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.LostPatch)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.ExtraPatchRowField)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.PatchHeaderOnlyDifference)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.LostPost)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.BadGatewayAfterPost)]
    [InlineData(WarehouseQueueOrderKind.Shipping, false, Interruption.GatewayTimeoutAfterPost)]
    public async Task Completion_posts_only_after_confirming_the_saved_line_fact(
        WarehouseQueueOrderKind kind, bool unchangedShipment, Interruption? interruption)
    {
        using var scenario = await CreateAsync(kind, interruption, WarehouseQueueTab.Working);
        var receipt = kind == WarehouseQueueOrderKind.Receiving;
        var table = receipt ? "Товары" : "ОтгружаемыеТовары";
        var original = JsonNode.Parse(scenario.Request.ReviewedSourceJson)!.AsObject();
        var lines = original[table]!.AsArray().Select((row, index) =>
        {
            var plan = row!["Количество"]!.GetValue<decimal>();
            var quantity = receipt ? 4m : unchangedShipment ? plan : index switch { 0 => 0m, 1 => 10m, _ => 8m };
            return new WarehouseQueueCompletionLine(index + 1, Guid.Parse(row["Номенклатура_Key"]!.GetValue<string>()),
                Guid.Empty, plan, quantity, quantity == plan ? null : Guid.NewGuid(), quantity == plan ? null : "Причина WMS");
        }).ToArray();
        var request = scenario.Request with
        {
            Completion = new WarehouseQueueCompletionPlan(
                CommandExecutor.ComputeHash(scenario.Request.ReviewedSourceJson), lines)
        };

        var first = Value(await scenario.Exchange.ExecuteAsync(request));
        var patchBody = Assert.Single(scenario.Transport.Calls.Where(call => call.Method == HttpMethod.Patch)).Body!;
        var patch = JsonNode.Parse(patchBody)!.AsObject();
        Assert.DoesNotContain("Reason", patchBody);
        Assert.Equal(WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Completed), patch["Статус"]!.GetValue<string>());
        var patchedRows = patch[table]!.AsArray();
        if (receipt)
        {
            var row = Assert.Single(patchedRows)!;
            Assert.Equal(4m, row["Количество"]!.GetValue<decimal>());
            Assert.Equal(4m, row["КоличествоУпаковок"]!.GetValue<decimal>());
            Assert.Equal("Строка источника", row["Комментарий"]!.GetValue<string>());
        }
        else
        {
            Assert.Equal(
                unchangedShipment
                    ? new[] { (5m, "Отгрузить"), (10m, "Отгрузить"), (12m, "Отгрузить") }
                    : new[] { (5m, "НеОтгружать"), (10m, "Отгрузить"), (8m, "Отгрузить"), (4m, "НеОтгружать") },
                patchedRows.Select(row => (row!["Количество"]!.GetValue<decimal>(), row["Действие"]!.GetValue<string>())));
            if (unchangedShipment)
                Assert.False(patch.ContainsKey("ТоварыПоРаспоряжениям"));
            else
            {
                var basis = patch["ТоварыПоРаспоряжениям"]!.AsArray();
                Assert.Equal(new[] { 8m, 10m }, basis.Select(row => row!["Количество"]!.GetValue<decimal>()));
                Assert.Equal(original["ТоварыПоРаспоряжениям"]![0]!["Распоряжение"]!.GetValue<string>(),
                    basis[0]!["Распоряжение"]!.GetValue<string>());
            }
        }

        if (interruption == Interruption.WrongAction)
        {
            Assert.Equal(WarehouseQueueTransitionStage.NeedsReview, first.Stage);
            Assert.True(first.CanRecheckPatch);
            Assert.Equal(0, scenario.Transport.Count(HttpMethod.Post));
            var retry = request with { RequestId = Guid.NewGuid(), OperatorUserId = Guid.NewGuid().ToString("D") };
            var stillBlocked = Value(await scenario.Exchange.ExecuteAsync(retry));
            Assert.Equal(WarehouseQueueTransitionStage.NeedsReview, stillBlocked.Stage);
            Assert.Equal(0, scenario.Transport.Count(HttpMethod.Post));

            scenario.Transport.ChangeShipmentAction(1, "Отгрузить");
            var resumed = Value(await scenario.Exchange.ExecuteAsync(retry with { RequestId = Guid.NewGuid() }));
            Assert.True(resumed.ConfirmedNow);
            Assert.Equal(first.TransitionId, resumed.TransitionId);
            Assert.Equal(1, scenario.Transport.Count(HttpMethod.Patch));
            Assert.Equal(1, scenario.Transport.Count(HttpMethod.Post));
            await AssertConfirmedWithoutStockAsync(request, resumed.TransitionId);
            return;
        }
        if (interruption is Interruption.LostPost or Interruption.BadGatewayAfterPost or Interruption.GatewayTimeoutAfterPost)
        {
            Assert.Equal(WarehouseQueueTransitionStage.NeedsReview, first.Stage);
            Assert.False(first.CanRecheckPatch);
            var retry = Value(await scenario.Exchange.ExecuteAsync(request with { RequestId = Guid.NewGuid() }));
            Assert.Equal(first, retry);
            Assert.Equal(1, scenario.Transport.Count(HttpMethod.Post));
            return;
        }
        if (interruption == Interruption.LostPatch)
        {
            Assert.Equal(WarehouseQueueTransitionStage.PatchRequested, first.Stage);
            Assert.Equal(0, scenario.Transport.Count(HttpMethod.Post));
            first = Value(await scenario.Exchange.ExecuteAsync(request with
            {
                RequestId = Guid.NewGuid(), OperatorUserId = Guid.NewGuid().ToString("D")
            }));
        }
        Assert.True(first.ConfirmedNow);
        Assert.Equal(interruption is Interruption.LostPatch or Interruption.PatchHeaderOnlyDifference ? 2 : 1,
            scenario.Transport.Count(HttpMethod.Get));
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Post));
        await AssertConfirmedWithoutStockAsync(request, first.TransitionId);
    }

    [Theory]
    [InlineData(Interruption.UnpostedGet, null, 0, 0)]
    [InlineData(Interruption.UnpostedPatch, WarehouseQueueTransitionStage.PatchRequested, 1, 0)]
    [InlineData(Interruption.ChangedPatch, WarehouseQueueTransitionStage.NeedsReview, 1, 0)]
    [InlineData(Interruption.LostPatch, WarehouseQueueTransitionStage.PatchRequested, 1, 0)]
    [InlineData(Interruption.LostPost, WarehouseQueueTransitionStage.NeedsReview, 1, 1)]
    [InlineData(Interruption.RejectedPost, WarehouseQueueTransitionStage.PatchConfirmed, 1, 1)]
    public async Task Interrupted_start_resumes_only_from_saved_evidence(Interruption interruption,
        WarehouseQueueTransitionStage? stage, int patches, int posts)
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Receiving, interruption);
        var first = await scenario.Exchange.ExecuteAsync(scenario.Request);
        if (stage is null)
        {
            Error(first, OperationErrorType.Conflict);
            Assert.Contains("непроведенный ордер", first.Error!.Message);
            await using var db = database.CreateDbContext();
            Assert.False(await db.WarehouseQueueTransitions.AnyAsync(attempt => attempt.RefKey == scenario.Request.RefKey));
        }
        else
        {
            var saved = Value(first);
            Assert.Equal(stage.Value, saved.Stage);
            Assert.NotNull(saved.Error);
            Assert.False(saved.ConfirmedNow);
            var replay = Value(await scenario.Exchange.ExecuteAsync(scenario.Request));
            Assert.Equal(saved, replay);
        }
        Assert.Equal(patches, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(posts, scenario.Transport.Count(HttpMethod.Post));

        if (stage is null)
            return;

        var retry = Value(await scenario.Exchange.ExecuteAsync(scenario.Request with
        {
            RequestId = Guid.NewGuid(), OperatorUserId = Guid.NewGuid().ToString("D"),
            SessionUserId = Guid.NewGuid().ToString("D")
        }));
        var canResume = interruption is Interruption.LostPatch or Interruption.RejectedPost;
        Assert.Equal(canResume, retry.ConfirmedNow);
        Assert.Equal(patches, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(posts + (canResume ? 1 : 0), scenario.Transport.Count(HttpMethod.Post));
        if (canResume)
            await AssertConfirmedWithoutStockAsync(scenario.Request, retry.TransitionId);
        else
        {
            Assert.Equal(stage.Value, retry.Stage);
            await using var db = database.CreateDbContext();
            Assert.False(await db.WarehouseAuditEvents.AnyAsync(audit => audit.WarehouseQueueTransitionId == retry.TransitionId));
        }
    }

    [Fact]
    public async Task Start_checks_the_resource_when_only_the_patch_response_differs()
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Receiving, Interruption.ExtraPatchRowField);

        var started = Value(await scenario.Exchange.ExecuteAsync(scenario.Request));

        Assert.True(started.ConfirmedNow);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get, HttpMethod.Post },
            scenario.Transport.Calls.Select(call => call.Method));
        await AssertConfirmedWithoutStockAsync(scenario.Request, started.TransitionId);
    }

    [Theory]
    [InlineData("ВРаботе", 1)]
    [InlineData("КПоступлению", 2)]
    public async Task Start_review_before_post_can_resume_by_badge(string currentStatus, int expectedPatchCount)
    {
        const WarehouseQueueOrderKind kind = WarehouseQueueOrderKind.Receiving;
        using var scenario = await CreateAsync(kind, Interruption.ChangedPatch);
        var original = scenario.Request;
        var stopped = Value(await scenario.Exchange.ExecuteAsync(original));
        Assert.Equal(WarehouseQueueTransitionStage.NeedsReview, stopped.Stage);
        Assert.True(stopped.CanRecheckPatch);
        Assert.Equal(0, scenario.Transport.Count(HttpMethod.Post));

        scenario.Transport.ChangeFirstQuantity(3);
        var current = scenario.Transport.SetStatus(currentStatus);
        await SaveQueueProjectionAsync(original with { ReviewedSourceJson = current },
            "УТ-00000001", DateTimeOffset.UtcNow);
        await using var provider = CreateQueueServices();
        await using var scope = provider.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IWarehouseQueueQueryStore>();
        var warehouse = new WarehouseQueueWarehouse(original.WarehouseId, "Магазин", WarehouseQueueMode.Store);
        var card = Assert.IsType<WarehouseQueueOrderDetails>(await queries.FindAsync(
            new WarehouseQueueWorkspaceInfo(warehouse, [warehouse]), kind, original.RefKey, default));
        Assert.True(card.CanStart);
        Assert.False(card.CanComplete);

        var otherOperator = Guid.NewGuid();
        var store = new Warehouse { Id = warehouse.Id };
        var command = StartCommand(scenario, new OperatorDirectory(original.SessionUserId, otherOperator.ToString("D"), store),
            queries, store);
        var request = new StartWarehouseQueueOrderRequest(Guid.NewGuid(), original.SessionUserId, otherOperator,
            kind, original.RefKey, original.WarehouseId, card.SourceVersion!);

        var resumed = Value(await command.ExecuteAsync(request));

        Assert.True(resumed.ConfirmedNow);
        Assert.Equal(stopped.TransitionId, resumed.TransitionId);
        Assert.Equal(expectedPatchCount, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Post));
        await AssertConfirmedWithoutStockAsync(original, resumed.TransitionId);
    }

    [Fact]
    public async Task Parallel_starts_confirm_only_one_operator()
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Shipping);
        scenario.Transport.PausePatch = true;
        var first = scenario.Exchange.ExecuteAsync(scenario.Request);
        try
        {
            await scenario.Transport.PatchEntered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Error(await scenario.Exchange.ExecuteAsync(scenario.Request with
            {
                RequestId = Guid.NewGuid(), OperatorUserId = Guid.NewGuid().ToString("D")
            }), OperationErrorType.Conflict);
        }
        finally
        {
            scenario.Transport.ReleasePatch.TrySetResult();
        }
        var confirmed = Value(await first);
        Assert.True(confirmed.ConfirmedNow);
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Patch));
        Assert.Equal(1, scenario.Transport.Count(HttpMethod.Post));
        await AssertConfirmedWithoutStockAsync(scenario.Request, confirmed.TransitionId);
    }

    [Theory]
    [InlineData(true, WarehouseType.Addressed)]
    [InlineData(false, WarehouseType.Store)]
    public async Task Exchange_rechecks_actual_warehouse_before_contacting_1c(bool active, WarehouseType type)
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Shipping);
        await using var db = database.CreateDbContext();
        var warehouse = await db.Warehouses.SingleAsync(x => x.Id == scenario.Request.WarehouseId);
        Success(warehouse.ConfigureOperations(active, type));
        await db.SaveChangesAsync();
        Error(await scenario.Exchange.ExecuteAsync(scenario.Request), OperationErrorType.Conflict);
        Assert.Empty(scenario.Transport.Calls);
        Assert.False(await db.WarehouseQueueTransitions.AnyAsync(x => x.WarehouseId == warehouse.Id));
    }

    [Fact]
    public async Task Start_checks_current_store_assignment_and_badge_access_before_contacting_1c()
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Shipping);
        var request = CommandRequest(scenario.Request);
        var store = new Warehouse { Id = request.WarehouseId };
        var depot = new Warehouse { Id = Guid.NewGuid() };
        var users = new OperatorDirectory(request.SessionUserId, scenario.Request.OperatorUserId, store, depot);
        var orders = new StoredOrder(new WarehouseQueueStoredDocument("Подготовлен", scenario.Request.ReviewedSourceJson));
        var command = StartCommand(scenario, users, orders, store, depot);

        users.Assign(request.SessionUserId, null);
        Assert.Contains("в режиме магазина", (await command.ExecuteAsync(request)).Error?.Message);
        users.Assign(request.SessionUserId, depot);
        Assert.Contains("в режиме магазина", (await command.ExecuteAsync(request)).Error?.Message);
        users.Assign(request.SessionUserId, store);

        users.Assign(scenario.Request.OperatorUserId, null);
        Assert.Contains("не назначен склад", (await command.ExecuteAsync(request)).Error?.Message);
        users.Assign(scenario.Request.OperatorUserId, depot);
        Assert.Contains("не совпадает", (await command.ExecuteAsync(request)).Error?.Message);
        users.Assign(scenario.Request.OperatorUserId, store, DateTimeOffset.UtcNow.AddHours(1));
        Assert.Contains("активному пользователю", (await command.ExecuteAsync(request)).Error?.Message);
        users.Assign(scenario.Request.OperatorUserId, store);
        users.Operators.Remove(scenario.Request.OperatorUserId);
        Assert.Contains("Operator", (await command.ExecuteAsync(request)).Error?.Message);
        Assert.Empty(scenario.Transport.Calls);

        users.Operators.Add(scenario.Request.OperatorUserId);
        var result = Value(await command.ExecuteAsync(request));
        Assert.True(result.ConfirmedNow);
        await AssertConfirmedWithoutStockAsync(scenario.Request, result.TransitionId);
    }

    [Fact]
    public async Task Stale_card_is_rejected_and_the_original_request_replays_after_projection_changes()
    {
        using var scenario = await CreateAsync(WarehouseQueueOrderKind.Receiving);
        var request = CommandRequest(scenario.Request);
        var store = new Warehouse { Id = request.WarehouseId };
        var users = new OperatorDirectory(request.SessionUserId, scenario.Request.OperatorUserId, store);
        var initial = new WarehouseQueueStoredDocument("КПоступлению", scenario.Request.ReviewedSourceJson);
        var workingJson = JsonNode.Parse(initial.DocumentJson)!.AsObject();
        workingJson["Статус"] = "ВРаботе";
        var working = new WarehouseQueueStoredDocument("ВРаботе", workingJson.ToJsonString());
        var orders = new StoredOrder(working);
        var command = StartCommand(scenario, users, orders, store);

        Assert.Contains("после открытия карточки", (await command.ExecuteAsync(request)).Error?.Message);
        Assert.Empty(scenario.Transport.Calls);
        orders.Document = initial;
        var confirmed = Value(await command.ExecuteAsync(request));
        Assert.True(confirmed.ConfirmedNow);
        var callsAfterConfirmation = scenario.Transport.Calls.Count;

        orders.Document = working;
        var replay = Value(await command.ExecuteAsync(request));
        Assert.Equal(confirmed.TransitionId, replay.TransitionId);
        Assert.False(replay.ConfirmedNow);
        Error(await command.ExecuteAsync(request with { SourceVersion = working.Version }), OperationErrorType.Conflict);
        Assert.Equal(callsAfterConfirmation, scenario.Transport.Calls.Count);
    }

    [Theory]
    [InlineData(WarehouseQueueOrderKind.Receiving)]
    [InlineData(WarehouseQueueOrderKind.Shipping)]
    public async Task Active_address_link_prevents_a_store_start(WarehouseQueueOrderKind kind)
    {
        using var scenario = await CreateAsync(kind);
        var request = scenario.Request;
        var now = DateTimeOffset.UtcNow;
        await using (var db = database.CreateDbContext())
        {
            if (kind == WarehouseQueueOrderKind.Receiving)
            {
                var addressOrder = Value(ReceivingOrder.CreateNew(request.WarehouseId, now));
                AssignTestReceivingOrderNumber(addressOrder);
                var source = Value(ReceivingSourceDocument.Create(request.RefKey));
                var link = Value(ReceivingOrderSourceLink.Create(addressOrder.Id, source.Id, now));
                db.AddRange(addressOrder, source, link);
            }
            else
            {
                var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "SKU" };
                var source = Value(ShippingOrder.Create(new ShippingOrderImportSnapshot(request.RefKey, false, true,
                    "РО 1С", now.UtcDateTime, request.WarehouseId, null, ShippingOrderStatus.Prepared,
                    ShippingOrderQueue.Unknown, null, null, WarehouseOperation.CustomerShipment,
                    Guid.NewGuid(), PartyType.Partner,
                    [new ShippingOrderItemImportSnapshot(1, sku.Id, 3, 3, ShippingOrderAction.PickUp)], []), now));
                var assembly = PickingAssembly(request.WarehouseId);
                Value(assembly.AttachSource(request.RefKey, request.ReviewedSourceJson,
                    new Dictionary<Guid, decimal> { [sku.Id] = 3 }, assembly.ResponsibleUserId, DateTimeOffset.UtcNow));
                db.AddRange(sku, source, assembly);
            }
            await db.SaveChangesAsync();
        }

        var result = await scenario.Exchange.ExecuteAsync(request);
        Error(result, OperationErrorType.Conflict);
        Assert.Contains("адресным процессом", result.Error!.Message);
        Assert.Empty(scenario.Transport.Calls);
    }

    private static StartWarehouseQueueOrderRequest CommandRequest(WarehouseQueueExchangeRequest request) => new(
        request.RequestId, request.SessionUserId, Guid.Parse(request.OperatorUserId), request.Kind, request.RefKey,
        request.WarehouseId, CommandExecutor.ComputeHash(request.ReviewedSourceJson));

    private StartWarehouseQueueOrder StartCommand(Scenario scenario, OperatorDirectory users, IWarehouseQueueQueryStore order,
        Warehouse store, Warehouse? depot = null)
    {
        Success(store.ConfigureOperations(true, WarehouseType.Store));
        if (depot is not null) Success(depot.ConfigureOperations(true, WarehouseType.Addressed));
        var workspace = new WarehouseQueueWorkspace(new WarehousePermission(users), users, TimeProvider.System);
        return new StartWarehouseQueueOrder(workspace, order, new WarehouseQueueTransitionStore(database), scenario.Exchange);
    }

    private async Task AssertConfirmedWithoutStockAsync(WarehouseQueueExchangeRequest request, Guid transitionId)
    {
        await using var db = database.CreateDbContext();
        var transition = await db.WarehouseQueueTransitions.SingleAsync(item => item.Id == transitionId);
        Assert.Equal(WarehouseQueueTransitionStage.Confirmed, transition.Stage);
        Assert.Equal(204, transition.PostStatusCode);
        var audit = await db.WarehouseAuditEvents.SingleAsync(item => item.WarehouseQueueTransitionId == transitionId
            && item.CommandType != null);
        Assert.Equal(request.OperatorUserId, audit.ActorUserId);
        Assert.Equal(request.SessionUserId, audit.CommandUserId);
        var receipt = await db.CommandReceipts.SingleAsync(item => item.UserId == request.SessionUserId
            && item.CommandType == audit.CommandType && item.RequestId == request.RequestId);
        Assert.Equal(transitionId, receipt.ResultResourceId);
        Assert.False(await db.InventoryMovements.AnyAsync(item => item.WarehouseId == request.WarehouseId));
    }

    private async Task<Scenario> CreateAsync(WarehouseQueueOrderKind kind, Interruption? interruption = null,
        WarehouseQueueTab tab = WarehouseQueueTab.Initial, WarehouseType warehouseType = WarehouseType.Store)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Склад" };
        Success(warehouse.ConfigureOperations(true, warehouseType));
        await using (var db = database.CreateDbContext())
        {
            db.Warehouses.Add(warehouse);
            await db.SaveChangesAsync();
        }
        var refKey = Guid.NewGuid();
        var items = kind == WarehouseQueueOrderKind.Receiving ? "Товары" : "ОтгружаемыеТовары";
        var document = new JsonObject
        {
            ["Ref_Key"] = refKey.ToString("D"), ["Склад_Key"] = warehouse.Id.ToString("D"),
            ["Number"] = "УТ-00000001",
            ["Статус"] = WarehouseQueueStatus.ForTab(kind, tab),
            ["Posted"] = true, ["DeletionMark"] = false,
            [items] = new JsonArray(new JsonObject
            {
                ["LineNumber"] = "1", ["Номенклатура_Key"] = Guid.NewGuid().ToString("D"),
                ["Количество"] = 3, ["КоличествоУпаковок"] = 3
            })
        };
        if (kind == WarehouseQueueOrderKind.Shipping)
            document["ТоварыПоРаспоряжениям"] = new JsonArray();
        if (tab == WarehouseQueueTab.Working)
        {
            if (kind == WarehouseQueueOrderKind.Receiving)
                document[items]![0]!["Комментарий"] = "Строка источника";
            else
            {
                var firstSku = Guid.NewGuid().ToString("D");
                var secondSku = Guid.NewGuid().ToString("D");
                document[items] = new JsonArray(
                    ShipmentLine("1", firstSku, 5), ShipmentLine("2", secondSku, 10), ShipmentLine("3", firstSku, 12));
                document["ТоварыПоРаспоряжениям"] = new JsonArray(
                    BasisLine("1", firstSku, 17), BasisLine("2", secondSku, 10));
            }
        }
        var request = new WarehouseQueueExchangeRequest(kind, refKey, warehouse.Id,
            Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid(), document.ToJsonString());
        var transport = new SimulatedOneS(document, items, interruption);
        var client = new HttpClient(transport) { BaseAddress = new Uri("https://one-s.test/odata/") };
        var source = new WarehouseQueueOrderSource(new ReceivingSourceReader(client), new ReceivingSourceParser(),
            new ShippingSourceReader(client), new OneSDocumentWriter(client));
        var store = new WarehouseQueueTransitionStore(database);
        var confirm = new ConfirmWarehouseQueueTransition(store, new CommandExecutor(new CommandExecutionStore(database)), TimeProvider.System);
        return new Scenario(new WarehouseQueueOrderExchange(store, source, confirm, TimeProvider.System), request, transport, client);
    }

    private static JsonObject ShipmentLine(string number, string sku, decimal quantity) => new()
    {
        ["LineNumber"] = number, ["Номенклатура_Key"] = sku, ["Действие"] = "Отобрать",
        ["ЭтоУпаковочныйЛист"] = false, ["ЭтоСлужебнаяСтрокаПустогоУпаковочногоЛиста"] = 0,
        ["Количество"] = quantity, ["КоличествоУпаковок"] = quantity
    };

    private static JsonObject BasisLine(string number, string sku, decimal quantity) => new()
    {
        ["LineNumber"] = number, ["Номенклатура_Key"] = sku, ["Количество"] = quantity,
        ["Распоряжение"] = Guid.NewGuid().ToString("D"), ["Распоряжение_Type"] = "StandardODATA.Document_ЗаказКлиента"
    };

    private sealed record Scenario(WarehouseQueueOrderExchange Exchange, WarehouseQueueExchangeRequest Request,
        SimulatedOneS Transport, HttpClient Client) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private sealed class OperatorDirectory : IWarehouseQueueWorkspaceStore, IWarehousePermissionStore
    {
        private readonly Dictionary<string, WarehouseQueueUserWarehouse> _assignments = [];
        private readonly Warehouse[] _warehouses;

        public OperatorDirectory(string sessionId, string operatorId, params Warehouse[] warehouses)
        {
            _warehouses = warehouses;
            Operators = [sessionId, operatorId];
            Assign(sessionId, warehouses[0]);
            Assign(operatorId, warehouses[0]);
        }

        public HashSet<string> Operators { get; }

        public void Assign(string userId, Warehouse? warehouse, DateTimeOffset? lockoutEnd = null) =>
            _assignments[userId] = new WarehouseQueueUserWarehouse(warehouse?.Id, warehouse, lockoutEnd);

        public Task<WarehouseQueueUserWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct) =>
            Task.FromResult(_assignments.GetValueOrDefault(userId));

        public Task<IReadOnlyList<Warehouse>> ReadActiveWarehousesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Warehouse>>(_warehouses);

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(Operators.Contains(userId));
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class StoredOrder(WarehouseQueueStoredDocument document) : IWarehouseQueueQueryStore
    {
        public WarehouseQueueStoredDocument Document { get; set; } = document;

        public Task<WarehouseQueueStoredDocument?> FindDocumentAsync(WarehouseQueueWarehouse warehouse,
            WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct) => Task.FromResult<WarehouseQueueStoredDocument?>(Document);

        public Task<IReadOnlyList<WarehouseQueueOrderSummary>> ListAsync(IReadOnlyList<WarehouseQueueWarehouse> warehouses,
            WarehouseQueueOrderKind kind, WarehouseQueueTab tab, string? number, CancellationToken ct) => throw new NotSupportedException();

        public Task<WarehouseQueueOrderDetails?> FindAsync(WarehouseQueueWorkspaceInfo workspace, WarehouseQueueOrderKind kind,
            Guid refKey, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class SimulatedOneS(JsonObject document, string items, Interruption? interruption) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body)> Calls { get; } = [];
        public bool PausePatch { get; set; }
        public bool RejectNextPost { get; set; }
        public TaskCompletionSource PatchEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePatch { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count(HttpMethod method) => Calls.Count(call => call.Method == method);

        public string SetStatus(string status)
        {
            document["Статус"] = status;
            return document.ToJsonString();
        }

        public void ChangeFirstQuantity(decimal quantity)
        {
            document[items]![0]!["Количество"] = quantity;
            document[items]![0]!["КоличествоУпаковок"] = quantity;
        }

        public void ChangeShipmentAction(int index, string action) => document[items]![index]!["Действие"] = action;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, Uri.UnescapeDataString(request.RequestUri!.PathAndQuery), body));
            if (request.Method == HttpMethod.Get)
            {
                if (interruption == Interruption.UnpostedGet)
                    document["Posted"] = false;
                return Json("{\"value\":[" + document.ToJsonString() + "]}");
            }
            if (request.Method == HttpMethod.Patch)
            {
                PatchEntered.TrySetResult();
                if (PausePatch)
                    await ReleasePatch.Task.WaitAsync(ct);
                foreach (var (name, value) in JsonNode.Parse(body!)!.AsObject())
                    document[name] = value?.DeepClone();
                if (interruption == Interruption.UnpostedPatch)
                    document["Posted"] = false;
                if (interruption == Interruption.ChangedPatch && Count(HttpMethod.Patch) == 1)
                    document[items]![0]!["Количество"] = 4;
                if (interruption == Interruption.WrongAction)
                    document[items]![1]!["Действие"] = "Отобрать";
                if (interruption == Interruption.LostPatch)
                    throw new HttpRequestException("Ответ PATCH потерян.");
                var fullResponse = document.DeepClone().AsObject();
                fullResponse["DataVersion"] = "AAAAAAAaPvI=";
                fullResponse["Ответственный_Key"] = Guid.NewGuid().ToString("D");
                if (interruption == Interruption.ExtraPatchRowField)
                    fullResponse[items]![0]!["Ref_Key"] = document["Ref_Key"]?.DeepClone();
                if (interruption == Interruption.PatchHeaderOnlyDifference)
                    fullResponse["Комментарий"] = "Значение только в ответе PATCH";
                return Json(fullResponse.ToJsonString());
            }
            if (interruption == Interruption.LostPost)
                throw new HttpRequestException("Ответ POST потерян.");
            if (interruption == Interruption.BadGatewayAfterPost)
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            if (interruption == Interruption.GatewayTimeoutAfterPost)
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
            if (RejectNextPost || interruption == Interruption.RejectedPost && Count(HttpMethod.Post) == 1)
            {
                RejectNextPost = false;
                return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("Проведение отклонено.") };
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value) };
    }
}
