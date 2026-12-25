using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Data;
using Wms.WebApp.Components.Pages.WarehouseQueuePages;

namespace Wms.WebApp.Components.Pages.ReceivingOrderPages;

public partial class Sources
{
    [SupplyParameterFromQuery(Name = "document")] public Guid? DocumentRefKey { get; set; }

    [Inject] private WarehouseQueries Warehouses { get; set; } = null!;
    [Inject] private GetReceivingSources ReceivingSources { get; set; } = null!;
    [Inject] private CreateReceivingOrder CreateOrder { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private IReadOnlyList<ReceivingSourceView> _sources = [];
    private readonly HashSet<Guid> _selected = [];
    private HashSet<Guid> _addressed = [];

    private bool CanSelect(ReceivingSourceView source) =>
        source.LinkedOrderId is null && source.WarehouseId is Guid id && _addressed.Contains(id);
    private Guid? _activeSourceRefKey;
    private Guid? _appliedDocumentRefKey;
    private (Guid RequestId, Guid[] SourceRefKeys)? _pendingCreate;
    private string? _sourceFilter;
    private string? _senderFilter;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private Guid? _warehouseId;
    private string? _queueFilter;
    private string? _statusFilter;
    private int _page;
    private string? _error;
    private bool _canManage;
    private bool _busy;

    private IEnumerable<ReceivingSourceView> FilteredSources
    {
        get
        {
            IEnumerable<ReceivingSourceView> matches = _sources;
            var sourceFilter = _sourceFilter?.Trim();
            if (!string.IsNullOrEmpty(sourceFilter))
                matches = matches.Where(x =>
                    x.Number?.Contains(sourceFilter, StringComparison.OrdinalIgnoreCase) == true
                    || x.RefKey.ToString().Contains(sourceFilter, StringComparison.OrdinalIgnoreCase));

            var senderFilter = _senderFilter?.Trim();
            if (!string.IsNullOrEmpty(senderFilter))
                matches = matches.Where(x => (x.SenderName ?? x.Sender)?.Contains(
                    senderFilter, StringComparison.CurrentCultureIgnoreCase) == true);

            if (_dateFrom is not null || _dateTo is not null)
                matches = matches.Where(x =>
                    DateTime.TryParse(x.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    && (_dateFrom is null || date.Date >= _dateFrom.Value.Date)
                    && (_dateTo is null || date.Date <= _dateTo.Value.Date));

            if (_warehouseId is Guid warehouseId)
                matches = matches.Where(x => (x.WarehouseId ?? Guid.Empty) == warehouseId);

            if (!string.IsNullOrEmpty(_queueFilter))
                matches = matches.Where(x => WarehouseQueueView.QueueLabel(x.QueueType) == _queueFilter);

            if (!string.IsNullOrEmpty(_statusFilter))
                matches = matches.Where(x => WarehouseQueueView.StatusLabel(x.Status) == _statusFilter);

            var requestedRefKey = DocumentRefKey;
            var prioritizeRequested = requestedRefKey is Guid
                && _activeSourceRefKey == requestedRefKey;
            return matches.OrderByDescending(x => prioritizeRequested && x.RefKey == requestedRefKey)
                .ThenBy(x => string.IsNullOrWhiteSpace(x.Number))
                .ThenBy(x => x.Number, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.RefKey);
        }
    }

    private IEnumerable<(Guid Id, string Name)> WarehouseOptions => _sources
        .Select(x => (Id: x.WarehouseId ?? Guid.Empty,
            Name: x.WarehouseName ?? x.WarehouseId?.ToString() ?? "Склад не указан"))
        .DistinctBy(warehouse => warehouse.Id)
        .OrderBy(warehouse => warehouse.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(warehouse => warehouse.Id);

    private IEnumerable<string> QueueOptions => _sources.Select(x => WarehouseQueueView.QueueLabel(x.QueueType))
        .Distinct().OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase);

    private IEnumerable<string> StatusOptions => _sources.Select(x => WarehouseQueueView.StatusLabel(x.Status))
        .Distinct().OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase);

    private void ResetPage() => _page = 0;

    private void ResetFilters()
    {
        _sourceFilter = null;
        _senderFilter = null;
        _dateFrom = null;
        _dateTo = null;
        _warehouseId = null;
        _queueFilter = null;
        _statusFilter = null;
        ResetPage();
    }

    private IEnumerable<ReceivingSourceView> SelectedSources =>
        _sources.Where(x => CanSelect(x) && _selected.Contains(x.RefKey));

    private Guid? SelectedWarehouseId
    {
        get
        {
            var warehouses = SelectedSources.Select(x => x.WarehouseId).Distinct().ToArray();
            return warehouses.Length == 1 ? warehouses[0] : null;
        }
    }

    private ReceivingSourceView? ActiveSource => _activeSourceRefKey is Guid refKey
        ? _sources.FirstOrDefault(x => x.RefKey == refKey) : null;

    private bool CanCreate => _canManage && (_pendingCreate is not null ||
        (_selected.Count > 0 && SelectedSources.Count() == _selected.Count
            && SelectedSources.All(x => x.WarehouseId is not null && x.VersionId is not null)
            && SelectedSources.Select(x => x.WarehouseId).Distinct().Count() == 1));

    private sealed record SourcePlanRow(Guid SkuId, decimal? Quantity);

    private IReadOnlyList<SourcePlanRow> SelectedPlan
    {
        get
        {
            var sources = SelectedSources.ToArray();
            var skuIds = sources.SelectMany(x => x.PlanBySku.Keys).Distinct().ToArray();
            return skuIds.Select(skuId =>
            {
                decimal? total = 0;
                foreach (var source in sources)
                {
                    if (!source.PlanBySku.TryGetValue(skuId, out var part))
                        continue;
                    if (part is null || total is null)
                    {
                        total = null;
                        continue;
                    }
                    try { total = checked(total.Value + part.Value); }
                    catch (OverflowException) { total = null; }
                }
                return new SourcePlanRow(skuId, total);
            }).OrderBy(x => SkuName(x.SkuId), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.SkuId).ToArray();
        }
    }

    private string SkuName(Guid skuId) =>
        SelectedSources.SelectMany(x => x.SkuNames)
            .FirstOrDefault(x => x.Key == skuId).Value ?? skuId.ToString();

    private string? SkuCode(Guid skuId) =>
        SelectedSources.Select(x => x.SkuCodes.GetValueOrDefault(skuId)).FirstOrDefault(code => code is not null);

    private static string SourceSkuName(ReceivingSourceView source, ReceivingSourceLineView line) =>
        line.StockKeepingUnitId is Guid skuId
            ? source.SkuNames.GetValueOrDefault(skuId) ?? skuId.ToString()
            : line.SourceSkuRefKey?.ToString() ?? "Не определена";

    private static IReadOnlyList<ReceivingSourceLineView> SortedSourceLines(ReceivingSourceView source) =>
        source.Lines.OrderBy(line => SourceSkuName(source, line), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(line => line.LineNumber).ToArray();

    private string SourceRowStyle(ReceivingSourceView source, int _) =>
        _selected.Contains(source.RefKey) || _activeSourceRefKey == source.RefKey
            ? "background-color: var(--mud-palette-background-gray);" : "";

    private void OnSourceRowClick(TableRowClickEventArgs<ReceivingSourceView> args)
    {
        if (args.Item is null)
            return;
        _activeSourceRefKey = args.Item.RefKey;
        _selected.Clear();
        _pendingCreate = null;
    }

    private static string SourceDate(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture)
            : value ?? "—";

    protected override Task OnInitializedAsync() => ReloadAsync();

    protected override void OnParametersSet()
    {
        if (DocumentRefKey == _appliedDocumentRefKey)
            return;
        _appliedDocumentRefKey = DocumentRefKey;
        _activeSourceRefKey = DocumentRefKey;
        _selected.Clear();
        _pendingCreate = null;
        ResetFilters();
        if (DocumentRefKey is Guid refKey)
        {
            var number = _sources.FirstOrDefault(x => x.RefKey == refKey)?.Number;
            _sourceFilter = string.IsNullOrWhiteSpace(number) ? refKey.ToString() : number;
        }
    }

    private async Task ReloadAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var user = (await Authentication.GetAuthenticationStateAsync()).User;
            _canManage = user.IsInRole(ApplicationRoles.Manager);
            _addressed = (await Warehouses.ListAddressedAsync(new ListQuery { Take = int.MaxValue }))
                .Items.Select(x => x.Id).ToHashSet();
            _sources = await ReceivingSources.ListAllAsync();
            ResetPage();
            _selected.IntersectWith(_sources.Where(CanSelect)
                .Select(x => x.RefKey));
            if (_activeSourceRefKey is Guid refKey && _sources.All(x => x.RefKey != refKey))
                _activeSourceRefKey = null;
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally { _busy = false; }
    }

    private void ToggleSource(Guid refKey, bool selected)
    {
        if (!_canManage || !_sources.Any(x => x.RefKey == refKey && CanSelect(x)))
            return;
        _pendingCreate = null;
        _activeSourceRefKey = null;
        if (selected)
            _selected.Add(refKey);
        else
            _selected.Remove(refKey);
    }

    private async Task CreateAsync()
    {
        if (_busy || !CanCreate)
            return;
        _busy = true;
        _error = null;
        try
        {
            var user = (await Authentication.GetAuthenticationStateAsync()).User;
            if (!user.IsInRole(ApplicationRoles.Manager))
            {
                _canManage = false;
                _error = "Создать ордер в Web может только менеджер.";
                return;
            }
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (userId is null)
            {
                _error = "Не удалось определить пользователя.";
                return;
            }
            _pendingCreate ??= (Guid.NewGuid(), _selected.ToArray());
            var pending = _pendingCreate.Value;
            var result = await CreateOrder.ExecuteAsync(new CreateReceivingOrderRequest(
                pending.RequestId, pending.SourceRefKeys, userId));
            if (result.IsSuccess)
            {
                _pendingCreate = null;
                Navigation.NavigateTo($"receiving-orders/{result.Value}");
            }
            else
            {
                _pendingCreate = null;
                _error = result.Error!.Message;
            }
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally { _busy = false; }
    }
}
