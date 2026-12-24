using Wms.Common;

namespace Wms.Domain;

public sealed class PickingSourceSelection
{
    private PickingSourceSelection() { }

    public Guid Id { get; private set; }
    public Guid PickingAssemblyId { get; private set; }
    public string UserId { get; private set; } = null!;
    public long OperationalRevision { get; private set; }
    public Guid StorageLocationId { get; private set; }
    public Guid StockKeepingUnitId { get; private set; }
    public DateOnly? ExpirationDate { get; private set; }
    public decimal SelectedQuantity { get; private set; }
    public decimal ExpectedPhysicalQuantity { get; private set; }
    public DateTimeOffset SelectedAtUtc { get; private set; }
    public DateTimeOffset? ConsumedAtUtc { get; private set; }

    public static OperationResult<PickingSourceSelection> Create(Guid pickingAssemblyId, string userId,
        long operationalRevision, Guid storageLocationId, Guid stockKeepingUnitId, DateOnly? expirationDate,
        decimal selectedQuantity, decimal expectedPhysicalQuantity, DateTimeOffset selectedAtUtc)
    {
        if (pickingAssemblyId == Guid.Empty || storageLocationId == Guid.Empty
            || stockKeepingUnitId == Guid.Empty || string.IsNullOrWhiteSpace(userId)
            || userId.Trim().Length > 36 || operationalRevision < 0 || selectedAtUtc == default
            || !WarehouseQuantity.IsPositive(selectedQuantity)
            || !WarehouseQuantity.IsNonNegative(expectedPhysicalQuantity)
            || selectedQuantity > expectedPhysicalQuantity)
            return OperationError.Invalid("Рабочий выбор источника Отбора недопустим.");

        return new PickingSourceSelection
        {
            Id = Guid.NewGuid(), PickingAssemblyId = pickingAssemblyId, UserId = userId.Trim(),
            OperationalRevision = operationalRevision, StorageLocationId = storageLocationId,
            StockKeepingUnitId = stockKeepingUnitId, ExpirationDate = expirationDate,
            SelectedQuantity = selectedQuantity, ExpectedPhysicalQuantity = expectedPhysicalQuantity,
            SelectedAtUtc = selectedAtUtc
        };
    }

    public OperationResult Consume(DateTimeOffset atUtc)
    {
        if (ConsumedAtUtc is not null)
            return OperationError.Conflict("Рабочий выбор уже использован.");
        if (atUtc < SelectedAtUtc)
            return OperationError.Invalid("Время завершения предшествует выбору источника.");
        ConsumedAtUtc = atUtc;
        return OperationResult.Success();
    }
}
