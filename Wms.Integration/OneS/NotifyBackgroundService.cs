using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wms.Application.Catalogs;
using Wms.Application.OneCNotifications;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Application.StockKeepingUnits;
using Wms.Common;
using Wms.Domain;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

internal sealed class NotifyBackgroundService(
    OneCNotificationSignal signal,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<NotifyBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            DateTimeOffset? next;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IOneCNotificationStore>();
                var poll = await store.PollAsync(ct);
                if (poll.Work is { } work)
                {
                    await using var lease = work;
                    await ProcessAsync(scope.ServiceProvider, store, work, ct);
                    continue;
                }
                next = poll.NextAtUtc;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError("Очередь 1С временно недоступна ({ErrorType}).", ex.GetType().Name);
                next = clock.GetUtcNow().AddSeconds(5);
            }
            await signal.WaitAsync(next, ct);
        }
    }

    private async Task ProcessAsync(IServiceProvider services, IOneCNotificationStore store,
        OneCNotificationClaim work, CancellationToken ct)
    {
        OneCNotificationFailure? failure;
        try
        {
            var result = await DispatchNotificationAsync(services, work, ct);
            failure = result.Error?.Type switch
            {
                null => null,
                OperationErrorType.Invalid => OneCNotificationFailure.Invalid,
                OperationErrorType.Conflict => OneCNotificationFailure.Busy,
                OperationErrorType.NotFound => OneCNotificationFailure.NotFound,
                _ => OneCNotificationFailure.Temporary
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            failure = OneCNotificationFailure.Temporary;
        }

        await store.CompleteAsync(work, failure, ct);
        if (failure.HasValue)
            logger.LogError("Уведомление 1С не обработано. Тип {Type}, RefKey {RefKey}, ошибка {Error}",
                work.Resource, work.RefKey.ToString("D"), failure.Value);
    }

    private static async Task<OperationResult> DispatchNotificationAsync(
        IServiceProvider services, OneCNotificationClaim work, CancellationToken ct)
    {
        var key = work.RefKey.ToString("D");
        return work.Resource switch
        {
            nameof(Catalog_ЗоныДоставки) =>
                await services.GetRequiredService<ImportCatalog<DeliveryDirection>>()
                    .ImportAsync(key, ct),
            nameof(Catalog_Номенклатура) =>
                await services.GetRequiredService<ImportStockKeepingUnits>()
                    .ImportAsync(key, ct),
            nameof(Catalog_Партнеры) =>
                await services.GetRequiredService<ImportPartners>()
                    .ImportAsync(key, ct),
            nameof(Catalog_Склады) =>
                await services.GetRequiredService<ImportCatalog<Warehouse>>()
                    .ImportAsync(key, ct),
            nameof(Catalog_СтруктураПредприятия) =>
                await services.GetRequiredService<ImportCatalog<OrganizationalUnit>>()
                    .ImportAsync(key, ct),
            nameof(Catalog_УпаковкиЕдиницыИзмерения) =>
                await services.GetRequiredService<ImportCatalog<UnitOfMeasure>>()
                    .ImportAsync(key, ct),
            nameof(Catalog_ФизическиеЛица) =>
                await services.GetRequiredService<ImportCatalog<Individual>>()
                    .ImportAsync(key, ct),
            OneCNotification.Receiving =>
                await services.GetRequiredService<SynchronizeReceivingSource>().ExecuteAsync(work.RefKey, ct),
            OneCNotification.Shipping =>
                await SynchronizeShippingDocumentAsync(services, work.RefKey, ct),
            nameof(InformationRegister_ШтрихкодыНоменклатуры) =>
                await services.GetRequiredService<ImportOneCSkuBarcodes>()
                    .ImportAsync(key, ct),
            _ => OperationError.Invalid("Неподдерживаемый тип уведомления 1С.")
        };
    }

    private static async Task<OperationResult> SynchronizeShippingDocumentAsync(
        IServiceProvider services, Guid refKey, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Process shipping order notification");
        activity?.SetTag("RefKey", refKey);
        var result = await services.GetRequiredService<SynchronizeShippingSource>().ExecuteAsync(refKey, ct);
        activity?.SetTag("Result", result.IsSuccess ? "Synchronized" : result.Error!.Type.ToString());
        return result;
    }
}
