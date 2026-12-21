using System.Security.Claims;
using Wms.Application.Authorization;
using Wms.Contracts.Mobile.V1;
using Wms.Data;

namespace Wms.WebApi.Mobile;

internal static class MobileStockInformationEndpoints
{
    public static IEndpointRouteBuilder MapMobileStockInformationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(MobileApiRoutes.StockInformation, ReadAsync)
            .WithTags("Mobile Stock Information")
            .RequireAuthorization(MobileAuthorization.PickingWorkerPolicy)
            .WithMobileResponses<MobileStockInformationResponse>();
        return endpoints;
    }

    private static async Task<IResult> ReadAsync(MobileStockInformationRequest request,
        ClaimsPrincipal principal, WarehousePermission permission, StockInformationQueryService query,
        CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
            return TypedResults.Unauthorized();

        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess)
            return MobileEndpointResults.CommandProblem(access.Error!);

        var result = await query.ReadAsync(request.WarehouseId, request.Barcode, ct);
        if (!result.IsSuccess)
            return MobileEndpointResults.CommandProblem(result.Error!);

        var info = result.Value!;
        return TypedResults.Ok(new MobileStockInformationResponse(Map(info.Cell), Map(info.Sku), info.SkuBarcodeAmbiguous));
    }

    private static MobileStockInformationResult? Map(StockInformationResult? result) =>
        result is null ? null : new(result.Code, result.Name, result.Unit,
            result.Rows.Select(row => new MobileStockInformationRow(row.Id, row.Code, row.Name, row.Unit, row.Quantity)).ToArray());
}
