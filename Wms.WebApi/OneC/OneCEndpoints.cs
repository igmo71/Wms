using Microsoft.AspNetCore.Mvc;
using Wms.Application.Catalogs;
using Wms.Application.StockKeepingUnits;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Integration.OneS;

namespace Wms.WebApi.OneC;

internal static class OneCEndpoints
{
    private sealed record NotifyRequest(string Ref_Key);

    public static void MapOneCEndpoints(this IEndpointRouteBuilder endpoints)
    {
        const string barcodes = "InformationRegister_ШтрихкодыНоменклатуры";
        var root = endpoints.MapGroup("/api/1c").ProducesValidationProblem();

        MapCatalog<ImportCatalog<DeliveryDirection>>(root, "Catalog_ЗоныДоставки",
            (import, ct) => import.ImportListAsync(ct), "Catalog_ЗоныДоставки_Endpoints");
        MapCatalog<ImportStockKeepingUnits>(root, "Catalog_Номенклатура",
            async (import, ct) => await import.ImportListAsync(ct));
        MapCatalog<ImportPartners>(root, "Catalog_Партнеры", (import, ct) => import.ImportListAsync(ct));
        MapCatalog<ImportCatalog<Warehouse>>(root, "Catalog_Склады", (import, ct) => import.ImportListAsync(ct));
        MapCatalog<ImportCatalog<OrganizationalUnit>>(root, "Catalog_СтруктураПредприятия",
            (import, ct) => import.ImportListAsync(ct));
        MapCatalog<ImportCatalog<Individual>>(root, "Catalog_ФизическиеЛица",
            (import, ct) => import.ImportListAsync(ct));
        MapCatalog<ImportCatalog<UnitOfMeasure>>(root, "Catalog_УпаковкиЕдиницыИзмерения",
            (import, ct) => import.ImportListAsync(ct));

        MapDocumentNotification(root, "Document_ПриходныйОрдерНаТовары");
        MapDocumentNotification(root, "Document_РасходныйОрдерНаТовары");

        var barcodeGroup = root.MapGroup($"/{barcodes}").WithTags(barcodes);
        MapImport<ImportOneCSkuBarcodes>(barcodeGroup, async (import, ct) => await import.ImportListAsync(ct));
        barcodeGroup.MapPost("/notify", async (
            [FromServices] NotifyChannel queue, [FromBody] NotifyRequest[] requests, CancellationToken ct) =>
        {
            foreach (var request in requests)
                await queue.EnqueueAsync(barcodes, request.Ref_Key, ct);

            return TypedResults.Ok();
        });
    }

    private static void MapCatalog<TImport>(
        RouteGroupBuilder root,
        string type,
        Func<TImport, CancellationToken, Task<OperationResult>> import,
        string? routeSegment = null) where TImport : class
    {
        var segment = routeSegment ?? type;
        var group = root.MapGroup($"/{segment}").WithTags(segment);
        MapImport(group, import).WithName($"{type}.Import");
        MapNotification(group, type);
    }

    private static RouteHandlerBuilder MapImport<TImport>(
        RouteGroupBuilder group, Func<TImport, CancellationToken, Task<OperationResult>> import)
        where TImport : class =>
        group.MapGet("/import", async ([FromServices] TImport useCase, CancellationToken ct) =>
        {
            var result = await import(useCase, ct);
            return result.IsSuccess
                ? (IResult)TypedResults.Ok()
                : Results.Problem(result.Error?.Message, statusCode: StatusCodes.Status502BadGateway);
        })
        .RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Manager));

    private static void MapDocumentNotification(RouteGroupBuilder root, string type) =>
        MapNotification(root.MapGroup($"/{type}").WithTags(type), type);

    private static void MapNotification(RouteGroupBuilder group, string type) =>
        group.MapPost("/notify", async (
            [FromServices] NotifyChannel queue, [FromBody] NotifyRequest request, CancellationToken ct) =>
        {
            await queue.EnqueueAsync(type, request.Ref_Key, ct);
            return TypedResults.Ok();
        })
        .WithName($"{type}.Notify");
}
