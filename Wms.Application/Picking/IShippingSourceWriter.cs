using System.Net;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Picking;

public interface IShippingSourceWriter
{
    Task<OperationResult<ShippingSourceSnapshot>> SetReadyForPickingAsync(Guid sourceId, CancellationToken ct);
    Task<OperationResult<ShippingSourceSnapshot>> SetPreparedAsync(Guid sourceId, CancellationToken ct);
    OperationResult<bool> TargetMatches(ShippingExchangeTarget target,
        string planSourceSnapshotJson, ShippingSourceSnapshot current);
    OperationResult ValidateTarget(ShippingExchangeTarget target,
        string planSourceSnapshotJson);
    Task<OperationResult<ShippingSourceSnapshot>> ApplyTargetAsync(ShippingExchangeTarget target,
        string planSourceSnapshotJson, ShippingSourceSnapshot current,
        CancellationToken ct);
    Task<ShippingPostResponse> PostAsync(Guid sourceId, CancellationToken ct);
}

public sealed record ShippingPostResponse(HttpStatusCode? StatusCode, OperationError? Error)
{
    public bool IsSuccess => StatusCode is { } status && (int)status is >= 200 and < 300;
    public bool IsOutcomeUnknown => StatusCode is null or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout;
}
