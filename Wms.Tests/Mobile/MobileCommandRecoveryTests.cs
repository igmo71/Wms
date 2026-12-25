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
            var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
            await Check(process, () => process.ConfirmPickAsync(assembly, 2, followRoute: false));
        }
        else if (action == "transfer")
        {
            var process = new ReplenishmentTaskProcess(new MobileReplenishmentClient(api));
            await Check(process, () => process.TransferAsync(_id, _warehouse, Guid.NewGuid(), "PK1", _sku, null, 2));
        }
        else
        {
            var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(api));
            await Check(process, () => process.CloseLpnAsync(Order(), Guid.NewGuid(), null));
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

            // Once confirmed, even a failed progress query must leave only a read.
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

    private MobilePickingAssemblyResponse Assembly() => new(_id, "P", _warehouse,
        MobilePickingAssemblyStatus.InProgress, 7, "u", "u", "User", DateTimeOffset.UtcNow,
        null, null, null, [], []);

    private HttpResponseMessage Selected() => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new MobilePickingSourceSelectionResponse(Guid.NewGuid(),
            MobilePickingSourceSelectionState.Active, 7, 3,
            new(Guid.NewGuid(), "PK1", _sku, null, 2, 2, 2, 0, 0, false)
            { ExpectedPhysicalQuantity = 2, MaximumQuantity = 2 }, 2))
    };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Confirmed_selection_is_retired_before_next_entry_can_fail(bool shortage, bool staleRevision)
    {
        var next = new MobilePickingEntryResponse(_id, _warehouse, "u", 8, 4,
            new(_sku, null, null, null, false, 3, 2), [], [],
            new(Guid.NewGuid(), "PK2", _sku, null, 1, false), false, false);
        static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => Selected(),
            2 => Ok(new MobilePickingResourceIdResponse(_id)),
            3 when staleRevision => Ok(next with { Revision = 7 }),
            3 => new(HttpStatusCode.OK) { Content = new StringContent("{") },
            4 => Ok(next with { Sku = null }),
            5 => Ok(next with { RouteRevision = 2 }),
            6 => throw new HttpRequestException("dropped"),
            _ => Ok(next)
        });
        using var http = handler.Client();
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
        Assert.NotNull(process.ActiveSelection);
        await Assert.ThrowsAsync<HttpRequestException>(() => shortage
            ? process.ReportShortageAsync(assembly, 1, followRoute: true)
            : process.ConfirmPickAsync(assembly, 2, followRoute: true));
        Assert.False(process.HasPendingCommand);
        Assert.True(process.NeedsRefresh);
        Assert.Null(process.ActiveSelection);
        Assert.Null(process.NextEntry);
        await Assert.ThrowsAsync<InvalidOperationException>(() => process.ConfirmPickAsync(assembly, 2, true));
        for (var attempt = 0; attempt < 3; attempt++)
            await Assert.ThrowsAsync<HttpRequestException>(process.RetryAsync);
        Assert.Equal(8, (await process.RetryAsync()).Revision);
        Assert.Equal("PK2", process.NextEntry!.Next!.LocationCode);
        Assert.False(process.HasPendingAction);
        Assert.All(handler.Methods.Skip(2), method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Rejected_neighbor_requires_a_new_scan_before_confirmation(HttpStatusCode rejection)
    {
        using var handler = new ScriptedHandler(n => n switch
        {
            1 or 3 => Selected(),
            2 => new(rejection),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = handler.Client();
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
        var original = process.ActiveSelection!.SelectionId;
        var card = new MobilePickingEntryResponse(_id, _warehouse, "u", 7, 3,
            new(_sku, null, null, null, false, 2, 0),
            [new(Guid.NewGuid(), "PK1", null, 2, 2, 0, 0, false)], [], null, false, false);
        await Assert.ThrowsAsync<MobileApiException>(() => process.ChooseLocationAsync(assembly, card, "PK2"));
        Assert.False(process.HasPendingAction);
        Assert.Null(process.ActiveSelection);
        await Assert.ThrowsAsync<InvalidOperationException>(() => process.ConfirmPickAsync(assembly, 2, true));
        Assert.Equal(2, handler.Calls);
        await process.ChooseLocationAsync(assembly, card, "PK1");
        Assert.NotEqual(original, process.ActiveSelection!.SelectionId);
    }

    [Fact]
    public async Task Whole_pallet_scan_is_only_a_preview_until_explicit_hold()
    {
        var pallet = new MobilePickingAvailabilityResponse(Guid.NewGuid(), "RS1", null, 2, 2, 0, 0, false)
            { FromReserve = true };
        var card = new MobilePickingEntryResponse(_id, _warehouse, "u", 7, 0,
            new(_sku, null, null, null, false, 2, 0), [pallet], [], null, false, false);
        var source = new MobilePickingScannedSourceResponse(pallet.StorageLocationId, "RS1", _sku, null,
            2, 2, 2, 0, 0, false) { FromReserve = true, ExpectedPhysicalQuantity = 2, MaximumQuantity = 2 };
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => Selected(),
            2 => new(HttpStatusCode.OK) { Content = JsonContent.Create(source) },
            3 => new(HttpStatusCode.OK) { Content = JsonContent.Create(new MobilePickingResourceIdResponse(_id)) },
            4 => Detail("pick"),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = handler.Client();
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
        await process.ChooseLocationAsync(assembly, card, pallet.LocationCode);
        Assert.Null(process.ActiveSelection);
        Assert.Equal(source, process.PalletPreview);
        await Assert.ThrowsAsync<InvalidOperationException>(() => process.ConfirmPickAsync(assembly, 2, true));
        Assert.Equal(2, handler.Calls);
        await process.HoldPalletAsync(_id, _warehouse, assembly.Revision, pallet.LocationCode, _sku);
        Assert.Null(process.PalletPreview);
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task Takeover_between_pick_and_next_read_leaves_no_choice_or_retry()
    {
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => Selected(),
            2 => new(HttpStatusCode.OK) { Content = JsonContent.Create(new MobilePickingResourceIdResponse(_id)) },
            3 => new(HttpStatusCode.Conflict),
            4 => new(HttpStatusCode.OK) { Content = JsonContent.Create(Assembly() with
                { Revision = 9, RouteRevision = 4, ResponsibleUserId = "other" }) },
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = handler.Client();
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
        var current = await process.ConfirmPickAsync(assembly, 2, followRoute: true);
        Assert.Equal("other", current.ResponsibleUserId);
        Assert.Null(process.NextEntry);
        Assert.Null(process.ActiveSelection);
        Assert.False(process.HasPendingAction);
        Assert.Equal(new[] { HttpMethod.Post, HttpMethod.Post, HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task Refresh_preserves_selection_only_for_same_operational_revision()
    {
        var card = new MobilePickingEntryResponse(_id, _warehouse, "u", 7, 4,
            new(_sku, null, null, null, false, 3, 0), [], [], null, false, false);
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => Selected(),
            2 => new(HttpStatusCode.OK) { Content = JsonContent.Create(card) },
            _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(card with { Revision = 8 }) }
        });
        using var http = handler.Client();
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var assembly = await process.SelectSourceAsync(Assembly(), "PK1", _sku);
        await process.ReadEntryAsync(assembly, _sku);
        Assert.NotNull(process.ActiveSelection);
        await process.ReadEntryAsync(assembly, _sku);
        Assert.Null(process.ActiveSelection);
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
        var command = process.OpenLpnAsync(Order(), "original");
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
            await Assert.ThrowsAsync<InvalidOperationException>(() => process.OpenLpnAsync(Order(), "replacement"));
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
            var reading = request.RequestUri!.AbsolutePath.EndsWith("/progress", StringComparison.Ordinal);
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
            var error = await Assert.ThrowsAsync<MobileApiException>(() => process.OpenLpnAsync(Order(), barcode));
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
            if (request.Method == HttpMethod.Get || request.RequestUri!.AbsolutePath.EndsWith("/progress", StringComparison.Ordinal))
            {
                if (action == "close") Assert.EndsWith("/progress", request.RequestUri!.AbsolutePath);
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
            if (action == "pick" && request.RequestUri!.AbsolutePath.EndsWith("/source/select", StringComparison.Ordinal))
                return test.Selected();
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

    private MobileReceivingWorkOrderResponse Order() =>
        new(_id, "R", DateTimeOffset.UtcNow, _warehouse,
            MobileReceivingOrderStatus.InReceiving, 1, null, true, 7, [], [], []);

    private HttpResponseMessage Detail(string action) => new(HttpStatusCode.OK)
    {
        Content = action switch
        {
            "pick" => JsonContent.Create(Assembly() with { Revision = 8, RouteRevision = 3 }),
            "transfer" => JsonContent.Create(new MobileReplenishmentTaskResponse(_id, "T", _warehouse, _sku, null,
                4, 2, 2, MobileReplenishmentTaskStatus.InProgress, "u", DateTimeOffset.UtcNow, null, null, null, null, [], [])),
            "close" or "order" => JsonContent.Create(new MobileReceivingProgressResponse(
                _id, _warehouse, MobileReceivingOrderStatus.InReceiving, 1, null, true, true, 8, [], [], [], [])),
            _ => JsonContent.Create(new MobileReceivingWorkOrderResponse(_id, "R", DateTimeOffset.UtcNow, _warehouse,
                MobileReceivingOrderStatus.InReceiving, 1, null, true, 8, [], [], []))
        }
    };
}
