using System.Text.Json;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed class PreparePickingClosure(CommandExecutor executor, IPickingAssemblyStore assemblies,
    PickingSupplyCoordinator supply, TimeProvider clock)
{
    private const string CommandType = "picking.assembly.prepare-closure";

    internal Task<OperationResult<Guid>> ExecuteAsync(Guid requestId, Guid assemblyId, long expectedRevision,
        string userId, CancellationToken ct) =>
        executor.ExecuteAsync(CommandType, requestId, CommandExecutor.ComputeHash(assemblyId.ToString("N")),
            userId, async (session, token) =>
            {
                var work = await assemblies.LoadWorkAsync(session, assemblyId, null, includeSources: false, token);
                var assembly = work.Assembly;
                if (assembly is null || assembly.Status != PickingAssemblyStatus.InProgress
                    || assembly.OperationalRevision != expectedRevision)
                    return OperationError.Conflict("Сборка изменилась во время проверки. Повторите сверку.");

                var now = clock.GetUtcNow();
                var prepared = await ReconcileAsync(session, work, userId, now, token);
                if (!prepared.IsSuccess) return prepared.Error!;
                var audit = WarehouseAuditEvent.Create(CommandType, now, userId, null, null, null, null, null, null,
                    JsonSerializer.Serialize(new { Revision = assembly.OperationalRevision, assembly.RouteRevision }),
                    commandUserId: userId, commandType: CommandType, requestId: requestId,
                    pickingAssemblyId: assemblyId);
                return audit.IsSuccess ? new CommandExecutionResult(assemblyId, [audit.Value!]) : audit.Error!;
            }, ct);

    internal async Task<OperationResult> ReconcileAsync(ICommandExecutionContext session,
        PickingWorkState work, string userId, DateTimeOffset now, CancellationToken ct)
    {
        var assembly = work.Assembly!;
        var remainingSkus = assembly.PlanLines.Select(x => x.StockKeepingUnitId).Distinct()
            .Where(sku => PickingDemand.RemainingQuantity(work, sku) > 0).Order();
        foreach (var sku in remainingSkus)
        {
            var result = await supply.ReconcileAsync(session, assembly.WarehouseId, sku, userId, now, ct);
            if (!result.IsSuccess) return result;
        }
        return OperationResult.Success();
    }
}
