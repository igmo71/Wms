using System.Text.Json;
using System.Text.Json.Serialization;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.WarehouseQueues;

public sealed record WarehouseQueueExchangeDocument(Guid RefKey, Guid? WarehouseId, string? Status,
    bool? Posted, bool? DeletionMark, string DocumentJson);

public sealed record WarehouseQueuePostResponse(int? StatusCode, OperationError? Error);

public interface IWarehouseQueueOrderSource
{
    Task<OperationResult<WarehouseQueueExchangeDocument>> ReadAsync(WarehouseQueueOrderKind kind, Guid refKey,
        CancellationToken ct);
    Task<OperationResult<WarehouseQueueExchangeDocument>> PatchAsync(WarehouseQueueOrderKind kind, Guid refKey,
        string patchJson, CancellationToken ct);
    Task<WarehouseQueuePostResponse> PostAsync(WarehouseQueueOrderKind kind, Guid refKey, CancellationToken ct);
    OperationResult<bool> ContentMatches(WarehouseQueueOrderKind kind, string reviewedJson, string currentJson);
    OperationResult<string> BuildCompletionTarget(WarehouseQueueOrderKind kind, Guid refKey,
        string reviewedJson, WarehouseQueueCompletionPlan plan);
    OperationResult<bool> CompletionTargetMatches(WarehouseQueueOrderKind kind, string reviewedJson,
        string targetJson, string currentJson);
}

public sealed record WarehouseQueueExchangeRequest(WarehouseQueueOrderKind Kind, Guid RefKey, Guid WarehouseId,
    string SessionUserId, string OperatorUserId, Guid RequestId, string ReviewedSourceJson,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WarehouseQueueCompletionPlan? Completion = null);

public sealed record WarehouseQueueExchangeResult(Guid TransitionId, WarehouseQueueTransitionStage Stage,
    string? Error, bool ConfirmedNow);

