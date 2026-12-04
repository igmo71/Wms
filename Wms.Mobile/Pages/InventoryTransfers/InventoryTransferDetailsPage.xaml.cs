using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class InventoryTransferDetailsPage : ContentPage
{
    private readonly MobileInventoryTransferClient _transferClient;
    private readonly MobileReferenceDataClient _referenceDataClient;
    private readonly IOperationalBarcodeScanner _scanner;
    private MobileInventoryTransferSummaryResponse _transfer;
    private IReadOnlyList<MobileInventoryTransferSkuBalanceResponse> _transitBalances = [];
    private Guid? _highlightMovementId;
    private Guid? _pendingCompleteRequestId;
    private bool _busy;
    private bool _detailsLoaded;

    private bool CanMove => !_busy && _detailsLoaded
        && _pendingCompleteRequestId is null
        && _transfer.Status != MobileInventoryTransferStatus.Completed;

    private bool CanComplete => !_busy && _detailsLoaded
        && _transfer.Status == MobileInventoryTransferStatus.InProgress
        && _transitBalances.Count == 0;

    public InventoryTransferDetailsPage(
        MobileInventoryTransferClient transferClient,
        MobileReferenceDataClient referenceDataClient,
        IOperationalBarcodeScanner scanner,
        MobileInventoryTransferSummaryResponse transfer)
    {
        InitializeComponent();
        _transferClient = transferClient;
        _referenceDataClient = referenceDataClient;
        _scanner = scanner;
        _transfer = transfer;
        DocumentPageTitle.Set(HeaderTitleLabel, "Перемещение", transfer.Number);
        Title = $"Перемещение · {transfer.Number}";
        ShowTransferHeader();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_busy)
            return;

        _detailsLoaded = false;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            var details = await _transferClient.GetAsync(_transfer.Id);
            _transfer = details.Transfer;
            _transitBalances = details.TransitBalances;
            _detailsLoaded = true;
            OperatorLabel.Text = details.OperatorDisplayName ?? "—";
            ShowTransferHeader();
            ShowTransitBalances();

            var items = details.Movements.Select(MapMovement).ToList();
            BindableLayout.SetItemsSource(MovementsLayout, items);
            EmptyHistoryLabel.IsVisible = items.Count == 0;
            MovementsTitleLabel.Text = $"Движения · {items.Count}";
        }
        catch (MobileApiException exception)
        {
            ErrorLabel.Text = exception.Message;
            ClearDetails();
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Сервер WMS недоступен.";
            ClearDetails();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ClearDetails()
    {
        _transitBalances = [];
        TransitBalancesLayout.Children.Clear();
        BindableLayout.SetItemsSource(MovementsLayout, null);
        EmptyTransitContentsLabel.IsVisible = false;
        EmptyHistoryLabel.IsVisible = false;
        MovementsTitleLabel.Text = "Движения";
        OperatorLabel.Text = "—";
    }

    private async void OnAddMovementClicked(object? sender, EventArgs e)
    {
        if (_transfer.Mode == MobileInventoryTransferMode.Direct)
        {
            await OpenDirectMovementAsync();
        }
        else
        {
            await OpenTransitMovementAsync(TransitInventoryTransferMovementMode.Pick);
        }
    }

    private async void OnPutFromTransitClicked(object? sender, EventArgs e) =>
        await OpenTransitMovementAsync(TransitInventoryTransferMovementMode.Put);

    private async Task OpenDirectMovementAsync()
    {
        if (!CanMove || _transfer.Mode != MobileInventoryTransferMode.Direct)
        {
            return;
        }

        _highlightMovementId = null;
        await Navigation.PushAsync(new DirectInventoryTransferPage(
            _transferClient,
            _referenceDataClient,
            _scanner,
            _transfer,
            OnMovementCompleted));
    }

    private async Task OpenTransitMovementAsync(
        TransitInventoryTransferMovementMode mode,
        MobileInventoryTransferSkuBalanceResponse? selectedSku = null)
    {
        if (!CanMove
            || _transfer.Mode != MobileInventoryTransferMode.Transit
            || (mode == TransitInventoryTransferMovementMode.Put && _transitBalances.Count == 0))
        {
            return;
        }

        _highlightMovementId = null;
        await Navigation.PushAsync(new TransitInventoryTransferMovementPage(
            _transferClient,
            _referenceDataClient,
            _scanner,
            _transfer,
            mode,
            _transitBalances,
            selectedSku,
            OnMovementCompleted));
    }

    private void OnMovementCompleted(MobileTransferMovementResult movement) => _highlightMovementId = movement.MovementId;

    private async void OnCompleteTransferClicked(object? sender, EventArgs e)
    {
        if (!CanComplete)
        {
            return;
        }

        if (_pendingCompleteRequestId is null)
        {
            var confirmed = await DisplayAlertAsync(
                "Завершить документ?",
                $"Перемещение {_transfer.Number} больше нельзя будет изменить.",
                "Завершить",
                "Отмена");
            if (!confirmed)
            {
                return;
            }

            _pendingCompleteRequestId = Guid.NewGuid();
        }

        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            await _transferClient.CompleteAsync(
                _transfer.Id,
                _pendingCompleteRequestId.Value);
            _pendingCompleteRequestId = null;
            await DisplayAlertAsync(
                "Документ завершён",
                $"Перемещение {_transfer.Number} успешно завершено.",
                "К списку");
            await Navigation.PopAsync();
        }
        catch (MobileApiException exception)
        {
            _pendingCompleteRequestId = null;
            CompleteTransferButton.Text = "Завершить";
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Ответ сервера не получен. Нажмите «Повторить».";
            CompleteTransferButton.Text = "Повторить";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        try
        {
            await LoadAsync();
        }
        finally
        {
            HistoryRefreshView.IsRefreshing = false;
        }
    }

    private void SetBusy(bool isBusy)
    {
        _busy = isBusy;
        ProgressIndicator.IsRunning = isBusy && !HistoryRefreshView.IsRefreshing;
        ProgressIndicator.IsVisible = ProgressIndicator.IsRunning;
        SetAvailableActions();
    }

    private void SetAvailableActions()
    {
        AddMovementButton.IsEnabled = CanMove;
        PutFromTransitButton.IsEnabled = CanMove && _transitBalances.Count > 0;
        CompleteTransferButton.IsEnabled = CanComplete;
    }

    private void ShowTransferHeader()
    {
        TransferStatusLabel.Text = InventoryTransferDisplay.Status(_transfer.Status);

        var hasTransit = _transfer.Mode == MobileInventoryTransferMode.Transit;
        TransitContentsSection.IsVisible = hasTransit && _transfer.Status != MobileInventoryTransferStatus.Completed;
        PutFromTransitButton.IsVisible = hasTransit;
        AddMovementButton.Text = hasTransit ? "В транзит" : "+ Движение";
        SemanticProperties.SetDescription(AddMovementButton, hasTransit ? "В транзит" : "Добавить движение");
        Grid.SetRow(CompleteTransferButton, hasTransit ? 1 : 0);
        Grid.SetColumn(CompleteTransferButton, hasTransit ? 0 : 1);
        Grid.SetColumnSpan(CompleteTransferButton, hasTransit ? 2 : 1);

        SetAvailableActions();
    }

    private void ShowTransitBalances()
    {
        TransitBalancesLayout.Children.Clear();
        TransitContentsTitleLabel.Text =
            $"Содержимое транзитной ячейки · {_transitBalances.Count}";
        EmptyTransitContentsLabel.IsVisible = _transitBalances.Count == 0;

        foreach (var balance in _transitBalances)
        {
            var layout = new Grid { ColumnSpacing = 8 };
            layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var nameLabel = new Label
            {
                Text = $"{balance.SkuName}\n{InventoryTransferDisplay.Expiration(balance.ExpirationDate)}",
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            };
            var quantityLabel = new Label
            {
                Text = $"{balance.Quantity:0.###} {InventoryTransferDisplay.Unit(balance.UnitOfMeasure)}",
                FontAttributes = FontAttributes.Bold
            };
            Grid.SetColumn(quantityLabel, 1);
            layout.Children.Add(nameLabel);
            layout.Children.Add(quantityLabel);

            var card = new Border { Padding = 9, Content = layout };
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await OpenTransitMovementAsync(
                TransitInventoryTransferMovementMode.Put,
                balance);
            card.GestureRecognizers.Add(tap);
            TransitBalancesLayout.Children.Add(card);
        }
    }

    private MovementListItem MapMovement(MobileInventoryTransferMovementResponse movement)
    {
        var highlighted = movement.MovementId == _highlightMovementId;
        return new MovementListItem(
            $"{movement.SkuName} · {InventoryTransferDisplay.Expiration(movement.ExpirationDate)}",
            $"{movement.Source.Address} → {movement.Destination.Address}",
            $"{movement.PostedAtUtc.ToLocalTime():dd.MM HH:mm}",
            $"{movement.Quantity:0.###}",
            InventoryTransferDisplay.Unit(movement.UnitOfMeasure),
            highlighted ? Colors.Green : Color.FromArgb("#D4D4D4"),
            highlighted ? 3 : 1);
    }

    private void OnActionButtonLoaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
        {
            AndroidFocus.Suppress(element);
        }
    }

    private sealed record MovementListItem(
        string SkuName,
        string Route,
        string PostedAt,
        string Quantity,
        string Unit,
        Color BorderColor,
        double BorderThickness);
}
