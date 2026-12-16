using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Wms.Application.Picking;
using Wms.Common;

namespace Wms.Integration.OneS;

public sealed class ShippingSourceReader(HttpClient httpClient, ILogger<ShippingSourceReader>? logger = null) : IShippingSourceReader
{
    internal const string SelectedFields =
        "Ref_Key,DeletionMark,Posted,Number,Date,Склад_Key,Статус,СкладскаяОперация,Получатель,Получатель_Type,Комментарий," +
        "Доброга_ТипОчереди,Доброга_НаправлениеДоставки_Key,Доброга_ПланируемаяДатаОтгрузки,ВсегоМест,ТоварыПоРаспоряжениям,ОтгружаемыеТовары";

    public async Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(
        Guid refKey, CancellationToken ct)
    {
        if (refKey == Guid.Empty)
            return OperationError.Invalid("Ref_Key расходного документа 1С обязателен.");

        var uri = "Document_РасходныйОрдерНаТовары?$format=json"
            + $"&$select={SelectedFields}&$filter=Ref_Key eq guid'{refKey:D}'";
        using var activity = PickingTracing.Source.StartActivity("Read shipping order from 1C", ActivityKind.Client);
        activity?.SetTag("RefKey", refKey);
        try
        {
            using var response = await httpClient.GetAsync(uri, ct);
            activity?.SetTag("HttpStatusCode", (int)response.StatusCode);
            logger?.LogInformation("Исходящий запрос 1С GET {DocumentKind} {RefKey}: HTTP {StatusCode}.",
                OneSDocumentKind.ShippingOrder, refKey, (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                return OperationError.Failure(
                    $"Не удалось прочитать расходный документ 1С: HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            activity?.SetTag("ResponseUtf8Bytes", Encoding.UTF8.GetByteCount(json));
            var result = ShippingSourceParser.Parse(refKey, json);
            if (result.IsSuccess)
            {
                activity?.SetTag("ShippingLineCount", result.Value!.Items.Count);
                activity?.SetTag("BasisLineCount", result.Value.BasisItems.Count);
                activity?.SetStatus(ActivityStatusCode.Ok);
            }
            else
                activity?.SetStatus(ActivityStatusCode.Error);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            logger?.LogWarning(exception, "Исходящий запрос 1С GET расходного ордера {RefKey} не завершён.", refKey);
            return OperationError.Failure($"Не удалось прочитать расходный документ 1С: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            logger?.LogWarning("Истекло время ожидания 1С GET расходного ордера {RefKey}.", refKey);
            return OperationError.Failure("Превышено время ожидания расходного документа 1С.");
        }
    }
}
