using System.Net;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wms.Common;

namespace Wms.Integration.OneS;

public enum OneSDocumentKind { ReceivingOrder, ShippingOrder }

public sealed record OneSDocumentWriteResponse(HttpStatusCode? StatusCode, OperationError? Error)
{
    public bool IsSuccess => StatusCode.HasValue && Error is null;
}

public sealed record OneSDocumentPatchResponse(OneSDocumentWriteResponse Response)
{
    public bool IsJsonReadable { get; init; }
    public string? DocumentJson { get; init; }
    public string? Status { get; init; }
    public bool? Posted { get; init; }
    public bool? DeletionMark { get; init; }
}

public sealed class OneSDocumentWriter(HttpClient httpClient, ILogger<OneSDocumentWriter>? logger = null)
{
    public async Task<OneSDocumentPatchResponse> PatchAsync(OneSDocumentKind kind, Guid refKey,
        string patchJson, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, DocumentUri(kind, refKey) + "?$format=json")
        {
            Content = new StringContent(patchJson, Encoding.UTF8, MediaTypeNames.Application.Json)
        };
        var (response, body) = await SendAsync(request, kind, refKey, ct);
        var result = new OneSDocumentPatchResponse(response);
        if (!response.IsSuccess || string.IsNullOrWhiteSpace(body))
            return result;

        try
        {
            using var json = JsonDocument.Parse(body);
            var document = json.RootElement;
            if (document.ValueKind != JsonValueKind.Object)
                return result with { IsJsonReadable = true };

            return result with
            {
                IsJsonReadable = true,
                DocumentJson = body,
                Status = document.TryGetProperty("Статус", out var status) && status.ValueKind == JsonValueKind.String
                    ? status.GetString() : null,
                Posted = ReadBoolean(document, "Posted"),
                DeletionMark = ReadBoolean(document, "DeletionMark")
            };
        }
        catch (JsonException)
        {
            return result;
        }
    }

    public async Task<OneSDocumentWriteResponse> PostAsync(OneSDocumentKind kind, Guid refKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, DocumentUri(kind, refKey) + "/Post?$format=json");
        var (response, _) = await SendAsync(request, kind, refKey, ct);
        return response;
    }

    private async Task<(OneSDocumentWriteResponse Response, string? Body)> SendAsync(
        HttpRequestMessage request, OneSDocumentKind kind, Guid refKey, CancellationToken ct)
    {
        HttpStatusCode? statusCode = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(httpClient.Timeout);
        try
        {
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            statusCode = response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(timeout.Token);
                return (Rejected(request, refKey, response.StatusCode, error), null);
            }

            var body = request.Method == HttpMethod.Patch
                ? await response.Content.ReadAsStringAsync(timeout.Token) : null;
            logger?.LogInformation("Исходящий запрос 1С {Method} {DocumentKind} {RefKey}: HTTP {StatusCode}.",
                request.Method.Method, kind, refKey, (int)response.StatusCode);
            return (new OneSDocumentWriteResponse(statusCode, null), body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (FailedRequest(request, refKey, statusCode, "Превышено время ожидания ответа 1С."), null);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return (FailedRequest(request, refKey, statusCode, $"Обмен с 1С не выполнен: {exception.Message}"), null);
        }
    }

    private OneSDocumentWriteResponse FailedRequest(
        HttpRequestMessage request, Guid refKey, HttpStatusCode? statusCode, string error)
    {
        if (statusCode is { } status && (int)status is (< 200 or >= 300))
            return Rejected(request, refKey, status, error);

        logger?.LogWarning("Исходящий запрос 1С {Method} {RefKey} не завершён: {Error}.",
            request.Method.Method, refKey, error);
        return new OneSDocumentWriteResponse(statusCode, OperationError.Failure(error));
    }

    private OneSDocumentWriteResponse Rejected(
        HttpRequestMessage request, Guid refKey, HttpStatusCode statusCode, string body)
    {
        var error = body.Length <= 1000 ? body : body[..1000];
        logger?.LogWarning("1С отклонила {Method} для ордера {RefKey}: HTTP {StatusCode}. {OneCError}",
            request.Method.Method, refKey, (int)statusCode, error);
        return new OneSDocumentWriteResponse(statusCode,
            OperationError.Failure($"1С отклонила {request.Method}: HTTP {(int)statusCode}. {error}"));
    }

    private static bool? ReadBoolean(JsonElement document, string property) =>
        document.TryGetProperty(property, out var value) && value.ValueKind is (JsonValueKind.True or JsonValueKind.False)
            ? value.GetBoolean() : null;

    private static string DocumentUri(OneSDocumentKind kind, Guid refKey)
    {
        var resource = kind switch
        {
            OneSDocumentKind.ReceivingOrder => "Document_ПриходныйОрдерНаТовары",
            OneSDocumentKind.ShippingOrder => "Document_РасходныйОрдерНаТовары",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return $"{resource}(guid'{refKey:D}')";
    }
}
