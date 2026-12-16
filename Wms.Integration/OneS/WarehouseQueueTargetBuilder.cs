using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wms.Application.Receiving;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using static Wms.Integration.OneS.ShippingTargetBuilder;

namespace Wms.Integration.OneS;

internal static class WarehouseQueueTargetBuilder
{
    private static readonly string[] ReceivingFields =
    [
        "LineNumber", "Номенклатура_Key", "Характеристика_Key", "Назначение_Key",
        "Упаковка_Key", "Количество", "КоличествоУпаковок", "СтатусУказанияСерий",
        "ДокументОтгрузки", "ДокументОтгрузки_Type", "УпаковочныйЛист_Key",
        "УпаковочныйЛистРодитель_Key", "Штрихкод", "ЭтоУпаковочныйЛист",
        "ЭтоСлужебнаяСтрокаПустогоУпаковочногоЛиста", "Комментарий", "Серия_Key"
    ];

    public static OperationResult<string> Build(WarehouseQueueOrderKind kind, Guid refKey, string sourceJson,
        WarehouseQueueCompletionPlan plan, IReceivingSourceParser receivingParser)
    {
        if (plan.Lines is not { Count: > 0 })
            return OperationError.Invalid("Для завершения нужен положительный факт по ордеру.");
        var facts = new Dictionary<int, WarehouseQueueCompletionLine>();
        foreach (var line in plan.Lines)
        {
            if (line is null || line.LineNumber <= 0 || !WarehouseQuantity.IsNonNegative(line.PlanQuantity)
                || !WarehouseQuantity.IsNonNegative(line.FactQuantity)
                || !facts.TryAdd(line.LineNumber, line))
                return OperationError.Invalid("Факт содержит некорректные номера строк или количества.");
        }
        if (facts.Values.All(line => line.FactQuantity == 0))
            return OperationError.Invalid("Для завершения нужен положительный факт по ордеру.");

        return kind == WarehouseQueueOrderKind.Receiving
            ? BuildReceipt(refKey, sourceJson, facts, receivingParser)
            : BuildShipment(refKey, sourceJson, facts);
    }

    private static OperationResult<string> BuildReceipt(Guid refKey, string sourceJson,
        Dictionary<int, WarehouseQueueCompletionLine> facts, IReceivingSourceParser receivingParser)
    {
        var parsed = receivingParser.Parse(refKey, "{\"value\":[" + sourceJson + "]}");
        if (!parsed.IsSuccess)
            return parsed.Error!;

        using var source = JsonDocument.Parse(sourceJson);
        var rows = new JsonArray();
        foreach (var (row, line) in source.RootElement.GetProperty("Товары").EnumerateArray().Zip(parsed.Value!.Lines))
        {
            if (!line.HasSourceLineNumber || !facts.Remove(line.LineNumber, out var fact)
                || !MatchesLine(fact, line.SkuRefKey, line.PackageRefKey, line.Quantity))
                return ChangedLine;

            var target = CopyFields(row.GetRawText(), ReceivingFields);
            target["LineNumber"] = line.LineNumber.ToString(CultureInfo.InvariantCulture);
            target["Количество"] = fact.FactQuantity;
            target["КоличествоУпаковок"] = fact.FactQuantity;
            rows.Add(target);
        }
        if (facts.Count != 0)
            return ChangedLine;
        return new JsonObject { ["Статус"] = "Принят", ["Товары"] = rows }.ToJsonString();
    }

