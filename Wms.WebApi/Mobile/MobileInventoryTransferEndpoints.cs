using System.Security.Claims;
using Wms.Application.Inventory.Transfers;
using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Data;

namespace Wms.WebApi.Mobile;

internal static class MobileInventoryTransferEndpoints
{
    public static IEndpointRouteBuilder MapMobileInventoryTransferEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(MobileApiRoutes.Base + "/warehouses", ListWarehousesAsync)
            .WithTags("Mobile Inventory Transfers").RequireAuthorization(MobileAuthorization.WarehouseOperatorPolicy)
            .WithMobileResponses<IReadOnlyList<MobileWarehouseResponse>>();

        var group = endpoints.MapGroup(MobileApiRoutes.InventoryTransfers)
            .WithTags("Mobile Inventory Transfers").RequireAuthorization(MobileAuthorization.WarehouseOperatorPolicy);
        group.MapGet("/source", GetSourceAsync).WithMobileResponses<MobileInventoryTransferSource>();
        group.MapPost("/confirm", ConfirmAsync).WithMobileResponses<MobileInventoryTransferReferenceResponse>();
        return endpoints;
    }

    private static async Task<IResult> ListWarehousesAsync(WarehouseQueries warehouses, CancellationToken ct)
    {
        var list = await warehouses.ListAddressedAsync(new ListQuery { ExcludeDeleted = true, SortBy = "Name", Take = int.MaxValue }, ct);
        return TypedResults.Ok(list.Items.Select(x => new MobileWarehouseResponse(x.Id, x.Name ?? string.Empty)).ToArray());
    }

    private static async Task<IResult> GetSourceAsync(Guid warehouseId, string locationCode, ClaimsPrincipal principal,
        StorageLocationLookup locations, TransferInventoryQueries queries, CancellationToken ct)
    {
        if (principal.FindFirstValue(ClaimTypes.NameIdentifier) is not string userId)
            return TypedResults.Unauthorized();
        if (warehouseId == Guid.Empty)
            return MobileEndpointResults.CommandProblem(OperationError.Invalid("Выберите склад."));

        var location = await locations.ResolveBarcodeAsync(locationCode, warehouseId, null, ct);
        if (!location.IsSuccess)
            return MobileEndpointResults.CommandProblem(location.Error!);

        var stock = await queries.GetSourceAsync(warehouseId, location.Value!.Id, userId, ct);
        if (!stock.IsSuccess)
            return MobileEndpointResults.CommandProblem(stock.Error!);

        var source = stock.Value!;
        return TypedResults.Ok(new MobileInventoryTransferSource(source.Location.Id, source.Location.DisplayAddress,
            source.Version, source.Groups.Select(x => new MobileInventoryTransferStockGroup(
                x.Sku.Id, x.Sku.Name ?? x.Sku.Code ?? "SKU", x.Sku.Code, x.Sku.BaseUnitOfMeasure?.Description,
                x.ExpirationDate, x.AccountingQuantity, x.AvailableQuantity)).ToArray()));
    }

    private static async Task<IResult> ConfirmAsync(MobileConfirmInventoryTransferRequest request,
        ClaimsPrincipal principal, TransferInventoryCommands commands, TransferInventoryQueries queries, CancellationToken ct)
    {
        if (principal.FindFirstValue(ClaimTypes.NameIdentifier) is not string userId)
            return TypedResults.Unauthorized();
        if (request.Lines is null || request.Lines.Any(x => x is null))
            return MobileEndpointResults.CommandProblem(OperationError.Invalid("Укажите группы товара."));

        var posted = await commands.ConfirmAsync(new(request.WarehouseId, request.SourceId, request.SourceVersion,
            request.DestinationId, request.Lines.Select(x => new DirectTransferLine(x.SkuId, x.ExpirationDate, x.Quantity)).ToArray()),
            new(request.ClientRequestId, userId), ct);
        if (!posted.IsSuccess)
            return MobileEndpointResults.CommandProblem(posted.Error!,
                posted.Error is TransferDestinationRejected ? MobileProblemCodes.TransferDestinationRejected : null);

        var result = await queries.GetConfirmedAsync(posted.Value, userId, ct);
        return result.IsSuccess
            ? TypedResults.Ok(new MobileInventoryTransferReferenceResponse(result.Value!.Id, result.Value.Number))
            : Results.StatusCode(StatusCodes.Status500InternalServerError);
    }
}
