using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Receiving;

public sealed partial class ReceivingCycleWorkTests
{
    [Fact]
    public async Task Thirty_sources_three_workers_thirty_lpns_read_each_document_only_at_cycle_boundaries()
    {
        var series = await PrepareAsync(documentCount: 30, labelCount: 30);
        var users = new[] { "first", "second", "third" };
        var gate = series.Reader.Pause();
        var first = series.JoinAsync(users[0]);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var second = series.JoinAsync(users[1]);
        gate.Release.TrySetResult();
        Assert.Equal(series.OrderId, Value(await first));
        Assert.Equal(series.OrderId, Value(await second));
        Assert.Equal(series.Keys.Order(), series.Reader.Calls.Order());
        series.Reader.Calls.Clear();
        Value(await series.JoinAsync(users[2], selectLocation: false));
        Assert.Empty(series.Reader.Calls);

        var known = new Dictionary<Guid, long>();
        var postingReads = new ReceivingSqlReads();
        var reads = new ReceivingSqlReads();
        var query = new ReceivingWorkQueryStore(database.WithInterceptor(reads));
        for (int i = 0; i < series.Labels.Length; i++)
        {
            var user = users[i % users.Length];
            var id = await series.PrepareLpnAsync(i, user, series.Skus[0], 1m);
            var result = Value(await series.CloseAsync(id, user, postingReads));
            Assert.Equal(30m, result.UsedPlan);
            Assert.Equal(i + 1m, result.TotalFact);
            Assert.Empty(series.Reader.Calls);
            var progress = await query.GetMobileProgressAsync(series.OrderId, users[0], known, default);
            var changed = Assert.Single(progress!.ChangedLpns);
            Assert.Equal(id, changed.Id);
            Assert.Equal(user, changed.ResponsibleUserId);
            Assert.Equal(i + 1m, Assert.Single(progress.Items).Fact);
            known.Add(id, changed.Revision);
        }

        Assert.DoesNotContain(postingReads.Commands, sql => sql.Contains("[SnapshotJson]")
            || sql.Contains("UPDATE [ReceivingSourceDocuments]"));
        Assert.Equal(30, postingReads.Commands.Count(sql => sql.Contains("ReceivingSourceDocuments")
            && sql.Contains("HOLDLOCK")));
        Assert.DoesNotContain(reads.Commands, sql => sql.Contains("[SnapshotJson]"));
        reads.Commands.Clear();
        var unchanged = await query.GetMobileProgressAsync(series.OrderId, users[1], known, default);
        Assert.Empty(unchanged!.ChangedLpns);
        Assert.Empty(unchanged.RemovedLpnIds);
        Assert.DoesNotContain(reads.Commands, sql => sql.Contains("LicensePlateNumberPutaways")
            || sql.Contains("[ExpirationDate]") || sql.Contains("[SnapshotJson]"));
        Assert.Empty(series.Reader.Calls);

        Value(await series.CompleteAsync());
        Assert.Equal(series.Keys.Order(), series.Reader.Calls.Order());
        await using var verify = database.CreateDbContext();
        var cycle = await verify.ReceivingCycles.Include(x => x.SourceVersions)
            .SingleAsync(x => x.ReceivingOrderId == series.OrderId);
        Assert.False(cycle.SourceCheckFailed);
        Assert.Equal(30, cycle.SourceVersions.Count);
        Assert.Equal(3, await verify.ReceivingOrderParticipants.CountAsync(x => x.ReceivingCycleId == cycle.Id));
        Assert.Equal(30, await verify.InventoryMovements.CountAsync(x => x.WarehouseId == series.Warehouse));
        Assert.Equal(30m, (await verify.InventoryBalances.SingleAsync(x => x.WarehouseId == series.Warehouse)).Quantity);
    }

