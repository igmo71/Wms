using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class PickingSkuPage : ContentPage
{
    private readonly MobilePickingClient _client;
    private readonly MobileReplenishmentClient _replenishments;
    private readonly MobileWarehouseSelection _selection;
    private readonly IServiceProvider _services;
    private PickingAssemblyProcess _process;
    private MobilePickingAssemblyResponse? _assembly;
    private MobilePickingWorkResponse? _work;
    private bool _busy;
    private bool _hasDisplayedRows;
    private bool _useSuppliedAssembly;
    private PickingSection _section = PickingSection.Sku;
    private MobilePickingReplenishmentsResponse? _replenishmentList;

    public PickingSkuPage(MobilePickingClient client,
        MobileReplenishmentClient replenishments,
        MobileWarehouseSelection selection, PickingAssemblyProcess process,
        IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _replenishments = replenishments;
        _selection = selection;
        _process = process;
        _services = services;
        SectionBar.SectionSelected += OnSectionSelected;
    }

    public IReadOnlyList<PickingSkuPlanRow> SkuRows { get; private set; } = [];
    private bool IsOwner => _assembly?.ResponsibleUserId == _selection.CurrentUserId;
    private bool CanWork => _assembly is { Status: MobilePickingAssemblyStatus.InProgress } && IsOwner;
    private bool IsClosed => _assembly?.Status == MobilePickingAssemblyStatus.Closed;
    private bool CanViewShortages => CanWork || IsClosed;
    private string SectionTitle => _section == PickingSection.Shortages ? "Недостачи" : "Отбор";

    internal void Show(MobilePickingAssemblyResponse assembly, PickingAssemblyProcess process,
        PickingSection section, bool useSuppliedAssembly)
    {
        _process = process;
        _section = section;
        _useSuppliedAssembly = useSuppliedAssembly;
        _work = null;
        _replenishmentList = null;
        _hasDisplayedRows = false;
        SkuRows = [];
        SkuCards.ItemsSource = null;
        ApplyHeader(assembly);
        EmptyShortagesLabel.IsVisible = false;
        SectionBar.SetShortageCount(null);
        UpdateActions();
    }

    internal void UseFreshAssemblyOnReturn(MobilePickingAssemblyResponse assembly)
    {
        if (_assembly is not { } current || current.Id != assembly.Id
            || current.WarehouseId != assembly.WarehouseId) return;
        _assembly = assembly;
        _useSuppliedAssembly = true;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var useSuppliedAssembly = _useSuppliedAssembly;
        _useSuppliedAssembly = false;
        await RefreshAsync(useSuppliedAssembly);
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        SkuRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync(bool useSuppliedAssembly = false)
    {
        if (_busy || _assembly is null) return;
        var assembly = _assembly;
        using var measurement = MobilePerformanceDiagnostics.Load(
            _section == PickingSection.Shortages ? SectionTitle : "SKU");
        SetBusy(true);
        try
        {
            if (!useSuppliedAssembly)
                assembly = await _client.GetAsync(assembly.Id, assembly.WarehouseId);
            _work = null;
            _replenishmentList = null;
            string? replenishmentError = null;
            if (assembly.Status == MobilePickingAssemblyStatus.Closed
                || assembly.Status == MobilePickingAssemblyStatus.InProgress
                    && assembly.ResponsibleUserId == _selection.CurrentUserId)
            {
                try
                {
                    var list = await _replenishments.AssemblyAsync(assembly.Id,
                        assembly.WarehouseId);
                    if (list.SnapshotAtUtc is not null && assembly.Status != MobilePickingAssemblyStatus.Closed)
                        assembly = await _client.GetAsync(assembly.Id, assembly.WarehouseId);
                    if (assembly.Status == MobilePickingAssemblyStatus.Closed && list.SnapshotAtUtc is null)
                    {
                        replenishmentError = "Не удалось получить снимок недостач при закрытии сборки.";
                    }
                    else
                    {
                        assembly = await _client.MatchWorkAsync(assembly, list.Work);
                        _work = list.Work;
                        _replenishmentList = list;
                    }
                }
                catch (MobileApiException exception)
                { replenishmentError = exception.Message; }
                catch (HttpRequestException)
                { replenishmentError = "Не удалось обновить Подпитки."; }
            }
            if (assembly.Status != MobilePickingAssemblyStatus.Closed && _work is null)
            {
                var work = await _client.WorkAsync(assembly.Id, assembly.WarehouseId);
                if (work.Status == MobilePickingAssemblyStatus.Closed)
                {
                    assembly = await _client.GetAsync(assembly.Id, assembly.WarehouseId);
                    replenishmentError = "Сборка закрыта. Потяните вниз, чтобы обновить снимок.";
                }
                else
                {
                    assembly = await _client.MatchWorkAsync(assembly, work);
                    _work = work;
                }
            }
            Apply(assembly);
            if (!_process.HasPendingAction)
                ErrorLabel.Text = replenishmentError ?? string.Empty;
        }
        catch (Exception exception) when (exception is MobileApiException or HttpRequestException)
        {
            if (!_hasDisplayedRows || useSuppliedAssembly) Apply(assembly);
            SectionBar.SetShortageCount(null);
            EmptyShortagesLabel.IsVisible = false;
            ErrorLabel.Text = exception is MobileApiException
                ? exception.Message : "Не удалось обновить сборку.";
        }
        finally { SetBusy(false); }
    }

    private void ApplyHeader(MobilePickingAssemblyResponse assembly)
    {
        _assembly = assembly;
        if (!CanViewShortages) _section = PickingSection.Sku;
        var skuSection = _section == PickingSection.Sku;
        AssemblyProgress.SetPickingReceivers(skuSection ? assembly.Sources : []);
        var plannedSkus = skuSection && _work is { } work
            ? work.Skus.Where(x => x.PlannedQuantity > 0).ToArray() : [];
        AssemblyProgress.SetPickingProgress(
            plannedSkus.Count(x => x.ConfirmedQuantity >= x.PlannedQuantity), plannedSkus.Length);
        StatusLabel.FormattedText = DocumentStatusSymbols.ForPicking(assembly.Status).Format();
        ExchangeLabel.IsVisible = assembly.Status == MobilePickingAssemblyStatus.Closed;
        if (ExchangeLabel.IsVisible)
        {
            var hasError = assembly.Sources.Any(source => source.ExchangeError is not null
                || source.ExchangeStage == MobileShippingExchangeStage.NeedsReview);
            var confirmed = assembly.Sources.All(source => source.ExchangeStage == MobileShippingExchangeStage.PostConfirmed);
            ExchangeLabel.FormattedText = DocumentStatusSymbols.ForExchange(confirmed, hasError).Format();
        }
        OwnerLabel.Text = assembly.ResponsibleDisplayName;
        SnapshotLabel.IsVisible = IsClosed && _replenishmentList?.SnapshotAtUtc is not null;
        SnapshotLabel.Text = _replenishmentList?.SnapshotAtUtc is { } snapshotAt
            ? $"На момент закрытия · {snapshotAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}" : string.Empty;
        DocumentPageTitle.Set(this, HeaderTitleLabel, SectionTitle, assembly.Number);
    }

    private void Apply(MobilePickingAssemblyResponse assembly)
    {
        var shortageCount = PickingStockSummary.CountShortages(_replenishmentList);
        ApplyHeader(assembly);
        var shortagesOnly = _section == PickingSection.Shortages;
        var entriesBySku = _work?.Entries.ToLookup(x => x.SkuId);
        var workSkus = _work?.Skus.Select(sku => (
                Sku: sku,
                Summary: PickingStockSummary.ForSku(_replenishmentList, sku),
                Replenishment: PickingReplenishmentAction.ForSku(_replenishmentList, sku.SkuId,
                    sku.PlannedQuantity - sku.ConfirmedQuantity, retainCovered: shortagesOnly)))
            .Where(row => !shortagesOnly || row.Summary.HasShortage
                || row.Replenishment.State == PickingReplenishmentState.Ready);
        var rows = workSkus?.Select(row =>
        {
            var sku = row.Sku;
            var stock = _replenishmentList?.StockBySku.GetValueOrDefault(sku.SkuId);
            return new PickingSkuPlanRow(sku.SkuId, sku.Name ?? sku.Code ?? sku.SkuId.ToString(), sku.Code,
                sku.PlannedQuantity, sku.ConfirmedQuantity, sku.Unit)
            {
                HasRecordedFact = entriesBySku?.Contains(sku.SkuId) == true,
                Entries = entriesBySku?[sku.SkuId].Select(entry => new PickingEntryListRow(
                    entry.Id,
                    string.IsNullOrWhiteSpace(entry.LocationName) ? entry.LocationCode : entry.LocationName,
                    entry.Quantity, entry.ExpirationDate,
                    assembly.Status == MobilePickingAssemblyStatus.InProgress && IsOwner))
                    .ToArray() ?? [],
                Stock = stock,
                CanViewStock = !IsClosed,
                ReceivingAccountingQuantity = sku.ReceivingAccountingQuantity,
                StockSummary = row.Summary,
                Replenishment = row.Replenishment
            };
        }).ToList()
            ?? (shortagesOnly || IsClosed ? [] : assembly.PlanLines.GroupBy(x => x.SkuId)
                .Select(group => new PickingSkuPlanRow(group.Key,
                    group.First().SkuName ?? group.First().SkuCode ?? group.Key.ToString(), group.First().SkuCode,
                    group.Sum(x => x.Quantity), 0, null))
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.SkuId).ToList());
        if (shortagesOnly && _replenishmentList is { } replenishments && _work is { } work)
        {
            var workSkuIds = work.Skus.Select(x => x.SkuId).ToHashSet();
            rows.AddRange(replenishments.ReplenishmentBySku
                .Where(x => x.Value.CoveredTask is not null && !workSkuIds.Contains(x.Key))
                .Select(x => new PickingSkuPlanRow(x.Key, x.Value.SkuName ?? x.Value.SkuCode ?? x.Key.ToString(), x.Value.SkuCode,
                    0, 0, x.Value.Unit)
                {
                    CanViewStock = !IsClosed,
                    Replenishment = PickingReplenishmentAction.ForSku(replenishments, x.Key, 0, retainCovered: true)
                })
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SkuId));
        }
        SkuRows = rows;
        _hasDisplayedRows = true;
        EmptyShortagesLabel.IsVisible = shortagesOnly && shortageCount == 0 && SkuRows.Count == 0;
        SectionBar.SetShortageCount(shortageCount);
        SkuCards.ItemsSource = SkuRows;
        UpdateActions();
    }

    private async void OnSkuTapped(object? sender, TappedEventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || _assembly.Status != MobilePickingAssemblyStatus.InProgress
            || !IsOwner || e.Parameter is not Guid skuId) return;
        var row = SkuRows.FirstOrDefault(x => x.SkuId == skuId);
        if (row is null || row.PlannedQuantity <= row.ConfirmedQuantity) return;
        var page = _services.GetRequiredService<PickingEntryPage>();
        page.ShowPick(_assembly, _process, skuId, PickingEntryOrigin.Sku);
        await Navigation.PushAsync(page);
    }

    private async void OnSkuInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null || IsClosed
            || sender is not Button { CommandParameter: Guid skuId }) return;
        var row = SkuRows.FirstOrDefault(x => x.SkuId == skuId);
        if (row is null) return;
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_assembly.WarehouseId, skuId, row.Name, row.SkuCode, row.Unit, fromPicking: true);
        await Navigation.PushAsync(page);
    }

    private async void OnReturnClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || _assembly.Status != MobilePickingAssemblyStatus.InProgress
            || !IsOwner || sender is not Button { CommandParameter: Guid entryId }) return;
        var entry = _work?.Entries.SingleOrDefault(x => x.Id == entryId);
        if (entry is null) return;
        var page = _services.GetRequiredService<PickingEntryPage>();
        page.ShowReturn(_assembly, _process, entry);
        await Navigation.PushAsync(page);
    }

    private async void OnReplenishmentClicked(object? sender, EventArgs e)
    {
        if (_busy || !CanViewShortages || sender is not Button { CommandParameter: Guid skuId }) return;
        var row = SkuRows.FirstOrDefault(x => x.SkuId == skuId);
        if (row?.Replenishment.IsVisible == true)
            await row.Replenishment.ShowAsync(this, IsClosed);
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || _assembly.Status is not (MobilePickingAssemblyStatus.InProgress
                or MobilePickingAssemblyStatus.Closed)
            || _assembly.Status == MobilePickingAssemblyStatus.InProgress && !IsOwner)
            return;
        SetBusy(true);
        try
        {
            if (_assembly.Status == MobilePickingAssemblyStatus.Closed)
            {
                var assemblyId = _assembly.Id;
                var warehouseId = _assembly.WarehouseId;
                var revision = _assembly.Revision;
                SetBusy(false);
                await RunCommandAsync(() => _process.CloseAsync(assemblyId,
                    warehouseId, revision), operation: "Закрытие и отгрузка");
                return;
            }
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
            SetBusy(false);
            await RunCommandAsync(() => _process.CloseAsync(_assembly.Id,
                _assembly.WarehouseId, check.Revision, check.CoverageHash), operation: "Закрытие и отгрузка");
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось сверить документы 1С."; }
        finally { SetBusy(false); }
    }

    private async void OnSectionSelected(object? sender, PickingSection section)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || section == PickingSection.Route && !CanWork
            || section == PickingSection.Shortages && !CanViewShortages) return;
        SetBusy(true);
        try
        {
            await PickingSectionNavigation.SwitchAsync(this, _services, _assembly,
                _process, section);
        }
        finally { SetBusy(false); }
    }

    private async void OnStartClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null || !IsOwner) return;
        await RunCommandAsync(() => _process.StartAsync(
            _assembly.Id, _assembly.WarehouseId), operation: "Начало отбора");
    }

    private async void OnTakeOverClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null || IsOwner) return;
        if (!await DisplayAlertAsync("Принять сборку",
            $"Сейчас за сборку отвечает {_assembly.ResponsibleDisplayName}. Принять её на себя?",
            "Принять", "Отмена")) return;
        await RunCommandAsync(() => _process.TakeOverAsync(
            _assembly.Id, _assembly.WarehouseId, _assembly.Revision), operation: "Принятие сборки");
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        await RunCommandAsync(_process.RetryAsync, retry: true,
            operation: _process.RecoveryButtonText);
    }

    private async Task RunCommandAsync(Func<Task<MobilePickingAssemblyResponse>> action,
        bool retry = false, string operation = "Команда")
    {
        if (_busy || _process.HasPendingAction && !retry) return;
        using var measurement = MobilePerformanceDiagnostics.Action(operation);
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        var refreshWork = false;
        try
        {
            var assembly = await action();
            if (_assembly?.Status == MobilePickingAssemblyStatus.InProgress
                && assembly.Status == MobilePickingAssemblyStatus.Closed
                && _process.LastCloseResult?.AssemblyId == assembly.Id)
            {
                await Navigation.PopAsync();
                return;
            }
            if (_process.LastStartResult?.PickingAssemblyId == assembly.Id
                && PickingSectionNavigation.DefaultFor(assembly, _selection.CurrentUserId) == PickingSection.Route)
            {
                await PickingSectionNavigation.SwitchAsync(this, _services, assembly,
                    _process, PickingSection.Route, useSuppliedAssembly: true);
                return;
            }
            var closedAssembly = assembly.Status == MobilePickingAssemblyStatus.Closed;
            var hasClosingSnapshot = closedAssembly && _replenishmentList?.SnapshotAtUtc is not null
                && _replenishmentList.PickingAssemblyId == assembly.Id;
            refreshWork = !hasClosingSnapshot && (closedAssembly || assembly.Status == MobilePickingAssemblyStatus.InProgress
                && assembly.ResponsibleUserId == _selection.CurrentUserId);
            if (!hasClosingSnapshot)
            {
                _work = null;
                if (!refreshWork)
                    await _process.UpdateScreenAsync(async () => _work = await _client.WorkAsync(assembly.Id, assembly.WarehouseId),
                        () => _client.GetAsync(assembly.Id, assembly.WarehouseId));
                _replenishmentList = null;
            }
            Apply(assembly);
            if (_process.LastStartResult is { Status: MobilePickingAssemblyStatus.Preparing } start)
                ErrorLabel.Text = string.Join("\n", start.Sources
                    .Where(x => x.Error is not null).Select(x => x.Error));
            if (_process.LastCloseResult is { AllConfirmed: false } close)
                ErrorLabel.Text = string.Join("\n", close.Documents
                    .Where(x => x.Error is not null)
                    .Select(x => $"{assembly.Sources.FirstOrDefault(s => s.SourceRefKey == x.SourceRefKey)?.Number ?? x.SourceRefKey.ToString()}: {x.Error}"));
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : "Действие выполнено, но экран не обновился. Потяните вниз.";
        }
        finally { SetBusy(false); }
        if (refreshWork) await RefreshAsync(useSuppliedAssembly: true);
    }

    private void UpdateActions()
    {
        var pending = _process.HasPendingAction;
        RetryButton.IsVisible = !_busy && pending;
        if (pending) RetryButton.Text = _process.RecoveryButtonText;
        StartButton.IsVisible = _assembly is { Status: MobilePickingAssemblyStatus.Draft
            or MobilePickingAssemblyStatus.Preparing } && IsOwner;
        if (_assembly is not null)
            StartButton.Text = _assembly.Status == MobilePickingAssemblyStatus.Preparing
                ? "Повторить начало" : "Начать Отбор";
        StartButton.IsEnabled = !_busy && !pending;
        TakeOverButton.IsVisible = _assembly is { Status: MobilePickingAssemblyStatus.Preparing
            or MobilePickingAssemblyStatus.InProgress } && !IsOwner;
        TakeOverButton.IsEnabled = !_busy && !pending;
        SectionBar.Update(_section, !_busy && !pending && _assembly is not null, CanWork, CanViewShortages);
        CloseButton.IsVisible = CanWork
            || _assembly is { Status: MobilePickingAssemblyStatus.Closed }
                && _assembly.Sources.Any(x =>
                    x.ExchangeStage != MobileShippingExchangeStage.PostConfirmed);
        CloseButton.Text = _assembly?.Status == MobilePickingAssemblyStatus.Closed
            ? "Закрыть и отгрузить · повторить обмен" : "Закрыть и отгрузить";
        CloseButton.IsEnabled = !_busy && !pending;
        NavigationPage.SetHasBackButton(this, !_busy && !pending);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ProgressIndicator.IsRunning = busy && !SkuRefreshView.IsRefreshing;
        ProgressIndicator.IsVisible = ProgressIndicator.IsRunning;
        UpdateActions();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }
}

