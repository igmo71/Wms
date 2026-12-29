using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class PickingAssemblyProcess(
    MobilePickingClient client) : MobileCommandProcess<MobilePickingAssemblyResponse>
{
    private (Guid AssemblyId, MobilePickingClosureCheckRequest Request)? _pendingClosureCheck;
    public MobilePickingStartResponse? LastStartResult { get; private set; }
    public MobilePickingCloseResponse? LastCloseResult { get; private set; }
    private MobilePickingSourceSelectionResponse? _selection;
    public MobilePickingScannedSourceResponse? PalletPreview { get; private set; }
    public MobilePickingEntryResponse? NextEntry { get; private set; }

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
        MobilePickingScannedSourceResponse source) =>
        Begin("Снять поддон", warehouseId, async id =>
        {
            await client.HoldPalletAsync(assemblyId,
                new(id, warehouseId, revision, source.LocationCode, source.SkuId,
                    source.FromRouteTap, source.FromRouteTap ? source.ExpirationDate : null));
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

    public async Task<MobilePickingEntryResponse> ReadEntryAsync(MobilePickingAssemblyResponse assembly, Guid skuId)
    {
        EnsureReady();
        var entry = await LoadEntryAsync(assembly, skuId);
        if (_selection is null || _selection.Revision != entry.Revision || _selection.Source.SkuId != skuId)
            ClearSelection();
        return entry;
    }

    private async Task<MobilePickingEntryResponse> LoadEntryAsync(MobilePickingAssemblyResponse assembly, Guid? skuId)
    {
        var entry = await client.EntryAsync(assembly.Id, assembly.WarehouseId, skuId);
        if (entry.AssemblyId != assembly.Id || entry.WarehouseId != assembly.WarehouseId
            || entry.ResponsibleUserId != assembly.ResponsibleUserId
            || entry.Revision < assembly.Revision || entry.RouteRevision < assembly.RouteRevision
            || skuId is null && entry.Revision == assembly.Revision
            || entry.Sku?.SkuId != (skuId ?? entry.Next?.SkuId)
            || skuId is not null && entry.Next is not null
            || skuId is null && entry.Next is null && !entry.HasGaps && !entry.AllPicked
            || entry.Entries.Any(x => x is null || x.SkuId != entry.Sku?.SkuId)
            || entry.Locations.Any(x => x is null))
            throw new HttpRequestException("Сервер вернул несогласованную карточку Отбора.");
        return entry;
    }

    public async Task<MobilePickingAssemblyResponse> ChooseLocationAsync(MobilePickingAssemblyResponse assembly,
        MobilePickingEntryResponse entry, string code)
    {
        EnsureReady();
        ClearSelection();
        var skuId = entry.Sku!.SkuId;
        var location = entry.Locations.FirstOrDefault(x =>
            string.Equals(x.LocationCode, code, StringComparison.OrdinalIgnoreCase));
        if (location is { FromReserve: false })
            return await SelectSourceAsync(assembly, code, skuId);

        // A pallet or an address missing from the snapshot needs a fresh check before a possible hold.
        var source = await client.ScanSourceAsync(assembly.Id,
            new(assembly.WarehouseId, skuId, code));
        if (source.SkuId != skuId)
            throw new HttpRequestException("Сервер вернул источник для другого SKU.");
        return await UseSourceAsync(assembly, source);
    }

    public async Task<MobilePickingAssemblyResponse> ChooseRoutePalletAsync(MobilePickingAssemblyResponse assembly,
        MobilePickingRouteStepResponse step)
    {
        EnsureReady();
        ClearSelection();
        var source = await client.ScanSourceAsync(assembly.Id,
            new(assembly.WarehouseId, step.SkuId, step.LocationCode, ExpirationDate: step.ExpirationDate,
                DateGroupSelected: true, FromRouteTap: true));
        if (!source.FromRouteTap || !source.FromReserve)
            throw new MobileApiException(System.Net.HttpStatusCode.UnprocessableEntity, MobileProblemCodes.InvalidCommand,
                "Сервер не подтвердил ручной выбор. Сканируйте ячейку.");
        if (source.SkuId != step.SkuId || source.StorageLocationId != step.StorageLocationId
            || source.ExpirationDate != step.ExpirationDate)
            throw new HttpRequestException("Сервер вернул другую ячейку или группу срока.");
        return await UseSourceAsync(assembly, source);
    }

    private Task<MobilePickingAssemblyResponse> UseSourceAsync(MobilePickingAssemblyResponse assembly,
        MobilePickingScannedSourceResponse source)
    {
        if (!source.FromReserve || source.PalletHeld)
            return SelectSourceAsync(assembly, source.LocationCode, source.SkuId, source.ExpirationDate,
                dateGroupSelected: true, fromRouteTap: source.FromRouteTap);
        PalletPreview = source;
        return Task.FromResult(assembly);
    }

    public Task<MobilePickingAssemblyResponse> SelectSourceAsync(MobilePickingAssemblyResponse assembly,
        string locationCode, Guid skuId, DateOnly? expirationDate = null, bool dateGroupSelected = false,
        decimal? quantity = null, bool fromRouteTap = false) =>
        Begin("Закрепить количество", assembly.WarehouseId, async id =>
        {
            var selected = await client.SelectSourceAsync(assembly.Id,
                new(id, assembly.WarehouseId, assembly.Revision, locationCode, skuId, expirationDate,
                    quantity, DateGroupSelected: dateGroupSelected, FromRouteTap: fromRouteTap));
            if (selected.State != MobilePickingSourceSelectionState.Active || selected.Revision != assembly.Revision)
                throw new MobileApiException(System.Net.HttpStatusCode.Conflict, "picking-selection-changed",
                    "Рабочий выбор завершён или изменился. Сканируйте ячейку заново.");
            if (selected.SelectionId == Guid.Empty || selected.Source.SkuId != skuId
                || !string.Equals(selected.Source.LocationCode, locationCode, StringComparison.OrdinalIgnoreCase)
                || selected.Source.FromRouteTap != fromRouteTap
                || selected.SelectedQuantity <= 0 || selected.RouteRevision < assembly.RouteRevision
                || quantity is not null && selected.SelectedQuantity != quantity
                || dateGroupSelected && selected.Source.ExpirationDate != expirationDate)
                throw new HttpRequestException("Сервер вернул несогласованный выбор источника.");
            _selection = selected;
            return assembly.Id;
        }, _ => Task.FromResult(assembly with { RouteRevision = _selection!.RouteRevision }));

    public Task<MobilePickingAssemblyResponse> ConfirmPickAsync(MobilePickingAssemblyResponse assembly,
        decimal quantity, bool followRoute)
    {
        var choice = RequireSelection(assembly);
        var source = choice.Source;
        return Begin("Подтвердить Отбор", assembly.WarehouseId, async id =>
        {
            await client.ConfirmPickAsync(assembly.Id,
                new(id, assembly.WarehouseId, choice.Revision, source.LocationCode, source.SkuId,
                    source.ExpirationDate, quantity, choice.SelectionId));
            return assembly.Id;
        }, _ => AfterPickAsync(assembly, followRoute));
    }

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

    public Task<MobilePickingAssemblyResponse> ReportShortageAsync(MobilePickingAssemblyResponse assembly,
        decimal foundQuantity, bool followRoute)
    {
        var choice = RequireSelection(assembly);
        var source = choice.Source;
        return Begin("Сообщить о недостаче", assembly.WarehouseId, async id =>
        {
            await client.ReportShortageAsync(assembly.Id,
                new(id, assembly.WarehouseId, choice.Revision, source.LocationCode, source.SkuId,
                    source.ExpirationDate, source.ExpectedPhysicalQuantity, foundQuantity, choice.SelectionId));
            return assembly.Id;
        }, _ => AfterPickAsync(assembly, followRoute));
    }

    private MobilePickingSourceSelectionResponse RequireSelection(MobilePickingAssemblyResponse assembly)
    {
        EnsureReady();
        if (ActiveSelection is not { } choice || choice.Revision != assembly.Revision)
            throw new InvalidOperationException("Сканируйте ячейку заново.");
        return choice;
    }

    private async Task<MobilePickingAssemblyResponse> AfterPickAsync(MobilePickingAssemblyResponse assembly,
        bool followRoute)
    {
        if (!followRoute)
        {
            var updated = await client.GetAsync(assembly.Id, assembly.WarehouseId);
            if (updated.Id != assembly.Id || updated.WarehouseId != assembly.WarehouseId
                || updated.Revision <= assembly.Revision || updated.RouteRevision < assembly.RouteRevision)
                throw new HttpRequestException("После отбора получена устаревшая сборка.");
            return updated;
        }
        try
        {
            var entry = await LoadEntryAsync(assembly, null);
            NextEntry = entry;
            return assembly with { Revision = entry.Revision, RouteRevision = entry.RouteRevision };
        }
        catch (MobileApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            // A transfer or closure can make the route permanently unavailable after a successful pick.
            var current = await client.GetAsync(assembly.Id, assembly.WarehouseId);
            if (current.Status == MobilePickingAssemblyStatus.InProgress
                && current.ResponsibleUserId == assembly.ResponsibleUserId) throw;
            return current;
        }
    }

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
        string label, Guid warehouseId, Func<Guid, Task<Guid>> execute,
        Func<Guid, Task<MobilePickingAssemblyResponse>>? read = null)
    {
        EnsureReady();
        LastStartResult = null;
        LastCloseResult = null;
        ClearSelection();
        NextEntry = null;
        _pendingClosureCheck = null;
        return BeginCommandAsync(label, execute, read ?? (id => client.GetAsync(id, warehouseId)));
    }

    public MobilePickingSourceSelectionResponse? ActiveSelection =>
        !HasPendingAction && _selection is { State: MobilePickingSourceSelectionState.Active } active
            ? active : null;

    internal void ClearSelection()
    {
        _selection = null;
        PalletPreview = null;
    }

    internal Task RefreshEntryAsync(MobilePickingAssemblyResponse assembly, Func<Task> update) =>
        UpdateScreenAsync(update, () => client.GetAsync(assembly.Id, assembly.WarehouseId));
}
