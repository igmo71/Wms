using Wms.Domain;

namespace Wms.Application.Inventory.Movements;

public sealed record ReplenishmentMovementCorrection(DateTimeOffset PostedAt, decimal Change, string? Reason);

public sealed record ReplenishmentMovementAssembly(Guid Id, string Number, decimal AllocatedQuantity);

public sealed record ReplenishmentMovementLink(Guid MovementId, int? LineNumber);

public sealed record ReplenishmentMovementHistory(InventoryMovement Movement, Guid TaskId,
    decimal OrderedQuantity, string OperatorName, IReadOnlyList<ReplenishmentMovementAssembly> Assemblies,
    IReadOnlyList<ReplenishmentMovementCorrection> Corrections,
    IReadOnlyList<ReplenishmentMovementLink> OtherSteps);
