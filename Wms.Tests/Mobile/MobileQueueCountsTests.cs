using System.Net;
using System.Net.Http.Json;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Tests.Mobile;

public sealed class MobileQueueCountsTests
{
    private readonly Guid _warehouse = Guid.NewGuid();
    private readonly MobileWarehouseSelection _selection = new();
    private readonly CachedMobileSessionStore _sessions = new(new MemoryStore());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Menu_requests_only_warehouses_and_one_summary(bool useDefault)
    {
        await Login(useDefault ? _warehouse : null);
        var counts = new MobileQueueCountsResponse(0, 5, 2);
        using var handler = new QueueHandler(path => Task.FromResult(path == MobileApiRoutes.Warehouses
            ? Warehouses() : Ok(counts)));
        using var http = handler.Client();
        var shown = new List<MobileQueueCountsResponse>();
        await Menu(http).RefreshAsync(shown.Add, default);
        Assert.Equal(counts, Assert.Single(shown));
        Assert.Equal(new[]
        {
            MobileApiRoutes.Warehouses, $"{MobileApiRoutes.QueueCounts}?warehouseId={_warehouse:D}"
        }, handler.Paths);
    }

    [Fact]
    public async Task Only_addressed_warehouse_replaces_unavailable_default()
    {
        await Login(Guid.NewGuid());
        var available = new MobileWarehouseResponse(_warehouse, "Склад");
        var another = new MobileWarehouseResponse(Guid.NewGuid(), "Другой склад");
        Assert.Equal(-1, _selection.Resolve([available, another]).Index);
        Assert.Equal(0, _selection.Resolve([available]).Index);
        Assert.Equal(1, _selection.Resolve([another, available]).Index);
    }

    [Theory]
    [InlineData("warehouse", true)]
    [InlineData("warehouse", false)]
    [InlineData("profile", false)]
    [InlineData("logout", true)]
    [InlineData("logout", false)]
    [InlineData("login", false)]
    [InlineData("refresh", false)]
    [InlineData("cancel", false)]
    public async Task Late_response_is_discarded_except_for_token_renewal(string change, bool beforeResolution)
    {
        await Login(_warehouse);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new QueueHandler(path =>
        {
            if (!beforeResolution && path == MobileApiRoutes.Warehouses)
                return Task.FromResult(Warehouses());
            waiting.TrySetResult();
            return reply.Task;
        });
        using var http = handler.Client();
        using var cancellation = new CancellationTokenSource();
        var shown = new List<MobileQueueCountsResponse>();
        var pending = Menu(http).RefreshAsync(shown.Add, cancellation.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        switch (change)
        {
            case "warehouse":
                _selection.Select(Guid.NewGuid());
                _selection.Select(_warehouse);
                break;
            case "profile":
                _selection.Initialize(new("other", "Other", "other@example.org", _warehouse));
                break;
            case "logout":
                _sessions.Clear();
                break;
            case "login":
                _sessions.Clear();
                await _sessions.SaveAsync(Session("new"));
                break;
            case "refresh":
                Assert.True(await _sessions.TryRefreshAsync((await _sessions.GetAsync())!, Session("renewed")));
                break;
            case "cancel":
                cancellation.Cancel();
                break;
        }
        var counts = new MobileQueueCountsResponse(3, 4, 5);
        reply.SetResult(beforeResolution ? Warehouses() : Ok(counts));
        try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Assert.Equal(beforeResolution ? 1 : 2, handler.Paths.Count);
        if (change == "refresh") Assert.Equal(counts, Assert.Single(shown));
        else Assert.Empty(shown);
    }

    [Fact]
    public async Task Incomplete_summary_cannot_display_partial_or_default_counts()
    {
        await Login(_warehouse);
        using var handler = new QueueHandler(path => Task.FromResult(
            path == MobileApiRoutes.Warehouses ? Warehouses() : Ok(new { Receiving = 3, Picking = 1 })));
        using var http = handler.Client();
        var shown = new List<MobileQueueCountsResponse>();
        await Assert.ThrowsAsync<HttpRequestException>(() => Menu(http).RefreshAsync(shown.Add, default));
        Assert.Empty(shown);
        Assert.Equal(2, handler.Paths.Count);
    }

    private MobileMenuCounts Menu(HttpClient http) =>
        new(new MobileReferenceDataClient(new MobileApiTransport(http)), _selection, _sessions);

    private async Task Login(Guid? warehouse)
    {
        await _sessions.SaveAsync(Session("first"));
        _selection.Initialize(new("operator", "Operator", "operator@example.org", warehouse));
    }

    private static MobileSession Session(string token) =>
        new("Bearer", token, $"refresh-{token}", DateTimeOffset.UtcNow.AddHours(1));

    private HttpResponseMessage Warehouses() => Ok(new[] { new MobileWarehouseResponse(_warehouse, "Warehouse") });

    private static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class QueueHandler(Func<string, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://wms.invalid/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            return respond(path);
        }
    }

    private sealed class MemoryStore : IMobileSessionStore
    {
        private MobileSession? _session;
        public Task<MobileSession?> GetAsync() => Task.FromResult(_session);
        public Task SaveAsync(MobileSession session)
        {
            _session = session;
            return Task.CompletedTask;
        }
        public void Clear() => _session = null;
    }
}
