using System.Text.Json;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class MainPage : ContentPage
{
    private readonly MobileIdentityClient _identityClient;
    private readonly IMobileSessionStore _sessionStore;
    private readonly MobileWarehouseSelection _warehouseSelection;
    private readonly MobileMenuCounts _menuCounts;
    private readonly MobileConnectionDiagnostics _connectionDiagnostics;
    private readonly IServiceProvider _services;
    private string? _connectionDiagnosticsReport;
    private CancellationTokenSource? _menuCountsRefresh;
    private bool _checkingSession;
    private bool _currentUserLoaded;
    private bool _homeVisible;
    private bool _checkingUpdate;
    private bool _downloadingUpdate;

    public MainPage(
        MobileIdentityClient identityClient,
        IServiceProvider services)
    {
        InitializeComponent();
        _identityClient = identityClient;
        _sessionStore = services.GetRequiredService<IMobileSessionStore>();
        _warehouseSelection = services.GetRequiredService<MobileWarehouseSelection>();
        _menuCounts = new MobileMenuCounts(services.GetRequiredService<MobileReferenceDataClient>(),
            _warehouseSelection, services.GetRequiredService<CachedMobileSessionStore>());
        _connectionDiagnostics = services.GetRequiredService<MobileConnectionDiagnostics>();
        _services = services;

        var appInfo = AppInfo.Current;
        ApplicationVersionLabel.Text = $"Версия {appInfo.VersionString} (сборка {appInfo.BuildString})";

        var settings = services.GetRequiredService<MobileApiSettings>();
        EnvironmentLabel.Text = settings.VisibleEnvironmentLabel ?? string.Empty;
        EnvironmentLabel.IsVisible = settings.VisibleEnvironmentLabel is not null;
        ScannerDiagnosticsButton.IsVisible = settings.ShowDiagnostics;
        ConnectionDiagnosticsButton.IsVisible = settings.ShowDiagnostics;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _homeVisible = true;
        _ = RefreshUpdateAsync();
        if (_checkingSession || ProgressIndicator.IsRunning)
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
                await LoadLoginAccountsAsync();
                return;
            }

            if (!_currentUserLoaded)
            {
                await RestoreCurrentUserAsync();
                if (LoginPanel.IsVisible)
                {
                    await LoadLoginAccountsAsync();
                }
            }
        }
        finally
        {
            _checkingSession = false;
        }

        await RefreshMenuCountsAsync();
    }

    protected override void OnDisappearing()
    {
        _homeVisible = false;
        _menuCountsRefresh?.Cancel();
        base.OnDisappearing();
    }

    internal async Task RefreshUpdateAsync()
    {
        if (_checkingUpdate || _downloadingUpdate || !MobileUpdate.IsProduction)
            return;

        _checkingUpdate = true;
        UpdateWmsButton.IsEnabled = false;
        try
        {
            UpdateWmsButton.IsVisible = await MobileUpdate.FindAsync() is not null;
        }
        catch (Exception exception) when (MobileUpdate.IsDownloadError(exception))
        {
            UpdateWmsButton.IsVisible = false;
        }
        finally
        {
            UpdateWmsButton.IsEnabled = true;
            _checkingUpdate = false;
        }
    }

    private async void OnUpdateWmsClicked(object? sender, EventArgs e)
    {
        if (_checkingUpdate || _downloadingUpdate)
            return;

        _downloadingUpdate = true;
        UpdateWmsButton.IsEnabled = false;
        UpdateWmsButton.Text = "Загрузка APK…";
        try
        {
            var update = await MobileUpdate.FindAsync();
            if (update is null)
            {
                UpdateWmsButton.IsVisible = false;
                return;
            }

            var path = await MobileUpdate.DownloadAsync(update);
            if (_homeVisible && !await Launcher.Default.OpenAsync(new OpenFileRequest("Обновление WMS",
                new ReadOnlyFile(path, "application/vnd.android.package-archive"))))
                throw new IOException("Android did not open the APK installer.");
        }
        catch (Exception exception) when (MobileUpdate.IsDownloadError(exception)
            || exception is Android.Content.ActivityNotFoundException)
        {
            if (_homeVisible)
                await DisplayAlertAsync("Обновление WMS",
                    "Не удалось скачать или открыть APK. Проверьте Wi-Fi и попробуйте ещё раз.", "ОК");
        }
        finally
        {
            UpdateWmsButton.Text = "Обновление WMS";
            UpdateWmsButton.IsEnabled = true;
            _downloadingUpdate = false;
        }
    }

    private async void OnReloadAccountsClicked(object? sender, EventArgs e) =>
        await LoadLoginAccountsAsync();

    private async Task LoadLoginAccountsAsync()
    {
        SetBusy(true);
        StatusLabel.Text = string.Empty;
        AccountPicker.ItemsSource = null;
        try
        {
            AccountPicker.ItemsSource = await _identityClient.GetLoginAccountsAsync();
            if (AccountPicker.Items.Count == 0)
            {
                StatusLabel.Text = "Нет доступных учётных записей.";
            }
        }
        catch (MobileApiException exception)
        {
            StatusLabel.Text = exception.Message;
        }
        catch (HttpRequestException exception)
        {
            _connectionDiagnostics.RecordFailure("Загрузка списка пользователей", exception);
            StatusLabel.Text = "Не удалось загрузить список пользователей.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnLoginClicked(object? sender, EventArgs e)
    {
        if (AccountPicker.SelectedItem is not MobileLoginAccount account)
        {
            StatusLabel.Text = "Выберите своё имя.";
            return;
        }

        var password = PasswordEntry.Text ?? string.Empty;
        if (password.Length == 0)
        {
            StatusLabel.Text = "Введите пароль.";
            return;
        }

        PasswordEntry.Text = string.Empty;

        SetBusy(true);
        StatusLabel.Text = string.Empty;
        try
        {
            ShowLoggedIn(await _identityClient.LoginAsync(account.Email, password));
        }
        catch (MobileApiException exception)
        {
            ShowLoggedOut();
            StatusLabel.Text = exception.Message;
        }
        catch (HttpRequestException exception)
        {
            _connectionDiagnostics.RecordFailure("Вход", exception);
            if (await _sessionStore.GetAsync() is not null)
                ShowSessionUnavailable();
            else
            {
                ShowLoggedOut();
                StatusLabel.Text = "Не удалось подтвердить вход. Повторите попытку.";
            }
        }
        finally
        {
            SetBusy(false);
        }

        await RefreshMenuCountsAsync();
    }

    private async void OnLogoutClicked(object? sender, EventArgs e)
    {
        _identityClient.Logout();
        ShowLoggedOut();
        await LoadLoginAccountsAsync();
        if (AccountPicker.Items.Count > 0)
        {
            StatusLabel.Text = "Сессия завершена на устройстве.";
        }
    }

    private async void OnInventoryTransferClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<InventoryTransferPage>());

    private async void OnInventoryCountClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(_services.GetRequiredService<InventoryCountPage>());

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

    private async void OnRefreshProfileClicked(object? sender, EventArgs e)
    {
        if (ProgressIndicator.IsRunning) return;
        await RestoreCurrentUserAsync();
        if (LoginPanel.IsVisible) await LoadLoginAccountsAsync();
        else await RefreshMenuCountsAsync();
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
        ProfileRecoveryPanel.IsVisible = false;
        _currentUserLoaded = true;
        CurrentUserLabel.Text = user.DisplayName;
        LoginPanel.IsVisible = false;
        SessionPanel.IsVisible = true;
    }

    private void ShowLoggedOut()
    {
        ClearMenuCounts();
        _warehouseSelection.Clear();
        _currentUserLoaded = false;
        ProfileRecoveryPanel.IsVisible = false;
        LoginPanel.IsVisible = true;
        SessionPanel.IsVisible = false;
        CurrentUserLabel.Text = string.Empty;
    }

    private void ShowSessionUnavailable()
    {
        _currentUserLoaded = false;
        LoginPanel.IsVisible = false;
        SessionPanel.IsVisible = false;
        ProfileRecoveryPanel.IsVisible = true;
        CurrentUserLabel.Text = "Сессия сохранена";
        StatusLabel.Text = "Не удалось загрузить данные пользователя. Обновите данные.";
    }

    private async Task RefreshMenuCountsAsync()
    {
        if (!_homeVisible || !_currentUserLoaded)
            return;

        ClearMenuCounts();
        using var refresh = new CancellationTokenSource();
        _menuCountsRefresh = refresh;
        var ct = refresh.Token;
        try
        {
            await _menuCounts.RefreshAsync(counts =>
            {
                SetMenuCount(ReceivingButton, ReceivingCountLabel, counts.Receiving);
                SetMenuCount(PickingButton, PickingCountLabel, counts.Picking);
                SetMenuCount(ReplenishmentButton, ReplenishmentCountLabel, counts.Replenishment);
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception) when (exception is MobileApiException or HttpRequestException or JsonException or IOException)
        {
            // Keep the menu usable without counts when either read fails.
        }
        finally
        {
            if (_menuCountsRefresh == refresh)
                _menuCountsRefresh = null;
        }
    }

    private void ClearMenuCounts()
    {
        _menuCountsRefresh?.Cancel();
        SetMenuCount(ReceivingButton, ReceivingCountLabel, 0);
        SetMenuCount(PickingButton, PickingCountLabel, 0);
        SetMenuCount(ReplenishmentButton, ReplenishmentCountLabel, 0);
    }

    private static void SetMenuCount(Button button, Label label, int count)
    {
        label.Text = count > 0 ? count.ToString() : string.Empty;
        label.IsVisible = count > 0;
        SemanticProperties.SetDescription(button,
            count > 0 ? $"{button.Text}. Активных операций: {label.Text}" : button.Text);
    }

    private void SetBusy(bool isBusy)
    {
        ProgressIndicator.IsVisible = isBusy;
        ProgressIndicator.IsRunning = isBusy;
        ProfileRecoveryPanel.IsEnabled = !isBusy;
        AccountPicker.IsEnabled = !isBusy && AccountPicker.Items.Count > 0;
        PasswordEntry.IsEnabled = AccountPicker.IsEnabled;
        LoginButton.IsEnabled = AccountPicker.IsEnabled;
        ReloadAccountsButton.IsVisible = !isBusy && AccountPicker.Items.Count == 0;
    }

}
