using System.Globalization;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Domain;

public sealed class PickingAssembly
{
    private readonly List<PickingAssemblySourceLink> _sourceLinks = [];
    private readonly List<PickingAssemblyPlanLine> _planLines = [];

    private PickingAssembly() { }

    public Guid Id { get; private set; }
    public string Number { get; private set; } = null!;
    public Guid WarehouseId { get; private set; }
    public Warehouse? Warehouse { get; private set; }
    public PickingAssemblyStatus Status { get; private set; }
    public long OperationalRevision { get; private set; }
    public long RouteRevision { get; private set; }
    public Guid? ActiveSelectionId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public string ResponsibleUserId { get; private set; } = null!;
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? FirstStartAttemptAtUtc { get; private set; }
    public DateTimeOffset? StartedAtUtc { get; private set; }
    public Guid? StartLeaseId { get; private set; }
    public DateTimeOffset? StartLeaseUntilUtc { get; private set; }
    public DateTimeOffset? ClosedAtUtc { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }
    public string? CancelledBy { get; private set; }
    public IReadOnlyCollection<PickingAssemblySourceLink> SourceLinks => _sourceLinks;
    public IReadOnlyCollection<PickingAssemblyPlanLine> PlanLines => _planLines;
    public IReadOnlyCollection<PickingAssemblySourceLink> ActiveSources =>
        _sourceLinks.Where(x => x.DetachedAtUtc is null).ToArray();

    public static OperationResult<PickingAssembly> CreateNew(
        Guid warehouseId, string userId, DateTimeOffset createdAtUtc)
    {
        if (warehouseId == Guid.Empty || !ValidUser(userId) || createdAtUtc == default)
            return OperationError.Invalid("Для сборки обязательны склад, исполнитель и время.");

        return new PickingAssembly
        {
            Id = Guid.NewGuid(), WarehouseId = warehouseId,
            CreatedBy = userId.Trim(), ResponsibleUserId = userId.Trim(),
            CreatedAtUtc = createdAtUtc, Status = PickingAssemblyStatus.Draft
        };
    }

