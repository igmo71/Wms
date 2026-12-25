using System.Net;
using System.Net.Http.Json;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Infrastructure.Data;
using Wms.Mobile.Services;
using Wms.Tests.Infrastructure;
using Wms.Tests.Picking;
using Wms.WebApi.Mobile;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Mobile;

[Collection(SqlDatabaseCollection.Name)]
public sealed class MobilePickingEntryTests(SqlDatabase database)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Route_reads_one_card_per_step_and_stops_at_completion_or_gap(bool gap)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Route" };
        var first = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "First" };
        var second = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var a = Location(warehouse.Id, zone, 2);
        var b = Location(warehouse.Id, zone, 1);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        var (owner, order) = ActiveAssembly(warehouse.Id, first.Id, 2);
        Success(owner.ChangePlan(order.Id, new Dictionary<Guid, decimal>
            { [first.Id] = 2, [second.Id] = gap ? 4 : 3 }, owner.OperationalRevision));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, first, second, zone, a, b, owner, order,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, a.Id, first.Id, 2,
                    DateTimeOffset.UtcNow, date)), Balance(warehouse.Id, b.Id, second.Id, 3),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, a.Id, first.Id, date, 2)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, b.Id, second.Id, null, 3)));
            await seed.SaveChangesAsync();
        }

        var assembly = new MobilePickingAssemblyResponse(owner.Id, "P", warehouse.Id,
            MobilePickingAssemblyStatus.InProgress, owner.OperationalRevision, Worker, Worker, Worker,
            DateTimeOffset.UtcNow, null, null, null, [], []) { RouteRevision = owner.RouteRevision };
        var stock = new StockAvailabilityStore(database);
        var assemblies = new PickingAssemblyStore(database);
        var query = new GetPickingSku(stock, Permission(), new PickingAssemblyQueryStore(database),
            TimeProvider.System, new BuildPickingRoute());
        var select = PickingSourceSelectionSafetyTests.SelectionCommand(database);
        var pick = new ConfirmPick(new CommandExecutor(new CommandExecutionStore(database)), assemblies, stock, stock,
            Permission(), new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()), TimeProvider.System);
        Error(await query.ExecuteAsync(owner.Id, first.Id, "another-operator"), OperationErrorType.Conflict);

        var root = $"{MobileApiRoutes.PickingAssemblies}/{owner.Id:D}";
        var card = $"/entry?warehouseId={warehouse.Id:D}";
        var calls = new List<string>();
        using var http = new HttpClient(new Handler(Respond)) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var initial = await process.ReadEntryAsync(assembly, first.Id);
        Assert.Equal(2m, initial.Sku!.PlannedQuantity);
        Assert.Equal(0m, initial.Sku.ConfirmedQuantity);
        Assert.Equal(date, Assert.Single(initial.Locations).ExpirationDate);
        assembly = await process.ChooseLocationAsync(assembly, initial, a.Code);
        Assert.Equal(date, process.ActiveSelection!.Source.ExpirationDate);
        assembly = await process.ConfirmPickAsync(assembly, 2, followRoute: true);
        var next = process.NextEntry!;
        Assert.Equal(second.Id, next.Sku!.SkuId);
        Assert.Equal(b.Id, next.Next!.StorageLocationId);
        Assert.Equal(3m, next.Next.Quantity);
        Assert.Equal(b.Id, Assert.Single(next.Locations).StorageLocationId);
        Assert.Empty(next.Entries);
        Assert.Equal(assembly.Revision, next.Revision);
        Assert.Equal(assembly.RouteRevision, next.RouteRevision);

        assembly = await process.ChooseLocationAsync(assembly, next, b.Code);
        assembly = await process.ConfirmPickAsync(assembly, 3, followRoute: true);
        Assert.Null(process.NextEntry!.Next);
        Assert.Null(process.NextEntry.Sku);
        Assert.Equal(gap, process.NextEntry.HasGaps);
        Assert.Equal(!gap, process.NextEntry.AllPicked);
        Assert.Equal(new[]
        {
            $"GET {card}&skuId={first.Id:D}", "POST /source/select", "POST /picks", $"GET {card}",
            "POST /source/select", "POST /picks", $"GET {card}"
        }, calls);

        var returning = MobilePickingEndpoints.MapCard(Value(await query.ExecuteAsync(owner.Id, first.Id, Worker)));
        Assert.Equal(2m, returning.Sku!.ConfirmedQuantity);
        Assert.Equal(date, Assert.Single(returning.Entries).ExpirationDate);
        Assert.Equal(assembly.Revision, returning.Revision);

        // Only HTTP hosting is replaced. Commands, SQL, API projections and the Mobile client are real.
        async Task<HttpResponseMessage> Respond(HttpRequestMessage message, CancellationToken ct)
        {
            var path = message.RequestUri!.PathAndQuery;
            Assert.StartsWith(root, path);
            var suffix = path[root.Length..];
            calls.Add($"{message.Method} {suffix}");
            if (message.Method == HttpMethod.Get)
            {
                Guid? sku = suffix == card ? null : first.Id;
                return Ok(MobilePickingEndpoints.MapCard(Value(await query.ExecuteAsync(owner.Id, sku, Worker, ct))));
            }
            if (suffix == "/source/select")
            {
                var request = (await message.Content!.ReadFromJsonAsync<MobilePickingSelectSourceRequest>(ct))!;
                Assert.False(request.DateGroupSelected);
                Assert.Null(request.DesiredQuantity);
                Assert.Equal(warehouse.Id, request.WarehouseId);
                var result = Value(await select.ExecuteAsync(new(request.ClientRequestId, owner.Id,
                    request.ExpectedRevision, request.LocationCode, request.SkuId, request.ExpirationDate,
                    request.DesiredQuantity, Worker, request.ScannedSkuId, request.DateGroupSelected), ct));
                return Ok(MobilePickingEndpoints.MapSelection(result));
            }
            Assert.Equal("/picks", suffix);
            var confirm = (await message.Content!.ReadFromJsonAsync<MobilePickingConfirmRequest>(ct))!;
            var entryId = Value(await pick.ExecuteAsync(new(confirm.ClientRequestId, owner.Id,
                confirm.ExpectedRevision, confirm.ScannedLocationCode, confirm.SkuId, confirm.ExpirationDate,
                confirm.Quantity, Worker, confirm.ScannedSkuId, confirm.SelectionId), ct));
            return Ok(new MobilePickingResourceIdResponse(entryId));
        }
    }

    [Fact]
    public async Task Sku_scan_and_larger_quantity_retry_only_the_uncertain_selection()
    {
        var id = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        var sku = Guid.NewGuid();
        var source = new MobilePickingScannedSourceResponse(Guid.NewGuid(), "PK1", sku, null, 5, 5, 2, 0, 0, false)
            { MaximumQuantity = 5, ExpectedPhysicalQuantity = 5 };
        var assembly = new MobilePickingAssemblyResponse(id, "P", warehouse,
            MobilePickingAssemblyStatus.InProgress, 7, Worker, Worker, Worker, DateTimeOffset.UtcNow,
            null, null, null, [], []);
        var selections = new List<MobilePickingSelectSourceRequest>();
        var accepted = Guid.NewGuid();
        using var http = new HttpClient(new Handler(Respond)) { BaseAddress = new Uri("https://wms.invalid/") };
        var process = new PickingAssemblyProcess(new MobilePickingClient(new MobileApiTransport(http)));
        var card = await process.ReadEntryAsync(assembly, sku);
        var cell = Assert.Single(card.Locations);
        assembly = await process.ChooseLocationAsync(assembly, card, cell.LocationCode);
        Assert.Equal(2m, process.ActiveSelection!.SelectedQuantity);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            process.SelectSourceAsync(assembly, "PK1", sku, null, dateGroupSelected: true, quantity: 4));
        Assert.Null(process.ActiveSelection);
        Assert.True(process.HasPendingCommand);
        assembly = await process.RetryAsync();
        Assert.Equal(4m, process.ActiveSelection!.SelectedQuantity);
        Assert.Equal(accepted, process.ActiveSelection.SelectionId);
        Assert.Equal(3, selections.Count);
        Assert.False(selections[0].DateGroupSelected);
        Assert.Null(selections[0].DesiredQuantity);
        Assert.True(selections[1].DateGroupSelected);
        Assert.Equal(selections[1], selections[2]);
        Assert.NotEqual(selections[0].ClientRequestId, selections[1].ClientRequestId);
        Assert.Equal(4m, selections[1].DesiredQuantity);
        assembly = await process.ConfirmPickAsync(assembly, 4, followRoute: false);
        Assert.Equal(8, assembly.Revision);
        Assert.Null(process.NextEntry);
        Assert.Null(process.ActiveSelection);

        async Task<HttpResponseMessage> Respond(HttpRequestMessage message, CancellationToken ct)
        {
            var path = message.RequestUri!.AbsolutePath;
            if (message.Method == HttpMethod.Get)
            {
                if (selections.Count == 0)
                {
                    Assert.EndsWith("/entry", path);
                    return Ok(new MobilePickingEntryResponse(id, warehouse, Worker, 7, 0,
                        new(sku, null, null, null, false, 5, 0),
                        [new(source.StorageLocationId, "PK1", null, 5, 5, 0, 0, false)], [], null, false, false));
                }
                Assert.EndsWith($"/{id:D}", path);
                return Ok(assembly with { Revision = 8 });
            }
            if (path.EndsWith("/source/select", StringComparison.Ordinal))
            {
                var request = (await message.Content!.ReadFromJsonAsync<MobilePickingSelectSourceRequest>(ct))!;
                selections.Add(request);
                if (selections.Count == 2) throw new HttpRequestException("lost");
                var quantity = request.DesiredQuantity ?? 2;
                return Ok(new MobilePickingSourceSelectionResponse(selections.Count == 1 ? Guid.NewGuid() : accepted,
                    MobilePickingSourceSelectionState.Active, 7, 2,
                    source with { SuggestedQuantity = quantity }, quantity));
            }
            Assert.EndsWith("/picks", path);
            var pick = (await message.Content!.ReadFromJsonAsync<MobilePickingConfirmRequest>(ct))!;
            Assert.Equal(accepted, pick.SelectionId);
            Assert.Equal(4m, pick.Quantity);
            return Ok(new MobilePickingResourceIdResponse(Guid.NewGuid()));
        }
    }

    private static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, ct);
    }
}
