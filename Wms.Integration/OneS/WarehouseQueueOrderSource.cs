using Microsoft.Extensions.Logging;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;

namespace Wms.Integration.OneS;

public sealed class WarehouseQueueOrderSource(IReceivingSourceReader receivingReader,
    IReceivingSourceParser receivingParser, IShippingSourceReader shippingReader, OneSDocumentWriter writer,
    ILogger<WarehouseQueueOrderSource>? logger = null)
    : IWarehouseQueueOrderSource
{
    private static readonly IReadOnlySet<string> ReceivingFields =
        OneSReviewedDocument.FieldsForComparison(ReceivingSourceReader.SelectedFields);

    public async Task<OperationResult<WarehouseQueueExchangeDocument>> ReadAsync(WarehouseQueueOrderKind kind,
        Guid refKey, CancellationToken ct)
    {
        if (kind == WarehouseQueueOrderKind.Shipping)
            return MapShipping(await shippingReader.ReadAsync(refKey, ct));

        var read = await receivingReader.ReadAsync(refKey, ct);
        if (!read.IsSuccess)
            return read.Error!;
        var parsed = receivingParser.Parse(refKey, read.Value!.RawResponseJson);
        return MapReceiving(parsed);
    }

    public async Task<OperationResult<WarehouseQueueExchangeDocument>> PatchAsync(WarehouseQueueOrderKind kind,
        Guid refKey, string patchJson, CancellationToken ct)
    {
        var response = await writer.PatchAsync(DocumentKind(kind), refKey, patchJson, ct);
        if (!response.Response.IsSuccess)
            return response.Response.Error!;
        if (response.Posted == false)
            return OperationError.Conflict("1С вернула непроведенный ордер. Обмен остановлен.");
        if (response.DocumentJson is not { } document)
            return OperationError.Failure("1С не вернула ордер в ответе на PATCH.");

        if (kind == WarehouseQueueOrderKind.Shipping)
            return MapShipping(ShippingSourceParser.ParsePatchDocument(refKey, document));
        var receiving = receivingParser.Parse(refKey, "{\"value\":[" + document + "]}");
        return MapReceiving(receiving);
    }

    public async Task<WarehouseQueuePostResponse> PostAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct)
    {
        var response = await writer.PostAsync(DocumentKind(kind), refKey, ct);
        return new WarehouseQueuePostResponse((int?)response.StatusCode, response.Error);
    }

    public OperationResult<bool> ContentMatches(WarehouseQueueOrderKind kind, string reviewedJson, string currentJson) =>
        OneSReviewedDocument.ContentMatches(reviewedJson, currentJson, ComparedFields(kind));

    public OperationResult<string> BuildCompletionTarget(WarehouseQueueOrderKind kind, Guid refKey,
        string reviewedJson, WarehouseQueueCompletionPlan plan) =>
        WarehouseQueueTargetBuilder.Build(kind, refKey, reviewedJson, plan, receivingParser);

    public OperationResult<bool> CompletionTargetMatches(WarehouseQueueOrderKind kind, Guid refKey, string reviewedJson,
        string targetJson, string currentJson) =>
        WarehouseQueueTargetBuilder.Matches(kind, refKey, reviewedJson, targetJson, currentJson, ComparedFields(kind),
            difference => logger?.LogWarning("Сверка завершения ордера 1С {RefKey}: {Difference}.", refKey, difference));

    private static IReadOnlySet<string> ComparedFields(WarehouseQueueOrderKind kind) => kind == WarehouseQueueOrderKind.Receiving
        ? ReceivingFields : ShippingStoredSnapshotParser.ComparedFields;

    private static OperationResult<WarehouseQueueExchangeDocument> MapReceiving(OperationResult<ParsedReceivingSource> parsed)
    {
        if (!parsed.IsSuccess)
            return parsed.Error!;
        var source = parsed.Value!;
        if (source.DocumentJson is not { } json)
            return OperationError.Failure("1С не вернула снимок приходного ордера.");
        return new WarehouseQueueExchangeDocument(source.RefKey, source.WarehouseId, source.RawStatus,
            source.Posted, source.DeletionMark, json);
    }

    private static OperationResult<WarehouseQueueExchangeDocument> MapShipping(OperationResult<ShippingSourceSnapshot> parsed)
    {
        if (!parsed.IsSuccess)
            return parsed.Error!;
        var source = parsed.Value!;
        return new WarehouseQueueExchangeDocument(source.RefKey, source.WarehouseId, source.RawStatus, source.Posted,
            source.DeletionMark, source.RawDocumentJson);
    }

    private static OneSDocumentKind DocumentKind(WarehouseQueueOrderKind kind) => kind == WarehouseQueueOrderKind.Receiving
        ? OneSDocumentKind.ReceivingOrder : OneSDocumentKind.ShippingOrder;
}
