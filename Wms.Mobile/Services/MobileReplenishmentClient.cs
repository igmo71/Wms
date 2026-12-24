using System.Net.Http.Json;
using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileReplenishmentClient
{
    private readonly MobileApiTransport transport;

    internal MobileReplenishmentClient(MobileApiTransport transport) =>
        this.transport = transport;

    private static string TasksRoute => MobileApiRoutes.ReplenishmentTasks;
    private static string AssembliesRoute => MobileApiRoutes.PickingAssemblies;

    public Task<MobilePickingReplenishmentsResponse> AssemblyAsync(
        Guid assemblyId, Guid warehouseId, CancellationToken ct = default) =>
        GetAsync<MobilePickingReplenishmentsResponse>(
            $"{AssembliesRoute}/{assemblyId:D}/replenishments?warehouseId={warehouseId:D}", ct);

    public async Task<IReadOnlyList<MobileReplenishmentQueueItemResponse>> QueueAsync(
        Guid warehouseId, CancellationToken ct = default)
    {
        using var response = await transport.GetAsync(
            $"{TasksRoute}?warehouseId={warehouseId:D}", ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<List<MobileReplenishmentQueueItemResponse>>(ct).ConfigureAwait(false)
            ?? throw MobileApiTransport.InvalidResponse(response,
                "Сервер вернул некорректную очередь Подпитки.");
    }

    public async Task<MobileReplenishmentTaskResponse> TaskAsync(
        Guid taskId, Guid warehouseId, CancellationToken ct = default)
    {
        using var response = await transport.GetAsync(
            $"{TasksRoute}/{taskId:D}?warehouseId={warehouseId:D}", ct).ConfigureAwait(false);
        return await MobileApiTransport.ReadCommandResponseAsync<MobileReplenishmentTaskResponse>(
            response, "Сервер вернул некорректные данные задания Подпитки.", ct).ConfigureAwait(false);
    }

    public Task<MobileReplenishmentStartSourceResponse> StartSourceAsync(
        Guid taskId, MobileReplenishmentStartSourceRequest request,
        CancellationToken ct = default) =>
        PostAsync<MobileReplenishmentStartSourceRequest, MobileReplenishmentStartSourceResponse>(
            $"{TasksRoute}/{taskId:D}/source", request, ct);

    public Task<MobileReplenishmentResourceIdResponse> TransferAsync(
        Guid taskId, MobileReplenishmentTransferRequest request,
        CancellationToken ct = default) =>
        PostAsync<MobileReplenishmentTransferRequest, MobileReplenishmentResourceIdResponse>(
            $"{TasksRoute}/{taskId:D}/transfers", request, ct);

    public Task<MobileReplenishmentResourceIdResponse> CompleteSourceAsync(
        Guid taskId, MobileReplenishmentCompleteSourceRequest request,
        CancellationToken ct = default) =>
        PostAsync<MobileReplenishmentCompleteSourceRequest, MobileReplenishmentResourceIdResponse>(
            $"{TasksRoute}/{taskId:D}/source-completion", request, ct);

    private async Task<T> GetAsync<T>(string route, CancellationToken ct)
    {
        using var response = await transport.GetAsync(route, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false)
            ?? throw MobileApiTransport.InvalidResponse(response,
                "Сервер вернул некорректные данные Подпитки.");
    }

    private async Task<TResult> PostAsync<T, TResult>(
        string route, T request, CancellationToken ct)
    {
        using var response = await transport.PostAsync(route, request, ct).ConfigureAwait(false);
        return await MobileApiTransport.ReadCommandResponseAsync<TResult>(
            response, "Сервер вернул некорректный результат команды Подпитки.", ct).ConfigureAwait(false);
    }
}
