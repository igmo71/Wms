using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class MainPage : ContentPage
{
    private readonly MobileIdentityClient _identityClient;
    private readonly IMobileSessionStore _sessionStore;
    private readonly MobileWarehouseSelection _warehouseSelection;
    private readonly MobileConnectionDiagnostics _connectionDiagnostics;
    private readonly IServiceProvider _services;
    private string? _connectionDiagnosticsReport;
    private bool _checkingSession;
    private bool _currentUserLoaded;

    public MainPage(
        MobileIdentityClient identityClient,
        IServiceProvider services)
    {
        InitializeComponent();
        _identityClient = identityClient;
        _sessionStore = services.GetRequiredService<IMobileSessionStore>();
        _warehouseSelection = services.GetRequiredService<MobileWarehouseSelection>();
        _connectionDiagnostics = services.GetRequiredService<MobileConnectionDiagnostics>();
        _services = services;

        var settings = services.GetRequiredService<MobileApiSettings>();
        EnvironmentLabel.Text = settings.EnvironmentLabel;
        ScannerDiagnosticsButton.IsVisible = settings.ShowDiagnostics;
        ConnectionDiagnosticsButton.IsVisible = settings.ShowDiagnostics;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_checkingSession)
        {
            return;
        }

        _checkingSession = true;
        try
        {
            var session = await _sessionStore.GetAsync();
            if (session is null)
            {
                ShowLoggedOut();
                return;
            }

            if (!_currentUserLoaded)
            {
                await RestoreCurrentUserAsync();
            }
        }
        finally
        {
            _checkingSession = false;
        }
    }

    private async void OnLoginClicked(object? sender, EventArgs e)
    {
        var email = EmailEntry.Text?.Trim() ?? string.Empty;
        var password = PasswordEntry.Text ?? string.Empty;
        PasswordEntry.Text = string.Empty;

        SetBusy(true);
        StatusLabel.Text = string.Empty;
        try
        {
            ShowLoggedIn(await _identityClient.LoginAsync(email, password));
        }
        catch (MobileApiException exception)
        {
            ShowLoggedOut();
            StatusLabel.Text = exception.Message;
        }
        catch (HttpRequestException exception)
        {
            _connectionDiagnostics.RecordFailure("Вход", exception);
            ShowLoggedOut();
            StatusLabel.Text = "Сервер WMS недоступен.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnLogoutClicked(object? sender, EventArgs e)
    {
        _identityClient.Logout();
        ShowLoggedOut();
        StatusLabel.Text = "Сессия завершена на устройстве.";
    }

    private async void OnInventoryTransferClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<InventoryTransferPage>());

    private async void OnInventoryCountClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<InventoryCountPage>());

    private async void OnStockCorrectionClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<StockCorrectionPage>());

    private async void OnStockInformationClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<StockInformationPage>());

    private async void OnReceivingOrdersClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<ReceivingOrderPage>());

    private async void OnPutawayClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<LicensePlateNumberPutawayPage>());

    private async void OnPickingClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<PickingAssemblyPage>());

    private async void OnReplenishmentsClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<ReplenishmentQueuePage>());

    private async void OnScannerDiagnosticsClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<ScannerDiagnosticsPage>());

    private async void OnConnectionDiagnosticsClicked(object? sender, EventArgs e)
    {
        ConnectionDiagnosticsButton.IsEnabled = false;
        CopyConnectionDiagnosticsButton.IsVisible = false;
        _connectionDiagnosticsReport = null;
        ConnectionDiagnosticsLabel.IsVisible = true;
        ConnectionDiagnosticsLabel.Text = "Проверка подключения…";

        try
        {
            _connectionDiagnosticsReport = await _connectionDiagnostics.RunAsync();
            ConnectionDiagnosticsLabel.Text = _connectionDiagnosticsReport;
            CopyConnectionDiagnosticsButton.IsVisible = true;
        }
        catch (Exception exception)
        {
            ConnectionDiagnosticsLabel.Text =
                $"Не удалось завершить диагностику: {exception.GetType().FullName}: {exception.Message}";
        }
        finally
        {
            ConnectionDiagnosticsButton.IsEnabled = true;
        }
    }

    private async void OnCopyConnectionDiagnosticsClicked(object? sender, EventArgs e)
    {
        if (_connectionDiagnosticsReport is not null)
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                .SetTextAsync(_connectionDiagnosticsReport);
        }
    }

    private async Task RestoreCurrentUserAsync()
    {
        SetBusy(true);
        StatusLabel.Text = string.Empty;

        try
        {
            ShowLoggedIn(await _identityClient.GetCurrentUserAsync());
        }
        catch (MobileApiException exception)
        {
            ShowLoggedOut();
            if (exception.StatusCode != System.Net.HttpStatusCode.Unauthorized)
            {
                StatusLabel.Text = exception.Message;
            }
        }
        catch (HttpRequestException exception)
        {
            _connectionDiagnostics.RecordFailure("Восстановление сессии", exception);
            ShowSessionUnavailable();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowLoggedIn(MobileCurrentUserResponse user)
    {
        _warehouseSelection.Initialize(user);
        _currentUserLoaded = true;
        CurrentUserLabel.Text = user.DisplayName;
        LoginPanel.IsVisible = false;
        SessionPanel.IsVisible = true;
    }

    private void ShowLoggedOut()
    {
        _warehouseSelection.Clear();
        _currentUserLoaded = false;
        LoginPanel.IsVisible = true;
        SessionPanel.IsVisible = false;
        CurrentUserLabel.Text = string.Empty;
    }

    private void ShowSessionUnavailable()
    {
        _currentUserLoaded = false;
        LoginPanel.IsVisible = false;
        SessionPanel.IsVisible = true;
        CurrentUserLabel.Text = "Сессия сохранена";
        StatusLabel.Text = "Сервер WMS недоступен. Повторите действие позже.";
    }

    private void SetBusy(bool isBusy)
    {
        ProgressIndicator.IsVisible = isBusy;
        ProgressIndicator.IsRunning = isBusy;
        LoginButton.IsEnabled = !isBusy;
    }

}
