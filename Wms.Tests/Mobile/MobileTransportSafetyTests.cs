using System.Net;
using Wms.Mobile.Services;

namespace Wms.Tests.Mobile;

public sealed class MobileTransportSafetyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_is_uncertain_and_transport_does_not_retry(bool post)
    {
        using var handler = new CancelledRequestHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var transport = new MobileApiTransport(client);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => post
            ? transport.PostAsync("command", new { ClientRequestId = Guid.NewGuid() })
            : transport.GetAsync("order"));

        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Caller_cancellation_is_not_misreported_as_timeout(bool post)
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new CancelledRequestHandler(cancellation.Cancel);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://wms.invalid/") };
        var transport = new MobileApiTransport(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => post
            ? transport.PostAsync("command", new { ClientRequestId = Guid.NewGuid() }, cancellation.Token)
            : transport.GetAsync("order", cancellation.Token));

        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task Http_rejection_keeps_its_existing_recovery_classification(HttpStatusCode status)
    {
        using var client = new HttpClient(new ResponseHandler(status))
        {
            BaseAddress = new Uri("https://wms.invalid/")
        };
        var transport = new MobileApiTransport(client);

        if (status == HttpStatusCode.Conflict)
            await Assert.ThrowsAsync<MobileApiException>(() => transport.PostAsync("command", new { }));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => transport.PostAsync("command", new { }));
    }

    [Fact]
    public async Task Unreadable_success_is_still_an_uncertain_command_result()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not-json")
        };

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            MobileApiTransport.ReadResponseAsync<object>(
                response, "Результат не подтверждён.", CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("[]")]
    public async Task Required_response_is_checked_for_both_reads_and_writes(string json)
    {
        using var handler = new ScriptedHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = handler.Client();
        var api = new MobileApiTransport(http);
        var picking = new MobilePickingClient(api);
        var receiving = new MobileReceivingOrderClient(api);
        var id = Guid.NewGuid();
        var calls = new Func<Task>[]
        {
            () => picking.GetAsync(id, id),
            () => picking.CreateAsync(id, "scan", id),
            () => new MobileReplenishmentClient(api).TaskAsync(id, id),
            () => receiving.GetAsync(id),
            () => receiving.OpenLpnAsync(id, "lpn", id),
            () => new MobileReferenceDataClient(api).ResolveSkuAsync("scan"),
            () => new MobileInventoryCountClient(api).GetAsync(id)
        };
        foreach (var call in calls)
            Assert.Equal(HttpStatusCode.OK, (await Assert.ThrowsAsync<HttpRequestException>(call)).StatusCode);
        Assert.Equal(calls.Length, handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Broken_connection_and_http_errors_do_not_retry_or_hide_rejection(bool post)
    {
        using var handler = new ScriptedHandler(n => n switch
        {
            1 => throw new IOException("disconnected"),
            2 => new(HttpStatusCode.Conflict) { Content = new StringContent("<html>") },
            3 => new(HttpStatusCode.RequestTimeout),
            4 => new(HttpStatusCode.BadGateway),
            _ => new(HttpStatusCode.OK) { Content = new StringContent(post ? "{\"resourceId\":\"11111111-1111-1111-1111-111111111111\"}" : "[]") }
        });
        using var http = handler.Client();
        var api = new MobileReceivingOrderClient(new MobileApiTransport(http));
        var id = Guid.NewGuid();
        Task Call() => post ? api.OpenLpnAsync(id, "LPN", id) : api.GetOrdersAsync(id);
        await Assert.ThrowsAsync<HttpRequestException>(Call);
        Assert.Equal(HttpStatusCode.Conflict, (await Assert.ThrowsAsync<MobileApiException>(Call)).StatusCode);
        Assert.Equal(HttpStatusCode.RequestTimeout, (await Assert.ThrowsAsync<HttpRequestException>(Call)).StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, (await Assert.ThrowsAsync<HttpRequestException>(Call)).StatusCode);
        await Call();
        Assert.Equal(5, handler.Calls);
    }

    private sealed class CancelledRequestHandler(Action? cancelCaller = null) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            cancelCaller?.Invoke();
            // Deterministic timeout-shaped failure; no network or wall-clock wait.
            return Task.FromException<HttpResponseMessage>(new TaskCanceledException(
                "Response unavailable", new TimeoutException(), cancellationToken));
        }
    }

    private sealed class ResponseHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
