using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wms.Application.SkuBarcodes;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Integration;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.SkuBarcodes;

[Collection(SqlDatabaseCollection.Name)]
public sealed class SkuBarcodeSynchronizationTests(SqlDatabase database)
{
    [Fact]
    public async Task Imports_preserve_local_pairs_and_roll_back_a_failed_snapshot()
    {
        var firstSkuId = Guid.NewGuid();
        var secondSkuId = Guid.NewGuid();
        await using (var seed = database.CreateDbContext())
        {
            seed.StockKeepingUnits.AddRange(
                new StockKeepingUnit { Id = firstSkuId, Name = "First" },
                new StockKeepingUnit { Id = secondSkuId, Name = "Second" });
            seed.SkuBarcodes.AddRange(
                new SkuBarcode
                {
                    SkuId = firstSkuId, Value = "LOCAL-1",
                    Source = SkuBarcodeSource.Wms
                },
                new SkuBarcode
                {
                    SkuId = secondSkuId, Value = "IMPORTED-1",
                    Source = SkuBarcodeSource.OneC
                });
            await seed.SaveChangesAsync();
        }

        var store = new SkuBarcodeStore(database);
        var synchronize = new SynchronizeSkuBarcodes(store, store);
        using var source = new BarcodeResponseHandler();
        var services = new ServiceCollection();
        services.AddSingleton(synchronize);
        services.AddOneCCatalogImports(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["OneCClient:BaseAddress"] = "https://1c.example.test/odata/",
                ["OneCClient:Username"] = "test",
                ["OneCClient:Password"] = "test"
            }).Build());
        services.AddHttpClient("OneCClient").ConfigurePrimaryHttpMessageHandler(() => source);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<ImportOneCSkuBarcodes>();

        source.Json = """{"value":[]}""";
        Success(await import.ImportAsync(firstSkuId.ToString("D")));
        source.Json = $$"""{"value":[{"Номенклатура_Key":"{{secondSkuId:D}}","Штрихкод":"IMPORTED-1"}]}""";
        Success(await import.ImportListAsync());
        source.Json = """{"value":null}""";
        Error(await import.ImportListAsync(), OperationErrorType.Failure);
        Assert.Equal(3, source.RequestUris.Count);
        Assert.Contains(firstSkuId.ToString("D"), source.RequestUris[0].Query);
        Assert.DoesNotContain("$filter", source.RequestUris[1].Query);
        Assert.All(source.RequestUris, uri => Assert.DoesNotContain("$skip", uri.Query));
        var rows = await LoadRowsAsync();
        Assert.Equal(2, rows.Length);
        Assert.Equal(SkuBarcodeSource.Wms,
            rows.Single(x => x.SkuId == firstSkuId).Source);

        await Assert.ThrowsAsync<DbUpdateException>(async () =>
            await synchronize.ExecuteAsync(null,
                Snapshot(new SkuBarcodeSourceItem(Guid.NewGuid(), "UNKNOWN-SKU"))));
        rows = await LoadRowsAsync();
        Assert.Equal(2, rows.Length);
        Assert.Contains(rows, x => x.SkuId == secondSkuId && x.Value == "IMPORTED-1");

        Success(await synchronize.ExecuteAsync(firstSkuId,
            Snapshot(new SkuBarcodeSourceItem(firstSkuId, "LOCAL-1"))));
        rows = await LoadRowsAsync();
        Assert.Equal(SkuBarcodeSource.OneC,
            rows.Single(x => x.SkuId == firstSkuId).Source);

        Success(await synchronize.ExecuteAsync(firstSkuId, Snapshot()));
        rows = await LoadRowsAsync();
        Assert.DoesNotContain(rows, x => x.SkuId == firstSkuId);

        Success(await synchronize.ExecuteAsync(null,
            Snapshot(new SkuBarcodeSourceItem(firstSkuId, "DUPLICATE"),
                new SkuBarcodeSourceItem(secondSkuId, "DUPLICATE"))));
        rows = await LoadRowsAsync();
        Assert.Equal(2, rows.Count(x => x.Value == "DUPLICATE"));
        Assert.All(rows, x => Assert.Equal(SkuBarcodeSource.OneC, x.Source));

        var list = new ListSkuBarcodes(store);
        var firstPage = await list.ExecuteAsync(new SkuBarcodeListQuery(
            null, false, true, "Value", false, 0, 1));
        var secondPage = await list.ExecuteAsync(new SkuBarcodeListQuery(
            null, false, true, "Value", false, 1, 1));
        Assert.Equal(2, firstPage.TotalItems);
        Assert.Equal(2, secondPage.TotalItems);
        Assert.True(Assert.Single(firstPage.Items).IsDuplicate);
        Assert.True(Assert.Single(secondPage.Items).IsDuplicate);
    }

    private async Task<SkuBarcode[]> LoadRowsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.SkuBarcodes.AsNoTracking().ToArrayAsync();
    }

    private static Func<CancellationToken,
        Task<OperationResult<IReadOnlyList<SkuBarcodeSourceItem>>>> Snapshot(
        params SkuBarcodeSourceItem[] items) =>
        _ => Task.FromResult(OperationResult<IReadOnlyList<SkuBarcodeSourceItem>>
            .Success(items));

    private sealed class BarcodeResponseHandler : HttpMessageHandler
    {
        public string Json { get; set; } = string.Empty;
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Json)
            });
        }
    }
}
