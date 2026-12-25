using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class PickingAssemblyProcess(
    MobilePickingClient client) : MobileCommandProcess<MobilePickingAssemblyResponse>
{
    private (Guid AssemblyId, MobilePickingClosureCheckRequest Request)? _pendingClosureCheck;
    public MobilePickingStartResponse? LastStartResult { get; private set; }
    public MobilePickingCloseResponse? LastCloseResult { get; private set; }
    public MobilePickingSourceSelectionResponse? LastSelectionResult { get; private set; }

    public Task<MobilePickingAssemblyResponse> CreateAsync(Guid warehouseId, string barcode) =>
        Begin("Создать сборку", warehouseId, async id =>
            (await client.CreateAsync(warehouseId, barcode, id)).AssemblyId);

    public Task<MobilePickingAssemblyResponse> AttachAsync(
        Guid assemblyId, Guid warehouseId, string barcode) =>
        Begin("Добавить РО 1С", warehouseId, async id =>
            (await client.AttachAsync(assemblyId, warehouseId, barcode, id)).AssemblyId);

    public Task<MobilePickingAssemblyResponse> DetachAsync(
        Guid assemblyId, Guid sourceRefKey, Guid warehouseId) =>
        Begin("Открепить РО 1С", warehouseId, async id =>
            (await client.DetachAsync(assemblyId, sourceRefKey, warehouseId, id)).AssemblyId);

    public Task<MobilePickingAssemblyResponse> StartAsync(Guid assemblyId, Guid warehouseId) =>
        Begin("Начать Отбор", warehouseId, async id =>
        {
            LastStartResult = await client.StartAsync(assemblyId, warehouseId, id);
            return LastStartResult.PickingAssemblyId;
        });

    public Task<MobilePickingAssemblyResponse> TakeOverAsync(
        Guid assemblyId, Guid warehouseId, long revision) =>
        Begin("Принять сборку", warehouseId, async id =>
            (await client.TakeOverAsync(assemblyId, warehouseId, revision, id)).AssemblyId);

    public Task<MobilePickingAssemblyResponse> HoldPalletAsync(
        Guid assemblyId, Guid warehouseId, long revision,
        string locationCode, Guid skuId) =>
        Begin("Снять поддон", warehouseId, async id =>
        {
            await client.HoldPalletAsync(assemblyId,
                new(id, warehouseId, revision, locationCode, skuId));
            return assemblyId;
        });

    public Task<MobilePickingAssemblyResponse> ReturnPalletAsync(
        Guid assemblyId, Guid warehouseId, long revision,
        string locationCode) =>
        Begin("Вернуть поддон", warehouseId, async id =>
        {
            await client.ReturnPalletAsync(assemblyId,
                new(id, warehouseId, revision, locationCode));
            return assemblyId;
        });

    public Task<MobilePickingAssemblyResponse> SelectSourceAsync(Guid assemblyId, Guid warehouseId, long revision,
        string locationCode, Guid skuId, DateOnly? expirationDate, decimal? quantity) =>
        Begin("Закрепить количество", warehouseId, async id =>
        {
            LastSelectionResult = await client.SelectSourceAsync(assemblyId,
                new(id, warehouseId, revision, locationCode, skuId, expirationDate, quantity));
            return assemblyId;
        });

    public Task<MobilePickingAssemblyResponse> ConfirmPickAsync(
        Guid assemblyId, Guid warehouseId, long revision,
        string locationCode, Guid skuId, DateOnly? expirationDate,
        decimal quantity, Guid selectionId) =>
        Begin("Подтвердить Отбор", warehouseId, async id =>
        {
            await client.ConfirmPickAsync(assemblyId,
                new(id, warehouseId, revision, locationCode, skuId,
                    expirationDate, quantity, selectionId));
            return assemblyId;
        });

    public Task<MobilePickingAssemblyResponse> ReducePickAsync(
        Guid assemblyId, Guid warehouseId, Guid entryId, long revision,
        string locationCode, decimal quantity, string? explanation) =>
        Begin("Вернуть товар", warehouseId, async id =>
        {
            await client.ReducePickAsync(assemblyId, entryId,
                new(id, warehouseId, revision, locationCode, quantity,
                    PhysicalReturnConfirmed: true, Explanation: explanation));
            return assemblyId;
        });

    public Task<MobilePickingAssemblyResponse> ReportShortageAsync(
        Guid assemblyId, Guid warehouseId, long revision,
        string locationCode, Guid skuId, DateOnly? expirationDate,
        decimal expectedQuantity, decimal foundQuantity, Guid selectionId, string? comment) =>
        Begin("Сообщить о недостаче", warehouseId, async id =>
        {
            await client.ReportShortageAsync(assemblyId,
                new(id, warehouseId, revision, locationCode, skuId,
                    expirationDate, expectedQuantity, foundQuantity, selectionId,
                    Comment: comment));
            return assemblyId;
        });

    public async Task<MobilePickingClosureCheckResponse> CheckClosureAsync(Guid assemblyId, Guid warehouseId)
    {
        EnsureReady();
        var request = _pendingClosureCheck is { } pending && pending.AssemblyId == assemblyId
            && pending.Request.WarehouseId == warehouseId
            ? pending.Request : new MobilePickingClosureCheckRequest(Guid.NewGuid(), warehouseId);
        _pendingClosureCheck = (assemblyId, request);
        try
        {
            var result = await client.CheckClosureAsync(assemblyId, request);
            _pendingClosureCheck = null;
            return result;
        }
        catch (MobileApiException)
        {
            _pendingClosureCheck = null;
            throw;
        }
    }

    public Task<MobilePickingAssemblyResponse> CloseAsync(
        Guid assemblyId, Guid warehouseId, long revision, string? reviewedCoverageHash = null) =>
        Begin("Закрыть и отгрузить", warehouseId, async id =>
        {
            LastCloseResult = await client.CloseAsync(assemblyId,
                new(id, warehouseId, revision, reviewedCoverageHash));
            return LastCloseResult.AssemblyId;
        });

    private Task<MobilePickingAssemblyResponse> Begin(
        string label, Guid warehouseId, Func<Guid, Task<Guid>> execute)
    {
        EnsureReady();
        LastStartResult = null;
        LastCloseResult = null;
        LastSelectionResult = null;
        _pendingClosureCheck = null;
        return BeginCommandAsync(label, execute, id => client.GetAsync(id, warehouseId));
    }

    public MobilePickingSourceSelectionResponse? ActiveSelection =>
        !HasPendingAction && LastSelectionResult is { State: MobilePickingSourceSelectionState.Active } active
            ? active : null;

    internal void ClearSelection() => LastSelectionResult = null;

    internal Task RefreshEntryAsync(MobilePickingAssemblyResponse assembly, Func<Task> update) =>
        UpdateScreenAsync(update, () => client.GetAsync(assembly.Id, assembly.WarehouseId));
}
