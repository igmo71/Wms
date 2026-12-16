using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wms.Application.Catalogs;
using Wms.Application.Picking;
using Wms.Application.Receiving;
using Wms.Application.StockKeepingUnits;
using Wms.Common;
using Wms.Domain;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

internal sealed class NotifyBackgroundService(
    NotifyChannel notifyChannel,
    IServiceScopeFactory scopeFactory,
    IOptions<OneCNotificationOptions> options,
    ILogger<NotifyBackgroundService> logger) : BackgroundService
{
    private readonly OneCNotificationOptions _notificationOptions = options.Value;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var notifyRecord in notifyChannel.Reader.ReadAllAsync(ct))
        {
            try
            {
                OperationResult result = await DispatchNotificationAsync(notifyRecord, ct);
                if (!result.IsSuccess)
                {
                    logger.LogError("Уведомление 1С не обработано. Тип: {Type}, RefKey: {RefKey}, ошибка: {Error}",
                        notifyRecord.Type, notifyRecord.Ref_Key, result.Error?.Message);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Непредвиденная ошибка обработки уведомления 1С. Тип: {Type}, RefKey: {RefKey}",
                    notifyRecord.Type, notifyRecord.Ref_Key);
            }
        }
    }

    private async Task<OperationResult> DispatchNotificationAsync(
        NotifyRecord notifyRecord,
        CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;

        return notifyRecord.Type switch
        {
            nameof(Catalog_ЗоныДоставки) =>
                await services.GetRequiredService<ImportCatalog<DeliveryDirection>>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_Номенклатура) =>
                await services.GetRequiredService<ImportStockKeepingUnits>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_Партнеры) =>
                await services.GetRequiredService<ImportPartners>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_Склады) =>
                await services.GetRequiredService<ImportCatalog<Warehouse>>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_СтруктураПредприятия) =>
                await services.GetRequiredService<ImportCatalog<OrganizationalUnit>>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_УпаковкиЕдиницыИзмерения) =>
                await services.GetRequiredService<ImportCatalog<UnitOfMeasure>>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            nameof(Catalog_ФизическиеЛица) =>
                await services.GetRequiredService<ImportCatalog<Individual>>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            "Document_ПриходныйОрдерНаТовары" =>
                await SynchronizeReceivingDocumentAsync(services, notifyRecord.Ref_Key, ct),
            "Document_РасходныйОрдерНаТовары" =>
                await SynchronizeShippingDocumentAsync(services, notifyRecord.Ref_Key, ct),
            nameof(InformationRegister_ШтрихкодыНоменклатуры) =>
                await services.GetRequiredService<ImportOneCSkuBarcodes>()
                    .ImportAsync(notifyRecord.Ref_Key, ct),
            _ => OperationError.Invalid($"Неподдерживаемый тип уведомления 1С: {notifyRecord.Type}.")
        };
    }

    private async Task<OperationResult> SynchronizeReceivingDocumentAsync(
        IServiceProvider services,
        string refKey,
        CancellationToken ct)
    {
        OperationResult<Guid> refKeyResult = await ParseDocumentIdAfterDelayAsync(
            refKey,
            "приходного",
            ct);
        if (!refKeyResult.IsSuccess)
            return refKeyResult.Error!;

        var result = await services.GetRequiredService<SynchronizeReceivingSource>()
            .ExecuteAsync(refKeyResult.Value, ct);
        return result.IsSuccess ? OperationResult.Success() : result.Error!;
    }

    private async Task<OperationResult> SynchronizeShippingDocumentAsync(
        IServiceProvider services,
        string refKey,
        CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Process shipping order notification");
        OperationResult<Guid> orderIdResult = await ParseDocumentIdAfterDelayAsync(
            refKey,
            "расходного",
            ct);
        if (!orderIdResult.IsSuccess)
            return orderIdResult.Error!;
        activity?.SetTag("RefKey", orderIdResult.Value);
        var result = await services.GetRequiredService<SynchronizeShippingSource>()
            .ExecuteAsync(orderIdResult.Value, ct);
        activity?.SetTag("Result", result.IsSuccess ? "Synchronized" : result.Error!.Type.ToString());
        return result.IsSuccess ? OperationResult.Success() : result.Error!;
    }

    private async Task<OperationResult<Guid>> ParseDocumentIdAfterDelayAsync(
        string refKey,
        string orderKind,
        CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(_notificationOptions.ImportDelay), ct);
        return Guid.TryParse(refKey, out Guid orderId)
            ? orderId
            : OperationError.Invalid($"Некорректный идентификатор {orderKind} ордера 1С.");
    }
}