    [Fact]
    public async Task Background_failure_allows_later_join_but_reopened_cycle_requires_a_new_successful_check()
    {
        var series = await PrepareAsync();
        Value(await series.JoinAsync("first"));
        var id = await series.PrepareLpnAsync(0, "first", series.Skus[0], 1);
        Value(await series.CloseAsync(id, "first"));
        series.Reader.Fail = true;
        Assert.False((await series.Sync.ExecuteAsync(series.Keys[0])).IsSuccess);
        series.Reader.Calls.Clear();
        Value(await series.JoinAsync("second", selectLocation: false));
        Assert.Empty(series.Reader.Calls);
        Value(await series.CompleteAsync());
        Assert.Single(series.Reader.Calls);
        await using var check = database.CreateDbContext();
        var old = await check.ReceivingCycles.AsNoTracking().Include(x => x.SourceVersions)
            .SingleAsync(x => x.ReceivingOrderId == series.OrderId);
        Assert.True(old.SourceCheckFailed);
        Assert.Single(old.SourceVersions);

        Value(await series.ReopenAsync());
        series.Reader.Calls.Clear();
        Error(await series.JoinAsync("second"), OperationErrorType.Conflict);
        Assert.Single(series.Reader.Calls);
        series.Reader.Fail = false;
        series.Reader.Quantity = 4;
        Value(await series.JoinAsync("second"));
        Assert.Equal(2, series.Reader.Calls.Count);
        series.Reader.Quantity = 2;
        Value(await series.CompleteAsync("second"));
        Assert.Equal(3, series.Reader.Calls.Count);

        await using var verify = database.CreateDbContext();
        var cycles = await verify.ReceivingCycles.Include(x => x.SourceVersions)
            .Where(x => x.ReceivingOrderId == series.OrderId).OrderBy(x => x.Number).ToArrayAsync();
        Assert.Equal(2, cycles.Length);
        Assert.Equal(old.PlanSnapshotJson, cycles[0].PlanSnapshotJson);
        Assert.Equal(old.FactSnapshotJson, cycles[0].FactSnapshotJson);
        Assert.True(cycles[0].SourceCheckFailed);
        Assert.Equal(old.SourceVersions.Single().ReceivingSourceVersionId,
            cycles[0].SourceVersions.Single().ReceivingSourceVersionId);
        Assert.False(cycles[1].SourceCheckFailed);
        Assert.Equal(2m, JsonDocument.Parse(cycles[1].PlanSnapshotJson!).RootElement[0].GetProperty("Quantity").GetDecimal());
        Assert.Equal(1m, JsonDocument.Parse(cycles[1].FactSnapshotJson!).RootElement[0].GetProperty("Quantity").GetDecimal());
        Assert.Equal(LicensePlateNumberStatus.Closed, (await verify.LicensePlateNumbers.SingleAsync(x => x.Id == id)).Status);
        Assert.Single(await verify.InventoryMovements.Where(x => x.LicensePlateNumberId == id).ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replacing_source_with_same_count_during_check_blocks_cycle_transition(bool starting)
    {
        var series = await PrepareAsync();
        if (!starting) Value(await series.JoinAsync("first"));
        var extra = Guid.NewGuid();
        var replacement = Value(await series.Sync.ExecuteAsync(extra));
        var gate = series.Reader.Pause();
        var pending = starting ? series.JoinAsync("first") : series.CompleteAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            await using var change = database.CreateDbContext();
            var link = await change.ReceivingOrderSourceLinks.SingleAsync(x => x.ReceivingOrderId == series.OrderId);
            Success(link.Detach(DateTimeOffset.UtcNow));
            change.Add(Value(ReceivingOrderSourceLink.Create(series.OrderId,
                replacement.ReceivingSourceDocumentId, DateTimeOffset.UtcNow)));
            (await change.ReceivingOrders.SingleAsync(x => x.Id == series.OrderId)).RecordSourceCompositionChange();
            await change.SaveChangesAsync();
        }
        finally { gate.Release.TrySetResult(); }
        Error(await pending, OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        Assert.Equal(starting ? ReceivingOrderStatus.ReadyForReceiving : ReceivingOrderStatus.InReceiving,
            (await verify.ReceivingOrders.SingleAsync(x => x.Id == series.OrderId)).Status);
        Assert.Equal(starting ? 0 : 1, await verify.ReceivingOrderParticipants.CountAsync(x => x.ReceivingOrderId == series.OrderId));
    }

    [Fact]
    public async Task Repeated_json_skips_plan_loading_until_sku_projection_changes_and_rejects_another_sender()
    {
        var series = await PrepareAsync(skuCount: 2, missingLastSku: true);
        var key = series.Keys.Single();
        var reads = new ReceivingSqlReads();
        var parser = new ReceivingSourceParser();
        var sync = new SynchronizeReceivingSource(series.Reader, parser,
            new ReceivingSourceStore(database.WithInterceptor(reads), parser), TimeProvider.System);
        var version = Value(await sync.ExecuteAsync(key));
        Assert.DoesNotContain(reads.Commands, sql => sql.Contains("[ReceivingOrderItems]"));
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(new StockKeepingUnit { Id = series.Skus.Last(), Name = "Later" });
            await seed.SaveChangesAsync();
        }
        reads.Commands.Clear();
        Assert.Equal(version.Id, Value(await sync.ExecuteAsync(key)).Id);
        Assert.Contains(reads.Commands, sql => sql.Contains("[ReceivingOrderItems]"));
        series.Reader.Sender = Guid.NewGuid();
        series.Reader.Quantity = 9;
        Assert.False((await sync.ExecuteAsync(key)).IsSuccess);
        await using var verify = database.CreateDbContext();
        var items = await verify.ReceivingOrderItems.Where(x => x.ReceivingOrderId == series.OrderId).ToArrayAsync();
        Assert.Equal(2, items.Length);
        Assert.All(items, item => Assert.Equal(1m, item.CurrentPlanQuantity));
        var source = await verify.ReceivingSourceDocuments.SingleAsync(x => x.RefKey == key);
        Assert.Equal(version.Id, source.LastSuccessfulVersionId);
        Assert.NotNull(source.LastAttemptError);
    }

    [Fact]
    public async Task Notification_reducing_plan_keeps_posted_fact_and_only_blocks_the_affected_sku()
    {
        var series = await PrepareAsync(skuCount: 200, labelCount: 3, initialQuantity: 100);
        Value(await series.JoinAsync("first"));
        var first = await series.PrepareLpnAsync(0, "first", series.Skus[0], 80);
        Assert.Equal(80m, Value(await series.CloseAsync(first, "first")).TotalFact);
        var query = new ReceivingWorkQueryStore(database);
        var original = await query.GetMobileOrderAsync(series.OrderId, "first", default);
        Assert.Equal(200, original!.Items.Count);
        var revisions = original.Lpns.ToDictionary(x => x.Id, x => x.Revision);

        series.Reader.Calls.Clear();
        series.Reader.Quantity = 70;
        Value(await series.Sync.ExecuteAsync(series.Keys[0]));
        Assert.Single(series.Reader.Calls);
        var progress = await query.GetMobileProgressAsync(series.OrderId, "first", revisions, default);
        Assert.Empty(progress!.ChangedLpns);
        Assert.Equal(200, progress.Items.Count);
        var changed = progress.Items.Single(x => x.SkuId == series.Skus[0]);
        Assert.Equal(10m, changed.Fact - changed.Plan);
        Assert.Equal(80m, changed.Fact);

        var excess = await series.PrepareLpnAsync(1, "first", series.Skus[0], 1);
        Error(await series.CloseAsync(excess, "first"), OperationErrorType.Conflict);
        var ordinary = await series.PrepareLpnAsync(2, "first", series.Skus[1], 1);
        Assert.False(Value(await series.CloseAsync(ordinary, "first")).ManagerException);
        Error(await series.CloseAsync(excess, "manager"), OperationErrorType.Conflict);
        var web = new CloseReceivingLpn(new CommandExecutor(new CommandExecutionStore(database)),
            new ReceivingWorkStore(database), new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new WarehousePermission(new SeriesPermissions()), TimeProvider.System);
        var accepted = Value(await web.ExecuteFromWebAsync(new CloseReceivingLpnCommand(
            Guid.NewGuid(), series.OrderId, excess, "manager", 2)));
        Assert.True(accepted.ManagerException);
        Assert.Equal(81m, accepted.TotalFact);
        Assert.Single(series.Reader.Calls);
        var after = await query.GetMobileProgressAsync(series.OrderId, "first", revisions, default);
        Assert.Equal(new[] { ordinary, excess }.Order(), after!.ChangedLpns.Select(x => x.Id).Order());
        Assert.Equal(81m, after.Items.Single(x => x.SkuId == series.Skus[0]).Fact);
        await using var verify = database.CreateDbContext();
        Assert.Equal(80m, (await verify.InventoryMovements.SingleAsync(x => x.LicensePlateNumberId == first)).Quantity);
        Assert.Equal(3, await verify.InventoryMovements.CountAsync(x => x.WarehouseId == series.Warehouse));
    }

    [Fact]
    public async Task Extra_manager_role_does_not_override_mobile_participation_ownership_or_plan()
    {
        var series = await PrepareAsync(labelCount: 2);
        Value(await series.JoinAsync("first"));
        Error(await series.CompleteAsync("manager"), OperationErrorType.Conflict);
        Value(await series.JoinAsync("manager", selectLocation: false));
        var sku = series.Skus[0];
        var id = await series.PrepareLpnAsync(0, "first", sku, 1);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var store = new ReceivingWorkStore(database);
        var roles = new WarehousePermission(new SeriesPermissions());
        var edit = new EditReceivingLpn(executor, store, roles, TimeProvider.System);
        var clear = new ClearReceivingLpnItem(executor, store, roles, TimeProvider.System);
        var cancel = new CancelReceivingLpn(executor, store, roles, TimeProvider.System);

        Error(await edit.ExecuteAsync(new(Guid.NewGuid(), series.OrderId, id, sku, 2, null, "manager", 2)),
            OperationErrorType.Conflict);
        Error(await clear.ExecuteAsync(new(Guid.NewGuid(), series.OrderId, id, 2, "manager")),
            OperationErrorType.Conflict);
        Error(await cancel.ExecuteAsync(new(Guid.NewGuid(), series.OrderId, id, "manager", 2)),
            OperationErrorType.Conflict);
        Error(await series.CloseAsync(id, "manager"), OperationErrorType.Conflict);
        var own = await series.PrepareLpnAsync(1, "manager", sku, 2);
        Error(await series.CloseAsync(own, "manager"), OperationErrorType.Conflict);
        Assert.Equal(1m, Value(await series.CloseAsync(id, "first")).TotalFact);
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.InventoryMovements.Where(x => x.WarehouseId == series.Warehouse).ToListAsync());
        Assert.Equal(LicensePlateNumberStatus.Open,
            (await verify.LicensePlateNumbers.SingleAsync(x => x.Id == own)).Status);
    }

