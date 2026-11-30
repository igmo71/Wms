using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wms.Domain;
using Wms.Integration.OneS;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Picking;

public sealed class ShippingSourceWriterTests
{
    private static readonly Guid OrderId = Guid.NewGuid();
    private static readonly Guid SkuId = Guid.NewGuid();

    [Theory]
    [InlineData(false, "КОтбору")]
    [InlineData(true, "Подготовлен")]
    public async Task Status_patch_sends_literal_cyrillic_field_name(bool returning, string status)
    {
        var document = JsonNode.Parse(Source())!.AsObject();
        document["DeletionMark"] = false;
        document["Статус"] = status;
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(document.ToJsonString())
        });
        using var client = Client(handler);

        var writer = new ShippingSourceWriter(new OneSDocumentWriter(client));
        var patched = Value(await (returning
            ? writer.SetPreparedAsync(OrderId, CancellationToken.None)
            : writer.SetReadyForPickingAsync(OrderId, CancellationToken.None)));
        Assert.Equal<bool?>(true, patched.Posted);
        Assert.Equal(status, patched.RawStatus);

        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Patch, call.Method);
        Assert.Equal($$"""{"Статус":"{{status}}"}""", call.Body);
    }

    [Fact]
    public async Task Matching_target_with_older_line_numbers_skips_patch()
    {
        var original = Source();
        var target = Target(original);
        var built = Value(new ShippingTargetBuilder().Build(target, original));
        var currentJson = JsonNode.Parse(original)!.AsObject();
        var patch = JsonNode.Parse(built.PatchJson)!.AsObject();
        foreach (var (name, value) in patch)
            currentJson[name] = value?.DeepClone();
        currentJson["ТоварыПоРаспоряжениям"]![0]!["LineNumber"] = 3;
        var current = Value(new ShippingStoredSnapshotParser()
            .Parse(OrderId, currentJson.ToJsonString()));
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}")
        });
        using var client = Client(handler);
        var writer = new ShippingSourceWriter(new OneSDocumentWriter(client));

        Assert.Same(current, Value(await writer.ApplyTargetAsync(target, original, current,
            CancellationToken.None)));
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Shipment_patch_writes_both_item_tables_and_target_status()
    {
        var original = Source();
        var target = Target(original);
        var current = Value(new ShippingStoredSnapshotParser()
            .Parse(OrderId, original));
        var response = JsonNode.Parse(original)!.AsObject();
        var built = Value(new ShippingTargetBuilder().Build(target, original));
        foreach (var (name, value) in JsonNode.Parse(built.PatchJson)!.AsObject())
            response[name] = value?.DeepClone();
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response.ToJsonString())
        });
        using var client = Client(handler);
        var writer = new ShippingSourceWriter(new OneSDocumentWriter(client));

        var saved = Value(await writer.ApplyTargetAsync(target, original, current,
            CancellationToken.None));
        Assert.Equal<bool?>(true, saved.Posted);
        Assert.True(Value(writer.TargetMatches(target, original, saved)));
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Patch, call.Method);
        Assert.EndsWith($"Document_РасходныйОрдерНаТовары(guid'{OrderId:D}')?$format=json",
            call.Uri, StringComparison.Ordinal);
        using var patch = JsonDocument.Parse(call.Body);
        Assert.Equal("Отгружен", patch.RootElement.GetProperty("Статус").GetString());
        Assert.Single(patch.RootElement.GetProperty("ОтгружаемыеТовары")
            .EnumerateArray());
        Assert.Single(patch.RootElement.GetProperty("ТоварыПоРаспоряжениям").EnumerateArray());
        Assert.DoesNotContain("PostingModeOperational", call.Body);
    }

    private static HttpClient Client(HttpMessageHandler handler) => new(handler)
    {
        BaseAddress = new Uri("https://one-c.example/odata/standard.odata/")
    };

    private static ShippingExchangeTarget Target(string source) =>
        Value(ShippingExchangeTarget.Create(Guid.NewGuid(), OrderId, 1,
            source, JsonSerializer.Serialize(new
            {
                Version = 1, Status = "Shipped",
                ApprovedPlan = new[] { new { SkuId, Quantity = 3m } },
                Allocation = new[] { new { SkuId, Quantity = 3m } }
            })));

    private static string Source() => new JsonObject
    {
        ["Ref_Key"] = OrderId.ToString(),
        ["Статус"] = "КОтбору",
        ["Posted"] = true,
        ["ОтгружаемыеТовары"] = new JsonArray
        {
            new JsonObject
            {
                ["LineNumber"] = 1,
                ["Номенклатура_Key"] = SkuId.ToString(),
                ["Количество"] = 3,
                ["КоличествоУпаковок"] = 3,
                ["Действие"] = "Отгрузить",
                ["ЭтоУпаковочныйЛист"] = false,
                ["ЭтоСлужебнаяСтрокаПустогоУпаковочногоЛиста"] = 0
            }
        },
        ["ТоварыПоРаспоряжениям"] = new JsonArray
        {
            new JsonObject
            {
                ["LineNumber"] = 1,
                ["Номенклатура_Key"] = SkuId.ToString(),
                ["Количество"] = 3,
                ["Распоряжение"] = Guid.NewGuid().ToString()
            }
        }
    }.ToJsonString();

    private sealed class RecordingHandler(Func<HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.Method, Uri.UnescapeDataString(request.RequestUri!.PathAndQuery), body));
            return respond();
        }
    }
}
