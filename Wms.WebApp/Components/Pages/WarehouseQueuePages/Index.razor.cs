using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.WarehouseQueues;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.WarehouseQueuePages;

public partial class Index : IAsyncDisposable
{
    private static readonly WarehouseQueueTab[] Tabs = Enum.GetValues<WarehouseQueueTab>();
    private readonly CancellationTokenSource _lifetime = new();

    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private GetWarehouseQueueOrders QueueOrders { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private ILogger<Index> Logger { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "kind")] public string? Kind { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] public string? Tab { get; set; }
    [SupplyParameterFromQuery(Name = "number")] public string? Number { get; set; }
    [SupplyParameterFromQuery(Name = "warehouse")] public Guid? WarehouseId { get; set; }

    private string? _userId;
    private WarehouseQueueOrderKind _kind;
    private string? _search;
    private string? _error;
    private WarehouseQueueBoard? _board;
    private bool _loading;
    private int _loadVersion;
    private Task? _refreshTask;

    protected override async Task OnInitializedAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        _userId = state.User.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    protected override Task OnParametersSetAsync()
    {
        _kind = WarehouseQueueView.ParseKind(Kind) ?? WarehouseQueueOrderKind.Receiving;
        _search = Number;
        _loading = true;
        return LoadBoardAsync(_lifetime.Token);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
            _refreshTask = RefreshPeriodicallyAsync(_lifetime.Token);
    }

    private WarehouseQueueTab ActiveTab => !_loading && _board is { } board ? board.Tab : WarehouseQueueView.ParseTab(Tab);

    private Guid? WarehouseFilter => !_loading && _board is { } board ? board.WarehouseFilter : WarehouseId;

    private static (int Count, string Weight) QueueTotals(IEnumerable<WarehouseQueueOrderSummary> orders)
    {
        var count = 0;
        double? knownWeightKg = null;
        var complete = true;
        foreach (var order in orders)
        {
            count++;
            if (order.KnownWeightKg is double kg)
                knownWeightKg = (knownWeightKg ?? 0) + kg;

            complete &= order.KnownWeightKg.HasValue && order.IsWeightComplete;
        }

        if (count == 0)
            return (0, WeightDisplay.Format(0));

        return (count, knownWeightKg is double total ? WeightDisplay.FormatTotal(total, complete) : "—");
    }

    private string KindUrl(WarehouseQueueOrderKind kind) =>
        WarehouseQueueView.BoardUrl(kind, ActiveTab, Number, WarehouseFilter);

    private void OpenScannedOrder(WarehouseQueueOrderReference order) => Navigation.NavigateTo(
        WarehouseQueueView.OrderUrl(order.Kind, order.RefKey, _kind, ActiveTab, Number, WarehouseFilter));

    private void SelectWarehouse(Guid? warehouseId) => Navigation.NavigateTo(
        WarehouseQueueView.BoardUrl(_kind, ActiveTab, Number, warehouseId));

    private void SearchByNumber(string? number)
    {
        _search = number;
        var filter = string.IsNullOrWhiteSpace(number) ? null : number.Trim();
        if (!string.Equals(filter, Number, StringComparison.Ordinal))
            Navigation.NavigateTo(WarehouseQueueView.BoardUrl(_kind, ActiveTab, filter, WarehouseFilter), replace: true);
    }

    private async Task LoadBoardAsync(CancellationToken ct)
    {
        var version = ++_loadVersion;
        try
        {
            var result = await QueueOrders.ListAsync(_userId, _kind, WarehouseQueueView.ParseTab(Tab), Number, WarehouseId, ct);
            if (ct.IsCancellationRequested || version != _loadVersion)
                return;

            _board = result.Value;
            _error = result.Error?.Message;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to load warehouse queue orders.");
            if (!ct.IsCancellationRequested && version == _loadVersion)
            {
                _board = null;
                _error = "Не удалось загрузить ордера.";
            }
        }
        finally
        {
            if (version == _loadVersion)
                _loading = false;
        }
    }

    private async Task RefreshPeriodicallyAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await InvokeAsync(async () =>
                {
                    if (ct.IsCancellationRequested || _loading)
                        return;

                    await LoadBoardAsync(ct);
                    if (!ct.IsCancellationRequested)
                        StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        if (_refreshTask is not null)
            await _refreshTask;
        _lifetime.Dispose();
    }
}