    [Fact]
    public async Task Web_cancellation_of_empty_lpn_requires_manager_and_reason_and_replays_once()
    {
        var series = await PrepareAsync();
        Value(await series.JoinAsync("first"));
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var store = new ReceivingWorkStore(database);
        var roles = new WarehousePermission(new SeriesPermissions());
        var id = Value(await new OpenReceivingLpn(executor, store, roles, TimeProvider.System)
            .ExecuteAsync(new(Guid.NewGuid(), series.OrderId, series.Labels[0], "first")));
        var cancel = new CancelReceivingLpn(executor, store, roles, TimeProvider.System);
        var request = new CancelReceivingLpnRequest(Guid.NewGuid(), series.OrderId, id, "manager", 1);
        const string reason = "Смена завершена";
        Error(await cancel.ExecuteFromWebAsync(request with { UserId = "first" }, reason), OperationErrorType.Conflict);
        Error(await cancel.ExecuteFromWebAsync(request, "  "), OperationErrorType.Invalid);
        Error(await cancel.ExecuteFromWebAsync(request with { ExpectedRevision = 2 }, reason), OperationErrorType.Conflict);
        Assert.Equal(id, Value(await cancel.ExecuteFromWebAsync(request, reason)));
        Assert.Equal(id, Value(await cancel.ExecuteFromWebAsync(request, reason)));
        Error(await cancel.ExecuteFromWebAsync(request, "Другая причина"), OperationErrorType.Conflict);
        Error(await cancel.ExecuteAsync(request), OperationErrorType.Conflict);
        Value(await series.CompleteAsync());
        await using var verify = database.CreateDbContext();
        var lpn = await verify.LicensePlateNumbers.SingleAsync(x => x.Id == id);
        Assert.Equal(LicensePlateNumberStatus.Cancelled, lpn.Status);
        Assert.Equal("manager", lpn.CancelledBy);
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.LicensePlateNumberId == id));
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x => x.RequestId == request.RequestId);
        using var values = JsonDocument.Parse(audit.AfterValuesJson!);
        Assert.Equal(reason, values.RootElement.GetProperty("Reason").GetString());
    }

    private async Task<ReceivingSeries> PrepareAsync(int documentCount = 1, int skuCount = 1,
        int labelCount = 1, decimal initialQuantity = 1, bool missingLastSku = false)
    {
        var warehouse = Guid.NewGuid();
        var zone = Zone(warehouse, "RC", ZoneType.Receiving);
        var location = Location(warehouse, zone, 1, allowsMultipleSkus: true);
        var batch = Value(LicensePlateNumberBatch.Issue(labelCount, "manager", DateTimeOffset.UtcNow));
        var keys = Enumerable.Range(0, documentCount).Select(_ => Guid.NewGuid()).ToArray();
        var skus = Enumerable.Range(0, skuCount).Select(_ => Guid.NewGuid()).ToArray();
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(new Warehouse { Id = warehouse, Name = "Receiving series" }, zone, location, batch);
            seed.AddRange(skus.Take(missingLastSku ? skuCount - 1 : skuCount)
                .Select(id => new StockKeepingUnit { Id = id, Name = $"Series {id:N}" }));
            await seed.SaveChangesAsync();
        }

        var reader = new SeriesReader(warehouse, skus) { Quantity = initialQuantity };
        var parser = new ReceivingSourceParser();
        var sync = new SynchronizeReceivingSource(reader, parser,
            new ReceivingSourceStore(database, parser), TimeProvider.System);
        foreach (var key in keys) Value(await sync.ExecuteAsync(key));
        var orderId = Value(await new CreateReceivingOrder(new ReceivingOrderStore(database),
            parser, TimeProvider.System).ExecuteAsync(new CreateReceivingOrderRequest(Guid.NewGuid(), keys, "manager")));
        reader.Calls.Clear();
        return new ReceivingSeries(database, orderId, warehouse, location.Id, keys, skus,
            batch.Labels.Select(x => x.Code).ToArray(), reader, sync);
    }

    private sealed record ReceivingSeries(SqlDatabase Database, Guid OrderId, Guid Warehouse, Guid LocationId,
        Guid[] Keys, Guid[] Skus, string[] Labels, SeriesReader Reader, SynchronizeReceivingSource Sync)
    {
        private CommandExecutor Executor => new(new CommandExecutionStore(Database));
        private ReceivingWorkStore Store => new(Database);
        private WarehousePermission Permission => new(new SeriesPermissions());

        public Task<OperationResult<Guid>> JoinAsync(string user, bool selectLocation = true) =>
            new JoinReceivingCycle(Executor, Store, Sync, new ReceivingSourceParser(), Permission, TimeProvider.System)
                .ExecuteAsync(new JoinReceivingCycleRequest(Guid.NewGuid(), OrderId, selectLocation ? LocationId : null, user));

        public Task<OperationResult<Guid>> CompleteAsync(string user = "first") =>
            new CompleteReceivingOrder(Executor, Store, Sync, Permission, TimeProvider.System)
                .ExecuteAsync(new CompleteReceivingOrderRequest(Guid.NewGuid(), OrderId, user));

        public Task<OperationResult<Guid>> ReopenAsync() =>
            new ReopenReceivingOrder(Executor, Store, Permission, TimeProvider.System)
                .ExecuteAsync(new ReopenReceivingOrderRequest(Guid.NewGuid(), OrderId, "manager", true));

        public async Task<Guid> PrepareLpnAsync(int index, string user, Guid sku, decimal quantity)
        {
            var id = Value(await new OpenReceivingLpn(Executor, Store, Permission, TimeProvider.System)
                .ExecuteAsync(new OpenReceivingLpnRequest(Guid.NewGuid(), OrderId, Labels[index], user)));
            Value(await new EditReceivingLpn(Executor, Store, Permission, TimeProvider.System)
                .ExecuteAsync(new EditReceivingLpnRequest(Guid.NewGuid(), OrderId, id, sku, quantity, null, user, 1)));
            return id;
        }

        public Task<OperationResult<CloseReceivingLpnResult>> CloseAsync(Guid id, string user,
            ReceivingSqlReads? reads = null)
        {
            var executor = reads is null ? Executor
                : new CommandExecutor(new CommandExecutionStore(Database.WithInterceptor(reads)));
            return new CloseReceivingLpn(executor, Store, new PostInventoryMovement.Handler(new InventoryPostingStore()),
                Permission, TimeProvider.System).ExecuteAsync(new CloseReceivingLpnCommand(Guid.NewGuid(), OrderId, id, user, 2));
        }
    }

    private sealed class SeriesPermissions : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId == "manager");
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class ReadGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class SeriesReader(Guid warehouse, Guid[] skus) : IReceivingSourceReader
    {
        private ReadGate? _gate;
        public ReadGate Pause() => _gate = new ReadGate();
        public ConcurrentQueue<Guid> Calls { get; } = new();
        public bool Fail { get; set; }
        public decimal Quantity { get; set; }
        public Guid Sender { get; set; } = Guid.NewGuid();

        public async Task<OperationResult<ReceivingSourceRead>> ReadAsync(Guid refKey, CancellationToken ct)
        {
            Calls.Enqueue(refKey);
            if (Interlocked.Exchange(ref _gate, null) is { } gate)
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            if (Fail) return OperationError.Failure("1С недоступна");
            var document = new
            {
                Ref_Key = refKey, Склад_Key = warehouse, Отправитель = Sender,
                Posted = true, DeletionMark = false, Number = "Series",
                Товары = skus.Select((id, i) => new
                {
                    LineNumber = i + 1, Номенклатура_Key = id, Количество = i == 0 ? Quantity : 1m
                })
            };
            return new ReceivingSourceRead(refKey, JsonSerializer.Serialize(new { value = new[] { document } }));
        }
    }

    private sealed class ReceivingSqlReads : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
