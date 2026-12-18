using System.Security.Claims;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Domain.Enums;

namespace Wms.WebApi.Mobile;

internal static class MobileLicensePlateNumberPutawayEndpoints
{
    public static IEndpointRouteBuilder MapMobileLicensePlateNumberPutawayEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(MobileApiRoutes.LicensePlateNumberPutaway)
            .WithTags("Mobile LPN Putaway")
            .RequireAuthorization(MobileAuthorization.ReceivingWorkerPolicy);
        group.MapGet("/resolve", ResolveAsync)
            .WithMobileResponses<MobileReceivingPutawayResponse>();
        group.MapGet("/{lpnId:guid}", GetAsync)
            .WithMobileResponses<MobileReceivingPutawayResponse>();
        group.MapPost("/{lpnId:guid}/putaways", PutawayAsync)
            .WithMobileResponses<MobileReceivingCommandIdResponse>();
        return endpoints;
    }

    private static async Task<IResult> ResolveAsync(
        string? code, IReceivingWorkQueryStore query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return MobileEndpointResults.CommandProblem(
                OperationError.Invalid("Отсканируйте LPN."));
        var lpn = await query.GetLpnAsync(null, code.Trim().ToUpperInvariant(), ct);
        return await MapPutawayAsync(lpn, query, ct);
    }

    private static async Task<IResult> GetAsync(
        Guid lpnId, IReceivingWorkQueryStore query, CancellationToken ct) =>
        await MapPutawayAsync(await query.GetLpnAsync(lpnId, null, ct), query, ct);

    private static async Task<IResult> MapPutawayAsync(
        ReceivingWorkLpnView? lpn, IReceivingWorkQueryStore query,
        CancellationToken ct)
    {
        if (lpn is null)
            return MobileEndpointResults.CommandProblem(OperationError.NotFound("LPN не найден."));
        var details = MobileReceivingOrderEndpoints.MapLpn(lpn);
        var item = details.Items.SingleOrDefault();
        if (lpn.Status != LicensePlateNumberStatus.Closed || item is null || item.RemainingQuantity <= 0)
            return TypedResults.Ok(new MobileReceivingPutawayResponse(details, []));

        var recommendations = await query.GetPutawayRecommendationsAsync(
            lpn.WarehouseId, item.SkuId, ct);
        return TypedResults.Ok(new MobileReceivingPutawayResponse(
            details, recommendations.Select(x =>
                new MobileReceivingPutawayRecommendationResponse(
                    x.StorageLocationId, x.Address, x.Name,
                    x.CurrentSkuQuantity is > 0
                        ? MobileReceivingPutawayRecommendationKind.CurrentSkuStock
                        : MobileReceivingPutawayRecommendationKind.EmptyWithSkuBalanceHistory,
                    x.CurrentSkuQuantity)).ToArray()));
    }

    private static async Task<IResult> PutawayAsync(
        Guid lpnId, MobileReceivingPutawayRequest request,
        ClaimsPrincipal principal, PutAwayReceivingLpn putaway,
        CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
            return TypedResults.Unauthorized();
        var result = await putaway.ExecuteAsync(new PutAwayReceivingLpnCommand(
            request.ClientRequestId, lpnId, request.LpnItemId,
            request.DestinationStorageLocationId, request.Quantity, userId), ct);
        return result.IsSuccess
            ? TypedResults.Ok(new MobileReceivingCommandIdResponse(result.Value))
            : MobileEndpointResults.CommandProblem(result.Error!);
    }
}
