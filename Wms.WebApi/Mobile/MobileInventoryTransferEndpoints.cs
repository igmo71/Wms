using System.Security.Claims;
using Wms.Application.Commands;
using Wms.Application.Inventory.Transfers;
using Wms.Application.StockKeepingUnits;
using Wms.Application.Warehouses;
using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Domain;
using Wms.Domain.Enums;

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
        group.MapGet("", ListAsync).WithMobileResponses<IReadOnlyList<MobileInventoryTransferSummaryResponse>>();
        group.MapGet("/{id:guid}", GetAsync).WithMobileResponses<MobileInventoryTransferDetailsResponse>();
        group.MapPost("", CreateAsync).WithMobileResponses<MobileInventoryTransferReferenceResponse>();
        group.MapPost("/{id:guid}/direct/sku/resolve", ResolvePhysicalSkuAsync)
            .WithMobileResponses<IReadOnlyList<MobileDirectTransferSkuResponse>>();
        group.MapGet("/{id:guid}/direct/skus", SearchPhysicalSkusAsync)
            .WithMobileResponses<IReadOnlyList<MobileDirectTransferSkuSearchResponse>>();
        group.MapPost("/{id:guid}/transit/sku/resolve", ResolveTransitSkuAsync)
            .WithMobileResponses<IReadOnlyList<MobileDirectTransferSkuResponse>>();
        group.MapGet("/{id:guid}/transit/skus", SearchTransitSkusAsync)
            .WithMobileResponses<IReadOnlyList<MobileDirectTransferSkuSearchResponse>>();
        group.MapPost("/{id:guid}/direct-movements", MoveDirectAsync).WithMobileResponses<MobileTransferMovementResult>();
        group.MapPost("/{id:guid}/pick-to-transit", PickToTransitAsync).WithMobileResponses<MobileTransferMovementResult>();
        group.MapPost("/{id:guid}/put-from-transit", PutFromTransitAsync).WithMobileResponses<MobileTransferMovementResult>();
        group.MapPost("/{id:guid}/complete", CompleteAsync).WithMobileResponses<MobileInventoryTransferReferenceResponse>();
        return endpoints;
    }

    private static async Task<IResult> ListWarehousesAsync(WarehouseService warehouses, CancellationToken ct)
    {
        var list = await warehouses.ListAsync(new ListQuery { ExcludeDeleted = true, SortBy = "Name", Take = int.MaxValue }, ct);
        return TypedResults.Ok(list.Items.Select(x => new MobileWarehouseResponse(x.Id, x.Name ?? string.Empty)).ToArray());
    }

    private static async Task<IResult> ListAsync(Guid warehouseId, ClaimsPrincipal principal,
        TransferInventoryQueries queries, CancellationToken ct)
    {
        var userId = UserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();
        if (warehouseId == Guid.Empty)
            return MobileEndpointResults.CommandProblem(OperationError.Invalid("Выберите склад."));

        var result = await queries.ListAsync(new TransferInventoryListQuery
        {
            WarehouseId = warehouseId,
            ActiveOnly = true,
            Take = 50
        }, userId, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value!.Items.Select(MapSummary).ToArray())
            : MobileEndpointResults.CommandProblem(result.Error!);
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal principal,
        TransferInventoryQueries queries, CancellationToken ct)
    {
        var userId = UserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();

        var result = await queries.GetDetailsAsync(id, userId, ct);
        if (!result.IsSuccess)
            return MobileEndpointResults.CommandProblem(result.Error!);

        var details = result.Value!;
        return TypedResults.Ok(new MobileInventoryTransferDetailsResponse(MapSummary(details.Transfer),
            details.Movements.Select(MapMovement).ToArray(),
            details.TransitBalances.Select(MapBalance).ToArray(),
            details.UserNames.GetValueOrDefault(details.Transfer.CreatedBy)));
    }

    private static async Task<IResult> CreateAsync(MobileCreateInventoryTransferRequest request, ClaimsPrincipal principal,
        TransferInventoryCommands commands, CancellationToken ct)
    {
        var userId = UserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();

        var context = new CommandContext(request.ClientRequestId, userId);
        var result = request.Mode switch
        {
            MobileInventoryTransferMode.Direct => await commands.CreateDirectAsync(request.WarehouseId, context, ct),
            MobileInventoryTransferMode.Transit => await commands.OpenTransitAsync(request.WarehouseId, context, ct),
            _ => OperationResult<Guid>.Failure(OperationError.Invalid("Выберите режим перемещения."))
        };
        return ReferenceResult(result);
    }

    private static Task<IResult> ResolvePhysicalSkuAsync(Guid id, MobileResolveDirectTransferSkuRequest request,
        ClaimsPrincipal principal, StockKeepingUnitService skus, TransferInventoryQueries queries, CancellationToken ct) =>
        ResolveSkuAsync(id, request.SourceStorageLocationId, request.Barcode, principal, skus, queries, ct);

    private static Task<IResult> ResolveTransitSkuAsync(Guid id, MobileResolveTransitTransferSkuRequest request,
        ClaimsPrincipal principal, StockKeepingUnitService skus, TransferInventoryQueries queries, CancellationToken ct) =>
        ResolveSkuAsync(id, null, request.Barcode, principal, skus, queries, ct);

    private static async Task<IResult> ResolveSkuAsync(Guid id, Guid? locationId, string barcode,
        ClaimsPrincipal principal, StockKeepingUnitService skus, TransferInventoryQueries queries, CancellationToken ct)
    {
        var userId = UserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();

        var sku = await skus.ResolveByBarcodeAsync(barcode, ct);
        if (!sku.IsSuccess)
            return MobileEndpointResults.CommandProblem(sku.Error!);

        var result = locationId is Guid location
            ? await queries.GetPhysicalSourceGroupsAsync(id, location, userId, sku.Value!.Id, ct: ct)
            : await queries.GetTransitSourceGroupsAsync(id, userId, sku.Value!.Id, ct: ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value!.Select(MapGroup).ToArray())
            : MobileEndpointResults.CommandProblem(result.Error!);
    }

    private static Task<IResult> SearchPhysicalSkusAsync(Guid id, Guid sourceStorageLocationId, string? query,
        ClaimsPrincipal principal, TransferInventoryQueries queries, CancellationToken ct) =>
        SearchSkusAsync(id, sourceStorageLocationId, query, principal, queries, ct);

    private static Task<IResult> SearchTransitSkusAsync(Guid id, string? query, ClaimsPrincipal principal,
        TransferInventoryQueries queries, CancellationToken ct) => SearchSkusAsync(id, null, query, principal, queries, ct);

    private static async Task<IResult> SearchSkusAsync(Guid id, Guid? locationId, string? query, ClaimsPrincipal principal,
        TransferInventoryQueries queries, CancellationToken ct)
    {
        var userId = UserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();

        var result = locationId is Guid location
            ? await queries.GetPhysicalSourceGroupsAsync(id, location, userId, search: query, limit: 20, ct: ct)
            : await queries.GetTransitSourceGroupsAsync(id, userId, search: query, limit: 20, ct: ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value!.Select(x => new MobileDirectTransferSkuSearchResponse(
                x.Sku.Id, x.Sku.Code ?? string.Empty, x.Sku.Name ?? string.Empty, x.Sku.BaseUnitOfMeasure?.Description,
                x.ExpirationDate, x.AvailableQuantity, x.IsExactMatch)).ToArray())
            : MobileEndpointResults.CommandProblem(result.Error!);
    }

    private static async Task<IResult> MoveDirectAsync(Guid id, MobileMoveDirectInventoryTransferRequest request,
        ClaimsPrincipal principal, TransferInventoryCommands commands, CancellationToken ct)
    {
        var userId = UserId(principal);
        return userId is null ? TypedResults.Unauthorized() : MovementResult(id, await commands.MoveDirectAsync(
            new(id, request.SourceStorageLocationId, request.DestinationStorageLocationId, request.StockKeepingUnitId,
                request.ExpirationDate, request.Quantity), new(request.ClientRequestId, userId), ct));
    }

    private static async Task<IResult> PickToTransitAsync(Guid id, MobilePickToTransitRequest request,
        ClaimsPrincipal principal, TransferInventoryCommands commands, CancellationToken ct)
    {
        var userId = UserId(principal);
        return userId is null ? TypedResults.Unauthorized() : MovementResult(id, await commands.LoadTransitAsync(
            new(id, request.SourceStorageLocationId, request.StockKeepingUnitId, request.ExpirationDate, request.Quantity),
            new(request.ClientRequestId, userId), ct));
    }

    private static async Task<IResult> PutFromTransitAsync(Guid id, MobilePutFromTransitRequest request,
        ClaimsPrincipal principal, TransferInventoryCommands commands, CancellationToken ct)
    {
        var userId = UserId(principal);
        return userId is null ? TypedResults.Unauthorized() : MovementResult(id, await commands.UnloadTransitAsync(
            new(id, request.DestinationStorageLocationId, request.StockKeepingUnitId, request.ExpirationDate, request.Quantity),
            new(request.ClientRequestId, userId), ct));
    }

    private static async Task<IResult> CompleteAsync(Guid id, MobileCompleteInventoryTransferRequest request,
        ClaimsPrincipal principal, TransferInventoryCommands commands, CancellationToken ct)
    {
        var userId = UserId(principal);
        return userId is null ? TypedResults.Unauthorized()
            : ReferenceResult(await commands.CompleteAsync(id, new(request.ClientRequestId, userId), ct));
    }

    private static string? UserId(ClaimsPrincipal principal) => principal.FindFirstValue(ClaimTypes.NameIdentifier);

    private static IResult ReferenceResult(OperationResult<Guid> result) => result.IsSuccess
        ? TypedResults.Ok(new MobileInventoryTransferReferenceResponse(result.Value))
        : MobileEndpointResults.CommandProblem(result.Error!);

    private static IResult MovementResult(Guid transferId, OperationResult<Guid> result) => result.IsSuccess
        ? TypedResults.Ok(new MobileTransferMovementResult(result.Value, transferId))
        : MobileEndpointResults.CommandProblem(result.Error!);

    private static MobileInventoryTransferSummaryResponse MapSummary(InventoryTransfer x) =>
        new(x.Id, x.Number, x.Date, x.WarehouseId, x.Warehouse?.Name ?? string.Empty,
            (MobileInventoryTransferStatus)x.Status, x.CreatedAtUtc, x.UpdatedAtUtc,
            x.TransitStorageLocationId is null ? MobileInventoryTransferMode.Direct : MobileInventoryTransferMode.Transit);

    private static MobileInventoryTransferMovementResponse MapMovement(InventoryMovement x) =>
        new(x.Id, x.StockKeepingUnitId, x.StockKeepingUnit?.Code ?? string.Empty, x.StockKeepingUnit?.Name ?? string.Empty,
            x.StockKeepingUnit?.BaseUnitOfMeasure?.Description, x.ExpirationDate, x.Quantity,
            MapLocation(x.SourceStorageLocation!), MapLocation(x.DestinationStorageLocation!),
            x.PostedAtUtc!.Value);

    private static MobileInventoryMovementLocationResponse MapLocation(StorageLocation x) =>
        new(x.Id, x.Zone?.Type == ZoneType.Transit ? "Транзит" : x.DisplayAddress, x.Name);

    private static MobileInventoryTransferSkuBalanceResponse MapBalance(TransferStockGroup x) =>
        new(x.Sku.Id, x.Sku.Code ?? string.Empty, x.Sku.Name ?? string.Empty, x.Sku.BaseUnitOfMeasure?.Description,
            x.ExpirationDate, x.AvailableQuantity);

    private static MobileDirectTransferSkuResponse MapGroup(TransferStockGroup x) =>
        new(x.Sku.Id, x.Sku.Code ?? string.Empty, x.Sku.Name ?? string.Empty, x.Sku.BaseUnitOfMeasure?.Description,
            x.ExpirationDate, x.AvailableQuantity);
}
