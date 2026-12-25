namespace Wms.Tests.Mobile;

internal sealed class ScriptedHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpMethod> Methods { get; } = [];
    public int Calls => Methods.Count;

    public HttpClient Client() => new(this) { BaseAddress = new Uri("https://wms.invalid/") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Methods.Add(request.Method);
        return Task.FromResult(respond(Calls));
    }
}
