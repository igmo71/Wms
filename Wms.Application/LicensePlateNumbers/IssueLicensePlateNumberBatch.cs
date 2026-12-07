using System.Globalization;
using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Application.Commands;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.LicensePlateNumbers;

public sealed class IssueLicensePlateNumberBatch(CommandExecutor executor, TimeProvider clock)
{
    public const string CommandType = "lpn-label.issue-batch";
    public const string IssuedEventType = "lpn-label.batch-issued";

    public Task<OperationResult<Guid>> ExecuteAsync(
        int quantity, CommandContext context, CancellationToken ct = default)
    {
        var hash = CommandExecutor.ComputeHash(quantity.ToString(CultureInfo.InvariantCulture));
        return executor.ExecuteAsync(CommandType, context.RequestId, hash, context.UserId,
            (session, _) => Task.FromResult(StageBatch(session, quantity, context)), ct);
    }

    private OperationResult<CommandExecutionResult> StageBatch(
        ICommandExecutionContext session, int quantity, CommandContext context)
    {
        var now = clock.GetUtcNow();
        var issued = LicensePlateNumberBatch.Issue(quantity, context.UserId, now);
        if (!issued.IsSuccess)
            return issued.Error!;

        var batch = issued.Value!;
        var audit = WarehouseAuditEvent.Create(
            IssuedEventType, now, context.UserId,
            actionSource: null, receivingOrderId: null,
            licensePlateNumberId: batch.Labels.First().Id,
            stockKeepingUnitId: null, receivingSourceDocumentId: null,
            beforeValuesJson: null,
            afterValuesJson: JsonSerializer.Serialize(new { BatchId = batch.Id, Quantity = quantity }),
            commandUserId: context.UserId, commandType: CommandType, requestId: context.RequestId);
        if (!audit.IsSuccess)
            return audit.Error!;

        session.Stage(batch);
        return new CommandExecutionResult(batch.Id, [audit.Value!]);
    }
}
