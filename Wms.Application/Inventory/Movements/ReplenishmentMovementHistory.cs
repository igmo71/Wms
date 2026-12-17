using Wms.Domain;

namespace Wms.Application.Inventory.Movements;

public sealed record ReplenishmentMovementCorrection(DateTimeOffset PostedAt, decimal Change, string? Reason);

public sealed record ReplenishmentMovementHistory(InventoryMovement Movement, Guid TaskId, Guid AssemblyId,
    string AssemblyNumber, string OperatorName, IReadOnlyList<ReplenishmentMovementCorrection> Corrections);
