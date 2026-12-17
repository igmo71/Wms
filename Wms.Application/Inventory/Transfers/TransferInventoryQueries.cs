using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Inventory.Transfers;

public sealed record TransferStockGroup(StockKeepingUnit Sku, DateOnly? ExpirationDate,
    decimal AccountingQuantity, decimal AvailableQuantity);

public sealed record TransferSource(StorageLocation Location, IReadOnlyList<TransferStockGroup> Groups)
{
    internal static bool IsPhysical(StorageLocation? location, Guid warehouseId) =>
        location is { IsFolder: false, DeletionMark: false, Warehouse.DeletionMark: false,
            Zone: { DeletionMark: false, Type: ZoneType.Storage or ZoneType.Reserve } }
        && location.WarehouseId == warehouseId && location.Zone.WarehouseId == warehouseId;

    public string Version => ComputeVersion(Location.WarehouseId, Location.Id, Groups);

    internal static string ComputeVersion(Guid warehouseId, Guid locationId, IReadOnlyList<TransferStockGroup> groups) =>
        CommandExecutor.ComputeHash(JsonSerializer.Serialize(new
        {
            warehouseId,
            locationId,
            Groups = groups.OrderBy(x => x.Sku.Id).ThenBy(x => x.ExpirationDate)
                .Select(x => new { x.Sku.Id, x.ExpirationDate, x.AccountingQuantity, x.AvailableQuantity })
        }));
}

public sealed record TransferInventoryDetails(InventoryTransfer Transfer, IReadOnlyList<InventoryMovement> Movements,
    string OperatorName);

public interface IInventoryTransferQueryStore
{
    Task<TransferSource?> ReadSourceAsync(Guid warehouseId, Guid locationId, CancellationToken ct);
    Task<InventoryTransfer?> FindAsync(Guid id, CancellationToken ct);
    Task<TransferInventoryDetails?> GetDetailsAsync(Guid id, CancellationToken ct);
}

public sealed class TransferInventoryQueries(IInventoryTransferQueryStore store, WarehousePermission permission)
{
    public async Task<OperationResult<TransferSource>> GetSourceAsync(Guid warehouseId, Guid locationId,
        string userId, CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var source = await store.ReadSourceAsync(warehouseId, locationId, ct);
        return source is null
            ? OperationError.Invalid("Выберите действующую ячейку Комплектации или Хранения на выбранном складе.")
            : source;
    }

    public async Task<OperationResult<InventoryTransfer>> GetConfirmedAsync(Guid id, string userId, CancellationToken ct)
    {
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var transfer = await store.FindAsync(id, ct);
        return transfer is null || transfer.CreatedBy != userId
            ? OperationError.NotFound("Перемещение не найдено.")
            : transfer;
    }

    public async Task<OperationResult<TransferInventoryDetails>> GetDetailsAsync(Guid id, string userId,
        CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorOrManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var details = await store.GetDetailsAsync(id, ct);
        return details is null ? OperationError.NotFound("Перемещение не найдено.") : details;
    }
}