public sealed record PickingSkuPlanRow(Guid SkuId, string Name, string? SkuCode,
    decimal PlannedQuantity, decimal ConfirmedQuantity, string? Unit)
{
    public IReadOnlyList<PickingEntryListRow> Entries { get; init; } = [];
    public MobilePickingSkuStockResponse? Stock { get; init; }
    public bool CanViewStock { get; init; } = true;
    public decimal ReceivingAccountingQuantity { get; init; }
    public PickingStockSummary StockSummary { get; init; }
    public PickingReplenishmentAction Replenishment { get; init; } = PickingReplenishmentAction.Hidden;
    public bool HasEntries => Entries.Count > 0;
    public bool HasActions => CanViewStock || Replenishment.IsVisible;
    public bool HasFooter => HasActions || HasEntries;
    public double FooterColumnSpacing => HasActions && HasEntries ? 6 : 0;
    public FormattedString PlanFormattedText => PickingQuantityText.Format($"План {PlannedQuantity:0.###}", Unit);
    public bool HasStock => Stock is not null;
    public bool HasReserveStock => Stock is { Reserve.Quantity: > 0 };
    public bool HasExpiredStorageStock => Stock?.Storage.HasExpiredStock == true;
    public bool ShowExpiredReserveStock => HasReserveStock && Stock?.Reserve.HasExpiredStock == true;
    public string StorageText => Stock is { } stock ? $"{stock.Storage.Quantity:0.###}" : "—";
    public string ReserveText => Stock is { } stock ? $"{stock.Reserve.Quantity:0.###}" : string.Empty;
    public bool HasRecordedFact { get; init; }
    public bool FactMatches => HasRecordedFact && ConfirmedQuantity == PlannedQuantity;
    public string FactText => FactMatches
        ? $"Факт ✓ {ConfirmedQuantity:0.###}" : $"Факт {ConfirmedQuantity:0.###}";
    public string FactDescription => FactMatches ? $"Факт {ConfirmedQuantity:0.###}, совпадает с планом" : FactText;
    public Color FactColor => FactMatches ? Color.FromArgb("#176B34") : Color.FromArgb("#202124");
    public bool HasReceivingStock => ReceivingAccountingQuantity > 0;
    public string ReceivingStockText => $"Ожидает размещения {ReceivingAccountingQuantity:0.###}";
    public Color BackgroundColor => FactMatches
        ? Color.FromArgb("#E4F5E7")
        : ConfirmedQuantity > 0 ? Color.FromArgb("#FFF1CF") : Colors.White;
}

public sealed record PickingEntryListRow(Guid Id, string Address, decimal Quantity,
    DateOnly? ExpirationDate, bool CanReturn)
{
    public string QuantityText => Quantity.ToString("0.###", CultureInfo.CurrentCulture);
    public bool HasExpiration => ExpirationDate is not null;
    public string ExpirationText => ExpirationDate is DateOnly date ? $"до {date:dd.MM.yyyy}" : string.Empty;
    public string ReturnDescription => $"Вернуть {QuantityText} в ячейку {Address}"
        + (HasExpiration ? $", срок {ExpirationText}" : string.Empty);
}