    private static OperationResult<string> BuildShipment(Guid refKey, string sourceJson,
        Dictionary<int, WarehouseQueueCompletionLine> facts)
    {
        var parsed = new ShippingStoredSnapshotParser().Parse(refKey, sourceJson);
        if (!parsed.IsSuccess)
            return parsed.Error!;
        var source = parsed.Value!;
        var rows = new List<JsonObject>();
        var remainders = new List<JsonObject>();
        var shippedBySku = new Dictionary<Guid, decimal>();
        var changed = false;
        foreach (var line in source.Items.OrderBy(line => line.LineNumber))
        {
            if (line.IsPackagingList is null || line.IsServiceLine is null)
                return OperationError.Conflict("Тип строки отгружаемых товаров 1С не определён.");
            if (!line.IsRegular)
            {
                rows.Add(CopyFields(line.RawLineJson, ShippingFields));
                continue;
            }
            if (!facts.Remove(line.LineNumber, out var fact)
                || line.Quantity != line.PackageQuantity
                || !MatchesLine(fact, line.StockKeepingUnitId, line.PackageRefKey, line.PackageQuantity)
                || fact.FactQuantity > fact.PlanQuantity)
                return ChangedLine;

            var shipped = fact.FactQuantity;
            var remainder = fact.PlanQuantity - shipped;
            changed |= remainder > 0;
            if (shipped > 0)
                shippedBySku[fact.SkuRefKey] = shippedBySku.GetValueOrDefault(fact.SkuRefKey) + shipped;
            rows.Add(ShippingLine(line.RawLineJson, shipped > 0 ? shipped : fact.PlanQuantity,
                shipped > 0 ? "Отгрузить" : "НеОтгружать"));
            if (shipped > 0 && remainder > 0)
                remainders.Add(ShippingLine(line.RawLineJson, remainder, "НеОтгружать"));
        }

        if (facts.Count != 0)
            return ChangedLine;
        if (source.BasisItems.Any(line => line.StockKeepingUnitId is not Guid sku
                || sku == Guid.Empty || line.Quantity is null))
            return OperationError.Conflict("Строка товаров по распоряжениям 1С содержит неизвестный товар или количество.");

        var patch = new JsonObject
        {
            ["Статус"] = "Отгружен",
            ["ОтгружаемыеТовары"] = NumberForPatch(rows.Concat(remainders))
        };
        if (changed)
        {
            var basis = BuildBasisItems(source, source, shippedBySku);
            if (!basis.IsSuccess)
                return basis.Error!;
            patch["ТоварыПоРаспоряжениям"] = basis.Value!;
        }
        else
        {
            var basis = source.BasisItems.Where(line => line.Quantity > 0)
                .GroupBy(line => line.StockKeepingUnitId!.Value)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity!.Value));
            if (basis.Count != shippedBySku.Count
                || shippedBySku.Any(item => basis.GetValueOrDefault(item.Key) != item.Value))
                return OperationError.Conflict("Количества к отгрузке не совпадают с товарами по распоряжениям 1С.");
        }
        return patch.ToJsonString();
    }

    public static OperationResult<bool> Matches(WarehouseQueueOrderKind kind, Guid refKey, string reviewedJson, string targetJson,
        string currentJson, IReadOnlySet<string> sourceFields, Action<string> reportDifference)
    {
        try
        {
            using var target = JsonDocument.Parse(targetJson);
            using var current = JsonDocument.Parse(currentJson);
            var targetDocument = target.RootElement;
            var currentDocument = current.RootElement;
            if (targetDocument.ValueKind != JsonValueKind.Object || currentDocument.ValueKind != JsonValueKind.Object)
                return OperationError.Conflict("Снимок ордера 1С для сверки нечитаем.");

            var unchangedFields = sourceFields.Where(field => field != "ВсегоМест"
                && !targetDocument.TryGetProperty(field, out _)).ToHashSet();
            var unchanged = OneSReviewedDocument.ContentMatches(reviewedJson, currentJson, unchangedFields,
                fields => reportDifference($"реквизит {fields.FirstOrDefault() ?? "Реквизиты ордера"}"));
            if (!unchanged.IsSuccess || unchanged.Value != true)
                return unchanged;

            if (kind == WarehouseQueueOrderKind.Receiving)
                return TableMatches("Товары", targetDocument, currentDocument, ReceivingFields, refKey, reportDifference,
                    retainLineNumbers: true);
            return TableMatches("ОтгружаемыеТовары", targetDocument, currentDocument, ShippingFields, refKey, reportDifference)
                && (!targetDocument.TryGetProperty("ТоварыПоРаспоряжениям", out _)
                    || TableMatches("ТоварыПоРаспоряжениям", targetDocument, currentDocument, BasisFields, refKey, reportDifference));
        }
        catch (JsonException)
        {
            return OperationError.Conflict("Снимок ордера 1С для сверки нечитаем.");
        }
    }

    private static bool TableMatches(string name, JsonElement target, JsonElement current,
        string[] fields, Guid refKey, Action<string> reportDifference, bool retainLineNumbers = false)
    {
        if (!target.TryGetProperty(name, out var expected) || expected.ValueKind != JsonValueKind.Array
            || !current.TryGetProperty(name, out var actual) || actual.ValueKind != JsonValueKind.Array)
        {
            reportDifference($"таблица {name} отсутствует или нечитаема");
            return false;
        }
        var expectedRows = expected.EnumerateArray().OrderBy(ReadLineNumber).ToArray();
        var actualRows = actual.EnumerateArray().OrderBy(ReadLineNumber).ToArray();
        if (actualRows.Any(row => ReadLineNumber(row) <= 0)
            || retainLineNumbers && !expectedRows.Select(ReadLineNumber).SequenceEqual(actualRows.Select(ReadLineNumber)))
        {
            reportDifference($"таблица {name}, номера строк");
            return false;
        }
        return RowsMatch(expectedRows.Select(row => row.GetRawText()), actualRows.Select(row => row.GetRawText()), fields,
            refKey, difference => reportDifference($"таблица {name}, {difference}"));
    }

    private static int ReadLineNumber(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty("LineNumber", out var number)
            && int.TryParse(number.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber)
                ? lineNumber : 0;

    private static bool MatchesLine(WarehouseQueueCompletionLine fact, Guid? sku, Guid? package, decimal? plan) =>
        sku.HasValue && sku != Guid.Empty && fact.SkuRefKey == sku && fact.PackageRefKey == package && fact.PlanQuantity == plan;

    private static OperationError ChangedLine => OperationError.Conflict("Факт не соответствует исходным товарным строкам 1С.");
}
