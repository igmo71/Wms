using Microsoft.Extensions.Logging;
using Wms.Application.StockKeepingUnits;
using Wms.Common;
using Wms.Domain;
using Wms.Integration.OneS.Models;

namespace Wms.Integration.OneS;

internal sealed class OneCStockKeepingUnitCatalogSource(
    OneCClient client,
    ILogger<OneCStockKeepingUnitCatalogSource> logger) : IStockKeepingUnitCatalogSource
{
    public int BatchSize => Catalog_Номенклатура.BatchSize;

    public Task<OperationResult<int>> CountAsync(CancellationToken ct) =>
        client.CountAsync(Catalog_Номенклатура.TotalUri,
            "1С вернула некорректный ответ: количество SKU отсутствует.", ct);

    public Task<OperationResult<ImportedStockKeepingUnit>> ReadAsync(
        string refKey, IReadOnlyDictionary<Guid, UnitOfMeasure> units, CancellationToken ct) =>
        client.ReadOneAsync<Catalog_Номенклатура, ImportedStockKeepingUnit>(
            Catalog_Номенклатура.GetUri(refKey),
            item => MapToStockKeepingUnit(item, units),
            "1С вернула некорректный ответ: SKU отсутствует.", ct);

    public Task<OperationResult<IReadOnlyList<ImportedStockKeepingUnit>>> ReadBatchAsync(
        int index, IReadOnlyDictionary<Guid, UnitOfMeasure> units, CancellationToken ct) =>
        client.ReadListAsync<Catalog_Номенклатура, ImportedStockKeepingUnit>(
            Catalog_Номенклатура.GetListUri(index),
            item => MapToStockKeepingUnit(item, units),
            "1С вернула некорректный ответ: пакет SKU отсутствует.", ct);

    private ImportedStockKeepingUnit MapToStockKeepingUnit(
        Catalog_Номенклатура fetchedItem,
        IReadOnlyDictionary<Guid, UnitOfMeasure> units)
    {
        var weight = NormalizePhysicalProperty(
            fetchedItem.ВесИспользовать,
            fetchedItem.ВесЧислитель,
            fetchedItem.ВесЗнаменатель,
            fetchedItem.ВесЕдиницаИзмерения_Key,
            "Вес",
            units);
        var volume = NormalizePhysicalProperty(
            fetchedItem.ОбъемИспользовать,
            fetchedItem.ОбъемЧислитель,
            fetchedItem.ОбъемЗнаменатель,
            fetchedItem.ОбъемЕдиницаИзмерения_Key,
            "Объем",
            units);

        var sku = new StockKeepingUnit
        {
            Id = fetchedItem.Ref_Key,
            BaseUnitOfMeasureId = fetchedItem.ЕдиницаИзмерения_Key == Guid.Empty ? null : fetchedItem.ЕдиницаИзмерения_Key,
            Code = fetchedItem.Code,
            ArticleNumber = string.IsNullOrWhiteSpace(fetchedItem.Артикул) ? null : fetchedItem.Артикул,
            DeletionMark = fetchedItem.DeletionMark,
            Name = fetchedItem.Description,
            WeightKg = weight.Value,
            VolumeM3 = volume.Value
        };

        LogPhysicalPropertyIssue(fetchedItem, "веса", weight.Issue);
        LogPhysicalPropertyIssue(fetchedItem, "объёма", volume.Issue);

        return new ImportedStockKeepingUnit(sku, weight.Issue is not null, volume.Issue is not null);
    }

    private static PhysicalPropertyResult NormalizePhysicalProperty(
        bool useProperty,
        double? propertyNumerator,
        double? propertyDenominator,
        Guid? unitId,
        string expectedMeasurementType,
        IReadOnlyDictionary<Guid, UnitOfMeasure> units)
    {
        if (!useProperty)
        {
            return new PhysicalPropertyResult(null, null);
        }

        if (propertyNumerator is not double numerator ||
            propertyDenominator is not double denominator ||
            !double.IsFinite(numerator) ||
            !double.IsFinite(denominator) ||
            numerator < 0 ||
            denominator <= 0)
        {
            return new PhysicalPropertyResult(null, "некорректные числитель или знаменатель свойства");
        }

        if (unitId is not Guid physicalUnitId || physicalUnitId == Guid.Empty ||
            !units.TryGetValue(physicalUnitId, out var unit))
        {
            return new PhysicalPropertyResult(null, "единица измерения не найдена");
        }

        if (unit.DeletionMark)
        {
            return new PhysicalPropertyResult(null, "единица измерения деактивирована");
        }

        if (!string.Equals(unit.MeasurementType, expectedMeasurementType, StringComparison.Ordinal))
        {
            return new PhysicalPropertyResult(
                null,
                $"ожидался тип единицы '{expectedMeasurementType}', получен '{unit.MeasurementType ?? "не указан"}'");
        }

        if (unit.Numerator is not double unitNumerator ||
            unit.Denominator is not double unitDenominator ||
            !double.IsFinite(unitNumerator) ||
            !double.IsFinite(unitDenominator) ||
            unitNumerator <= 0 ||
            unitDenominator <= 0)
        {
            return new PhysicalPropertyResult(null, "некорректные числитель или знаменатель единицы измерения");
        }

        var normalizedValue = numerator / denominator * unitNumerator / unitDenominator;
        return double.IsFinite(normalizedValue)
            ? new PhysicalPropertyResult(normalizedValue, null)
            : new PhysicalPropertyResult(null, "результат пересчёта не является конечным числом");
    }

    private void LogPhysicalPropertyIssue(
        Catalog_Номенклатура item,
        string propertyName,
        string? issue)
    {
        if (issue is null)
        {
            return;
        }

        logger.LogWarning("Для номенклатуры {SkuId} ({SkuCode}) не импортировано значение {PropertyName}: {Issue}",
            item.Ref_Key, item.Code, propertyName, issue);
    }

    private sealed record PhysicalPropertyResult(double? Value, string? Issue);
}
