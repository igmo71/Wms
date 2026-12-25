using System.Security.Claims;
using Wms.Application.Queries;
using Wms.Contracts.Mobile.V1;

namespace Wms.WebApi.Mobile;

internal static class MobileQueueEndpoints
{
    public static IEndpointRouteBuilder MapMobileQueueEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(MobileApiRoutes.QueueCounts, GetCountsAsync)
            .WithTags("Mobile Queues")
            .RequireAuthorization(MobileAuthorization.PickingWorkerPolicy)
            .WithMobileResponses<MobileQueueCountsResponse>();
        return endpoints;
    }

    private static async Task<IResult> GetCountsAsync(Guid warehouseId, ClaimsPrincipal principal,
        GetOperatorQueueCounts get, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var result = await get.ExecuteAsync(warehouseId, userId, ct);
        if (!result.IsSuccess) return MobileEndpointResults.CommandProblem(result.Error!);
        var counts = result.Value!;
        return TypedResults.Ok(new MobileQueueCountsResponse(counts.Receiving, counts.Picking, counts.Replenishment));
    }
}
