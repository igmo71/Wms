using Wms.Common;
using Wms.Contracts.Mobile.V1;
using Wms.Data;

namespace Wms.WebApi.Mobile;

internal sealed class MobileWarehouseFilter(WarehouseQueries warehouses) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        var ct = context.HttpContext.RequestAborted;
        Guid? Route(string key) => Guid.TryParse(request.RouteValues[key]?.ToString(), out var id) ? id : null;

        var order = Route("orderId");
        var assembly = Route("assemblyId");
        var task = Route("taskId");
        var count = Route("inventoryCountId");
        if ((order ?? assembly ?? task ?? count) is not null)
        {
            if (!await warehouses.AllowsMobileDocumentAsync(order, assembly, task, count, ct))
                return Unavailable();
        }
        else
        {
            var warehouse = Route("warehouseId")
                ?? context.Arguments.OfType<MobilePickingCreateRequest>().FirstOrDefault()?.WarehouseId
                ?? context.Arguments.OfType<MobileStartInventoryCountRequest>().FirstOrDefault()?.WarehouseId;
            if (warehouse is null && Guid.TryParse(request.Query["warehouseId"].ToString(), out var selected))
                warehouse = selected;
            if (warehouse is Guid id && !await warehouses.IsAddressedAsync(id, ct))
                return Unavailable();
        }

        return await next(context);
    }

    private static IResult Unavailable() => MobileEndpointResults.CommandProblem(
        OperationError.Conflict("Для работы на ТСД нужен действующий адресный склад."));
}
