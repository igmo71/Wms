using System.Text.Json;
using Wms.Common;

namespace Wms.Domain;

public enum WarehouseQueueOrderKind { Receiving = 0, Shipping = 1 }

public enum WarehouseQueueTransitionAction { Start = 1, Complete = 2 }

public enum WarehouseQueueTransitionStage
{
    IntentSaved = 1,
    PatchRequested = 2,
    PatchConfirmed = 3,
    PostRequested = 4,
    PostAccepted = 5,
    Confirmed = 6,
    NeedsReview = 7
}

public sealed record WarehouseQueueTransitionIntent(
    WarehouseQueueOrderKind Kind, Guid RefKey, Guid WarehouseId, WarehouseQueueTransitionAction Action,
    string SessionUserId, string OperatorUserId, Guid RequestId, string RequestHash,
    string ReviewedSourceJson, string TargetJson, int CycleNumber = 1);

public sealed class WarehouseQueueTransition
{
    public const int MaximumErrorLength = 2000;
    public const string SourceReturnedEventType = "warehouse-queue.source-returned";

    private WarehouseQueueTransition() { }

    public Guid Id { get; private set; }
    public WarehouseQueueOrderKind Kind { get; private set; }
    public Guid RefKey { get; private set; }
    public Guid WarehouseId { get; private set; }
    public int CycleNumber { get; private set; }
    public WarehouseQueueTransitionAction Action { get; private set; }
    public string SessionUserId { get; private set; } = null!;
    public string OperatorUserId { get; private set; } = null!;
    public Guid RequestId { get; private set; }
    public string RequestHash { get; private set; } = null!;
    public string ReviewedSourceJson { get; private set; } = null!;
    public string TargetJson { get; private set; } = null!;
    public WarehouseQueueTransitionStage Stage { get; private set; }
    public long OperationalRevision { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public DateTimeOffset? PatchRequestedAtUtc { get; private set; }
    public DateTimeOffset? PatchConfirmedAtUtc { get; private set; }
    public DateTimeOffset? PostRequestedAtUtc { get; private set; }
    public DateTimeOffset? PostAcceptedAtUtc { get; private set; }
    public int? PostStatusCode { get; private set; }
    public DateTimeOffset? ConfirmedAtUtc { get; private set; }
    public string? ConfirmedSourceJson { get; private set; }
    public string? LastError { get; private set; }

    public bool CanRecheckPatch => CanRecheckRequestedPatch(Stage,
        PatchRequestedAtUtc, PatchConfirmedAtUtc, PostRequestedAtUtc);

    public static bool CanRecheckRequestedPatch(WarehouseQueueTransitionStage stage,
        DateTimeOffset? patchRequestedAtUtc, DateTimeOffset? patchConfirmedAtUtc, DateTimeOffset? postRequestedAtUtc) =>
        stage == WarehouseQueueTransitionStage.NeedsReview
        && patchRequestedAtUtc.HasValue && patchConfirmedAtUtc is null && postRequestedAtUtc is null;

    public static OperationResult<WarehouseQueueTransition> Create(WarehouseQueueTransitionIntent intent, DateTimeOffset atUtc)
    {
        if (!Enum.IsDefined(intent.Kind) || !Enum.IsDefined(intent.Action) || intent.RefKey == Guid.Empty
            || intent.WarehouseId == Guid.Empty || intent.RequestId == Guid.Empty || atUtc == default || intent.CycleNumber < 1
            || string.IsNullOrWhiteSpace(intent.SessionUserId) || intent.SessionUserId.Length > 36
            || string.IsNullOrWhiteSpace(intent.OperatorUserId) || intent.OperatorUserId.Length > 36
            || string.IsNullOrWhiteSpace(intent.RequestHash) || intent.RequestHash.Length != 64
            || !IsJsonObject(intent.ReviewedSourceJson) || !IsJsonObject(intent.TargetJson))
            return OperationError.Invalid("Укажите ордер, склад, исполнителя и проверенный план перехода.");

        return new WarehouseQueueTransition
        {
            Id = Guid.NewGuid(),
            Kind = intent.Kind,
            RefKey = intent.RefKey,
            WarehouseId = intent.WarehouseId,
            CycleNumber = intent.CycleNumber,
            Action = intent.Action,
            SessionUserId = intent.SessionUserId.Trim(),
            OperatorUserId = intent.OperatorUserId.Trim(),
            RequestId = intent.RequestId,
            RequestHash = intent.RequestHash,
            ReviewedSourceJson = intent.ReviewedSourceJson,
            TargetJson = intent.TargetJson,
            Stage = WarehouseQueueTransitionStage.IntentSaved,
            CreatedAtUtc = atUtc,
            UpdatedAtUtc = atUtc
        };
    }

    public OperationResult RequestPatch(DateTimeOffset atUtc)
    {
        var result = Advance(WarehouseQueueTransitionStage.IntentSaved, WarehouseQueueTransitionStage.PatchRequested, atUtc);
        if (result.IsSuccess)
            PatchRequestedAtUtc = atUtc;
        return result;
    }

    public OperationResult ConfirmPatch(DateTimeOffset atUtc)
    {
        var expected = CanRecheckPatch ? WarehouseQueueTransitionStage.NeedsReview : WarehouseQueueTransitionStage.PatchRequested;
        var result = Advance(expected, WarehouseQueueTransitionStage.PatchConfirmed, atUtc);
        if (result.IsSuccess)
            PatchConfirmedAtUtc = atUtc;
        return result;
    }

    public OperationResult RequestPost(DateTimeOffset atUtc)
    {
        var result = Advance(WarehouseQueueTransitionStage.PatchConfirmed, WarehouseQueueTransitionStage.PostRequested, atUtc);
        if (result.IsSuccess)
            PostRequestedAtUtc = atUtc;
        return result;
    }

    public OperationResult AcceptPost(int statusCode, DateTimeOffset atUtc)
    {
        if (statusCode is < 200 or >= 300)
            return OperationError.Invalid("Для подтверждения POST нужен успешный HTTP-ответ 1С.");

        var result = Advance(WarehouseQueueTransitionStage.PostRequested, WarehouseQueueTransitionStage.PostAccepted, atUtc);
        if (result.IsSuccess)
        {
            PostStatusCode = statusCode;
            PostAcceptedAtUtc = atUtc;
        }
        return result;
    }

    public OperationResult RejectPost(string error, DateTimeOffset atUtc)
    {
        if (Stage != WarehouseQueueTransitionStage.PostRequested)
            return OperationError.Conflict("Отказ POST относится к другой стадии перехода.");

        var result = RecordFailure(error, atUtc);
        if (result.IsSuccess)
        {
            PostRequestedAtUtc = null;
            Stage = WarehouseQueueTransitionStage.PatchConfirmed;
        }
        return result;
    }

    public OperationResult Confirm(string confirmedSourceJson, DateTimeOffset atUtc)
    {
        if (!IsJsonObject(confirmedSourceJson))
            return OperationError.Invalid("Укажите проверенный итоговый документ 1С.");

        var result = Advance(WarehouseQueueTransitionStage.PostAccepted, WarehouseQueueTransitionStage.Confirmed, atUtc);
        if (result.IsSuccess)
        {
            ConfirmedSourceJson = confirmedSourceJson;
            ConfirmedAtUtc = atUtc;
        }
        return result;
    }

    public OperationResult RecordFailure(string error, DateTimeOffset atUtc, bool needsReview = false)
    {
        if (Stage == WarehouseQueueTransitionStage.Confirmed)
            return OperationError.Conflict("Переход уже подтверждён.");
        if (string.IsNullOrWhiteSpace(error) || atUtc < UpdatedAtUtc)
            return OperationError.Invalid("Укажите время и причину ошибки обмена.");

        var message = error.Trim();
        LastError = message.Length <= MaximumErrorLength ? message : message[..MaximumErrorLength];
        if (needsReview)
            Stage = WarehouseQueueTransitionStage.NeedsReview;
        UpdatedAtUtc = atUtc;
        OperationalRevision++;
        return OperationResult.Success();
    }

    private OperationResult Advance(WarehouseQueueTransitionStage expected, WarehouseQueueTransitionStage next, DateTimeOffset atUtc)
    {
        if (Stage != expected)
            return OperationError.Conflict("Этап перехода изменился. Проверьте сохранённую попытку.");
        if (atUtc < UpdatedAtUtc)
            return OperationError.Invalid("Время перехода предшествует последнему этапу обмена.");

        Stage = next;
        UpdatedAtUtc = atUtc;
        LastError = null;
        OperationalRevision++;
        return OperationResult.Success();
    }

    private static bool IsJsonObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
