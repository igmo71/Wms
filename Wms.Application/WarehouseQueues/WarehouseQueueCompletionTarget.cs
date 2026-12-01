using System.Text.Json;
using Wms.Common;

namespace Wms.Application.WarehouseQueues;

public sealed record WarehouseQueueCompletionTarget(string PatchJson, WarehouseQueueCompletionPlan Plan)
{
    public static OperationResult<WarehouseQueueCompletionTarget> Read(string targetJson)
    {
        try
        {
            var target = JsonSerializer.Deserialize<WarehouseQueueCompletionTarget>(targetJson);
            if (target is { PatchJson.Length: > 0, Plan.Lines.Count: > 0 })
                return target;
        }
        catch (JsonException)
        {
        }
        return OperationError.Conflict("Сохранённый факт складского ордера нечитаем.");
    }
}
