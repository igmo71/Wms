using System.Diagnostics;
using System.Text;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;

namespace Wms.Integration.OneS;

public sealed class ShippingSourceWriter(OneSDocumentWriter documents) : IShippingSourceWriter
{
    public OperationResult ValidateTarget(ShippingExchangeTarget target,
        string planSourceSnapshotJson)
    {
        var built = new ShippingTargetBuilder().Build(target,
            planSourceSnapshotJson);
        return built.IsSuccess ? OperationResult.Success() : built.Error!;
    }

    public OperationResult<bool> TargetMatches(ShippingExchangeTarget target,
        string planSourceSnapshotJson, ShippingSourceSnapshot current)
    {
        if (target is null || current is null
            || target.ShippingOrderId != current.RefKey)
            return OperationError.Invalid("Цель обмена и прочитанный РО 1С не совпадают.");
        var builder = new ShippingTargetBuilder();
        var built = builder.Build(target, planSourceSnapshotJson);
        return built.IsSuccess
            ? builder.MatchesCurrent(built.Value!, current)
            : built.Error!;
    }

    public Task<OperationResult<ShippingSourceSnapshot>> SetReadyForPickingAsync(Guid sourceId, CancellationToken ct) =>
        WritePatchAsync(sourceId, """{"Статус":"КОтбору"}""", ct);

    public Task<OperationResult<ShippingSourceSnapshot>> SetPreparedAsync(Guid sourceId, CancellationToken ct) =>
        WritePatchAsync(sourceId, """{"Статус":"Подготовлен"}""", ct);

    public async Task<OperationResult<ShippingSourceSnapshot>> ApplyTargetAsync(ShippingExchangeTarget target,
        string planSourceSnapshotJson, ShippingSourceSnapshot current,
        CancellationToken ct)
    {
        if (target is null || current is null
            || target.ShippingOrderId != current.RefKey)
            return OperationError.Invalid("Цель обмена и прочитанный РО 1С не совпадают.");
        var builder = new ShippingTargetBuilder();
        var built = builder.Build(target, planSourceSnapshotJson);
        if (!built.IsSuccess) return built.Error!;
        if (builder.MatchesCurrent(built.Value!, current))
            return current;

        return await WritePatchAsync(target.ShippingOrderId, built.Value!.PatchJson, ct);
    }

    private async Task<OperationResult<ShippingSourceSnapshot>> WritePatchAsync(Guid refKey,
        string patchJson, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Patch shipping order in 1C", ActivityKind.Client);
        activity?.SetTag("RefKey", refKey);
        var patched = await documents.PatchAsync(OneSDocumentKind.ShippingOrder, refKey, patchJson, ct);
        activity?.SetTag("HttpStatusCode", (int?)patched.Response.StatusCode);
        activity?.SetStatus(ActivityStatusCode.Error);
        if (patched.DocumentJson is { } documentJson)
            activity?.SetTag("ResponseUtf8Bytes", Encoding.UTF8.GetByteCount(documentJson));
        if (!patched.Response.IsSuccess)
            return patched.Response.Error!;
        if (patched.Posted == false)
            return OperationError.Conflict("1С вернула непроведенный ордер. Обмен остановлен.");
        if (patched.DocumentJson is null)
            return OperationError.Failure("1С не вернула расходный документ в ответе на PATCH.");
        var result = ShippingSourceParser.ParsePatchDocument(refKey, patched.DocumentJson);
        if (result.IsSuccess)
        {
            activity?.SetTag("ShippingLineCount", result.Value!.Items.Count);
            activity?.SetTag("BasisLineCount", result.Value.BasisItems.Count);
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        return result;
    }

    public async Task<ShippingPostResponse> PostAsync(Guid sourceId, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Post shipping order in 1C", ActivityKind.Client);
        activity?.SetTag("RefKey", sourceId);
        var response = await documents.PostAsync(OneSDocumentKind.ShippingOrder, sourceId, ct);
        var posted = new ShippingPostResponse(response.StatusCode, response.Error);
        activity?.SetTag("HttpStatusCode", (int?)response.StatusCode);
        activity?.SetTag("OutcomeUnknown", posted.IsOutcomeUnknown);
        activity?.SetStatus(response.IsSuccess ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
        return posted;
    }
}
