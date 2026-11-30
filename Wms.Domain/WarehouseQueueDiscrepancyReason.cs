using Wms.Common;

namespace Wms.Domain;

public enum WarehouseQueueReasonApplicability { Receiving = 1, Shipping = 2, Both = 3 }

public sealed class WarehouseQueueDiscrepancyReason
{
    public const int MaximumNameLength = 200;

    private WarehouseQueueDiscrepancyReason() { }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public WarehouseQueueReasonApplicability Applicability { get; private set; }
    public bool DeletionMark { get; private set; }
    public long OperationalRevision { get; private set; }

    public bool IsAvailableFor(WarehouseQueueOrderKind kind) => !DeletionMark && (kind, Applicability) is
        (WarehouseQueueOrderKind.Receiving, WarehouseQueueReasonApplicability.Receiving or WarehouseQueueReasonApplicability.Both)
        or (WarehouseQueueOrderKind.Shipping, WarehouseQueueReasonApplicability.Shipping or WarehouseQueueReasonApplicability.Both);

    public static OperationResult<WarehouseQueueDiscrepancyReason> Create(
        string? name, WarehouseQueueReasonApplicability applicability)
    {
        var validation = Validate(name, applicability);
        if (!validation.IsSuccess)
            return validation.Error!;

        return new WarehouseQueueDiscrepancyReason
        {
            Id = Guid.NewGuid(),
            Name = validation.Value!,
            Applicability = applicability
        };
    }

    public OperationResult Change(string? name, WarehouseQueueReasonApplicability applicability)
    {
        if (DeletionMark)
            return OperationError.Conflict("Причина помечена удалённой.");
        var validation = Validate(name, applicability);
        if (!validation.IsSuccess)
            return validation.Error!;

        if (Name != validation.Value || Applicability != applicability)
        {
            Name = validation.Value!;
            Applicability = applicability;
            OperationalRevision++;
        }
        return OperationResult.Success();
    }

    public OperationResult MarkDeleted()
    {
        if (!DeletionMark)
        {
            DeletionMark = true;
            OperationalRevision++;
        }
        return OperationResult.Success();
    }

    private static OperationResult<string> Validate(string? name, WarehouseQueueReasonApplicability applicability)
    {
        var normalized = name?.Trim();
        if (string.IsNullOrEmpty(normalized) || normalized.Length > MaximumNameLength)
            return OperationError.Invalid($"Укажите название причины длиной до {MaximumNameLength} символов.");
        if (!Enum.IsDefined(applicability))
            return OperationError.Invalid("Укажите, для каких ордеров используется причина.");
        return normalized;
    }
}
