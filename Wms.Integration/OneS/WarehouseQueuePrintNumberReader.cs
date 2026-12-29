using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

public sealed class WarehouseQueuePrintNumberReader(IHttpClientFactory httpClientFactory,
    ILogger<WarehouseQueuePrintNumberReader> logger)
{
    internal const string HttpClientName = nameof(WarehouseQueuePrintNumberReader);

    public async Task<string?> ReadAsync(Guid refKey, CancellationToken ct)
    {
        var uri = "InformationRegister_Доброга_НомераСкладскойОчереди?$format=json"
            + $"&$filter=Документ_Key eq guid'{refKey:D}'";

        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var response = await client.GetFromJsonAsync<RootObject<QueueNumberEntry>>(uri, ct);
            if (response?.Value is not { } entries)
                return null;

            var numbers = entries
                .Where(entry => entry?.Документ_Key == refKey)
                .Select(entry => entry.Представление)
                .Where(number => !string.IsNullOrWhiteSpace(number))
                .Distinct(StringComparer.Ordinal)
                .Take(2)
                .ToArray();

            return numbers is [var number] ? number : null;
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Истекло время ожидания номера складской очереди для ордера {RefKey}.", refKey);
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            or InvalidOperationException or UriFormatException)
        {
            logger.LogWarning(exception, "Не удалось получить номер складской очереди для ордера {RefKey}.", refKey);
            return null;
        }
    }

    private sealed record QueueNumberEntry(Guid Документ_Key, string? Представление);
}
