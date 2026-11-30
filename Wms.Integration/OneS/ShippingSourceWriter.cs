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
        var patched = await documents.PatchAsync(OneSDocumentKind.ShippingOrder, refKey, patchJson, ct);
        if (!patched.Response.IsSuccess)
            return patched.Response.Error!;
        if (patched.Posted == false)
            return OperationError.Conflict("1С вернула непроведенный ордер. Обмен остановлен.");
        if (patched.DocumentJson is null)
            return OperationError.Failure("1С не вернула расходный документ в ответе на PATCH.");
        return ShippingSourceParser.ParsePatchDocument(refKey, patched.DocumentJson);
    }

    public async Task<ShippingPostResponse> PostAsync(Guid sourceId, CancellationToken ct)
    {
        var response = await documents.PostAsync(OneSDocumentKind.ShippingOrder, sourceId, ct);
        return new ShippingPostResponse(response.StatusCode, response.Error);
    }
}
