using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Tests.Mobile;

public sealed class MobileCommandRecoveryTests
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly Guid _warehouse = Guid.NewGuid();
    private readonly Guid _sku = Guid.NewGuid();

    [Theory]
    [InlineData("pick", false)]
    [InlineData("pick", true)]
    [InlineData("transfer", false)]
    [InlineData("transfer", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    public async Task Only_uncertain_write_can_be_replayed_and_only_reads_follow_confirmation(string action, bool lost)
    {
        using var handler = new CommandHandler(this, action, lost);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var api = new MobileApiTransport(http);
        if (action == "pick")
        {
            var process = new PickingAssemblyProcess(new MobilePickingClient(api));
            await Check(process, () => process.ConfirmPickAsync(_id, _warehouse, 7, "PK1", _sku, null, 2, Guid.NewGuid()));
        }
        else if (action == "transfer")
        {
            var process = new ReplenishmentTaskProcess(new MobileReplenishmentClient(api));
            await Check(process, () => process.TransferAsync(_id, _warehouse, Guid.NewGuid(), "PK1", _sku, null, 2));
        }
        else
        {
            var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(api));
            await Check(process, () => process.CloseLpnAsync(_id, Guid.NewGuid(), null));
            Assert.Equal(_id, process.LastCloseResult!.LpnId);
        }

        async Task Check<T>(MobileCommandProcess<T> process, Func<Task<T>> execute)
        {
            if (lost)
            {
                await Assert.ThrowsAsync<HttpRequestException>(execute);
                Assert.True(process.HasPendingCommand);
                Assert.False(process.NeedsRefresh);
                await Assert.ThrowsAsync<InvalidOperationException>(execute);
                Assert.Single(handler.Writes);
                Assert.Equal(0, handler.Reads);
            }

            // POST succeeded. A malformed GET, a rejected GET and a dropped GET must all leave only a read.
            await Assert.ThrowsAsync<HttpRequestException>(lost ? process.RetryAsync : execute);
            Assert.False(process.HasPendingCommand);
            Assert.True(process.NeedsRefresh);
            Assert.Equal("Обновить данные", process.RecoveryButtonText);
            await Assert.ThrowsAsync<InvalidOperationException>(execute);
            await Assert.ThrowsAsync<MobileApiException>(process.RetryAsync);
            Assert.True(process.NeedsRefresh);
            await Assert.ThrowsAsync<HttpRequestException>(process.RetryAsync);
            Assert.True(process.NeedsRefresh);
            await process.RetryAsync();
            Assert.False(process.HasPendingAction);
            await Assert.ThrowsAsync<InvalidOperationException>(process.RetryAsync);
            Assert.Equal(4, handler.Reads);
            Assert.Equal(lost ? 2 : 1, handler.Writes.Count);
            var original = Assert.Single(handler.Writes.Distinct());
            using var json = JsonDocument.Parse(original.Body);
            Assert.NotEqual(Guid.Empty, json.RootElement.GetProperty("clientRequestId").GetGuid());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Confirmed_selection_is_retired_before_route_or_next_sku_can_fail(bool shortage, bool failSku)
    {
        var selectionId = Guid.NewGuid();
        var source = new MobilePickingScannedSourceResponse(Guid.NewGuid(), "PK1", _sku, null, 2, 2, 2, 0, 0, false);
        var selected = new MobilePickingSourceSelectionResponse(selectionId, MobilePickingSourceSelectionState.Active,
            8, 0, source, 2);
        var work = new MobilePickingWorkResponse(_id, MobilePickingAssemblyStatus.InProgress, 8, "u", [], []);
        var step = new MobilePickingRouteStepResponse(Guid.NewGuid(), "PK2", _sku, null, 1, false);
        var route = new MobilePickingRouteResponse(8, [step], [], work);
        static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => Ok(selected),
            2 or 4 => Detail("pick"),
            3 => Ok(new MobilePickingResourceIdResponse(_id)),
            5 when !failSku => new(HttpStatusCode.OK) { Content = new StringContent("{") },
            5 => Ok(route),
            6 when failSku => throw new HttpRequestException("dropped"),
            _ when n == (failSku ? 7 : 6) => Detail("pick"),
            _ when n == (failSku ? 8 : 7) => Ok(route),
            _ => Ok(new MobilePickingSkuResponse(_sku, 3, 2, 1, []))
        });
        using var http = handler.Client();
        var client = new MobilePickingClient(new MobileApiTransport(http));
        var process = new PickingAssemblyProcess(client);
        await process.SelectSourceAsync(_id, _warehouse, 8, "PK1", _sku, null, 2);
        Assert.Equal(selectionId, process.ActiveSelection!.SelectionId);
        var assembly = shortage
            ? await process.ReportShortageAsync(_id, _warehouse, 8, "PK1", _sku, null, 2, 1, selectionId, null)
            : await process.ConfirmPickAsync(_id, _warehouse, 8, "PK1", _sku, null, 2, selectionId);
        async Task Next()
        {
            Assert.Null(process.ActiveSelection);
            var next = await client.RouteAsync(_id, _warehouse);
            await client.SkuAsync(_id, _warehouse, next.Steps[0].SkuId);
        }
        await Assert.ThrowsAsync<HttpRequestException>(() => process.RefreshEntryAsync(assembly, Next));
        Assert.False(process.HasPendingCommand);
        Assert.True(process.NeedsRefresh);
        Assert.Null(process.ActiveSelection);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            process.ConfirmPickAsync(_id, _warehouse, 8, "PK1", _sku, null, 2, selectionId));
        await process.RefreshEntryAsync(await process.RetryAsync(), Next);
        Assert.False(process.HasPendingAction);
        Assert.All(handler.Methods.Skip(3), method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task Confirmed_order_creation_reloads_by_the_returned_id_without_creating_again()
    {
        using var handler = new CommandHandler(this, "create", false);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        await Assert.ThrowsAsync<HttpRequestException>(() => process.CreateAsync(Guid.NewGuid()));
        Assert.True(process.NeedsRefresh);
        Assert.Equal(_id, process.LastResourceId);
        await Assert.ThrowsAsync<MobileApiException>(process.RetryAsync);
        await Assert.ThrowsAsync<HttpRequestException>(process.RetryAsync);
        Assert.Equal(_id, (await process.RetryAsync()).Id);
        Assert.Single(handler.Writes);
    }

    [Fact]
    public async Task Repeated_taps_cannot_replace_the_in_flight_write_or_its_refresh()
    {
        using var handler = new PausedHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        var command = process.OpenLpnAsync(_id, "original");
        await handler.Writing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Blocked();
        handler.Write.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(new MobileReceivingCommandIdResponse(_id)) });
        await handler.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(process.HasPendingCommand);
        Assert.True(process.NeedsRefresh);
        await Blocked();
        handler.Read.SetResult(Detail("order"));
        Assert.Equal(_id, (await command).Id);
        Assert.False(process.HasPendingAction);
        Assert.Equal(2, handler.Calls);

        async Task Blocked()
        {
            await Assert.ThrowsAsync<InvalidOperationException>(process.RetryAsync);
            await Assert.ThrowsAsync<InvalidOperationException>(() => process.OpenLpnAsync(_id, "replacement"));
        }
    }

    private sealed class PausedHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<HttpResponseMessage> Write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<HttpResponseMessage> Read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var reading = request.Method == HttpMethod.Get;
            (reading ? Reading : Writing).SetResult();
            return (reading ? Read : Write).Task.WaitAsync(ct);
        }
    }

    [Fact]
    public async Task Rejected_command_allows_correction_with_a_new_id()
    {
        using var handler = new CommandHandler(this, "reject", false);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        foreach (var barcode in new[] { "bad", "corrected" })
        {
            var error = await Assert.ThrowsAsync<MobileApiException>(() => process.OpenLpnAsync(_id, barcode));
            Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
            Assert.False(process.HasPendingAction);
        }
        Assert.Equal(0, handler.Reads);
        Assert.Equal(2, handler.Writes.Select(x => JsonSerializer.Deserialize<JsonElement>(x.Body)
            .GetProperty("clientRequestId").GetGuid()).Distinct().Count());
    }

    private sealed class CommandHandler(MobileCommandRecoveryTests test, string action, bool lost) : HttpMessageHandler
    {
        public List<(string Route, string Body)> Writes { get; } = [];
        public int Reads { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Contains(test._id.ToString(), request.RequestUri!.AbsolutePath);
                return ++Reads switch
                {
                    1 => new(HttpStatusCode.OK) { Content = new StringContent("{") },
                    2 => new(HttpStatusCode.Conflict),
                    3 => throw new HttpRequestException("dropped"),
                    _ => test.Detail(action)
                };
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Writes.Add((request.RequestUri!.PathAndQuery, await request.Content!.ReadAsStringAsync(ct)));
            if (lost && Writes.Count == 1) throw new HttpRequestException("response lost");
            if (action == "reject") return new(HttpStatusCode.Conflict);
            return new(HttpStatusCode.OK)
            {
                Content = action switch
                {
                    "create" => JsonContent.Create(new MobileReceivingCommandIdResponse(test._id)),
                    "pick" => JsonContent.Create(new MobilePickingResourceIdResponse(test._id)),
                    "transfer" => JsonContent.Create(new MobileReplenishmentResourceIdResponse(test._id)),
                    _ => JsonContent.Create(new MobileReceivingCloseResultResponse(test._id, 2, 2, true, null, null, false))
                }
            };
        }
    }

    private HttpResponseMessage Detail(string action) => new(HttpStatusCode.OK)
    {
        Content = action switch
        {
            "pick" => JsonContent.Create(new MobilePickingAssemblyResponse(_id, "P", _warehouse,
                MobilePickingAssemblyStatus.InProgress, 8, "u", "u", "User", DateTimeOffset.UtcNow, null, null, null, [], [])),
            "transfer" => JsonContent.Create(new MobileReplenishmentTaskResponse(_id, "T", _warehouse, _sku, null,
                4, 2, 2, MobileReplenishmentTaskStatus.InProgress, "u", DateTimeOffset.UtcNow, null, null, null, null, [], [])),
            _ => JsonContent.Create(new MobileReceivingWorkOrderResponse(_id, "R", DateTimeOffset.UtcNow, _warehouse,
                MobileReceivingOrderStatus.InReceiving, 1, null, true, 8, [], [], []))
        }
    };
}
