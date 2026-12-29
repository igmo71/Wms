using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class PickingRoutePage : ContentPage
{
    private readonly MobilePickingClient _client;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly MobileWarehouseSelection _selection;
    private readonly IServiceProvider _services;
    private PickingAssemblyProcess _process;
    private MobilePickingAssemblyResponse? _assembly;
    private MobilePickingReplenishmentsResponse? _replenishmentList;
    private bool _busy;
    private bool _visible;
    private bool _useSuppliedAssembly;
    private bool _returningFromSkuInfo;
    private long _scanGeneration;

    public PickingRoutePage(MobilePickingClient client,
        IOperationalBarcodeScanner scanner,
        MobileWarehouseSelection selection,
        PickingAssemblyProcess process,
        IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _scanner = scanner;
        _selection = selection;
        _process = process;
        _services = services;
        CameraScannerView.Configure(scanner);
        SectionBar.SectionSelected += OnSectionSelected;
    }

    public IReadOnlyList<PickingRouteRow> Rows { get; private set; } = [];
    private bool CanWork => _assembly is { Status: MobilePickingAssemblyStatus.InProgress } assembly
        && assembly.ResponsibleUserId == _selection.CurrentUserId;
    private bool CanViewShortages => CanWork || _assembly?.Status == MobilePickingAssemblyStatus.Closed;

    public void Show(MobilePickingAssemblyResponse assembly, PickingAssemblyProcess process, bool useSuppliedAssembly)
    {
        _process = process;
        _useSuppliedAssembly = useSuppliedAssembly;
        ApplyAssembly(assembly);
        SectionBar.Update(PickingSection.Route, !_process.HasPendingAction, CanWork, CanViewShortages);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        if (_returningFromSkuInfo)
            _returningFromSkuInfo = false;
        else
        {
            var suppliedAssembly = _useSuppliedAssembly ? _assembly : null;
            _useSuppliedAssembly = false;
            await RefreshAsync(suppliedAssembly);
        }
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        RouteRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync(MobilePickingAssemblyResponse? updatedAssembly = null)
    {
        if (_busy || _assembly is null) return;
        using var measurement = MobilePerformanceDiagnostics.Load("Маршрут");
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            var assembly = updatedAssembly ?? await _client.GetAsync(_assembly.Id, _assembly.WarehouseId);
            ApplyAssembly(assembly);
            var route = await LoadRouteAsync(assembly);
            if (route is null)
            {
                ClearRoute();
                if (_assembly is { Status: MobilePickingAssemblyStatus.InProgress })
                {
                    EmptyLabel.Text = "Сборка назначена другому оператору.";
                    EmptyLabel.IsVisible = true;
                }
                return;
            }
            _replenishmentList = route.Replenishments;
            ApplyAssembly(await _client.MatchWorkAsync(assembly, route.Replenishments.Work));
            SectionBar.SetShortageCount(PickingStockSummary.CountShortages(_replenishmentList));
            ApplyRoute(route);
        }
        catch (MobileApiException exception)
        {
            ClearRoute();
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ClearRoute();
            ErrorLabel.Text = "Не удалось обновить маршрут.";
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private void ApplyRoute(MobilePickingRouteResponse route)
    {
        var work = route.Replenishments.Work;
        var skus = work.Skus.ToDictionary(x => x.SkuId);
        var reservedBySku = route.Steps.GroupBy(x => x.SkuId)
            .ToDictionary(x => x.Key, x => x.Sum(step => step.Quantity));
        var uncoveredBySku = route.Gaps.GroupBy(x => x.SkuId)
            .ToDictionary(x => x.Key, x => x.Sum(gap => gap.Quantity));
        var countedSkus = work.Entries.Select(entry => entry.SkuId).ToHashSet();
        var shownSkus = new HashSet<Guid>();
        var rows = route.Steps.Select((step, index) =>
            CreateRow(step.SkuId, step, index == 0, shownSkus.Add(step.SkuId))).ToList();
        foreach (var sku in work.Skus.Where(x => uncoveredBySku.ContainsKey(x.SkuId) && !shownSkus.Contains(x.SkuId)))
            rows.Add(CreateRow(sku.SkuId, null, false, true));

        Rows = rows;
        RouteCards.ItemsSource = Rows;
        RouteProgress.SetPickingProgress(route.FullyPickedSkuCount, route.TotalSkuCount);
        RouteHint.IsVisible = route.Steps.Count > 0;
        EmptyLabel.Text = work.Skus.All(x => x.ConfirmedQuantity >= x.PlannedQuantity)
            ? "Отбор по маршруту завершён." : "Шагов маршрута нет.";
        EmptyLabel.IsVisible = Rows.Count == 0;

        PickingRouteRow CreateRow(Guid skuId, MobilePickingRouteStepResponse? step, bool isCurrent, bool showSummary)
        {
            var sku = skus.GetValueOrDefault(skuId);
            var plan = sku?.PlannedQuantity.ToString("0.###", CultureInfo.CurrentCulture) ?? "—";
            var fact = sku?.ConfirmedQuantity.ToString("0.###", CultureInfo.CurrentCulture) ?? "—";
            var factMatches = sku is not null && countedSkus.Contains(skuId)
                && sku.ConfirmedQuantity == sku.PlannedQuantity;
            var remaining = sku is null ? 0 : sku.PlannedQuantity - sku.ConfirmedQuantity;
            var locationName = step?.LocationName;
            var expiry = step?.ExpirationDate is DateOnly date ? $"до {date:dd.MM.yyyy}" : string.Empty;
            var pallet = step?.DirectPalletPick == true;
            var detail = pallet ? string.Join(" · ", new[] { expiry, "снять весь поддон" }.Where(x => x.Length > 0)) : expiry;
            return new(skuId, step, isCurrent, sku?.Name ?? sku?.Code ?? skuId.ToString(),
                PickingQuantityText.Format($"План {plan}", sku?.Unit), $"Резерв {reservedBySku.GetValueOrDefault(skuId):0.###}",
                factMatches ? $"Факт ✓ {fact}" : $"Факт {fact}",
                detail)
            {
                FactMatches = factMatches,
                SkuCode = sku?.Code,
                Unit = sku?.Unit,
                FactDescription = factMatches ? $"Факт {fact}, совпадает с планом" : $"Факт {fact}",
                Address = string.IsNullOrWhiteSpace(locationName) ? step?.LocationCode : locationName,
                HasExpiredStock = step?.CellAvailability?.HasExpiredStock == true,
                StockSummary = new(showSummary ? _replenishmentList?.ShortageBySku.GetValueOrDefault(skuId)
                    ?? uncoveredBySku.GetValueOrDefault(skuId) : 0,
                    _replenishmentList?.StockBySku.GetValueOrDefault(skuId)?.FreeStorageQuantity),
                Replenishment = showSummary ? PickingReplenishmentAction.ForSku(_replenishmentList, skuId, remaining)
                    : PickingReplenishmentAction.Hidden
            };
        }
    }

    private async Task<MobilePickingRouteResponse?> LoadRouteAsync(MobilePickingAssemblyResponse assembly)
    {
        if (!CanWork)
            return null;
        try
        {
            return await _client.RouteAsync(assembly.Id, assembly.WarehouseId);
        }
        catch (MobileApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // The assembly can close or change hands between the two reads.
            ApplyAssembly(await _client.GetAsync(assembly.Id, assembly.WarehouseId));
            if (CanWork)
                throw;
            return null;
        }
    }

    private void ClearRoute()
    {
        Rows = [];
        _replenishmentList = null;
        SectionBar.SetShortageCount(null);
        RouteCards.ItemsSource = null;
        RouteProgress.SetPickingProgress(0, 0);
        RouteHint.IsVisible = false;
        EmptyLabel.IsVisible = false;
    }

    private void ApplyAssembly(MobilePickingAssemblyResponse assembly)
    {
        _assembly = assembly;
        RouteProgress.SetPickingReceivers(CanWork ? assembly.Sources : []);
        DocumentPageTitle.Set(this, HeaderTitleLabel, "Отбор", assembly.Number);
        StatusLabel.FormattedText = DocumentStatusSymbols.ForPicking(assembly.Status).Format();
        OwnerLabel.Text = assembly.ResponsibleDisplayName;
    }

    private async void OnStepTapped(object? sender, TappedEventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || e.Parameter is not PickingRouteRow row) return;
        await OpenStepAsync(row, null);
    }

    private async void OnSkuInfoClicked(object? sender, EventArgs e)
    {
        if (!_visible || _busy || _returningFromSkuInfo || _process.HasPendingAction || _assembly is null
            || sender is not Button { BindingContext: PickingRouteRow row }) return;
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_assembly.WarehouseId, row.SkuId, row.Heading, row.SkuCode, row.Unit, fromPicking: true);
        _returningFromSkuInfo = true;
        await Navigation.PushAsync(page);
    }

    private async void OnChooseCellClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: PickingRouteRow { CanChooseCell: true } row })
            await OpenStepAsync(row, null);
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await OpenScannedStepAsync(scan.Value);
        });
    }

    private async Task OpenScannedStepAsync(string? code)
    {
        if (!_visible || _busy || _process.HasPendingAction || !CanWork || !RouteHint.IsVisible
            || string.IsNullOrWhiteSpace(code)) return;
        var scannedCode = code.Trim();
        var row = Rows.FirstOrDefault(x => string.Equals(x.LocationCode,
            scannedCode, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            ErrorLabel.Text = "Ячейки нет в текущем маршруте. Обновите маршрут или выберите SKU.";
            await UpdateCameraAsync();
            return;
        }
        await OpenStepAsync(row, scannedCode);
    }

    private async Task OpenStepAsync(PickingRouteRow row, string? scannedCode)
    {
        if (_assembly is null || !CanWork || _busy || _process.HasPendingAction) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            var page = _services.GetRequiredService<PickingEntryPage>();
            page.ShowPick(_assembly, _process, row.SkuId,
                row.HasStep ? PickingEntryOrigin.Route : PickingEntryOrigin.Sku, row.Step, scannedCode);
            await Navigation.PushAsync(page);
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnReplenishmentClicked(object? sender, EventArgs e)
    {
        if (_busy || !CanWork || sender is not Button { CommandParameter: PickingRouteRow row }
            || !row.Replenishment.IsVisible) return;
        SetBusy(true);
        try { await row.Replenishment.ShowAsync(this); }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnSectionSelected(object? sender, PickingSection section)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || (section == PickingSection.Shortages && !CanViewShortages)) return;
        SetBusy(true);
        try
        {
            await PickingSectionNavigation.SwitchAsync(this, _services, _assembly,
                _process, section);
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null || !CanWork) return;
        SetBusy(true);
        try
        {
            var check = await _process.CheckClosureAsync(_assembly.Id, _assembly.WarehouseId);
            if (!check.CanOperatorClose)
            {
                ErrorLabel.Text = string.Join("\n", check.HardBlocks.Concat(check.ManagerIssues));
                if (string.IsNullOrWhiteSpace(ErrorLabel.Text))
                    ErrorLabel.Text = "Сборка требует решения руководителя склада.";
                await DisplayAlertAsync(check.HardBlocks.Count > 0
                        ? "Закрытие пока невозможно" : "Требуется решение руководителя",
                    ErrorLabel.Text + (check.ManagerIssues.Count > 0
                        ? "\n\nСверьте сборку с 1С и примите решение в веб-приложении." : ""),
                    "Понятно");
                return;
            }
            if (!await DisplayAlertAsync("Закрыть и отгрузить",
                "Складской факт будет проведён. Продолжить?", "Закрыть", "Отмена")) return;
            await RunWorkAsync(() => _process.CloseAsync(_assembly.Id,
                _assembly.WarehouseId, check.Revision, check.CoverageHash));
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось сверить документы 1С."; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        await RunWorkAsync(_process.RetryAsync);
    }

    private async Task RunWorkAsync(Func<Task<MobilePickingAssemblyResponse>> execute)
    {
        using var measurement = MobilePerformanceDiagnostics.Action("Закрытие и отгрузка");
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            var assembly = await execute();
            ApplyAssembly(assembly);
            if (assembly.Status == MobilePickingAssemblyStatus.Closed)
                await Navigation.PopAsync();
            else
                await PickingSectionNavigation.SwitchAsync(this, _services, assembly,
                    _process, PickingSection.Sku);
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : "Команда выполнена, но экран не обновился. Потяните вниз.";
        }
        finally { SetBusy(false); }
        await UpdateCameraAsync();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Interlocked.Increment(ref _scanGeneration);
        ProgressIndicator.IsVisible = busy && !RouteRefreshView.IsRefreshing;
        ProgressIndicator.IsRunning = ProgressIndicator.IsVisible;
        RetryButton.IsVisible = !busy && _process.HasPendingAction;
        if (_process.HasPendingAction) RetryButton.Text = _process.RecoveryButtonText;
        var canNavigate = !busy && !_process.HasPendingAction && _assembly is not null;
        RouteCards.IsEnabled = canNavigate;
        SectionBar.Update(PickingSection.Route, canNavigate, CanWork, CanViewShortages);
        CloseButton.IsVisible = CanWork;
        CloseButton.IsEnabled = canNavigate && CanWork;
        NavigationPage.SetHasBackButton(this, !busy && !_process.HasPendingAction);
        if (busy) CameraScannerView.Stop();
    }

    private async Task UpdateCameraAsync()
    {
        if (_visible && !_busy && !_process.HasPendingAction && CanWork && RouteHint.IsVisible
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else CameraScannerView.Stop();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }
}

public sealed record PickingRouteRow(Guid SkuId, MobilePickingRouteStepResponse? Step,
    bool IsCurrent, string Heading,
    FormattedString PlanFormattedText, string ReservedText, string FactText,
    string Detail)
{
    public string? LocationCode => Step?.LocationCode;
    public bool DirectPalletPick => Step?.DirectPalletPick == true;
    public string StepQuantity => Step is { } step ? $"Взять {step.Quantity:0.###}" : string.Empty;
    public string? Address { get; init; } = Step?.LocationCode;
    public bool FactMatches { get; init; }
    public string? SkuCode { get; init; }
    public string? Unit { get; init; }
    public string FactDescription { get; init; } = FactText;
    public Color FactColor => DocumentStatusSymbols.ColorFor(
        FactMatches ? DocumentStatusTone.Success : DocumentStatusTone.Neutral);
    public bool HasExpiredStock { get; init; }
    public PickingStockSummary StockSummary { get; init; }
    public PickingReplenishmentAction Replenishment { get; init; } = PickingReplenishmentAction.Hidden;
    public bool HasStep => LocationCode is not null;
    public bool CanChooseCell => !HasStep;
    public string ZoneIcon => DirectPalletPick ? "picking_pallet.png" : "picking_shelf.png";
    public string ZoneName => DirectPalletPick ? "Хранение" : "Комплектация";
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}
