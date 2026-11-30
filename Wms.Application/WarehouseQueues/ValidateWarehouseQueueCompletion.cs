using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public sealed record WarehouseQueueLineFact(int LineNumber, decimal? Quantity, Guid? ReasonId);

public sealed record WarehouseQueueCompletionLine(int LineNumber, Guid SkuRefKey, Guid PackageRefKey,
    decimal PlanQuantity, decimal FactQuantity, Guid? ReasonId, string? ReasonName);

public sealed record WarehouseQueueCompletionPlan(string SourceVersion, IReadOnlyList<WarehouseQueueCompletionLine> Lines);

public sealed class ValidateWarehouseQueueCompletion(IWarehouseQueueReasonStore reasons)
{
    public async Task<OperationResult<WarehouseQueueCompletionPlan>> ExecuteAsync(WarehouseQueueOrderDetails currentOrder,
        string? reviewedSourceVersion, IReadOnlyList<WarehouseQueueLineFact> facts, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reviewedSourceVersion) || currentOrder.SourceVersion != reviewedSourceVersion)
            return OperationError.Conflict("Ордер 1С изменился. Сверьте актуальный план и факт.");
        var kind = currentOrder.Order.Kind;
        if (!Enum.IsDefined(kind) || currentOrder.Order.Status != WarehouseQueueStatus.ForTab(kind, WarehouseQueueTab.Working))
            return OperationError.Conflict("Завершить можно ордер в рабочем статусе.");
        if (currentOrder.Lines.Count == 0 || facts is null || facts.Count != currentOrder.Lines.Count)
            return OperationError.Invalid("Укажите факт по всем товарным строкам ордера.");

        var factsByLine = new Dictionary<int, WarehouseQueueLineFact>();
        foreach (var fact in facts)
        {
            if (fact is null || fact.LineNumber <= 0 || !factsByLine.TryAdd(fact.LineNumber, fact))
                return OperationError.Invalid("В факте указан неверный или повторный номер строки.");
        }

        var lines = new List<WarehouseQueueCompletionLine>(currentOrder.Lines.Count);
        foreach (var line in currentOrder.Lines)
        {
            if (!line.HasSourceLineNumber || line.LineNumber <= 0)
                return OperationError.Conflict("В ордере есть строка без корректного номера 1С.");
            if (!factsByLine.Remove(line.LineNumber, out var fact))
                return OperationError.Invalid($"Факт не соответствует строке {line.LineNumber} ордера 1С.");
            if (line.SkuRefKey is not Guid sku || sku == Guid.Empty || line.PackageRefKey is not Guid package
                || line.PlanQuantity is not decimal plan || !WarehouseQuantity.IsNonNegative(plan))
                return OperationError.Conflict($"Для строки {line.LineNumber} не определён товар, упаковка или план 1С.");
            if (fact.Quantity is not decimal quantity || !WarehouseQuantity.IsNonNegative(quantity))
                return OperationError.Invalid($"Укажите неотрицательное количество в строке {line.LineNumber} с точностью до трёх знаков.");
            if (kind == WarehouseQueueOrderKind.Shipping && quantity > plan)
                return OperationError.Invalid($"Факт в строке {line.LineNumber} превышает план отгрузки.");

            lines.Add(new WarehouseQueueCompletionLine(line.LineNumber, sku, package, plan, quantity,
                quantity == plan ? null : fact.ReasonId, null));
        }

        if (lines.All(line => line.FactQuantity == 0))
            return OperationError.Conflict("Факт по всем строкам равен нулю. Ордер остаётся в работе до решения в 1С.");
        if (lines.FirstOrDefault(line => line.FactQuantity != line.PlanQuantity
                && line.ReasonId.GetValueOrDefault() == Guid.Empty) is { } missing)
            return OperationError.Invalid($"Укажите причину расхождения в строке {missing.LineNumber}.");
        if (lines.All(line => line.ReasonId is null))
            return new WarehouseQueueCompletionPlan(reviewedSourceVersion, lines);

        var available = (await reasons.ListAsync(includeDeleted: false, ct))
            .Where(reason => reason.IsAvailableFor(kind)).ToDictionary(reason => reason.Id);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.ReasonId is not Guid reasonId)
                continue;
            if (!available.TryGetValue(reasonId, out var reason))
                return OperationError.Conflict($"Причина в строке {line.LineNumber} недоступна для этого вида ордера.");
            lines[index] = line with { ReasonName = reason.Name };
        }

        return new WarehouseQueueCompletionPlan(reviewedSourceVersion, lines);
    }
}
