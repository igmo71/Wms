using System.Net;
using System.Net.Http.Json;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Tests.Mobile;

public sealed class ReceivingRecoverySafetyTests
{
    [Theory]
    [InlineData("close")]
    [InlineData("edit")]
    [InlineData("cancel")]
    public async Task Lost_response_retries_original_receiving_command_and_blocks_replacement(string kind)
    {
        using var handler = new LostResponseHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        var orderId = Guid.NewGuid();
        var order = new MobileReceivingWorkOrderResponse(orderId, "R", DateTimeOffset.UtcNow,
            handler.Warehouse, MobileReceivingOrderStatus.InReceiving, 1, null, true, 1, [], [], []);
        var lpnId = Guid.NewGuid();
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ExecuteAsync(process, kind, order, lpnId));
        Assert.True(process.HasPendingCommand);
        // A pending command retains its original LPN, quantity and date.
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = ExecuteAsync(process, kind, order with { Id = Guid.NewGuid() }, Guid.NewGuid());
        });
        Assert.Single(handler.Requests);

        await process.RetryAsync();
        Assert.False(process.HasPendingCommand);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0], handler.Requests[1]);
        Assert.Single(handler.AppliedRequestIds);
    }

    private static Task<MobileReceivingWorkOrderResponse> ExecuteAsync(
        ReceivingOrderReceivingProcess process, string kind, MobileReceivingWorkOrderResponse order, Guid lpnId) => kind switch
        {
            "cancel" => process.CancelLpnAsync(order, lpnId, 1),
            "close" => process.CloseLpnAsync(order, lpnId, 1),
            "edit" => process.EditLpnAsync(order, lpnId,
                Guid.Parse("22d96f33-94af-4f27-81cf-49caa448a93d"),
                1.25m, new DateOnly(2027, 1, 1), 1),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    [Theory]
    [InlineData("open")]
    [InlineData("edit")]
    [InlineData("clear")]
    [InlineData("cancel")]
    [InlineData("close")]
    public async Task Lpn_commands_read_progress_and_merge_other_workers_without_reloading_full_order(string command)
    {
        var orderId = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var lpnId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var keptId = Guid.NewGuid();
        var removedId = Guid.NewGuid();
        MobileReceivingWorkLpnResponse Label(Guid id, long revision) =>
            new(id, id.ToString(), orderId, warehouse, MobileLicensePlateNumberStatus.Open,
                "worker", null, revision, [], []);
        var retained = Label(keptId, 5);
        var order = new MobileReceivingWorkOrderResponse(orderId, "R", DateTimeOffset.UtcNow, warehouse,
            MobileReceivingOrderStatus.InReceiving, 1, null, true, 7, [],
            [new MobileReceivingWorkItemResponse(skuId, "SKU", "Product", false, "шт", 100, 0)],
            [Label(otherId, 1), retained, Label(removedId, 2)]);
        var progress = new MobileReceivingProgressResponse(orderId, warehouse, order.Status, 1, null,
            true, true, 9, [Guid.NewGuid()], [new MobileReceivingProgressItem(skuId, 70, 80, true, true, true)],
            [removedId], [Label(lpnId, 1), Label(otherId, 2) with
            {
                Status = MobileLicensePlateNumberStatus.Closed, ResponsibleUserName = "Другой сотрудник"
            }]);
        using var handler = new ProgressHandler(progress, lpnId);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        var result = command switch
        {
            "open" => await process.OpenLpnAsync(order, "LPN"),
            "edit" => await process.EditLpnAsync(order, lpnId, skuId, 1, null, 1),
            "clear" => await process.ClearLpnItemAsync(order, lpnId, 1),
            "cancel" => await process.CancelLpnAsync(order, lpnId, 1),
            _ => await process.CloseLpnAsync(order, lpnId, 1)
        };
        Assert.Equal(1, handler.Writes);
        Assert.Equal(1, handler.ProgressReads);
        Assert.Equal(1L, handler.Known![otherId]);
        Assert.Equal(5L, handler.Known[keptId]);
        Assert.Equal(9L, result.Revision);
        Assert.Equal(progress.SourceRefKeys, result.SourceRefKeys);
        var item = Assert.Single(result.Items);
        Assert.Equal(70m, item.PlanQuantity);
        Assert.Equal(80m, item.FactQuantity);
        Assert.True(item.TracksExpirationDate);
        Assert.True(item.HasBarcode);
        Assert.Equal("Product", item.SkuName);
        Assert.Same(retained, result.Lpns.Single(x => x.Id == keptId));
        Assert.DoesNotContain(result.Lpns, x => x.Id == removedId);
        Assert.Contains(result.Lpns, x => x.Id == lpnId);
        Assert.Equal("Другой сотрудник", result.Lpns.Single(x => x.Id == otherId).ResponsibleUserName);
    }

    [Fact]
    public async Task New_sku_needs_full_details_and_lost_details_only_repeat_the_read()
    {
        var order = new MobileReceivingWorkOrderResponse(Guid.NewGuid(), "R", DateTimeOffset.UtcNow,
            Guid.NewGuid(), MobileReceivingOrderStatus.InReceiving, 1, null, true, 7, [], [], []);
        var sku = Guid.NewGuid();
        var progress = new MobileReceivingProgressResponse(order.Id, order.WarehouseId, order.Status, 1, null,
            true, true, 8, [], [new MobileReceivingProgressItem(sku, 1, null, true, false, false)], [], []);
        var full = order with
        {
            Revision = 8, Items = [new MobileReceivingWorkItemResponse(sku, "SKU", "New", false, "шт", 1, null)]
        };
        using var handler = new ProgressHandler(progress, Guid.NewGuid(), full);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new ReceivingOrderReceivingProcess(new MobileReceivingOrderClient(new MobileApiTransport(http)));
        await Assert.ThrowsAsync<HttpRequestException>(() => process.OpenLpnAsync(order, "LPN"));
        Assert.True(process.NeedsRefresh);
        Assert.False(process.HasPendingCommand);
        Assert.Equal("New", Assert.Single((await process.RetryAsync()).Items).SkuName);
        Assert.Equal(1, handler.Writes);
        Assert.Equal(2, handler.ProgressReads);
        Assert.Equal(2, handler.DetailReads);
    }

    private sealed class ProgressHandler(MobileReceivingProgressResponse progress, Guid lpnId,
        MobileReceivingWorkOrderResponse? full = null) : HttpMessageHandler
    {
        public int Writes { get; private set; }
        public int ProgressReads { get; private set; }
        public int DetailReads { get; private set; }
        public IReadOnlyDictionary<Guid, long>? Known { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                Assert.NotNull(full);
                if (++DetailReads == 1) throw new HttpRequestException("Lost detail response");
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(full) };
            }
            if (path.EndsWith("/progress", StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.EndsWith($"/{progress.OrderId:D}/progress", path);
                ProgressReads++;
                Known = (await request.Content!.ReadFromJsonAsync<MobileReceivingProgressRequest>(ct))!.KnownLpns;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(progress) };
            }
            Writes++;
            return new(HttpStatusCode.OK)
            {
                Content = path.EndsWith("/close", StringComparison.Ordinal)
                    ? JsonContent.Create(new MobileReceivingCloseResultResponse(lpnId, 1, 1, true, null, null))
                    : JsonContent.Create(new MobileReceivingCommandIdResponse(lpnId))
            };
        }
    }

    private sealed class LostResponseHandler : HttpMessageHandler
    {
        public Guid Warehouse { get; } = Guid.NewGuid();
        public List<(string Route, string Body)> Requests { get; } = [];
        public HashSet<Guid> AppliedRequestIds { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/progress", StringComparison.Ordinal))
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new MobileReceivingProgressResponse(
                        Guid.Parse(request.RequestUri.Segments[^2].TrimEnd('/')), Warehouse,
                        MobileReceivingOrderStatus.InReceiving, 1, null, true, true, 2, [], [], [], []))
                };
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            using var payload = System.Text.Json.JsonDocument.Parse(body);
            Assert.Equal(1L, payload.RootElement.GetProperty("expectedRevision").GetInt64());
            var requestId = payload.RootElement.GetProperty("clientRequestId").GetGuid();
            AppliedRequestIds.Add(requestId);
            if (Requests.Count == 1)
                throw new TaskCanceledException("Response lost after commit.", new TimeoutException());

            // The second request represents a receipt replay.
            return new(HttpStatusCode.OK)
            {
                Content = request.RequestUri.AbsolutePath.EndsWith("/close")
                    ? JsonContent.Create(new MobileReceivingCloseResultResponse(
                        Guid.Empty, 1m, 1m, true, null, null))
                    : JsonContent.Create(new MobileReceivingCommandIdResponse(Guid.Empty))
            };
        }
    }
}