// The calling workplace authorizes the session and badge and validates the operator's decision.
public sealed class WarehouseQueueOrderExchange(IWarehouseQueueTransitionStore store, IWarehouseQueueOrderSource source,
    ConfirmWarehouseQueueTransition confirm, TimeProvider clock)
{
    private const string UnknownPost = "Результат POST неизвестен. Проведение должен проверить руководитель.";
    private const string ChangedOrder = "Ордер 1С изменился после сверки. Откройте его заново.";

    public async Task<OperationResult<WarehouseQueueExchangeResult>> ExecuteAsync(
        WarehouseQueueExchangeRequest request, CancellationToken ct = default)
    {
        if (request is null || !Enum.IsDefined(request.Kind) || string.IsNullOrWhiteSpace(request.ReviewedSourceJson))
            return OperationError.Invalid("Укажите вид складского ордера.");
        var completing = request.Completion is not null;
        var initialStatus = WarehouseQueueStatus.ForTab(request.Kind,
            completing ? WarehouseQueueTab.Working : WarehouseQueueTab.Initial);
        var targetStatus = WarehouseQueueStatus.ForTab(request.Kind,
            completing ? WarehouseQueueTab.Completed : WarehouseQueueTab.Working);
        var action = completing ? WarehouseQueueTransitionAction.Complete : WarehouseQueueTransitionAction.Start;
        var targetJson = $$"""{"Статус":"{{targetStatus}}"}""";
        if (request.Completion is { } completion)
        {
            if (completion.SourceVersion != CommandExecutor.ComputeHash(request.ReviewedSourceJson))
                return OperationError.Conflict(ChangedOrder);
            var target = source.BuildCompletionTarget(request.Kind, request.RefKey, request.ReviewedSourceJson, completion);
            if (!target.IsSuccess)
                return target.Error!;
            targetJson = JsonSerializer.Serialize(new WarehouseQueueCompletionTarget(target.Value!, completion));
        }
        var intent = new WarehouseQueueTransitionIntent(request.Kind, request.RefKey, request.WarehouseId,
            action, request.SessionUserId, request.OperatorUserId, request.RequestId,
            CommandExecutor.ComputeHash(JsonSerializer.Serialize(request)), request.ReviewedSourceJson, targetJson);
        var created = WarehouseQueueTransition.Create(intent, clock.GetUtcNow());
        if (!created.IsSuccess)
            return created.Error!;

        var acquired = await store.AcquireAsync(request.RefKey, ct);
        if (!acquired.IsSuccess)
            return acquired.Error!;
        await using var lease = acquired.Value!;

        var saved = await store.ReadAsync(request.Kind, request.RefKey, intent.Action, ct);
        var attempt = saved ?? created.Value!;
        if (attempt.WarehouseId != request.WarehouseId)
            return OperationError.Conflict("Попытка перехода относится к другому складу.");
        var replay = saved is not null && saved.RequestId == intent.RequestId
            && saved.SessionUserId == created.Value!.SessionUserId;
        if (replay && attempt.RequestHash != intent.RequestHash)
            return OperationError.Conflict("Этот идентификатор запроса уже использован с другими данными.");
        if (attempt.Stage is WarehouseQueueTransitionStage.Confirmed or WarehouseQueueTransitionStage.NeedsReview
            || replay && attempt.LastError is not null)
            return View(attempt);
        if (saved is not null && completing && attempt.TargetJson != targetJson)
            return OperationError.Conflict("Завершение ордера уже начато с другим фактом.");
        var patchJson = attempt.TargetJson;
        if (completing)
        {
            var target = WarehouseQueueCompletionTarget.Read(attempt.TargetJson);
            if (!target.IsSuccess)
                return target.Error!;
            patchJson = target.Value!.PatchJson;
        }
        if (await store.HasActiveAddressLinkAsync(attempt.Kind, attempt.RefKey, ct))
            return OperationError.Conflict("Ордер уже связан с адресным процессом WMS.");

        var read = await source.ReadAsync(attempt.Kind, attempt.RefKey, ct);
        if (!read.IsSuccess)
            return saved is null ? read.Error! : await FailAsync(attempt, read.Error!, ct);
        var current = read.Value!;
        var validation = ValidateDocument(attempt, current, patchJson,
            attempt.Stage != WarehouseQueueTransitionStage.IntentSaved && current.Status == targetStatus);
        if (validation.Error is { } error)
            return saved is null ? error : await FailAsync(attempt, error, ct, validation.NeedsReview);
        if (attempt.Stage == WarehouseQueueTransitionStage.PostRequested)
            return await FailAsync(attempt, OperationError.Conflict(UnknownPost), ct, needsReview: true);

        if (attempt.Stage == WarehouseQueueTransitionStage.IntentSaved && current.Status != initialStatus)
            return saved is null ? OperationError.Conflict(ChangedOrder)
                : await FailAsync(attempt, OperationError.Conflict(ChangedOrder), ct, needsReview: true);
        if (saved is null)
        {
            var accepted = await store.SaveIntentAsync(attempt, ct);
            if (!accepted.IsSuccess)
                return accepted.Error!;
            attempt = accepted.Value!;
        }

        if (attempt.Stage == WarehouseQueueTransitionStage.IntentSaved)
        {
            var requested = await ProgressAsync(attempt, (item, at) => item.RequestPatch(at), ct);
            if (!requested.IsSuccess)
                return requested.Error!;
            attempt = requested.Value!;
        }
        if (attempt.Stage == WarehouseQueueTransitionStage.PatchRequested)
        {
            if (current.Status == initialStatus)
            {
                var patched = await source.PatchAsync(attempt.Kind, attempt.RefKey, patchJson, ct);
                if (!patched.IsSuccess)
                    return await FailAsync(attempt, patched.Error!, ct);
                current = patched.Value!;
                validation = ValidateDocument(attempt, current, patchJson, matchesTarget: true);
                if (validation.Error is { } patchError)
                    return await FailAsync(attempt, patchError, ct, validation.NeedsReview);
            }
            if (current.Status != targetStatus)
                return await FailAsync(attempt, OperationError.Conflict("1С не подтвердила целевой статус ордера."),
                    ct, needsReview: true);
            var confirmedPatch = await ProgressAsync(attempt, (item, at) => item.ConfirmPatch(at), ct);
            if (!confirmedPatch.IsSuccess)
                return confirmedPatch.Error!;
            attempt = confirmedPatch.Value!;
        }

        if (current.Status != targetStatus)
            return await FailAsync(attempt, OperationError.Conflict(ChangedOrder), ct, needsReview: true);
        if (attempt.Stage == WarehouseQueueTransitionStage.PatchConfirmed)
        {
            var requested = await ProgressAsync(attempt, (item, at) => item.RequestPost(at), ct);
            if (!requested.IsSuccess)
                return requested.Error!;
            attempt = requested.Value!;
            var post = await source.PostAsync(attempt.Kind, attempt.RefKey, ct);
            if (post.StatusCode is not int code)
                return await FailAsync(attempt, OperationError.Conflict(UnknownPost), ct, needsReview: true);
            if (code is < 200 or >= 300)
            {
                var message = post.Error?.Message ?? $"1С отклонила POST. HTTP {code}.";
                var rejected = await ProgressAsync(attempt, (item, at) => item.RejectPost(message, at), ct);
                return rejected.IsSuccess ? View(rejected.Value!) : rejected.Error!;
            }
            var acceptedPost = await ProgressAsync(attempt, (item, at) => item.AcceptPost(code, at), ct);
            if (!acceptedPost.IsSuccess)
                return acceptedPost.Error!;
            attempt = acceptedPost.Value!;
        }

        var confirmed = await confirm.ExecuteAsync(attempt, current.DocumentJson, ct);
        return confirmed.IsSuccess
            ? new WarehouseQueueExchangeResult(attempt.Id, WarehouseQueueTransitionStage.Confirmed, null, true)
            : confirmed.Error!;
    }

    private (OperationError? Error, bool NeedsReview) ValidateDocument(WarehouseQueueTransition attempt,
        WarehouseQueueExchangeDocument document, string patchJson, bool matchesTarget)
    {
        if (document.RefKey != attempt.RefKey || document.WarehouseId != attempt.WarehouseId || document.DeletionMark != false)
            return (OperationError.Conflict("Ордер 1С недоступен на складе сессии или помечен на удаление."), true);
        if (document.Posted != true)
            return (OperationError.Conflict(document.Posted == false
                ? "1С вернула непроведенный ордер. Обмен остановлен."
                : "1С не вернула признак проведения ордера."), false);
        var verifiesFact = matchesTarget && attempt.Action == WarehouseQueueTransitionAction.Complete;
        var same = verifiesFact
            ? source.CompletionTargetMatches(attempt.Kind, attempt.ReviewedSourceJson, patchJson, document.DocumentJson)
            : source.ContentMatches(attempt.Kind, attempt.ReviewedSourceJson, document.DocumentJson);
        if (!same.IsSuccess)
            return (same.Error, false);
        return same.Value == true ? (null, false) : (OperationError.Conflict(verifiesFact
            ? "1С не подтвердила ожидаемые реквизиты и товарные строки ордера." : ChangedOrder), true);
    }

    private async Task<OperationResult<WarehouseQueueExchangeResult>> FailAsync(WarehouseQueueTransition attempt,
        OperationError error, CancellationToken ct, bool needsReview = false)
    {
        var failed = await ProgressAsync(attempt, (item, at) => item.RecordFailure(error.Message, at, needsReview), ct);
        return failed.IsSuccess ? View(failed.Value!) : failed.Error!;
    }

    private Task<OperationResult<WarehouseQueueTransition>> ProgressAsync(WarehouseQueueTransition attempt,
        Func<WarehouseQueueTransition, DateTimeOffset, OperationResult> update, CancellationToken ct) =>
        store.SaveProgressAsync(attempt.Id, attempt.OperationalRevision, item => update(item, clock.GetUtcNow()), ct);

    private static WarehouseQueueExchangeResult View(WarehouseQueueTransition attempt) =>
        new(attempt.Id, attempt.Stage, attempt.LastError, false);
}
