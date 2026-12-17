using System.Diagnostics;
using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record StartPickingAssemblyRequest(Guid RequestId, Guid PickingAssemblyId, string UserId);

public sealed record PickingSourceStartResult(Guid ShippingOrderId, bool Confirmed, string? Error);

public sealed record StartPickingAssemblyResult(
    Guid PickingAssemblyId, PickingAssemblyStatus Status,
    IReadOnlyList<PickingSourceStartResult> Sources);

public sealed class StartPickingAssembly(
    CommandExecutor executor, ICommandExecutionStore commandStore,
    IPickingAssemblyStore store, IShippingExchangeStore exchangeStore,
    SynchronizeShippingSource synchronize, IShippingStoredSnapshotParser parser,
    IShippingSourceWriter writer, WarehousePermission permission,
    AllocatePickingStart allocate, TimeProvider clock)
{
    private const string ClaimType = "picking.assembly.start.claim";
    private const string SourceType = "picking.assembly.start.source";
    private const string PatchIntentType = "picking.assembly.start.patch-intent";
    private const string Unposted = "1С вернула непроведенный ордер. Обмен остановлен.";
    private const string UnknownPost = "Результат POST неизвестен. Руководителю нужно проверить проведение ордера в 1С.";
    private const string ReleaseType = "picking.assembly.start.release";
    private const string ResponseType = "picking.assembly.start";
    private const int MaxConcurrentSourceExchanges = 2;

    public async Task<OperationResult<StartPickingAssemblyResult>> ExecuteAsync(
        StartPickingAssemblyRequest request, CancellationToken ct = default)
    {
        using var summary = PickingTracing.Source.StartActivity("Start picking assembly");
        summary?.SetTag("AssemblyId", request?.PickingAssemblyId);
        summary?.SetTag("RequestId", request?.RequestId);
        try
        {
            var result = await ExecuteCoreAsync(request, summary, ct);
            if (result.IsSuccess)
            {
                var started = result.Value!;
                summary?.SetTag("Result", started.Status.ToString());
                summary?.SetTag("OrderCount", started.Sources.Count);
                summary?.SetTag("ConfirmedOrderCount", started.Sources.Count(x => x.Confirmed));
                summary?.SetStatus(ActivityStatusCode.Ok);
            }
            else
            {
                summary?.SetTag("Result", result.Error!.Type.ToString());
                summary?.SetStatus(ActivityStatusCode.Error);
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            summary?.SetTag("Result", "Cancelled");
            throw;
        }
        catch
        {
            summary?.SetTag("Result", "Failed");
            summary?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }

    private async Task<OperationResult<StartPickingAssemblyResult>> ExecuteCoreAsync(
        StartPickingAssemblyRequest? request, Activity? summary, CancellationToken ct)
    {
        if (request is null || request.RequestId == Guid.Empty
            || request.PickingAssemblyId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.UserId) || request.UserId.Length > 36)
            return OperationError.Invalid("Укажите сборку, идентификатор запроса и исполнителя.");
        var access = await permission.RequireOperatorAsync(request.UserId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        var hash = CommandExecutor.ComputeHash(request.PickingAssemblyId.ToString("N"));
        var completed = await commandStore.FindReceiptAsync(
            request.UserId, ResponseType, request.RequestId, ct);
        if (completed is not null)
            return completed.RequestHash == hash
                ? await ReadResultAsync(request.PickingAssemblyId, ct)
                : OperationError.Conflict("Этот идентификатор запроса уже использован с другими данными.");

        var assembly = await store.ReadStartStateAsync(request.PickingAssemblyId, ct);
        if (assembly is null)
            return OperationError.NotFound("Сборка WMS не найдена.");
        if (assembly.ResponsibleUserId != request.UserId.Trim())
            return OperationError.Conflict("Сначала примите сборку на себя.");
        summary?.SetTag("OrderCount", assembly.ActiveSources.Count);
        if (assembly.Status == PickingAssemblyStatus.InProgress || assembly.IsReadyForAllocation)
            return await RespondAsync(request, hash, summary, ct);
        if (assembly.Status is not (PickingAssemblyStatus.Draft or PickingAssemblyStatus.Preparing))
            return OperationError.Conflict("Начало Отбора для этой сборки недоступно.");

        if (assembly.Status == PickingAssemblyStatus.Draft)
        {
            using var phase = new StartPhase(summary, "Check draft picking sources", "DraftCheckMs");
            foreach (var link in assembly.ActiveSources)
            {
                var refreshed = await synchronize.ExecuteAsync(link.ShippingOrderId, ct);
                if (!refreshed.IsSuccess)
                    return refreshed.Error!;
            }
            assembly = await store.ReadStartPlanAsync(request.PickingAssemblyId, ct)
                ?? throw new InvalidOperationException("Сборка исчезла во время сверки.");
            foreach (var link in assembly.ActiveSources)
            {
                var source = await store.ReadSourceAsync(link.ShippingOrderId, ct);
                if (source is null)
                    return OperationError.NotFound("РО 1С не найден после сверки.");
                var eligible = PickingSourceEligibility.Plan(source, assembly.WarehouseId);
                if (!eligible.IsSuccess)
                    return eligible.Error!;
                var matching = ValidateSource(assembly, link.ShippingOrderId, source);
                if (!matching.IsSuccess)
                    return matching.Error!;
            }
        }

        var leaseId = Guid.NewGuid();
        var claimed = await ClaimAsync(request, leaseId, hash, summary, ct);
        if (!claimed.IsSuccess)
            return claimed.Error!;

        using (new StartPhase(summary, "Exchange picking sources", "ExchangeMs"))
        {
            try
            {
                var current = await store.ReadStartStateAsync(request.PickingAssemblyId, ct)
                    ?? throw new InvalidOperationException("Сборка исчезла после фиксации начала.");
                using var progressWrites = new SemaphoreSlim(1);
                foreach (var batch in current.ActiveSources.Where(x => x.StartConfirmedAtUtc is null)
                    .Chunk(MaxConcurrentSourceExchanges))
                {
                    await Task.WhenAll(batch.Select(link =>
                        StartAndRecordSourceAsync(request, leaseId, current, link, progressWrites, ct)));
                }
            }
            finally
            {
                await ReleaseAsync(request, leaseId, CancellationToken.None);
            }
        }

        return await RespondAsync(request, hash, summary, ct);
    }

    private async Task<OperationResult<Guid>> ClaimAsync(StartPickingAssemblyRequest request,
        Guid leaseId, string hash, Activity? summary, CancellationToken ct)
    {
        using var phase = new StartPhase(summary, "Claim picking start", "ClaimMs");
        var claimRequestId = Guid.NewGuid();
        return await executor.ExecuteAsync(ClaimType, claimRequestId, hash,
            request.UserId, async (session, operationCt) =>
            {
                var current = await store.LoadStartStateAsync(session,
                    request.PickingAssemblyId, operationCt);
                if (current is null)
                    return OperationError.NotFound("Сборка WMS не найдена.");
                if (current.ResponsibleUserId != request.UserId.Trim())
                    return OperationError.Conflict("Сначала примите сборку на себя.");
                if (current.Status == PickingAssemblyStatus.Draft)
                {
                    if (current.ActiveSources.Count == 0)
                        return OperationError.Conflict("В сборке нет документов 1С.");
                    var frozen = current.FreezeForStart(request.UserId, clock.GetUtcNow());
                    if (!frozen.IsSuccess)
                        return frozen.Error!;
                }
                var now = clock.GetUtcNow();
                var claim = current.ClaimStart(leaseId, now, now.AddMinutes(10));
                if (!claim.IsSuccess)
                    return claim.Error!;
                return Effect("picking.assembly.start-claimed", current.Id,
                    request.UserId, ClaimType, claimRequestId, now,
                    new { request.RequestId, LeaseId = leaseId });
            }, ct, commitTracing: PickingTracing.Source);
    }

    private async Task<OperationResult<StartPickingAssemblyResult>> RespondAsync(
        StartPickingAssemblyRequest request, string hash, Activity? summary, CancellationToken ct)
    {
        var assembly = await store.ReadStartStateAsync(request.PickingAssemblyId, ct);
        if (assembly is null)
            return OperationError.NotFound("Сборка WMS не найдена.");
        if (assembly.IsReadyForAllocation)
        {
            using var phase = new StartPhase(summary, "Allocate picking start", "AllocationMs");
            var allocation = await allocate.ExecuteAsync(request, assembly.WarehouseId, ct);
            if (!allocation.IsSuccess)
                return allocation.Error!;
        }
        var response = await executor.ExecuteAsync(ResponseType, request.RequestId, hash,
            request.UserId, (session, operationCt) => Task.FromResult(
                Effect("picking.assembly.start-response", request.PickingAssemblyId,
                    request.UserId, ResponseType, request.RequestId,
                    clock.GetUtcNow(), new { request.PickingAssemblyId })), ct);
        if (!response.IsSuccess)
            return response.Error!;
        return await ReadResultAsync(request.PickingAssemblyId, ct);
    }

    private async Task StartAndRecordSourceAsync(StartPickingAssemblyRequest request,
        Guid leaseId, PickingAssembly assembly, PickingAssemblySourceLink link,
        SemaphoreSlim progressWrites, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Start picking for shipping order");
        activity?.SetTag("RefKey", link.ShippingOrderId);
        var error = await StartSourceAsync(request, leaseId, assembly, link, progressWrites, ct);
        await RecordSourceAsync(request, leaseId, link.ShippingOrderId, error, progressWrites, ct);
        activity?.SetTag("Confirmed", error is null);
    }

    private async Task<string?> StartSourceAsync(StartPickingAssemblyRequest request,
        Guid leaseId, PickingAssembly assembly, PickingAssemblySourceLink link,
        SemaphoreSlim progressWrites, CancellationToken ct)
    {
        var sourceId = link.ShippingOrderId;
        OperationResult<IAsyncDisposable> acquired;
        using (var activity = PickingTracing.Source.StartActivity("Acquire shipping exchange lock"))
        {
            acquired = await exchangeStore.AcquireAsync(sourceId, ct);
            activity?.SetTag("Acquired", acquired.IsSuccess);
        }
        if (!acquired.IsSuccess)
            return acquired.Error!.Message;
        await using var exchangeLease = acquired.Value!;

        var fresh = await synchronize.ReadAndSaveAsync(sourceId, ct);
        if (!fresh.IsSuccess)
            return fresh.Error!.Message;
        var source = fresh.Value!;
        var (error, _) = ValidateExchangeSource(assembly, link, source);
        if (error is not null)
            return error;
        if (link.StartRequiresReview || link.StartPostRequestedAtUtc is not null
                && link.StartPostAcceptedAtUtc is null)
            return UnknownPost;
        if (link.StartPostAcceptedAtUtc is not null)
            return source.Status == ShippingOrderStatus.ReadyForPicking
                ? null : "РО 1С изменил статус после проведения. Требуется разбор руководителем.";

        if (source.Status == ShippingOrderStatus.Prepared)
        {
            if (link.StartPatchConfirmedAtUtc is not null)
                return "РО 1С изменил статус после PATCH. Требуется разбор руководителем.";
            await RecordExchangeProgressAsync(request, leaseId, sourceId, null, progressWrites, ct);
            var patched = await writer.SetReadyForPickingAsync(sourceId, ct);
            if (!patched.IsSuccess)
                return patched.Error!.Message;
            source = patched.Value!;
            (string? Error, bool ContentDiffers) validation;
            using (PickingTracing.Source.StartActivity("Check picking PATCH response"))
                validation = ValidateExchangeSource(assembly, link, source);
            if (source.Status == ShippingOrderStatus.ReadyForPicking && validation.ContentDiffers)
            {
                using var activity = PickingTracing.Source.StartActivity("Recheck picking source after PATCH");
                activity?.SetTag("RefKey", sourceId);
                var verified = await synchronize.ReadAndSaveAsync(sourceId, ct);
                if (!verified.IsSuccess)
                {
                    activity?.SetTag("Result", verified.Error!.Type.ToString());
                    return verified.Error!.Message;
                }
                source = verified.Value!;
                validation = ValidateExchangeSource(assembly, link, source);
                activity?.SetTag("SourceStatus", source.Status.ToString());
                activity?.SetTag("Result", validation.Error is null
                    && source.Status == ShippingOrderStatus.ReadyForPicking ? "Verified" : "Rejected");
            }
            if (validation.Error is not null)
                return validation.Error;
            if (source.Status != ShippingOrderStatus.ReadyForPicking)
                return "1С не подтвердила статус КОтбору после PATCH.";
        }
        else if (link.StartPatchRequestedAtUtc is null)
        {
            return "Статус РО 1С переключён вне WMS; требуется разбор перед началом Отбора.";
        }

        if (link.StartPatchConfirmedAtUtc is null)
            await RecordExchangeProgressAsync(request, leaseId, sourceId,
                PickingSourceStartMilestone.PatchConfirmed, progressWrites, ct);
        await RecordExchangeProgressAsync(request, leaseId, sourceId,
            PickingSourceStartMilestone.PostRequested, progressWrites, ct);
        var posted = await writer.PostAsync(sourceId, ct);
        if (!posted.IsSuccess)
        {
            if (posted.IsOutcomeUnknown)
                return UnknownPost;
            await RecordExchangeProgressAsync(request, leaseId, sourceId,
                PickingSourceStartMilestone.PostRejected, progressWrites, ct);
            return posted.Error!.Message;
        }
        await RecordExchangeProgressAsync(request, leaseId, sourceId,
            PickingSourceStartMilestone.PostAccepted, progressWrites, ct);

        var saved = await synchronize.SaveReadAsync(source, ct);
        return saved.Error?.Message;
    }

    private (string? Error, bool ContentDiffers) ValidateExchangeSource(PickingAssembly assembly,
        PickingAssemblySourceLink link, ShippingSourceSnapshot source)
    {
        if (source.Posted == false)
            return (Unposted, false);
        if (source.Posted is null || source.DeletionMark is null)
            return ("1С не вернула признак проведения или удаления расходного ордера.", false);
        if (source.DeletionMark == true || source.WarehouseId != assembly.WarehouseId)
            return ("Склад документа 1С изменён или документ помечен на удаление.", false);
        if (source.Status is not (ShippingOrderStatus.Prepared or ShippingOrderStatus.ReadyForPicking))
            return ("Документ 1С не находится в статусе Подготовлен или КОтбору.", false);
        var same = parser.UnchangedApartFromStatusAndPosting(link.ShippingOrderId,
            link.PlanSourceSnapshotJson, source);
        if (!same.IsSuccess)
            return (same.Error!.Message, false);
        return same.Value == true ? (null, false)
            : ("Реквизиты или строки документа 1С изменились после фиксации плана сборки.", true);
    }

    private async Task RecordExchangeProgressAsync(StartPickingAssemblyRequest request,
        Guid leaseId, Guid sourceId, PickingSourceStartMilestone? milestone,
        SemaphoreSlim progressWrites, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Record picking exchange milestone");
        activity?.SetTag("Milestone", milestone?.ToString() ?? "PatchRequested");
        activity?.SetTag("RefKey", sourceId);
        var intentId = Guid.NewGuid();
        var commandType = milestone is null ? PatchIntentType : "picking.assembly.start.exchange";
        await WriteStartProgressAsync(progressWrites, () => executor.ExecuteAsync(commandType, intentId,
            CommandExecutor.ComputeHash($"{request.PickingAssemblyId:N}:{sourceId:N}:{leaseId:N}:{milestone}"),
            request.UserId, async (session, operationCt) =>
            {
                var assembly = await store.LoadStartStateAsync(session,
                    request.PickingAssemblyId, operationCt);
                if (assembly is null)
                    return OperationError.NotFound("Сборка WMS не найдена.");
                var now = clock.GetUtcNow();
                var marked = milestone is { } step
                    ? assembly.RecordStartMilestone(leaseId, sourceId, step, now)
                    : assembly.RecordStartPatchIntent(leaseId, sourceId, now);
                if (!marked.IsSuccess)
                    return marked.Error!;
                return Effect(milestone is null ? "picking.assembly.start-patch-requested"
                        : "picking.assembly.source-start-exchange", assembly.Id,
                    request.UserId, commandType, intentId, now,
                    new { ShippingOrderId = sourceId, Milestone = milestone?.ToString() });
            }, ct, commitTracing: PickingTracing.Source), ct);
    }

    private static OperationResult ValidateSource(PickingAssembly assembly,
        Guid sourceId, ShippingOrder? source)
    {
        if (source is null || source.LastSourceCheckError is not null)
            return OperationError.Conflict("Документ 1С не прошёл успешную сверку.");
        if (source.DeletionMark || source.WarehouseId != assembly.WarehouseId)
            return OperationError.Conflict("Склад документа 1С изменён или документ помечен на удаление.");
        if (source.Status is not (ShippingOrderStatus.Prepared or ShippingOrderStatus.ReadyForPicking))
            return OperationError.Conflict("Документ 1С не находится в статусе Подготовлен или КОтбору.");
        if (!source.Posted)
            return OperationError.Conflict(Unposted);

        var planned = assembly.PlanLines.Where(x => x.ShippingOrderId == sourceId)
            .ToDictionary(x => x.StockKeepingUnitId, x => x.Quantity);
        var current = source.Items.GroupBy(x => x.StockKeepingUnitId)
            .ToDictionary(x => x.Key, x => x.Sum(line => line.PlanQuantity));
        if (planned.Count != current.Count
            || planned.Any(x => !current.TryGetValue(x.Key, out var quantity)
                || quantity != x.Value))
            return OperationError.Conflict("Строки документа 1С изменились после фиксации плана сборки.");
        return OperationResult.Success();
    }

    private async Task RecordSourceAsync(StartPickingAssemblyRequest request,
        Guid leaseId, Guid sourceId, string? error, SemaphoreSlim progressWrites, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Record picking source result");
        activity?.SetTag("RefKey", sourceId);
        activity?.SetTag("Confirmed", error is null);
        var progressId = Guid.NewGuid();
        await WriteStartProgressAsync(progressWrites, () => executor.ExecuteAsync(SourceType, progressId,
            CommandExecutor.ComputeHash($"{request.PickingAssemblyId:N}:{sourceId:N}:{leaseId:N}"),
            request.UserId, async (session, operationCt) =>
            {
                var assembly = await store.LoadStartStateAsync(session,
                    request.PickingAssemblyId, operationCt);
                if (assembly is null)
                    return OperationError.NotFound("Сборка WMS не найдена.");
                var now = clock.GetUtcNow();
                var recorded = assembly.RecordSourceStartResult(leaseId, sourceId, now,
                    error is { Length: > 2000 } ? error[..2000] : error);
                if (!recorded.IsSuccess)
                    return recorded.Error!;
                return Effect("picking.assembly.source-start-result", assembly.Id,
                    request.UserId, SourceType, progressId, now,
                    new { ShippingOrderId = sourceId,
                        Error = error is { Length: > 2000 } ? error[..2000] : error });
            }, ct, commitTracing: PickingTracing.Source), ct);
    }

    private static async Task WriteStartProgressAsync(SemaphoreSlim progressWrites,
        Func<Task<OperationResult<Guid>>> write, CancellationToken ct)
    {
        // Every source update also changes the assembly revision and lease.
        await progressWrites.WaitAsync(ct);
        try
        {
            var result = await write();
            if (!result.IsSuccess)
                throw new InvalidOperationException(result.Error!.Message);
        }
        finally
        {
            progressWrites.Release();
        }
    }

    private async Task ReleaseAsync(StartPickingAssemblyRequest request,
        Guid leaseId, CancellationToken ct)
    {
        using var activity = PickingTracing.Source.StartActivity("Release picking start claim");
        var releaseId = Guid.NewGuid();
        var result = await executor.ExecuteAsync(ReleaseType, releaseId,
            CommandExecutor.ComputeHash($"{request.PickingAssemblyId:N}:{leaseId:N}"),
            request.UserId, async (session, operationCt) =>
            {
                var assembly = await store.LoadStartStateAsync(session,
                    request.PickingAssemblyId, operationCt);
                if (assembly is null)
                    return OperationError.NotFound("Сборка WMS не найдена.");
                var now = clock.GetUtcNow();
                var released = assembly.ReleaseStart(leaseId);
                if (!released.IsSuccess)
                    return released.Error!;
                return Effect("picking.assembly.start-lease-released", assembly.Id,
                    request.UserId, ReleaseType, releaseId, now,
                    new { Status = assembly.Status.ToString() });
            }, ct, commitTracing: PickingTracing.Source);
        if (!result.IsSuccess)
            throw new InvalidOperationException(result.Error!.Message);
    }

    private async Task<OperationResult<StartPickingAssemblyResult>> ReadResultAsync(
        Guid assemblyId, CancellationToken ct)
    {
        var assembly = await store.ReadStartStateAsync(assemblyId, ct);
        if (assembly is null)
            return OperationError.NotFound("Сборка WMS не найдена.");
        return new StartPickingAssemblyResult(assemblyId, assembly.Status,
            assembly.ActiveSources.Select(x => new PickingSourceStartResult(
                x.ShippingOrderId, x.StartConfirmedAtUtc is not null, x.LastStartError))
                .ToArray());
    }

    private static OperationResult<CommandExecutionResult> Effect(
        string eventType, Guid assemblyId, string userId, string commandType,
        Guid commandId, DateTimeOffset now, object data)
    {
        var audit = WarehouseAuditEvent.Create(eventType, now, userId, null,
            null, null, null, null, null, JsonSerializer.Serialize(data),
            commandUserId: userId, commandType: commandType,
            requestId: commandId, pickingAssemblyId: assemblyId);
        return audit.IsSuccess
            ? new CommandExecutionResult(assemblyId, [audit.Value!])
            : audit.Error!;
    }

    private sealed class StartPhase(Activity? summary, string name, string durationTag) : IDisposable
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly Activity? _activity = PickingTracing.Source.StartActivity(name);

        public void Dispose()
        {
            _activity?.Dispose();
            summary?.SetTag(durationTag, Stopwatch.GetElapsedTime(_started).TotalMilliseconds);
        }
    }
}