    public OperationResult AssignNumber(string number)
    {
        if (!string.IsNullOrEmpty(Number))
            return OperationError.Conflict("Номер сборки уже назначен.");
        if (number is null || number.Length != 13
            || !DateTime.TryParseExact(number, "yyMMdd-HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return OperationError.Invalid("Номер сборки должен иметь формат yyMMdd-HHmmss.");
        Number = number;
        return OperationResult.Success();
    }

    public OperationResult<PickingAssemblySourceLink> AttachSource(
        Guid shippingOrderId, string sourceSnapshotJson,
        IReadOnlyDictionary<Guid, decimal> planBySku,
        string userId, DateTimeOffset attachedAtUtc)
    {
        if (Status != PickingAssemblyStatus.Draft)
            return OperationError.Conflict("Состав сборки зафиксирован после попытки начала Отбора.");
        if (_sourceLinks.Any(x => x.ShippingOrderId == shippingOrderId && x.DetachedAtUtc is null))
            return OperationError.Conflict("Документ 1С уже привязан к этой сборке.");
        var validation = ValidatePlan(planBySku);
        if (!validation.IsSuccess)
            return validation.Error!;
        if (attachedAtUtc < CreatedAtUtc)
            return OperationError.Invalid("Время привязки предшествует созданию сборки.");

        var link = PickingAssemblySourceLink.Create(Id, shippingOrderId,
            sourceSnapshotJson, userId, attachedAtUtc);
        if (!link.IsSuccess)
            return link.Error!;
        var lines = CreatePlanLines(shippingOrderId, planBySku);
        if (!lines.IsSuccess)
            return lines.Error!;

        _sourceLinks.Add(link.Value!);
        _planLines.AddRange(lines.Value!);
        AdvanceOperationalRevision();
        return link.Value!;
    }

    public OperationResult RefreshDraftSourcePlan(
        Guid shippingOrderId, string sourceSnapshotJson,
        IReadOnlyDictionary<Guid, decimal> planBySku)
    {
        if (Status != PickingAssemblyStatus.Draft)
            return OperationError.Conflict("После попытки начала Отбора источник не меняет план WMS.");
        var link = ActiveLink(shippingOrderId);
        if (link is null)
            return OperationError.NotFound("Документ 1С не привязан к сборке.");
        var validation = ValidatePlan(planBySku);
        if (!validation.IsSuccess)
            return validation.Error!;
        var sameSnapshot = link.PlanSourceSnapshotJson == sourceSnapshotJson;
        var refresh = link.RefreshPlanSource(sourceSnapshotJson);
        if (!refresh.IsSuccess)
            return refresh;

        var existing = _planLines.Where(x => x.ShippingOrderId == shippingOrderId)
            .ToDictionary(x => x.StockKeepingUnitId);
        if (sameSnapshot && existing.Count == planBySku.Count
            && existing.Values.All(line => planBySku.TryGetValue(line.StockKeepingUnitId, out var quantity)
                && line.Quantity == quantity))
            return OperationResult.Success();

        foreach (var line in existing.Values)
        {
            if (planBySku.TryGetValue(line.StockKeepingUnitId, out var quantity))
                line.SetQuantity(quantity);
            else
                _planLines.Remove(line);
        }
        foreach (var (skuId, quantity) in planBySku)
        {
            if (!existing.ContainsKey(skuId))
                _planLines.Add(PickingAssemblyPlanLine.Create(Id,
                    shippingOrderId, skuId, quantity).Value!);
        }
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult DetachSource(Guid shippingOrderId,
        string userId, DateTimeOffset detachedAtUtc)
    {
        if (Status != PickingAssemblyStatus.Draft)
            return OperationError.Conflict("После попытки начала Отбора документ открепить нельзя.");
        var link = ActiveLink(shippingOrderId);
        if (link is null)
            return OperationError.NotFound("Документ 1С не привязан к сборке.");
        var detach = link.Detach(userId, detachedAtUtc);
        if (!detach.IsSuccess)
            return detach;

        _planLines.RemoveAll(x => x.ShippingOrderId == shippingOrderId);
        if (_sourceLinks.All(x => x.DetachedAtUtc is not null))
        {
            Status = PickingAssemblyStatus.Cancelled;
            CancelledAtUtc = detachedAtUtc;
            CancelledBy = userId.Trim();
        }
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult FreezeForStart(string userId, DateTimeOffset atUtc)
    {
        if (Status != PickingAssemblyStatus.Draft || ActiveSources.Count == 0)
            return OperationError.Conflict("Начать можно только непустую сборку в черновике.");
        if (ResponsibleUserId != userId?.Trim() || atUtc < CreatedAtUtc)
            return OperationError.Invalid("Начать сборку может её ответственный исполнитель.");
        Status = PickingAssemblyStatus.Preparing;
        FirstStartAttemptAtUtc = atUtc;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordSourceStartResult(Guid leaseId, Guid shippingOrderId,
        DateTimeOffset atUtc, string? error)
    {
        if (Status != PickingAssemblyStatus.Preparing || StartLeaseId != leaseId)
            return OperationError.Conflict("Сборка не ожидает запуска источников.");
        var link = ActiveLink(shippingOrderId);
        if (link is null || link.StartConfirmedAtUtc is not null)
            return OperationError.Conflict("Источник отсутствует или его переход уже подтверждён.");
        if (FirstStartAttemptAtUtc is not DateTimeOffset startAtUtc
            || atUtc < startAtUtc || error is { Length: > 2000 })
            return OperationError.Invalid("Результат запуска источника недопустим.");
        if (error is null && (link.StartRequiresReview || link.StartPostRequestedAtUtc is not null
                && (link.StartPostAcceptedAtUtc is null || link.StartPostAcceptedAtUtc > atUtc)))
            return OperationError.Conflict("Успешный ответ на проведение ордера не подтверждён.");
        link.RecordStartAttempt(atUtc, error);
        StartLeaseUntilUtc = atUtc.AddMinutes(10);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordStartPatchIntent(Guid leaseId, Guid shippingOrderId,
        DateTimeOffset atUtc)
    {
        if (Status != PickingAssemblyStatus.Preparing || StartLeaseId != leaseId)
            return OperationError.Conflict("Сборка не ожидает этого запуска источника.");
        var link = ActiveLink(shippingOrderId);
        if (link is null || link.StartConfirmedAtUtc is not null || link.StartRequiresReview || atUtc == default)
            return OperationError.Conflict("Источник отсутствует или уже подтверждён.");
        link.RecordStartPatchIntent(atUtc);
        StartLeaseUntilUtc = atUtc.AddMinutes(10);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordStartMilestone(Guid leaseId, Guid shippingOrderId,
        PickingSourceStartMilestone milestone, DateTimeOffset atUtc)
    {
        if (Status != PickingAssemblyStatus.Preparing || StartLeaseId != leaseId)
            return OperationError.Conflict("Сборка не ожидает этого запуска источника.");
        var link = ActiveLink(shippingOrderId);
        if (link is null || link.StartConfirmedAtUtc is not null || link.StartRequiresReview)
            return OperationError.Conflict("Источник недоступен для записи этапа запуска.");
        var recorded = link.RecordStartMilestone(milestone, atUtc);
        if (!recorded.IsSuccess)
            return recorded;
        StartLeaseUntilUtc = atUtc.AddMinutes(10);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public bool IsReadyForAllocation => Status == PickingAssemblyStatus.Preparing
        && ActiveSources.Count > 0
        && ActiveSources.All(x => x.StartConfirmedAtUtc is not null);

    public OperationResult CompleteStart(DateTimeOffset atUtc)
    {
        if (!IsReadyForAllocation)
            return OperationError.Conflict("Все документы 1С должны быть подготовлены к Отбору.");
        if (FirstStartAttemptAtUtc is not DateTimeOffset startAtUtc || atUtc < startAtUtc)
            return OperationError.Invalid("Время начала сборки недопустимо.");
        Status = PickingAssemblyStatus.InProgress;
        StartedAtUtc = atUtc;
        StartLeaseId = null;
        StartLeaseUntilUtc = null;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult ClaimStart(Guid leaseId, DateTimeOffset atUtc,
        DateTimeOffset untilUtc)
    {
        if (Status != PickingAssemblyStatus.Preparing)
            return OperationError.Conflict("Сборка не ожидает запуска источников.");
        if (leaseId == Guid.Empty || atUtc == default || untilUtc <= atUtc)
            return OperationError.Invalid("Время или идентификатор запуска недопустимы.");
        if (StartLeaseId is not null && StartLeaseUntilUtc > atUtc)
            return OperationError.Conflict("Начало Отбора уже выполняется. Повторите после завершения попытки.");
        StartLeaseId = leaseId;
        StartLeaseUntilUtc = untilUtc;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult ReleaseStart(Guid leaseId)
    {
        if (StartedAtUtc is not null && StartLeaseId is null)
            return OperationResult.Success();
        if (StartLeaseId != leaseId)
            return OperationError.Conflict("Попытка начала Отбора уже заменена другой.");
        StartLeaseId = null;
        StartLeaseUntilUtc = null;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult TakeOver(string userId, long expectedRevision,
        DateTimeOffset atUtc)
    {
        if (Status is not (PickingAssemblyStatus.Preparing or PickingAssemblyStatus.InProgress))
            return OperationError.Conflict("Передать можно только начатую сборку.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите экран перед передачей.");
        if (StartLeaseId is not null && StartLeaseUntilUtc > atUtc)
            return OperationError.Conflict("Дождитесь завершения текущей попытки начала Отбора.");
        if (!ValidUser(userId) || atUtc == default || atUtc < CreatedAtUtc)
            return OperationError.Invalid("Исполнитель или время передачи недопустимы.");
        if (ResponsibleUserId == userId.Trim())
            return OperationError.Conflict("Сборка уже закреплена за вами.");

        ResponsibleUserId = userId.Trim();
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordPhysicalWork(string userId, long expectedRevision)
    {
        if (Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("Физический Отбор доступен только в начатой сборке.");
        if (ResponsibleUserId != userId?.Trim())
            return OperationError.Conflict("Сначала примите сборку на себя.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите экран и повторите действие.");
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordReplenishmentOrder(string userId, long expectedRevision)
    {
        if (Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("Заказать Подпитку можно только для начатой сборки.");
        if (ResponsibleUserId != userId?.Trim())
            return OperationError.Conflict("Сначала примите сборку на себя.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите предложения Подпитки.");
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordRouteAdjustment()
    {
        if (Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("Закрепление можно изменить только для начатой сборки.");
        AdvanceRouteRevision();
        return OperationResult.Success();
    }

    public OperationResult AssignSelection(PickingSourceSelection selection)
    {
        if (Status != PickingAssemblyStatus.InProgress || selection.PickingAssemblyId != Id
            || selection.UserId != ResponsibleUserId || selection.OperationalRevision != OperationalRevision
            || selection.ConsumedAtUtc is not null)
            return OperationError.Conflict("Рабочий выбор не соответствует текущему состоянию сборки.");

        ActiveSelectionId = selection.Id;
        return OperationResult.Success();
    }

    public bool IsSelectionActive(PickingSourceSelection selection) =>
        Status == PickingAssemblyStatus.InProgress && ActiveSelectionId == selection.Id
        && selection.PickingAssemblyId == Id && selection.UserId == ResponsibleUserId
        && selection.OperationalRevision == OperationalRevision && selection.ConsumedAtUtc is null;

    private void AdvanceOperationalRevision()
    {
        OperationalRevision++;
        ActiveSelectionId = null;
    }

    public void AdvanceRouteRevision() => RouteRevision++;

    public OperationResult ChangePlan(Guid shippingOrderId,
        IReadOnlyDictionary<Guid, decimal> planBySku, long expectedRevision)
    {
        if (Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("План можно изменить только в начатой сборке.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите данные перед изменением плана.");
        if (ActiveLink(shippingOrderId) is null)
            return OperationError.NotFound("РО 1С не привязан к этой сборке.");
        var validation = ValidatePlan(planBySku);
        if (!validation.IsSuccess) return validation;
        var totals = new Dictionary<Guid, decimal>();
        foreach (var line in _planLines.Where(x => x.ShippingOrderId != shippingOrderId))
            totals[line.StockKeepingUnitId] = line.Quantity + totals.GetValueOrDefault(line.StockKeepingUnitId);
        foreach (var (skuId, quantity) in planBySku)
        {
            var total = totals.GetValueOrDefault(skuId) + quantity;
            if (!WarehouseQuantity.IsNonNegative(total))
                return OperationError.Invalid("Общий план SKU превышает допустимое количество.");
            totals[skuId] = total;
        }
        var existing = _planLines.Where(x => x.ShippingOrderId == shippingOrderId)
            .ToDictionary(x => x.StockKeepingUnitId);
        foreach (var line in existing.Values)
        {
            if (planBySku.TryGetValue(line.StockKeepingUnitId, out var quantity))
                line.SetQuantity(quantity);
            else
                _planLines.Remove(line);
        }
        foreach (var (skuId, quantity) in planBySku)
        {
            if (!existing.ContainsKey(skuId))
                _planLines.Add(PickingAssemblyPlanLine.Create(Id,
                    shippingOrderId, skuId, quantity).Value!);
        }
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult Close(string userId, long expectedRevision,
        DateTimeOffset closedAtUtc)
    {
        if (Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("Закрыть можно только начатую сборку.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Повторите проверку закрытия.");
        if (!ValidUser(userId) || closedAtUtc == default
            || StartedAtUtc is not DateTimeOffset startedAt
            || closedAtUtc < startedAt)
            return OperationError.Invalid("Исполнитель или время закрытия недопустимы.");
        Status = PickingAssemblyStatus.Closed;
        ClosedAtUtc = closedAtUtc;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RequestCancellation(string userId,
        long expectedRevision, DateTimeOffset requestedAtUtc)
    {
        if (Status is not (PickingAssemblyStatus.Draft
            or PickingAssemblyStatus.Preparing or PickingAssemblyStatus.InProgress))
            return OperationError.Conflict("Отменить можно только незакрытую сборку.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите данные перед отменой.");
        if (!ValidUser(userId) || requestedAtUtc == default
            || requestedAtUtc < CreatedAtUtc)
            return OperationError.Invalid("Исполнитель или время отмены недопустимы.");
        if (StartLeaseId is not null && StartLeaseUntilUtc > requestedAtUtc)
            return OperationError.Conflict("Дождитесь завершения текущей попытки начала Отбора.");

        Status = PickingAssemblyStatus.CancellationPending;
        CancelledBy = userId.Trim();
        StartLeaseId = null;
        StartLeaseUntilUtc = null;
        foreach (var link in ActiveSources.Where(x => x.StartConfirmedAtUtc is null
            && x.StartPatchRequestedAtUtc is null))
            link.ReleaseAfterCancellation(userId, requestedAtUtc);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordReturnPatchIntent(Guid shippingOrderId,
        long expectedRevision, DateTimeOffset atUtc)
    {
        var checkedLink = ReturnLink(shippingOrderId, expectedRevision, atUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        if (checkedLink.Value!.StartPatchRequestedAtUtc is null || checkedLink.Value.ReturnRequiresReview)
            return OperationError.Conflict("WMS не переключала этот РО 1С.");
        checkedLink.Value.RecordReturnPatchIntent(atUtc);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult ConfirmReturnPatch(Guid shippingOrderId,
        long expectedRevision, DateTimeOffset atUtc)
    {
        var checkedLink = ReturnLink(shippingOrderId, expectedRevision, atUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        if (checkedLink.Value!.ReturnPatchRequestedAtUtc is null || checkedLink.Value.ReturnRequiresReview
            || checkedLink.Value.ReturnPatchConfirmedAtUtc is not null)
            return OperationError.Conflict("Возврат статуса РО 1С ещё не запрошен.");
        checkedLink.Value.ConfirmReturnPatch(atUtc);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordReturnPostRequest(Guid shippingOrderId,
        long expectedRevision, DateTimeOffset atUtc)
    {
        var checkedLink = ReturnLink(shippingOrderId, expectedRevision, atUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        var link = checkedLink.Value!;
        if (link.ReturnRequiresReview || link.ReturnPatchConfirmedAtUtc is null
            || link.ReturnPostRequestedAtUtc is not null)
            return OperationError.Conflict("Проведение уже запрошено или возврат статуса не подтверждён.");
        link.RecordReturnPostRequest(atUtc);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordReturnPostResponse(Guid shippingOrderId,
        long expectedRevision, DateTimeOffset atUtc, string? rejection)
    {
        var checkedLink = ReturnLink(shippingOrderId, expectedRevision, atUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        var link = checkedLink.Value!;
        if (link.ReturnRequiresReview || link.ReturnPostRequestedAtUtc is null
            || link.ReturnPostAcceptedAtUtc is not null)
            return OperationError.Conflict("Для записи ответа 1С требуется открытая попытка POST.");
        if (rejection is not null && (string.IsNullOrWhiteSpace(rejection) || rejection.Length > 2000))
            return OperationError.Invalid("Укажите причину отказа 1С длиной до 2000 символов.");
        link.RecordReturnPostResponse(atUtc, rejection is null, rejection);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult RecordReturnFailure(Guid shippingOrderId,
        long expectedRevision, DateTimeOffset atUtc, string error)
    {
        var checkedLink = ReturnLink(shippingOrderId, expectedRevision, atUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        if (string.IsNullOrWhiteSpace(error) || error.Length > 2000)
            return OperationError.Invalid("Укажите причину ошибки возврата РО 1С.");
        checkedLink.Value!.RecordReturnError(atUtc, error.Trim());
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    public OperationResult ReleaseCancelledSource(Guid shippingOrderId,
        string userId, long expectedRevision, DateTimeOffset releasedAtUtc)
    {
        var checkedLink = ReturnLink(shippingOrderId,
            expectedRevision, releasedAtUtc);
        if (!checkedLink.IsSuccess) return checkedLink.Error!;
        if (!ValidUser(userId))
            return OperationError.Invalid("Исполнитель освобождения РО 1С не определён.");
        var link = checkedLink.Value!;
        if (link.ReturnRequiresReview || (link.StartConfirmedAtUtc is not null
                || link.ReturnPatchRequestedAtUtc is not null) && link.ReturnPostAcceptedAtUtc is null)
            return OperationError.Conflict("Проведение возвращённого РО 1С ещё не подтверждено.");
        link.ConfirmReturnPost(releasedAtUtc);
        link.ReleaseAfterCancellation(userId, releasedAtUtc);
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    private OperationResult<PickingAssemblySourceLink> ReturnLink(
        Guid shippingOrderId, long expectedRevision, DateTimeOffset atUtc)
    {
        if (Status != PickingAssemblyStatus.CancellationPending)
            return OperationError.Conflict("Сборка не ожидает возврата статусов 1С.");
        if (OperationalRevision != expectedRevision)
            return OperationError.Conflict("Сборка изменилась. Обновите возврат РО 1С.");
        var link = ActiveLink(shippingOrderId);
        if (link is null)
            return OperationError.NotFound("РО 1С не ожидает завершения отмены.");
        if (atUtc == default || atUtc < CreatedAtUtc
            || link.LastReturnAttemptAtUtc is DateTimeOffset previous
                && atUtc < previous)
            return OperationError.Invalid("Время возврата РО 1С недопустимо.");
        return link;
    }

    public OperationResult CompleteCancellation(DateTimeOffset completedAtUtc,
        bool hasActiveReplenishments)
    {
        if (Status != PickingAssemblyStatus.CancellationPending
            || ActiveSources.Count != 0 || hasActiveReplenishments)
            return OperationError.Conflict("Отмена ожидает завершения Подпиток и возврата статусов РО 1С.");
        if (completedAtUtc == default || completedAtUtc < CreatedAtUtc)
            return OperationError.Invalid("Время завершения отмены недопустимо.");
        Status = PickingAssemblyStatus.Cancelled;
        CancelledAtUtc = completedAtUtc;
        AdvanceOperationalRevision();
        return OperationResult.Success();
    }

    private PickingAssemblySourceLink? ActiveLink(Guid shippingOrderId) =>
        _sourceLinks.SingleOrDefault(x =>
            x.ShippingOrderId == shippingOrderId && x.DetachedAtUtc is null);

    private OperationResult<List<PickingAssemblyPlanLine>> CreatePlanLines(
        Guid shippingOrderId, IReadOnlyDictionary<Guid, decimal> planBySku)
    {
        var lines = new List<PickingAssemblyPlanLine>(planBySku.Count);
        foreach (var (skuId, quantity) in planBySku)
        {
            var line = PickingAssemblyPlanLine.Create(Id, shippingOrderId, skuId, quantity);
            if (!line.IsSuccess)
                return line.Error!;
            lines.Add(line.Value!);
        }
        return lines;
    }

    private static OperationResult ValidatePlan(IReadOnlyDictionary<Guid, decimal>? planBySku)
    {
        if (planBySku is null || planBySku.Any(x => x.Key == Guid.Empty
            || !WarehouseQuantity.IsNonNegative(x.Value)))
            return OperationError.Invalid("План содержит недопустимый SKU или количество.");
        return OperationResult.Success();
    }

    private static bool ValidUser(string? userId) =>
        !string.IsNullOrWhiteSpace(userId) && userId.Trim().Length <= 36;
}
