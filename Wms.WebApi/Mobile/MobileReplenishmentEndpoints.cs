using System.Security.Claims;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Data;

namespace Wms.WebApi.Mobile;

internal static class MobileReplenishmentEndpoints
{
    public static IEndpointRouteBuilder MapMobileReplenishmentEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var assemblies = endpoints.MapGroup(MobileApiRoutes.PickingAssemblies)
            .WithTags("Mobile Picking Replenishments")
            .AddEndpointFilter<MobileWarehouseFilter>()
            .RequireAuthorization(MobileAuthorization.PickingWorkerPolicy);
        assemblies.MapGet("/{assemblyId:guid}/replenishments", GetAssemblyAsync)
            .WithMobileResponses<MobilePickingReplenishmentsResponse>();

        var tasks = endpoints.MapGroup(MobileApiRoutes.ReplenishmentTasks)
            .WithTags("Mobile Replenishment Tasks")
            .AddEndpointFilter<MobileWarehouseFilter>()
            .RequireAuthorization(MobileAuthorization.PickingWorkerPolicy);
        tasks.MapGet("", ListAsync)
            .WithMobileResponses<IReadOnlyList<MobileReplenishmentQueueItemResponse>>();
        tasks.MapGet("/{taskId:guid}", GetTaskAsync)
            .WithMobileResponses<MobileReplenishmentTaskResponse>();
        tasks.MapPost("/{taskId:guid}/source", StartSourceAsync)
            .WithMobileResponses<MobileReplenishmentStartSourceResponse>();
        tasks.MapPost("/{taskId:guid}/transfers", TransferAsync)
            .WithMobileResponses<MobileReplenishmentResourceIdResponse>();
        tasks.MapPost("/{taskId:guid}/source-completion", CompleteSourceAsync)
            .WithMobileResponses<MobileReplenishmentResourceIdResponse>();
        return endpoints;
    }

    private static async Task<IResult> GetAssemblyAsync(
        Guid assemblyId, Guid warehouseId, ClaimsPrincipal principal,
        IPickingAssemblyStore assemblies, GetPickingReplenishments get,
        CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var warehouse = await CheckAssemblyWarehouseAsync(assemblies,
            assemblyId, warehouseId, ct);
        if (!warehouse.IsSuccess)
            return MobileEndpointResults.CommandProblem(warehouse.Error!);
        var result = await get.ExecuteAsync(assemblyId, userId, ct);
        if (!result.IsSuccess)
            return MobileEndpointResults.CommandProblem(result.Error!);
        return TypedResults.Ok(MapPickingReplenishments(result.Value!));
    }

    internal static MobilePickingReplenishmentsResponse MapPickingReplenishments(PickingReplenishmentsView view) =>
        new MobilePickingReplenishmentsResponse(
            view.PickingAssemblyId, view.Revision,
            view.Deficits.Select(x => new MobileReplenishmentDeficitResponse(
                x.StockKeepingUnitId, x.Quantity)).ToArray(),
            view.Tasks.Select(x => new MobilePickingReplenishmentTaskResponse(
                x.Id, x.Number, x.StockKeepingUnitId, x.OrderedQuantity, x.RemainingQuantity,
                (MobileReplenishmentTaskStatus)x.Status)).ToArray(),
            MobilePickingEndpoints.MapWork(view.Work), view.PickableBySku)
        {
            SnapshotAtUtc = view.SnapshotAtUtc,
            RouteRevision = view.RouteRevision,
            ShortageBySku = view.ShortageBySku,
            StockBySku = view.StockBySku.ToDictionary(x => x.Key, x =>
                new MobilePickingSkuStockResponse(MobilePickingEndpoints.MapFreeStock(x.Value.Storage),
                    MobilePickingEndpoints.MapFreeStock(x.Value.Reserve))
                { FreeStorageQuantity = x.Value.FreeStorageQuantity }),
            ReplenishmentBySku = view.ReplenishmentBySku.ToDictionary(x => x.Key, x =>
                new MobilePickingSkuReplenishmentResponse(MapReference(x.Value.CurrentTask),
                    MapReference(x.Value.CoveredTask), x.Value.SkuCode, x.Value.SkuName, x.Value.Unit))
        };

    private static MobileReplenishmentTaskReferenceResponse? MapReference(ReplenishmentTaskReference? task) =>
        task is null ? null : new(task.Id, task.Number, (MobileReplenishmentTaskStatus)task.Status);

    private static async Task<IResult> ListAsync(
        Guid warehouseId, ClaimsPrincipal principal, GetReplenishmentTasks get,
        ApplicationUserQueryService userNames, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var result = await get.ExecuteAsync(warehouseId, userId, ct);
        if (!result.IsSuccess)
            return MobileEndpointResults.CommandProblem(result.Error!);

        var tasks = result.Value!;
        var names = await userNames.GetDisplayNamesAsync(tasks.Select(x => x.AssignedTo), ct);
        return TypedResults.Ok<IReadOnlyList<MobileReplenishmentQueueItemResponse>>(
            tasks.Select(x => new MobileReplenishmentQueueItemResponse(
                x.Id, x.Number, x.AssemblyNumbers,
                x.StockKeepingUnitId, x.SkuCode, x.SkuName,
                x.OrderedQuantity, x.TransferredQuantity, x.RemainingQuantity,
                (MobileReplenishmentTaskStatus)x.Status,
                x.AssignedTo is { } assigneeId ? names.GetValueOrDefault(assigneeId) : null,
                x.OrderedAtUtc, x.PriorityQueue.ToString(),
                x.RecommendedSourceLocationId, x.RecommendedSourceCode,
                x.RecommendedDestinationLocationId, x.RecommendedDestinationCode)
            {
                RecommendedSourceName = x.RecommendedSourceName,
                RecommendedDestinationName = x.RecommendedDestinationName
            }).ToArray());
    }

    private static async Task<IResult> GetTaskAsync(
        Guid taskId, Guid warehouseId, ClaimsPrincipal principal,
        GetReplenishmentTask get, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var result = await get.ExecuteAsync(taskId, userId, ct);
        if (!result.IsSuccess)
            return MobileEndpointResults.CommandProblem(result.Error!);
        var detail = result.Value!;
        if (detail.WarehouseId != warehouseId)
            return MobileEndpointResults.CommandProblem(OperationError.Conflict(
                "Задание относится к другому складу."));
        return TypedResults.Ok(new MobileReplenishmentTaskResponse(
            detail.Id, detail.Number, detail.WarehouseId,
            detail.StockKeepingUnitId, detail.SkuName,
            detail.OrderedQuantity, detail.TransferredQuantity, detail.RemainingQuantity,
            (MobileReplenishmentTaskStatus)detail.Status,
            detail.AssignedTo, detail.OrderedAtUtc,
            detail.RecommendedSourceLocationId, detail.RecommendedSourceCode,
            detail.RecommendedDestinationLocationId,
            detail.RecommendedDestinationCode,
            detail.Cycles.Select(cycle => new MobileReplenishmentSourceCycleResponse(
                cycle.Id, cycle.SourceLocationId, cycle.SourceCode,
                cycle.StartedAtUtc, cycle.CompletedAtUtc,
                cycle.Transfers.Select(transfer => new MobileReplenishmentTransferResponse(
                    transfer.Id, transfer.DestinationLocationId,
                    transfer.DestinationCode, transfer.ExpirationDate,
                    transfer.Quantity, transfer.EffectiveQuantity,
                    transfer.ConfirmedAtUtc)
                    { DestinationName = transfer.DestinationName }).ToArray())
                { SourceName = cycle.SourceName }).ToArray(),
            detail.ActiveSourceStock.Select(x => new MobileReplenishmentSourceStockResponse(
                x.SkuId, x.SkuName, x.ExpirationDate, x.AvailableQuantity) { SkuCode = x.SkuCode }).ToArray())
        { SkuCode = detail.SkuCode, RecommendedSourceName = detail.RecommendedSourceName,
            RecommendedDestinationName = detail.RecommendedDestinationName });
    }

    private static async Task<IResult> StartSourceAsync(
        Guid taskId, MobileReplenishmentStartSourceRequest request,
        ClaimsPrincipal principal, IReplenishmentStore store,
        StartReplenishmentSource start, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var warehouse = await CheckTaskWarehouseAsync(store, taskId,
            request.WarehouseId, ct);
        if (!warehouse.IsSuccess)
            return MobileEndpointResults.CommandProblem(warehouse.Error!);
        var result = await start.ExecuteAsync(new StartReplenishmentSourceRequest(
            request.ClientRequestId, taskId, request.SourceLocationCode,
            userId), ct);
        if (!result.IsSuccess) return MobileEndpointResults.CommandProblem(result.Error!);
        var started = result.Value != taskId;
        return TypedResults.Ok(new MobileReplenishmentStartSourceResponse(taskId, started,
            started ? result.Value : null));
    }

    private static async Task<IResult> TransferAsync(
        Guid taskId, MobileReplenishmentTransferRequest request,
        ClaimsPrincipal principal, IReplenishmentStore store,
        ConfirmReplenishmentTransfer transfer, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var warehouse = await CheckTaskWarehouseAsync(store, taskId,
            request.WarehouseId, ct);
        if (!warehouse.IsSuccess)
            return MobileEndpointResults.CommandProblem(warehouse.Error!);
        return ResourceId(await transfer.ExecuteAsync(
            new ConfirmReplenishmentTransferRequest(request.ClientRequestId,
                taskId, request.SourceCycleId,
                request.DestinationLocationCode, request.SkuId,
                request.ExpirationDate, request.Quantity, userId), ct));
    }

    private static async Task<IResult> CompleteSourceAsync(
        Guid taskId, MobileReplenishmentCompleteSourceRequest request,
        ClaimsPrincipal principal, IReplenishmentStore store,
        CompleteReplenishmentSource complete, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return TypedResults.Unauthorized();
        var warehouse = await CheckTaskWarehouseAsync(store, taskId,
            request.WarehouseId, ct);
        if (!warehouse.IsSuccess)
            return MobileEndpointResults.CommandProblem(warehouse.Error!);
        return ResourceId(await complete.ExecuteAsync(
            new CompleteReplenishmentSourceRequest(request.ClientRequestId,
                taskId, request.SourceCycleId, request.ScannedSourceLocationCode, userId), ct));
    }

    private static async Task<OperationResult> CheckAssemblyWarehouseAsync(
        IPickingAssemblyStore store, Guid assemblyId, Guid warehouseId,
        CancellationToken ct)
    {
        if (assemblyId == Guid.Empty || warehouseId == Guid.Empty)
            return OperationError.Invalid("Выберите сборку и склад.");
        var actualWarehouseId = await store.FindWarehouseIdAsync(assemblyId, ct);
        return actualWarehouseId is null
            ? OperationError.NotFound("Сборка WMS не найдена.")
            : actualWarehouseId == warehouseId
                ? OperationResult.Success()
                : OperationError.Conflict("Сборка относится к другому складу.");
    }

    private static async Task<OperationResult> CheckTaskWarehouseAsync(
        IReplenishmentStore store, Guid taskId, Guid warehouseId,
        CancellationToken ct)
    {
        if (taskId == Guid.Empty || warehouseId == Guid.Empty)
            return OperationError.Invalid("Выберите задание и склад.");
        var task = await store.ReadTaskAsync(taskId, ct);
        return task is null
            ? OperationError.NotFound("Задание Подпитки не найдено.")
            : task.WarehouseId == warehouseId
                ? OperationResult.Success()
                : OperationError.Conflict("Задание относится к другому складу.");
    }

    private static IResult ResourceId(OperationResult<Guid> result) =>
        result.IsSuccess
            ? TypedResults.Ok(new MobileReplenishmentResourceIdResponse(result.Value))
            : MobileEndpointResults.CommandProblem(result.Error!);
}
