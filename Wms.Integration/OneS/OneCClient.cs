using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Wms.Common;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

internal sealed class OneCClient(HttpClient httpClient, ILogger<OneCClient> logger)
{
    private static readonly ActivitySource Tracing = new("Wms.Integration.OneS");

    private readonly HttpClient _httpClient = httpClient;
    private readonly ILogger<OneCClient> _logger = logger;

    internal async Task<OperationResult<TItem>> ReadOneAsync<TModel, TItem>(
        string uri, Func<TModel, TItem> map, string missingMessage, CancellationToken ct)
        where TItem : class
    {
        var result = await GetValueAsync<RootObject<TModel>>(uri, ct);
        if (!result.IsSuccess)
            return result.Error!;

        return result.Value?.Value is [var item, ..] && item is not null
            ? map(item)
            : OperationError.Failure(missingMessage);
    }

    internal async Task<OperationResult<IReadOnlyList<TItem>>> ReadListAsync<TModel, TItem>(
        string uri, Func<TModel, TItem> map, string missingMessage, CancellationToken ct)
    {
        var result = await GetValueAsync<RootObject<TModel>>(uri, ct);
        if (!result.IsSuccess)
            return result.Error!;

        if (result.Value?.Value is not { } items || items.Exists(item => item is null))
            return OperationError.Failure(missingMessage);

        return OperationResult<IReadOnlyList<TItem>>.Success(items.Select(map).ToArray());
    }

    internal async Task<OperationResult<int>> CountAsync(
        string uri, string missingMessage, CancellationToken ct)
    {
        var result = await GetValueAsync<int?>(uri, ct);
        if (!result.IsSuccess)
            return result.Error!;

        return result.Value is int count && count >= 0
            ? count
            : OperationError.Failure(missingMessage);
    }

    private Task<OperationResult<TResponse?>> GetValueAsync<TResponse>(
        string uri,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);

        return SendAsync<TResponse>(request, ct);
    }

    private async Task<OperationResult<TResponse?>> SendAsync<TResponse>(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            using var activity = Tracing.StartActivity("Read 1C catalog source", ActivityKind.Client);
            using var scope = _logger.BeginScope("OneCClient {Method} {Uri}", request.Method, request.RequestUri);

            string responseContent = string.Empty;

            try
            {
                using var response = await _httpClient.SendAsync(request, ct);

                responseContent = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    var error = JsonSerializer.Deserialize<OneCError>(responseContent);

                    _logger.LogError("Запрос к 1С завершился ошибкой {StatusCode}: {Error}", response.StatusCode, error);

                    return OperationError.Failure($"Запрос к 1С завершился ошибкой {response.StatusCode}: {error?.OdataError?.Message?.Value}");
                }

                if (string.IsNullOrWhiteSpace(responseContent))
                    return default(TResponse);

                var result = JsonSerializer.Deserialize<TResponse>(responseContent);

                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "1С вернула некорректный JSON. Метод: {Method}, адрес: {Uri}, ответ: {ResponseContent}",
                    request.Method, request.RequestUri, responseContent);

                return OperationError.Failure("1С вернула некорректный JSON.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось выполнить запрос к 1С. Метод: {Method}, адрес: {Uri}", request.Method, request.RequestUri);

                return OperationError.Failure($"Не удалось выполнить запрос к 1С: {ex.Message}");
            }
        }
    }
}
