using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Inventory.Transfers;

public sealed class TransferInventoryListQuery : ListQuery
{
    public Guid? WarehouseId { get; set; }
    public InventoryTransferStatus? Status { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? OperatorSearch { get; set; }
    public bool ActiveOnly { get; set; }
}

public sealed record TransferInventoryDetails(InventoryTransfer Transfer, IReadOnlyList<InventoryMovement> Movements,
    IReadOnlyList<TransferStockGroup> TransitBalances, IReadOnlyDictionary<string, string> UserNames);

public sealed record TransferViewer(string UserId, bool CanReadOtherOperators);

public sealed record TransferStockGroup(StockKeepingUnit Sku, DateOnly? ExpirationDate,
    decimal AvailableQuantity, bool IsExactMatch);

public interface IInventoryTransferQueryStore
{
    Task<ListResult<InventoryTransfer>> ListAsync(TransferInventoryListQuery query, TransferViewer viewer,
        CancellationToken ct);

    Task<TransferInventoryDetails?> GetDetailsAsync(Guid transferId, TransferViewer viewer, CancellationToken ct);

    Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetPhysicalSourceGroupsAsync(Guid transferId,
        Guid locationId, TransferViewer viewer, Guid? skuId, string? search, int limit, CancellationToken ct);

    Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetTransitSourceGroupsAsync(Guid transferId,
        TransferViewer viewer, Guid? skuId, string? search, int limit, CancellationToken ct);
}

public sealed class TransferInventoryQueries(IInventoryTransferQueryStore store, WarehousePermission permission)
{
    public async Task<OperationResult<ListResult<InventoryTransfer>>> ListAsync(TransferInventoryListQuery query,
        string userId, CancellationToken ct = default, bool allowManager = false)
    {
        var access = await GetViewerAsync(userId, allowManager, ct);
        return access.IsSuccess ? await store.ListAsync(query, access.Value!, ct) : access.Error!;
    }

    public async Task<OperationResult<TransferInventoryDetails>> GetDetailsAsync(Guid transferId, string userId,
        CancellationToken ct = default, bool allowManager = false)
    {
        var access = await GetViewerAsync(userId, allowManager, ct);
        if (!access.IsSuccess)
            return access.Error!;

        var details = await store.GetDetailsAsync(transferId, access.Value!, ct);
        return details is null ? OperationError.NotFound("Перемещение не найдено.") : details;
    }

    public async Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetPhysicalSourceGroupsAsync(Guid transferId,
        Guid locationId, string userId, Guid? skuId = null, string? search = null, int limit = 50,
        CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(userId, ct);
        return access.IsSuccess
            ? await store.GetPhysicalSourceGroupsAsync(transferId, locationId, new TransferViewer(userId, false),
                skuId, search, limit, ct)
            : access.Error!;
    }

    public async Task<OperationResult<IReadOnlyList<TransferStockGroup>>> GetTransitSourceGroupsAsync(Guid transferId,
        string userId, Guid? skuId = null, string? search = null, int limit = 50, CancellationToken ct = default)
    {
        var access = await permission.RequireOperatorAsync(userId, ct);
        return access.IsSuccess
            ? await store.GetTransitSourceGroupsAsync(transferId, new TransferViewer(userId, false), skuId, search, limit, ct)
            : access.Error!;
    }

    private async Task<OperationResult<TransferViewer>> GetViewerAsync(string userId, bool allowManager, CancellationToken ct)
    {
        if (allowManager && (await permission.RequireManagerAsync(userId, ct)).IsSuccess)
            return new TransferViewer(userId, true);

        var access = await permission.RequireOperatorAsync(userId, ct);
        return access.IsSuccess ? new TransferViewer(userId, false) : access.Error!;
    }
}
