using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class ReceivingOrderLicensePlateNumberPage : ContentPage
{
    private const string SearchPrompt = "Введите не менее двух символов.";

    private readonly MobileReceivingOrderClient _orders;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private readonly MobileWarehouseSelection _selection;
    private ReceivingOrderReceivingProcess _process = null!;
    private MobileReceivingWorkOrderResponse? _order;
    private MobileReceivingWorkOrderResponse? _suppliedOrder;
    private Guid _orderId;
    private Guid _lpnId;
    private Guid? _pendingSkuId;
    private Guid? _selectedSkuId;
    private bool _catalogSearch;
    private bool _showMatchedSkus;
    private bool _visible;
    private bool _busy;
    private bool _searchBusy;
    private long? _closeAfterSaveRevision;
    private int _searchVersion;
    private long _scanGeneration;

    public ReceivingOrderLicensePlateNumberPage(MobileReceivingOrderClient orders,
        IOperationalBarcodeScanner scanner, IServiceProvider services, MobileWarehouseSelection selection)
    {
        InitializeComponent();
        _orders = orders;
        _selection = selection;
        _scanner = scanner;
        _services = services;
        BindingContext = this;
        CameraScannerView.Configure(scanner);
    }

    public IReadOnlyList<ReceivingSkuChoiceRow> CandidateRows { get; private set; } = [];
    private MobileReceivingWorkLpnResponse? Lpn =>
        _order?.Lpns.SingleOrDefault(x => x.Id == _lpnId);

    private bool CanEdit => _order?.IsParticipant == true
        && Lpn is { Status: MobileLicensePlateNumberStatus.Open, ResponsibleUserId: { } owner }
        && owner == _selection.CurrentUserId;

    public void Show(Guid orderId, Guid lpnId, ReceivingOrderReceivingProcess process,
        Guid? selectedSkuId = null, MobileReceivingWorkOrderResponse? suppliedOrder = null)
    {
        _suppliedOrder = suppliedOrder;
        InvalidateSkuSearch();
        _orderId = orderId;
        _lpnId = lpnId;
        _process = process;
        _selectedSkuId = selectedSkuId;
        _catalogSearch = false;
        _showMatchedSkus = false;
        SkuSearch.Text = string.Empty;
        _closeAfterSaveRevision = null;
        ChoicePanel.IsVisible = false;
    }

    private async void OnSelectedInfoClicked(object? sender, EventArgs e)
    {
        if (_selectedSkuId is not Guid skuId || _order is null
            || _busy || _process.HasPendingAction) return;
        await OpenSkuLocationsAsync(skuId, SkuNameLabel.Text, SkuCodeLabel.Code);
    }

    private async void OnCandidateInfoClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: Guid skuId } || _order is null
            || _busy || _process.HasPendingAction) return;
        var row = CandidateRows.FirstOrDefault(x => x.SkuId == skuId);
        await OpenSkuLocationsAsync(skuId, row?.Name, row?.SkuCode);
    }

    private async Task OpenSkuLocationsAsync(Guid skuId, string? name, string? skuCode)
    {
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_order!.WarehouseId, skuId, name, skuCode,
            _order.Items.FirstOrDefault(x => x.SkuId == skuId)?.UnitOfMeasure);
        await Navigation.PushAsync(page);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        if (_suppliedOrder is { } supplied)
        {
            _suppliedOrder = null;
            Apply(supplied);
        }
        else
            await RefreshAsync();
        if (_catalogSearch && ChoicePanel.IsVisible) await SearchAsync();
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        InvalidateSkuSearch();
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        if (_catalogSearch && ChoicePanel.IsVisible) await SearchAsync();
        LpnRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync()
    {
        if (_busy || _orderId == Guid.Empty) return;
        InvalidateSkuSearch();
        SetBusy(true);
        try { Apply(await _orders.GetAsync(_orderId)); }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось обновить LPN."; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private void Apply(MobileReceivingWorkOrderResponse order)
    {
        _order = order;
        DocumentPageTitle.Set(this, HeaderTitleLabel, "Приёмка", order.Number);
        OrderProgress.ShowReceivingOrder(order);
        var lpn = Lpn;
        if (lpn is null)
        {
            ErrorLabel.Text = "LPN больше не входит в этот ордер.";
            return;
        }
        CodeLabel.Text = lpn.Code;
        var status = DocumentStatusSymbols.ForLpn(lpn.Status);
        StatusIcon.Text = status.Glyph;
        StatusIcon.TextColor = status.TextColor;
        StatusIcon.FontAttributes = status.GlyphFontAttributes;
        SemanticProperties.SetDescription(StatusIcon, $"Статус LPN: {status.Description}");
        if (lpn.Items.SingleOrDefault() is { } item)
            _selectedSkuId = item.SkuId;
        else if (_selectedSkuId is Guid selected && order.Items.All(x => x.SkuId != selected))
            _selectedSkuId = null;
        var editable = CanEdit;
        if (!editable && lpn.Items.Count == 0) _selectedSkuId = null;
        OwnerHintLabel.IsVisible = !editable && lpn.Status == MobileLicensePlateNumberStatus.Open;
        OwnerHintLabel.Text = string.IsNullOrWhiteSpace(lpn.ResponsibleUserName)
            ? "LPN доступен только для просмотра."
            : $"Только просмотр. Ответственный — {lpn.ResponsibleUserName}.";
        ScanHintLabel.IsVisible = editable && _selectedSkuId is null;
        ActionsGrid.IsVisible = editable;
        ChoicePanel.IsVisible = editable && _selectedSkuId is null;
        if (!_catalogSearch) ShowOrderCandidates();
        ShowSelectedSku();
        UpdateRecovery();
    }

    private void ShowSelectedSku()
    {
        var sku = _order?.Items.FirstOrDefault(x => x.SkuId == _selectedSkuId);
        EditorPanel.IsVisible = sku is not null;
        var canEditSku = sku is not null && CanEdit;
        ClearSkuButton.IsVisible = canEditSku;
        CloseButton.IsVisible = canEditSku;
        var isOrderSkuList = ChoicePanel.IsVisible && !_catalogSearch;
        var wasSearchVisible = SearchInput.IsVisible;
        SearchInput.IsVisible = ChoicePanel.IsVisible && _catalogSearch;
        if (wasSearchVisible && !SearchInput.IsVisible)
            InvalidateSkuSearch();
        VisibilityControl.IsVisible = isOrderSkuList;
        SearchButton.IsVisible = isOrderSkuList;
        CloseSearchButton.IsVisible = SearchInput.IsVisible;
        CancelButton.IsVisible = !SearchInput.IsVisible;
        Grid.SetColumn(CancelButton, isOrderSkuList ? 1 : 2);
        VisibilityEyeSlash.IsVisible = _showMatchedSkus;
        SemanticProperties.SetDescription(VisibilityButton, _showMatchedSkus
            ? "Скрыть принятые SKU" : "Показать принятые SKU");
        if (sku is null) return;

        var item = Lpn?.Items.SingleOrDefault(x => x.SkuId == sku.SkuId);
        SkuNameLabel.Text = sku.SkuName ?? sku.SkuCode ?? sku.SkuId.ToString();
        SkuCodeLabel.Code = sku.SkuCode;
        PlanLabel.Text = Format(sku.PlanQuantity);
        FactLabel.Text = DocumentStatusSymbols.FactText(sku.PlanQuantity, sku.FactQuantity);
        FactLabel.TextColor = DocumentStatusSymbols.FactColor(sku.PlanQuantity, sku.FactQuantity);
        SemanticProperties.SetDescription(FactLabel,
            DocumentStatusSymbols.FactDescription(sku.PlanQuantity, sku.FactQuantity));
        CurrentLabel.Text = item is null ? "нет" : Format(item.Quantity);
        UnitLabel.Text = sku.UnitOfMeasure ?? "—";
        QuantityEntry.Text = item?.Quantity.ToString("0.###", CultureInfo.CurrentCulture);
        ExpirationPanel.IsVisible = sku.TracksExpirationDate || item?.ExpirationDate is not null;
        ExpirationHintLabel.IsVisible = canEditSku;
        ExpirationHintLabel.Text = sku.TracksExpirationDate
            ? "Укажите срок годности перед сохранением LPN."
            : "Сохранённый срок годности не удаляется при выключении его учёта.";
        ExpirationPicker.Date = item?.ExpirationDate is DateOnly date
            ? date.ToDateTime(TimeOnly.MinValue) : null;
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await HandleScanAsync(scan.Value);
        });
    }

    private async Task HandleScanAsync(string barcode)
    {
        if (!_visible || _busy || _process.HasPendingAction || Lpn is null) return;
        if (_order?.IsParticipant != true)
        {
            ErrorLabel.Text = "Сначала присоединитесь к приёмке.";
            return;
        }
        if (barcode.Trim().StartsWith("LPN", StringComparison.OrdinalIgnoreCase))
        {
            ErrorLabel.Text = "LPN сканируется в списке LPN ордера.";
            return;
        }
        if (!CanEdit)
        {
            ErrorLabel.Text = "Изменять можно только свой открытый LPN.";
            return;
        }
        if (_selectedSkuId is not null)
        {
            ErrorLabel.Text = "Сначала уберите выбранный SKU.";
            return;
        }
        SetBusy(true);
        try
        {
            var sku = await _orders.ResolveSkuAsync(_orderId, barcode);
            SetBusy(false);
            await SelectSkuAsync(sku.SkuId, sku.IsInOrder,
                !string.IsNullOrWhiteSpace(sku.Name) ? sku.Name
                : !string.IsNullOrWhiteSpace(sku.Code) ? sku.Code : sku.SkuId.ToString());
        }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось определить SKU. Повторите сканирование."; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnClearSkuClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _selectedSkuId is null
            || Lpn is not { Status: MobileLicensePlateNumberStatus.Open } lpn
            || !CanEdit) return;

        if (lpn.Items.SingleOrDefault() is null)
        {
            if (HasUnsavedChanges(lpn) && !await DisplayAlertAsync("Убрать SKU",
                    "Несохранённое количество и срок будут сброшены. Продолжить?",
                    "Убрать", "Назад")) return;
            ResetSkuSelection();
            ShowSelectedSku();
            UpdateRecovery();
            return;
        }

        var confirmation = $"Убрать SKU и сохранённое количество из {lpn.Code}?";
        if (HasUnsavedChanges(lpn))
            confirmation += " Несохранённые изменения тоже будут сброшены.";
        if (!await DisplayAlertAsync("Убрать SKU", confirmation,
                "Убрать", "Назад")) return;
        await ExecuteAsync(async () => ApplyClearedSku(
            await _process.ClearLpnItemAsync(_order!, _lpnId, lpn.Revision)));
    }

    private void ResetSkuSelection()
    {
        _selectedSkuId = null;
        _catalogSearch = false;
        _showMatchedSkus = false;
        SkuSearch.Text = string.Empty;
        ChoicePanel.IsVisible = true;
        ScanHintLabel.IsVisible = true;
        ShowOrderCandidates();
    }

    private void ApplyClearedSku(MobileReceivingWorkOrderResponse order)
    {
        ResetSkuSelection();
        Apply(order);
    }

    private void OnVisibilityClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _catalogSearch
            || !ChoicePanel.IsVisible) return;
        _showMatchedSkus = !_showMatchedSkus;
        ShowOrderCandidates();
        ShowSelectedSku();
    }

    private async void OnSearchToggleClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || !ChoicePanel.IsVisible) return;
        _catalogSearch = !_catalogSearch;
        SkuSearch.Text = string.Empty;
        if (_catalogSearch)
        {
            SetCandidateRows([], SearchPrompt);
            ShowSelectedSku();
            await ContentScroll.ScrollToAsync(0, 0, false);
            if (_visible && SearchInput.IsVisible)
                SkuSearch.Focus();
        }
        else
        {
            SkuSearch.Unfocus();
            ShowOrderCandidates();
            ShowSelectedSku();
            await SkuSearch.HideSoftInputAsync(CancellationToken.None);
        }
    }

    private void OnClearSkuSearchClicked(object? sender, EventArgs e)
    {
        SkuSearch.Text = string.Empty;
        SkuSearch.Focus();
    }

    private async void OnSkuSearchTextChanged(object? sender, TextChangedEventArgs e) => await SearchAsync();

    private void ShowOrderCandidates()
    {
        if (_order is null || _catalogSearch) return;
        var current = _order.Items.Where(x => x.IsCurrent).ToArray();
        var rows = current
            .Where(x => _showMatchedSkus
                || !(x.PlanQuantity is decimal plan && x.FactQuantity == plan))
            .Select(x => CreateChoiceRow(x.SkuId, x.SkuName, x.SkuCode,
                x.UnitOfMeasure, x.PlanQuantity, x.FactQuantity, true))
            .ToArray();
        var message = rows.Length > 0 ? string.Empty
            : current.Length == 0 ? "В ордере пока нет SKU."
            : "Все SKU приняты. Нажмите значок глаза, чтобы показать их.";
        SetCandidateRows(SortCandidates(rows), message);
    }

    private async Task SearchAsync()
    {
        if (_busy || !CanSearchSkus)
            return;

        var searchVersion = ++_searchVersion;
        SetSearchBusy(false);
        var query = SkuSearch.Text?.Trim() ?? string.Empty;
        SetCandidateRows([], query.Length < 2 ? SearchPrompt : string.Empty);
        if (query.Length < 2)
            return;

        try
        {
            await Task.Delay(300);
            if (!IsCurrentSearch(searchVersion))
                return;

            SetSearchBusy(true);
            var results = await _orders.SearchSkuAsync(_orderId, query);
            if (!IsCurrentSearch(searchVersion))
                return;

            var rows = results.Take(MobileSkuSearchLimits.VisibleResultCount).Select(x =>
            {
                var orderItem = _order?.Items.FirstOrDefault(item => item.SkuId == x.SkuId);
                return CreateChoiceRow(x.SkuId, x.Name, x.Code,
                    orderItem?.UnitOfMeasure, x.CurrentPlanQuantity, x.FactQuantity, x.IsInOrder,
                    x.ArticleNumber);
            });
            var message = results.Count switch
            {
                0 => "SKU не найдены.",
                > MobileSkuSearchLimits.VisibleResultCount =>
                    $"Найдено более {MobileSkuSearchLimits.VisibleResultCount} товаров. Уточните запрос",
                _ => string.Empty
            };
            SetCandidateRows(SortCandidates(rows), message);
        }
        catch (MobileApiException ex)
        {
            if (IsCurrentSearch(searchVersion))
                SetCandidateRows([], ex.Message);
        }
        catch (HttpRequestException)
        {
            if (IsCurrentSearch(searchVersion))
                SetCandidateRows([], "Не удалось найти SKU.");
        }
        finally
        {
            if (searchVersion == _searchVersion)
                SetSearchBusy(false);
        }
    }

    private bool CanSearchSkus => _visible && _catalogSearch && ChoicePanel.IsVisible
        && !_process.HasPendingAction && CanEdit;

    private bool IsCurrentSearch(int searchVersion) => searchVersion == _searchVersion && CanSearchSkus;

    private void InvalidateSkuSearch()
    {
        _searchVersion++;
        SetSearchBusy(false);
    }

    private void SetCandidateRows(IReadOnlyList<ReceivingSkuChoiceRow> rows, string message)
    {
        CandidateRows = rows;
        OnPropertyChanged(nameof(CandidateRows));
        CandidateHintLabel.Text = message;
        CandidateHintLabel.IsVisible = message.Length > 0;
    }

    private static ReceivingSkuChoiceRow[] SortCandidates(IEnumerable<ReceivingSkuChoiceRow> rows) =>
        rows.OrderBy(x => x.Name, StringComparer.Create(
                CultureInfo.GetCultureInfo("ru-RU"), ignoreCase: true))
            .ThenBy(x => x.Details, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.SkuId)
            .ToArray();

    private static ReceivingSkuChoiceRow CreateChoiceRow(Guid skuId, string? skuName,
        string? skuCode, string? unitOfMeasure, decimal? plan, decimal? fact, bool inOrder,
        string? articleNumber = null)
    {
        var name = !string.IsNullOrWhiteSpace(skuName) ? skuName
            : !string.IsNullOrWhiteSpace(skuCode) ? skuCode : skuId.ToString();
        var hasArticle = !string.IsNullOrWhiteSpace(articleNumber);
        var details = string.Join(" · ", new[]
        {
            hasArticle ? $"Артикул: {articleNumber}" : null,
            inOrder ? null : "Вне плана"
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var unit = inOrder && !string.IsNullOrWhiteSpace(unitOfMeasure)
            ? $" {unitOfMeasure}" : string.Empty;
        var currentPlan = inOrder ? plan : null;
        return new ReceivingSkuChoiceRow(skuId, name, skuCode, details,
            $"{Format(currentPlan)}{unit}", DocumentStatusSymbols.FactText(currentPlan, fact),
            DocumentStatusSymbols.FactDescription(currentPlan, fact),
            DocumentStatusSymbols.FactColor(currentPlan, fact), inOrder,
            fact is null,
            inOrder && currentPlan is decimal expected && fact == expected,
            inOrder && currentPlan is decimal planned && fact is decimal actual && planned != actual);
    }

    private async void OnCandidateTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not Guid id || _busy || _process.HasPendingAction) return;
        var candidate = CandidateRows.SingleOrDefault(x => x.SkuId == id);
        if (candidate is not null) await SelectSkuAsync(id, candidate.IsInOrder, candidate.Name);
    }

    private async Task SelectSkuAsync(Guid skuId, bool inOrder, string? skuName = null)
    {
        if (_busy || _process.HasPendingAction || !CanEdit) return;
        if (_selectedSkuId is Guid currentSku && currentSku != skuId
            && Lpn is { } currentLpn && HasUnsavedChanges(currentLpn)
            && !await DisplayAlertAsync("Несохранённое количество",
                "Выбор другого SKU сбросит несохранённое количество и срок. Продолжить?",
                "Продолжить", "Назад")) return;
        if (!inOrder)
        {
            if (!await DisplayAlertAsync("Нет в ордере", skuName ?? skuId.ToString(),
                    "Добавить с планом 0", "Назад")) return;
            _pendingSkuId = skuId;
            await ExecuteAsync(async () => Apply(await _process.AddSkuAsync(_orderId, skuId)));
            if (_process.HasPendingAction || _pendingSkuId is null) return;
            _pendingSkuId = null;
        }
        _selectedSkuId = skuId;
        ChoicePanel.IsVisible = false;
        ScanHintLabel.IsVisible = false;
        ShowSelectedSku();
        UpdateRecovery();
        await UpdateCameraAsync();
    }

    private async void OnQuantityCompleted(object? sender, EventArgs e)
    {
        QuantityEntry.Unfocus();
        await QuantityEntry.HideSoftInputAsync(CancellationToken.None);
    }

    private async void OnApplyClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction
            || Lpn is not { Status: MobileLicensePlateNumberStatus.Open } lpn
            || !CanEdit) return;
        if (!TryReadEditedValues(out var skuId, out var quantity, out var expiration)) return;
        if (!HasUnsavedChanges(lpn))
        {
            await ReturnToLpnListAsync();
            return;
        }
        if (await ExecuteAsync(async () => Apply(await _process.EditLpnAsync(
            _order!, _lpnId, skuId, quantity, expiration, lpn.Revision))))
            await ReturnToLpnListAsync();
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (Lpn is not { Status: MobileLicensePlateNumberStatus.Open } lpn
            || _busy || _process.HasPendingAction || !CanEdit) return;
        if (!TryReadEditedValues(out var skuId, out var quantity, out var expiration)) return;
        var needsSave = HasUnsavedChanges(lpn);
        if (!await DisplayAlertAsync("Провести приход",
                $"Закрыть {lpn.Code} и провести {quantity:0.###}?", "Да", "Нет")) return;
        if (_busy || _process.HasPendingAction) return;
        if (!CanEdit || Lpn?.Revision != lpn.Revision)
        {
            ErrorLabel.Text = "LPN изменился. Проверьте данные перед закрытием.";
            return;
        }

        var revision = lpn.Revision;
        if (needsSave)
        {
            // One successful edit advances this LPN exactly once, even when its response was lost.
            revision++;
            _closeAfterSaveRevision = revision;
            var saved = await ExecuteAsync(async () => Apply(await _process.EditLpnAsync(
                _order!, _lpnId, skuId, quantity, expiration, lpn.Revision)));
            if (!saved)
            {
                if (!_process.HasPendingAction) _closeAfterSaveRevision = null;
                return;
            }
            _closeAfterSaveRevision = null;
        }
        await CloseSavedLpnAsync(revision);
    }

    private async Task CloseSavedLpnAsync(long expectedRevision)
    {
        if (!CanEdit || Lpn?.Revision != expectedRevision)
        {
            ErrorLabel.Text = "LPN изменился после сохранения. Проверьте данные перед закрытием.";
            return;
        }
        if (!await ExecuteAsync(async () => Apply(await _process.CloseLpnAsync(
                _order!, _lpnId, expectedRevision))))
            return;
        await FinishCloseAsync();
    }

    private async Task FinishCloseAsync()
    {
        if (_process.LastCloseResult is null) return;
        var result = _process.LastCloseResult;
        if (!result.SourceCheckSucceeded)
            await DisplayAlertAsync("LPN закрыт по плану WMS", "Последняя сверка с 1С не удалась. Проверьте источники ордера.", "Понятно");
        await ReturnToSkuListAsync();
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        if (Lpn is not { Status: MobileLicensePlateNumberStatus.Open } lpn
            || _busy || _process.HasPendingAction || !CanEdit) return;
        if (!await DisplayAlertAsync("Отменить LPN", $"Отменить {lpn.Code} без прихода?", "Отменить", "Назад")) return;
        if (await ExecuteAsync(async () => Apply(await _process.CancelLpnAsync(_order!, _lpnId, lpn.Revision)))
            && Lpn?.Status == MobileLicensePlateNumberStatus.Cancelled)
            await ReturnAfterCancelAsync();
    }

    private async Task<bool> ExecuteAsync(Func<Task> action)
    {
        if (_busy || _process.HasPendingAction) return false;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try { await action(); return true; }
        catch (MobileApiException ex) { await HandleFailureAsync(ex); }
        catch (HttpRequestException) { ErrorLabel.Text = _process.RecoveryMessage; }
        catch (InvalidOperationException ex) { ErrorLabel.Text = ex.Message; }
        finally { SetBusy(false); UpdateRecovery(); await UpdateCameraAsync(); }
        return false;
    }

    private async Task HandleFailureAsync(MobileApiException ex)
    {
        if (!_process.NeedsRefresh)
        {
            _pendingSkuId = null;
            _closeAfterSaveRevision = null;
            if (ex.Code == "request_conflict")
            {
                try { Apply(await _orders.GetAsync(_orderId)); }
                catch (MobileApiException) { }
                catch (HttpRequestException) { }
            }
        }
        ErrorLabel.Text = ex.Message;
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        var action = _process.PendingLabel;
        var succeeded = false;
        SetBusy(true);
        try
        {
            var order = await _process.RetryAsync();
            if (action == "Убрать SKU") ApplyClearedSku(order);
            else Apply(order);
            ErrorLabel.Text = string.Empty;
            succeeded = true;
        }
        catch (MobileApiException ex) { await HandleFailureAsync(ex); }
        catch (HttpRequestException) { ErrorLabel.Text = _process.RecoveryMessage; }
        finally { SetBusy(false); UpdateRecovery(); await UpdateCameraAsync(); }
        if (!succeeded) return;
        if (action == "Добавить SKU" && _pendingSkuId is Guid skuId)
        {
            _pendingSkuId = null;
            await SelectSkuAsync(skuId, true);
        }
        else if (action == "Сохранить LPN")
        {
            if (_closeAfterSaveRevision is long revision)
            {
                _closeAfterSaveRevision = null;
                await CloseSavedLpnAsync(revision);
            }
            else await ReturnToLpnListAsync();
        }
        else if (action == "Закрыть LPN")
            await FinishCloseAsync();
        else if (action == "Отменить LPN")
            await ReturnAfterCancelAsync();
    }

    private async Task ReturnAfterCancelAsync()
    {
        var stack = Navigation.NavigationStack;
        if (_order is not null && stack.Count > 1)
        {
            switch (stack[^2])
            {
                case ReceivingOrderSkuPage skus: skus.Show(_order, _process); break;
                case ReceivingOrderLpnListPage lpns: lpns.Show(_order, _process); break;
                case ReceivingOrderSkuDistributionPage distribution: distribution.UseUpdatedOrder(_order); break;
            }
        }
        await Navigation.PopAsync();
    }

    private async Task ReturnToLpnListAsync()
    {
        var stack = Navigation.NavigationStack.ToArray();
        if (stack.Length > 1 && stack[^2] is ReceivingOrderLpnListPage previous && _order is not null)
        {
            previous.Show(_order, _process);
            await Navigation.PopAsync();
            return;
        }

        if (_order is null) return;
        var section = Array.FindLastIndex(stack, page =>
            page is ReceivingOrderSkuPage or ReceivingOrderLpnListPage);
        if (section < 0) return;

        var list = _services.GetRequiredService<ReceivingOrderLpnListPage>();
        list.Show(_order, _process);
        await Navigation.PushAsync(list);
        foreach (var page in stack.Skip(section))
            Navigation.RemovePage(page);
    }

    private async Task ReturnToSkuListAsync()
    {
        var stack = Navigation.NavigationStack.ToArray();
        if (stack.Length > 1 && stack[^2] is ReceivingOrderSkuPage previous && _order is not null)
        {
            previous.Show(_order, _process);
            await Navigation.PopAsync();
            return;
        }

        if (_order is null) return;
        var section = Array.FindLastIndex(stack, page =>
            page is ReceivingOrderSkuPage or ReceivingOrderLpnListPage);
        if (section < 0) return;

        var list = _services.GetRequiredService<ReceivingOrderSkuPage>();
        list.Show(_order, _process);
        await Navigation.PushAsync(list);
        foreach (var page in stack.Skip(section))
            Navigation.RemovePage(page);
    }

    private void UpdateRecovery()
    {
        RetryButton.IsVisible = _process.HasPendingAction;
        RetryButton.Text = _process.RecoveryButtonText;
        var canEdit = !_busy && !_process.HasPendingAction
            && CanEdit;
        ClearSkuButton.IsEnabled = canEdit;
        CloseButton.IsEnabled = canEdit;
        CancelButton.IsEnabled = canEdit;
        VisibilityButton.IsEnabled = canEdit;
        SearchButton.IsEnabled = canEdit;
        CloseSearchButton.IsEnabled = canEdit;
        ClearSearchButton.IsEnabled = canEdit;
        SkuSearch.IsEnabled = canEdit;
        QuantityPanel.IsEnabled = canEdit;
        ExpirationPicker.IsEnabled = canEdit;
        NavigationPage.SetHasBackButton(this, !_busy && !_process.HasPendingAction);
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }

    private void SetBusy(bool busy)
    {
        Interlocked.Increment(ref _scanGeneration);
        _busy = busy;
        UpdateProgressIndicator();
        UpdateRecovery();
    }

    private void SetSearchBusy(bool busy)
    {
        _searchBusy = busy;
        UpdateProgressIndicator();
    }

    private void UpdateProgressIndicator()
    {
        ProgressIndicator.IsRunning = _busy || _searchBusy;
        ProgressIndicator.IsVisible = ProgressIndicator.IsRunning;
    }

    private async Task UpdateCameraAsync()
    {
        if (_visible && !_busy && !_process.HasPendingAction
            && CanEdit
            && _selectedSkuId is null
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else CameraScannerView.Stop();
    }

    private static string Format(decimal? value) => value?.ToString("0.###") ?? "?";

    private bool TryReadEditedValues(out Guid skuId, out decimal quantity,
        out DateOnly? expiration)
    {
        skuId = _selectedSkuId ?? Guid.Empty;
        expiration = SelectedExpiration();
        if (skuId == Guid.Empty)
        {
            quantity = default;
            ErrorLabel.Text = "Выберите SKU.";
            return false;
        }
        if (!TryReadQuantity(out quantity))
        {
            ErrorLabel.Text = "Введите положительное количество с точностью до трёх знаков.";
            return false;
        }
        var selectedSkuId = skuId;
        if (_order?.Items.FirstOrDefault(x => x.SkuId == selectedSkuId)?.TracksExpirationDate == true
            && expiration is null)
        {
            ErrorLabel.Text = "Выберите дату срока годности.";
            return false;
        }
        if (expiration is DateOnly date && date < DateOnly.FromDateTime(DateTime.UtcNow))
        {
            ErrorLabel.Text = "Срок годности не может быть раньше сегодняшней даты.";
            return false;
        }
        return true;
    }

    private bool TryReadQuantity(out decimal quantity) =>
        decimal.TryParse((QuantityEntry.Text ?? string.Empty).Trim().Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quantity)
        && WarehouseQuantityInput.IsSupported(quantity) && quantity > 0;

    private DateOnly? SelectedExpiration() =>
        ExpirationPanel.IsVisible && ExpirationPicker.Date is DateTime date
            ? DateOnly.FromDateTime(date) : null;

    private bool HasUnsavedChanges(MobileReceivingWorkLpnResponse lpn)
    {
        var item = lpn.Items.SingleOrDefault();
        if (item is null)
            return _selectedSkuId is not null
                && (!string.IsNullOrWhiteSpace(QuantityEntry.Text)
                    || SelectedExpiration() is not null);
        return _selectedSkuId != item.SkuId
            || !TryReadQuantity(out var quantity) || quantity != item.Quantity
            || SelectedExpiration() != item.ExpirationDate;
    }

    private void OnNonScanControlLoaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) AndroidFocus.Suppress(element);
    }
}

public sealed record ReceivingSkuChoiceRow(Guid SkuId, string Name, string? SkuCode, string Details,
    string PlanText, string FactText, string FactDescription, Color FactColor, bool IsInOrder,
    bool IsUnchecked, bool IsMatched, bool IsDifferent)
{
    public bool HasDetails => !string.IsNullOrEmpty(Details);
}
