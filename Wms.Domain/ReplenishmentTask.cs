using System.Globalization;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Domain;

public sealed class ReplenishmentTask
{
    private readonly List<ReplenishmentSourceCycle> _sourceCycles = [];
    private readonly List<ReplenishmentContribution> _contributions = [];
    private ReplenishmentTask() { }

    public Guid Id { get; private set; }
    public string Number { get; private set; } = null!;
    public Guid WarehouseId { get; private set; }
    public Guid StockKeepingUnitId { get; private set; }
    public decimal OrderedQuantity { get; private set; }
    public decimal TransferredQuantity { get; private set; }
    public decimal RemainingQuantity => _contributions.Sum(x => x.RemainingQuantity);
    public Guid? RecommendedSourceStorageLocationId { get; private set; }
    public Guid? RecommendedDestinationStorageLocationId { get; private set; }
    public ReplenishmentTaskStatus Status { get; private set; }
    public string OrderedBy { get; private set; } = null!;
    public string? AssignedTo { get; private set; }
    public DateTimeOffset OrderedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }
    public string? CancelledBy { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public IReadOnlyCollection<ReplenishmentSourceCycle> SourceCycles => _sourceCycles;
    public IReadOnlyCollection<ReplenishmentContribution> Contributions => _contributions;

    public static OperationResult<ReplenishmentTask> Order(Guid id, Guid warehouseId, Guid skuId,
        IReadOnlyDictionary<Guid, decimal> contributions, Guid? sourceId, Guid? destinationId,
        string userId, DateTimeOffset now)
    {
        if (id == Guid.Empty || warehouseId == Guid.Empty || skuId == Guid.Empty
            || string.IsNullOrWhiteSpace(userId) || userId.Length > 36 || now == default)
            return OperationError.Invalid("Укажите склад, SKU, исполнителя и время заказа Подпитки.");

        var task = new ReplenishmentTask
        {
            Id = id,
            WarehouseId = warehouseId,
            StockKeepingUnitId = skuId,
            OrderedBy = userId.Trim(),
            OrderedAtUtc = now,
            Status = ReplenishmentTaskStatus.Ordered
        };
        var updated = task.UpdateOrder(contributions, sourceId, destinationId, now);
        return updated.IsSuccess ? task : updated.Error!;
    }

    public OperationResult AssignNumber(string number)
    {
        if (!string.IsNullOrEmpty(Number))
            return OperationError.Conflict("Номер Подпитки уже назначен.");
        if (number is null || number.Length != 13
            || !DateTime.TryParseExact(number, "yyMMdd-HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return OperationError.Invalid("Номер Подпитки должен иметь формат yyMMdd-HHmmss.");
        Number = number;
        return OperationResult.Success();
    }

    public OperationResult UpdateOrder(IReadOnlyDictionary<Guid, decimal> contributions,
        Guid? sourceId, Guid? destinationId, DateTimeOffset now)
    {
        if (Status != ReplenishmentTaskStatus.Ordered)
            return OperationError.Conflict("Состав начатой Подпитки уже зафиксирован.");
        if (now == default || now < UpdatedAtUtc || sourceId == Guid.Empty || destinationId == Guid.Empty
            || contributions.Any(x => x.Key == Guid.Empty || !WarehouseQuantity.IsPositive(x.Value))
            || !WarehouseQuantity.IsPositive(contributions.Values.Sum()))
            return OperationError.Invalid("Состав заказа Подпитки недопустим.");

        var total = contributions.Values.Sum();
        if (total == OrderedQuantity && sourceId == RecommendedSourceStorageLocationId
            && destinationId == RecommendedDestinationStorageLocationId
            && _contributions.All(x => x.OrderedQuantity == contributions.GetValueOrDefault(x.PickingAssemblyId)))
            return OperationResult.Success();

        foreach (var existing in _contributions)
            existing.UpdateOrder(contributions.GetValueOrDefault(existing.PickingAssemblyId));
        var existingIds = _contributions.Select(x => x.PickingAssemblyId).ToHashSet();
        foreach (var (assemblyId, quantity) in contributions)
        {
            if (existingIds.Contains(assemblyId))
                continue;
            var contribution = new ReplenishmentContribution(Id, assemblyId);
            contribution.UpdateOrder(quantity);
            _contributions.Add(contribution);
        }

        OrderedQuantity = total;
        RecommendedSourceStorageLocationId = sourceId;
        RecommendedDestinationStorageLocationId = destinationId;
        UpdatedAtUtc = now;
        return OperationResult.Success();
    }

    public void ReduceStartedDemand(IReadOnlyDictionary<Guid, decimal> outstanding, DateTimeOffset now)
    {
        if (Status != ReplenishmentTaskStatus.InProgress)
            return;

        foreach (var contribution in _contributions)
            contribution.ReduceTo(outstanding.GetValueOrDefault(contribution.PickingAssemblyId));
        FinishIfSatisfied(now);
    }

    public OperationResult UpdateRecommendedSource(Guid? sourceId, DateTimeOffset now)
    {
        if (Status != ReplenishmentTaskStatus.InProgress || RemainingQuantity == 0
            || _sourceCycles.Any(x => x.CompletedAtUtc is null))
            return OperationError.Conflict("Следующий источник Подпитки выбирается после возврата поддона.");
        if (sourceId == Guid.Empty || now == default || now < UpdatedAtUtc)
            return OperationError.Invalid("Рекомендация источника Подпитки недопустима.");

        if (RecommendedSourceStorageLocationId != sourceId)
        {
            RecommendedSourceStorageLocationId = sourceId;
            UpdatedAtUtc = now;
        }
        return OperationResult.Success();
    }

    public OperationResult<ReplenishmentSourceCycle> StartSource(
        Guid cycleId, Guid sourceId, string userId, DateTimeOffset startedAtUtc)
    {
        if (Status is ReplenishmentTaskStatus.Completed or ReplenishmentTaskStatus.Cancelled
            || RemainingQuantity == 0)
            return OperationError.Conflict("Задание Подпитки больше не требует нового источника.");
        if (_sourceCycles.Any(x => x.CompletedAtUtc is null))
            return OperationError.Conflict("Сначала завершите работу с уже снятым поддоном.");
        if (AssignedTo is not null && AssignedTo != userId)
            return OperationError.Conflict("Задание выполняется другим подпитчиком.");
        if (startedAtUtc == default || startedAtUtc < UpdatedAtUtc)
            return OperationError.Invalid("Время начала предшествует последнему действию задания.");
        if (_sourceCycles.Any(x => x.Id == cycleId))
            return OperationError.Conflict("Цикл источника уже сохранён.");

        var result = ReplenishmentSourceCycle.Create(cycleId, Id, sourceId, userId, startedAtUtc);
        if (!result.IsSuccess)
            return result.Error!;

        _sourceCycles.Add(result.Value!);
        RecommendedSourceStorageLocationId = sourceId;
        AssignedTo = userId.Trim();
        UpdatedAtUtc = startedAtUtc;
        Status = ReplenishmentTaskStatus.InProgress;
        return result.Value!;
    }

    public OperationResult<ReplenishmentTransfer> ConfirmTransfer(
        Guid transferId, Guid cycleId, Guid destinationId, DateOnly? expirationDate,
        decimal quantity, Guid movementId, string userId, DateTimeOffset confirmedAtUtc)
    {
        if (Status != ReplenishmentTaskStatus.InProgress || AssignedTo != userId)
            return OperationError.Conflict("Подтвердить Подпитку может исполнитель начатого задания.");
        if (!WarehouseQuantity.IsPositive(quantity) || !WarehouseQuantity.IsPositive(TransferredQuantity + quantity))
            return OperationError.Invalid("Количество переноса или итог Подпитки превышает допустимую точность.");
        if (confirmedAtUtc == default || confirmedAtUtc < UpdatedAtUtc)
            return OperationError.Invalid("Время подтверждения предшествует последнему действию задания.");
        var cycle = _sourceCycles.SingleOrDefault(x => x.Id == cycleId);
        if (cycle is null)
            return OperationError.NotFound("Цикл источника Подпитки не найден.");
        if (_sourceCycles.SelectMany(x => x.Transfers)
            .Any(x => x.Id == transferId || x.InventoryMovementId == movementId))
            return OperationError.Conflict("Шаг Подпитки уже сохранён.");

        var result = ReplenishmentTransfer.Create(transferId, cycleId, destinationId,
            expirationDate, quantity, movementId, userId, confirmedAtUtc);
        if (!result.IsSuccess)
            return result.Error!;
        var added = cycle.AddTransfer(result.Value!);
        if (!added.IsSuccess)
            return added.Error!;

        TransferredQuantity += quantity;
        UpdatedAtUtc = confirmedAtUtc;
        return result.Value!;
    }

    public OperationResult Allocate(ReplenishmentTransfer transfer, Guid assemblyId, decimal quantity)
    {
        var contribution = _contributions.SingleOrDefault(x => x.PickingAssemblyId == assemblyId);
        if (contribution is null || quantity > contribution.RemainingQuantity
            || transfer.Allocations.Any(x => x.PickingAssemblyId == assemblyId)
            || !_sourceCycles.Any(x => x.Transfers.Contains(transfer)))
            return OperationError.Conflict("Резерв превышает актуальный вклад сборки.");

        var allocated = transfer.Allocate(assemblyId, quantity);
        if (!allocated.IsSuccess)
            return allocated;
        contribution.ReduceTo(contribution.RemainingQuantity - quantity);
        return OperationResult.Success();
    }

    public OperationResult AllocateSurplus(ReplenishmentTransfer transfer, Guid assemblyId, decimal quantity)
    {
        if (Status != ReplenishmentTaskStatus.InProgress
            || !_sourceCycles.Any(x => x.CompletedAtUtc is null && x.Transfers.Contains(transfer)))
            return OperationError.Conflict("Шаг Подпитки не принадлежит заданию.");
        return transfer.Allocate(assemblyId, quantity);
    }

    public OperationResult CompleteSource(Guid cycleId, Guid scannedSourceId, string userId, DateTimeOffset now)
    {
        if (Status != ReplenishmentTaskStatus.InProgress || AssignedTo != userId)
            return OperationError.Conflict("Завершить работу с поддоном может исполнитель задания.");
        if (now == default || now < UpdatedAtUtc)
            return OperationError.Invalid("Время завершения предшествует последнему действию задания.");
        var cycle = _sourceCycles.SingleOrDefault(x => x.Id == cycleId);
        if (cycle is null)
            return OperationError.NotFound("Цикл источника Подпитки не найден.");

        var completed = cycle.Complete(scannedSourceId, now);
        if (!completed.IsSuccess)
            return completed;
        UpdatedAtUtc = now;
        RecommendedSourceStorageLocationId = null;
        FinishIfSatisfied(now);
        return OperationResult.Success();
    }

    public OperationResult CorrectTransfer(Guid transferId, decimal quantityChange, DateTimeOffset now)
    {
        if (Status is not (ReplenishmentTaskStatus.InProgress or ReplenishmentTaskStatus.Completed)
            || !_sourceCycles.SelectMany(x => x.Transfers).Any(x => x.Id == transferId))
            return OperationError.Conflict("Проведённый шаг Подпитки не принадлежит заданию.");
        var total = TransferredQuantity + quantityChange;
        if (quantityChange == 0 || !WarehouseQuantity.IsSupported(quantityChange)
            || !WarehouseQuantity.IsNonNegative(total) || now == default || now < UpdatedAtUtc)
            return OperationError.Invalid("Изменение количества или время корректировки недопустимы.");

        TransferredQuantity = total;
        UpdatedAtUtc = now;
        return OperationResult.Success();
    }

    public OperationResult Cancel(string userId, DateTimeOffset now)
    {
        if (Status != ReplenishmentTaskStatus.Ordered)
            return OperationError.Conflict("Отменить можно только ещё не начатую Подпитку.");
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 36 || now == default || now < UpdatedAtUtc)
            return OperationError.Invalid("Для отмены обязательны пользователь и корректное время.");

        foreach (var contribution in _contributions)
            contribution.ReduceTo(0);
        Status = ReplenishmentTaskStatus.Cancelled;
        CancelledBy = userId.Trim();
        CancelledAtUtc = now;
        UpdatedAtUtc = now;
        return OperationResult.Success();
    }

    private void FinishIfSatisfied(DateTimeOffset now)
    {
        if (RemainingQuantity != 0 || _sourceCycles.Any(x => x.CompletedAtUtc is null))
            return;
        Status = ReplenishmentTaskStatus.Completed;
        RecommendedSourceStorageLocationId = null;
        CompletedAtUtc = now;
        UpdatedAtUtc = now;
    }
}
