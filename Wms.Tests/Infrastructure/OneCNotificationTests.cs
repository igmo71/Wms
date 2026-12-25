using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wms.Application.Authorization;
using Wms.Application.OneCNotifications;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Integration;
using Wms.Integration.OneS;
using Wms.WebApi.OneC;

namespace Wms.Tests.Infrastructure;

public sealed class OneCNotificationTests(SqlDatabase database) : IClassFixture<SqlDatabase>, IAsyncLifetime
{
    private const string Catalog = "Catalog_Номенклатура";
    private const string Barcodes = "InformationRegister_ШтрихкодыНоменклатуры";
    private readonly ManualClock _clock = new();
    private OneCNotificationStore Store => new(database, _clock);
    private static readonly CancellationToken Ct = CancellationToken.None;

    public async Task InitializeAsync()
    {
        await using var db = database.CreateDbContext();
        await db.OneCNotifications.ExecuteDeleteAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Migration_preserves_existing_data_and_creates_empty_queue()
    {
        var old = new SqlDatabase();
        try
        {
            await using var db = old.CreateDbContext();
            await db.GetService<IMigrator>().MigrateAsync("20261223203236_WarehouseEventReservationDispatch");
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO [Warehouses] ([Id], [Name], [DeletionMark]) VALUES ({id}, N'Existing', 0)");
            await db.Database.MigrateAsync();
            await using var verify = old.CreateDbContext();
            Assert.True(await verify.Warehouses.AnyAsync(x => x.Id == id));
            Assert.False(await verify.OneCNotifications.AnyAsync());
        }
        finally { await old.DisposeAsync(); }
    }

    [Fact]
    public async Task Endpoint_acknowledges_whole_batch_only_after_commit_and_merges_per_resource()
    {
        var key = Guid.NewGuid();
        var second = Guid.NewGuid();
        var signal = new OneCNotificationSignal(_clock);
        var wake = signal.WaitAsync(null, Ct);
        async Task<int?> Send(IOneCNotificationStore queue, params string?[] values) =>
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(
                await OneCNotificationEndpoint.AcceptAsync(Barcodes, values, queue, signal, Ct)).StatusCode;

        Assert.Equal(400, await Send(Store, key.ToString(), "bad"));
        Assert.Equal(400, await Send(Store, key.ToString(), Guid.Empty.ToString()));
        var failing = new OneCNotificationStore(database.WithInterceptor(new FailBeforeCommit()), _clock);
        Assert.Equal(503, await Send(failing, key.ToString(), second.ToString()));
        Assert.False(wake.IsCompleted);
        Assert.Equal(0, (await Store.StatusAsync(Ct)).Pending);

        Assert.Equal(200, await Send(Store, key.ToString(), second.ToString(), key.ToString("N")));
        await wake.WaitAsync(TimeSpan.FromSeconds(5));
        await Store.EnqueueAsync(Catalog, [key], Ct);
        Assert.Equal(3, (await Store.StatusAsync(Ct)).Pending);
        var imported = new HashSet<(string, Guid)>();
        for (var i = 0; i < 3; i++)
        {
            await using var work = await ClaimAsync();
            Assert.True(imported.Add((work.Resource, work.RefKey)));
            await Store.CompleteAsync(work, null, Ct);
        }
        Assert.Contains((Catalog, key), imported);
        Assert.Contains((Barcodes, key), imported);
        Assert.Contains((Barcodes, second), imported);
        Assert.Null((await Store.PollAsync(Ct)).Work);
    }

    [Fact]
    public async Task Crash_after_import_replays_without_duplicate_version_and_fences_old_completion()
    {
        var key = Guid.NewGuid();
        await Store.EnqueueAsync(OneCNotification.Receiving, [key], Ct);
        _clock.Advance(3);
        var reader = new Reader();
        var parser = new ReceivingSourceParser();
        var sync = new SynchronizeReceivingSource(reader, parser, new ReceivingSourceStore(database, parser), _clock);
        var interrupted = await ClaimAsync();
        Guid version;
        await using (interrupted)
        {
            Assert.Null((await Store.PollAsync(Ct)).Work);
            version = (await sync.ExecuteAsync(key)).Value!.Id;
        }
        await using var replay = await ClaimAsync();
        Assert.NotEqual(interrupted.ClaimId, replay.ClaimId);
        await Store.CompleteAsync(interrupted, null, Ct);
        Assert.Equal(1, (await Store.StatusAsync(Ct)).Pending);
        Assert.Equal(version, (await sync.ExecuteAsync(replay.RefKey)).Value!.Id);
        await Store.CompleteAsync(replay, null, Ct);
        Assert.Equal(0, (await Store.StatusAsync(Ct)).Pending);
        await using var db = database.CreateDbContext();
        var document = await db.ReceivingSourceDocuments.SingleAsync(x => x.RefKey == key);
        Assert.Equal(1, await db.ReceivingSourceVersions.CountAsync(x => x.ReceivingSourceDocumentId == document.Id));
    }

    [Theory]
    [InlineData(OneCNotification.Receiving)]
    [InlineData(OneCNotification.Shipping)]
    public async Task Signals_move_deadline_to_five_seconds_and_do_not_block_other_ready_work(string type)
    {
        var key = Guid.NewGuid();
        var start = _clock.GetUtcNow();
        var signal = new OneCNotificationSignal(_clock);
        for (var second = 0; second <= 2; second++)
        {
            if (second > 0) _clock.Advance(1);
            await OneCNotificationEndpoint.AcceptAsync(type, [key.ToString()], Store, signal, Ct);
            // Commit between poll and wait must not lose the pulse.
            await signal.WaitAsync(null, Ct).WaitAsync(TimeSpan.FromSeconds(5));
            var poll = await Store.PollAsync(Ct);
            Assert.Null(poll.Work);
            Assert.Equal(start.AddSeconds(second + 3), poll.NextAtUtc);
        }
        var busy = Guid.NewGuid();
        for (int i = 0; i < 12; i++)
            await Store.EnqueueAsync(type, [busy], Ct);
        await Store.EnqueueAsync(Barcodes, [key], Ct);
        await using (var barcode = await ClaimAsync())
        {
            Assert.Equal(Barcodes, barcode.Resource);
            await Store.CompleteAsync(barcode, null, Ct);
        }
        var waiting = signal.WaitAsync((await Store.PollAsync(Ct)).NextAtUtc, Ct);
        _clock.Advance(2);
        Assert.False(waiting.IsCompleted);
        await Store.EnqueueAsync(type, [busy], Ct);
        Assert.Null((await Store.PollAsync(Ct)).Work);
        _clock.Advance(1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(start.AddSeconds(5), _clock.GetUtcNow());
        await using (var work = await ClaimAsync())
        {
            Assert.Equal(key, work.RefKey);
            await Store.CompleteAsync(work, null, Ct);
        }
        var next = await Store.PollAsync(Ct);
        Assert.Null(next.Work);
        Assert.Equal(start.AddSeconds(7), next.NextAtUtc);
    }

    [Fact]
    public async Task Worker_reads_latest_document_once_at_second_five_and_suspends_invalid_projection()
    {
        var key = Guid.NewGuid();
        var reader = new IncompleteShippingReader(_clock);
        var start = _clock.GetUtcNow();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(_clock)
            .AddScoped<IOneCNotificationStore>(_ => Store)
            .AddScoped(_ => new SynchronizeShippingSource(reader, new ShippingSourceStore(database), _clock))
            .AddOneCNotifications();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var worker = provider.GetRequiredService<IHostedService>();
        var signal = provider.GetRequiredService<OneCNotificationSignal>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        for (var i = 0; i <= 2; i++)
        {
            if (i > 0) _clock.Advance(1);
            await OneCNotificationEndpoint.AcceptAsync(OneCNotification.Shipping, [key.ToString()], Store, signal, ct);
        }

        // Consume the startup pulse before advancing to the last deadline.
        await worker.StartAsync(ct);
        try
        {
            await _clock.IdleAfterPulse.Task.WaitAsync(ct);
            _clock.Advance(2);
            Assert.Empty(reader.Reads);
            _clock.Advance(1);
            await _clock.FallbackScheduled.Task.WaitAsync(ct);
            Assert.Equal(start.AddSeconds(5), Assert.Single(reader.Reads));
            var error = (await Store.StatusAsync(ct)).LastError!;
            Assert.Equal(OneCNotificationFailure.Invalid, error.Reason);
            Assert.Null(error.RetryAtUtc);
            Assert.DoesNotContain("private-value", error.Description);
            Assert.Null((await Store.PollAsync(ct)).Work);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    private sealed class IncompleteShippingReader(TimeProvider clock) : IShippingSourceReader
    {
        public List<DateTimeOffset> Reads { get; } = [];

        public Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(Guid refKey, CancellationToken ct)
        {
            Reads.Add(clock.GetUtcNow());
            return Task.FromResult(ShippingSourceParser.Parse(refKey, $$"""
                {"value":[{"Ref_Key":"{{refKey}}","Комментарий":"private-value",
                    "ОтгружаемыеТовары":[],"ТоварыПоРаспоряжениям":[]}]}
                """));
        }
    }

    [Fact]
    public async Task New_receipt_after_ready_query_moves_deadline_before_claim()
    {
        var key = Guid.NewGuid();
        await Store.EnqueueAsync(OneCNotification.Shipping, [key], Ct);
        _clock.Advance(3);
        var racing = new OneCNotificationStore(new BeforeLease(database,
            () => Store.EnqueueAsync(OneCNotification.Shipping, [key], Ct)), _clock);
        var poll = await racing.PollAsync(Ct);
        Assert.Null(poll.Work);
        Assert.Equal(_clock.GetUtcNow().AddSeconds(3), poll.NextAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Notification_during_read_survives_old_result_and_respects_new_deadline(bool oldFailed)
    {
        var key = Guid.NewGuid();
        var first = _clock.GetUtcNow();
        await Store.EnqueueAsync(OneCNotification.Receiving, [key], Ct);
        _clock.Advance(3);
        await using (var previous = await ClaimAsync())
        {
            await Store.EnqueueAsync(OneCNotification.Receiving, [key], Ct);
            await Store.CompleteAsync(previous, oldFailed ? OneCNotificationFailure.Invalid : null, Ct);
        }
        Assert.Equal(first, (await Store.StatusAsync(Ct)).OldestAtUtc);
        Assert.Equal(0, await Store.RetryFailedAsync(Ct));
        Assert.Null((await Store.PollAsync(Ct)).Work);
        _clock.Advance(3);
        await using var latest = await ClaimAsync();
        Assert.Equal(key, latest.RefKey);
        await Store.CompleteAsync(latest, null, Ct);
        Assert.Equal(0, (await Store.StatusAsync(Ct)).Pending);
    }

    [Fact]
    public async Task Lost_signal_is_recovered_by_fallback_and_retries_survive_restart()
    {
        var key = Guid.NewGuid();
        var signal = new OneCNotificationSignal(_clock);
        var waiting = signal.WaitAsync((await Store.PollAsync(Ct)).NextAtUtc, Ct);
        await Store.EnqueueAsync(Catalog, [key], Ct);
        _clock.Advance(29);
        Assert.False(waiting.IsCompleted);
        _clock.Advance(1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        var attempt = 0;
        foreach (var seconds in new[] { 5, 15, 30, 60, 300, 300 })
        {
            await using (var work = await ClaimAsync())
            {
                Assert.Equal(key, work.RefKey);
                await Store.CompleteAsync(work, OneCNotificationFailure.Temporary, Ct);
            }
            Assert.Equal(++attempt, (await Store.StatusAsync(Ct)).LastError!.Attempts);
            var poll = await Store.PollAsync(Ct);
            Assert.Null(poll.Work);
            Assert.Equal(_clock.GetUtcNow().AddSeconds(seconds), poll.NextAtUtc);
            var wake = signal.WaitAsync(poll.NextAtUtc, Ct);
            var delay = Math.Min(30, seconds);
            _clock.Advance(delay - 1);
            Assert.False(wake.IsCompleted);
            Assert.Null((await Store.PollAsync(Ct)).Work);
            _clock.Advance(1);
            await wake.WaitAsync(TimeSpan.FromSeconds(5));
            _clock.Advance(seconds - delay);
        }
        await using var success = await ClaimAsync();
        await Store.CompleteAsync(success, null, Ct);
        Assert.Null((await Store.StatusAsync(Ct)).LastError);
    }

    [Fact]
    public async Task Diagnostics_and_retry_require_admin_and_keep_invalid_rows_until_retry()
    {
        var admin = new ManageOneCNotifications(Store, new Rights());
        var empty = (await admin.StatusAsync("admin")).Value!;
        Assert.Equal(new OneCNotificationStatus(0, 0, null, null), empty);
        var first = _clock.GetUtcNow();
        var key = Guid.NewGuid();
        await Store.EnqueueAsync(OneCNotification.Shipping, [key], Ct);
        _clock.Advance(1);
        await Store.EnqueueAsync(OneCNotification.Shipping, [key], Ct);
        await Store.EnqueueAsync(Catalog, [key], Ct);
        await using (var busy = await ClaimAsync())
            await Store.CompleteAsync(busy, OneCNotificationFailure.Busy, Ct);
        _clock.Advance(1);
        await Store.EnqueueAsync(Barcodes, [key], Ct);
        await using (var invalid = await ClaimAsync())
            await Store.CompleteAsync(invalid, OneCNotificationFailure.Invalid, Ct);

        foreach (var denied in new[] { null, "", "manager", "operator" })
        {
            Assert.False((await admin.StatusAsync(denied)).IsSuccess);
            Assert.False((await admin.RetryFailedAsync(denied)).IsSuccess);
        }
        var state = (await admin.StatusAsync("admin")).Value!;
        Assert.Equal(3, state.Pending);
        Assert.Equal(2, state.Failed);
        Assert.Equal(TimeSpan.FromSeconds(2), _clock.GetUtcNow() - state.OldestAtUtc!.Value);
        Assert.Equal(first, state.OldestAtUtc);
        Assert.Equal(Barcodes, state.LastError!.Resource);
        Assert.Equal(OneCNotificationFailure.Invalid, state.LastError.Reason);
        Assert.Contains("Некорректные данные", state.LastError.Description);
        Assert.Null(state.LastError.RetryAtUtc);
        Assert.Null((await Store.PollAsync(Ct)).Work);

        Assert.Equal(2, (await admin.RetryFailedAsync("admin")).Value);
        Assert.Equal(0, (await admin.RetryFailedAsync("admin")).Value);
        for (var i = 0; i < 2; i++)
        {
            await using var retry = await ClaimAsync();
            Assert.NotEqual(OneCNotification.Shipping, retry.Resource);
            await Store.CompleteAsync(retry, null, Ct);
        }
        Assert.Equal(first.AddSeconds(4), (await Store.PollAsync(Ct)).NextAtUtc);
    }

    [Fact]
    public async Task Manual_retry_during_background_retry_does_not_replace_claim_or_consume_new_signal()
    {
        var key = Guid.NewGuid();
        var admin = new ManageOneCNotifications(Store, new Rights());
        await Store.EnqueueAsync(Catalog, [key], Ct);
        await using (var work = await ClaimAsync())
            await Store.CompleteAsync(work, OneCNotificationFailure.NotFound, Ct);
        _clock.Advance(5);
        await using (var retry = await ClaimAsync())
        {
            Assert.Equal(0, (await admin.RetryFailedAsync("admin")).Value);
            Assert.Null((await Store.PollAsync(Ct)).Work);
            await Store.EnqueueAsync(Catalog, [key], Ct);
            await Store.CompleteAsync(retry, null, Ct);
        }
        await using var fresh = await ClaimAsync();
        Assert.Equal(key, fresh.RefKey);
        await Store.CompleteAsync(fresh, null, Ct);
        Assert.Equal(0, (await Store.StatusAsync(Ct)).Pending);
    }

    private async Task<OneCNotificationClaim> ClaimAsync() =>
        Assert.IsType<OneCNotificationClaim>((await Store.PollAsync(Ct)).Work);

    private sealed class Rights : IWarehouseAdministratorPermissionStore
    {
        public Task<bool> HasAdministratorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId == "admin");
    }

    private sealed class Reader : IReceivingSourceReader
    {
        public Task<OperationResult<ReceivingSourceRead>> ReadAsync(Guid refKey, CancellationToken ct) =>
            Task.FromResult<OperationResult<ReceivingSourceRead>>(new ReceivingSourceRead(refKey,
                $$"""{"value":[{"Ref_Key":"{{refKey}}","Товары":[]}]}"""));
    }

    private sealed class FailBeforeCommit : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("commit failed");
    }

    private sealed class BeforeLease(SqlDatabase database, Func<Task> enqueue)
        : IDbContextFactory<ApplicationDbContext>
    {
        private int _calls;
        public ApplicationDbContext CreateDbContext() => database.CreateDbContext();

        public async Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (++_calls == 2) await enqueue();
            return CreateDbContext();
        }
    }

    // One active WaitAsync at a time, just like the sequential worker.
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch.AddYears(55);
        private Scheduled? _timer;
        public override DateTimeOffset GetUtcNow() => _now;

        public TaskCompletionSource IdleAfterPulse { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FallbackScheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waits;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Scheduled(_now + dueTime, callback, state);
            _timer = timer;
            if (++_waits == 2) IdleAfterPulse.TrySetResult();
            if (dueTime == TimeSpan.FromSeconds(30)) FallbackScheduled.TrySetResult();
            return timer;
        }

        public void Advance(int seconds)
        {
            _now = _now.AddSeconds(seconds);
            if (_timer is { } timer && timer.At <= _now)
            {
                _timer = null;
                timer.Fire();
            }
        }

        private sealed class Scheduled(DateTimeOffset at, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public DateTimeOffset At => at;
            public void Fire() { if (!_disposed) callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
