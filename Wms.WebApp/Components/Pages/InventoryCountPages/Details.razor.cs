using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Commands;
using Wms.Application.Inventory.Counts;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryCountPages;

public partial class Details : IDisposable
{
    [Parameter] public Guid Id { get; set; }
    [Inject] private GetInventoryCountReport Report { get; set; } = null!;
    [Inject] private InventoryCountCommandService CountCommands { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private ILogger<Details> Logger { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private InventoryCountReportDetail? _detail;
    private PendingDeletion? _pendingDeletion;
    private bool _isLoading;
    private bool _isBusy;
    private bool _isConfirming;
    private bool _disposed;
    private int _version;
    private string? _readError;
    private string? _operationError;

    private bool IsDraft => _detail?.Count.Status == InventoryCountStatus.Draft;
    private bool InputsLocked => _isLoading || _isBusy || _isConfirming || _pendingDeletion is not null;
    private string BackUrl => InventoryCountReportNavigation.BackUrl(new Uri(Navigation.Uri));

    private IReadOnlyList<InventoryCountItem> SortedItems => _detail?.Count.Items
        .OrderBy(x => x.StockKeepingUnit?.Name ?? x.StockKeepingUnitId.ToString(), StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(x => x.LineNumber).ToArray() ?? [];

    protected override Task OnParametersSetAsync()
    {
        if (_pendingDeletion is { } pending && pending.CountId != Id)
        {
            _pendingDeletion = null;
            _operationError = null;
        }
        if (_detail?.Count.Id != Id)
            _detail = null;
        return ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        var version = ++_version;
        var id = Id;
        _isLoading = true;
        _readError = null;
        try
        {
            var userId = await GetUserIdAsync();
            var result = await Report.ReadDetailAsync(userId, id, _lifetime.Token);
            if (_disposed || version != _version || Id != id)
                return;
            _detail = result.IsSuccess ? result.Value : null;
            if (!result.IsSuccess)
                _readError = result.Error!.Message;
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && version == _version && Id == id)
            {
                Logger.LogError(exception, "Failed to load inventory count {InventoryCountId}.", id);
                _detail = null;
                _readError = "Не удалось загрузить инвентаризацию.";
            }
        }
        finally
        {
            if (!_disposed && version == _version)
                _isLoading = false;
        }
    }

    private async Task DeleteDraftAsync()
    {
        if (InputsLocked || !IsDraft)
            return;
        var countId = Id;
        var returnUrl = BackUrl;
        _isConfirming = true;
        _operationError = null;
        bool? confirmed;
        try
        {
            confirmed = await DialogService.ShowMessageBoxAsync("Удалить черновик",
                "Введённые данные инвентаризации будут удалены, а её удержание ячейки снято.",
                yesText: "Удалить", cancelText: "Оставить");
        }
        finally
        {
            _isConfirming = false;
        }

        if (confirmed != true || _disposed || Id != countId)
            return;

        var userId = await GetUserIdAsync();
        if (string.IsNullOrWhiteSpace(userId))
        {
            _operationError = "Не удалось определить текущего пользователя.";
            return;
        }
        if (Id != countId || _disposed)
            return;

        _pendingDeletion = new(countId, new CommandContext(Guid.NewGuid(), userId), returnUrl);
        await RetryAsync();
    }

    private async Task RetryAsync()
    {
        if (_isBusy || _pendingDeletion is not { } pending)
            return;
        _isBusy = true;
        _operationError = null;

        try
        {
            if (await GetUserIdAsync() != pending.Context.UserId)
            {
                _operationError = "Повторите операцию под сотрудником, который её начал.";
                return;
            }

            var result = await CountCommands.DeleteDraftAsManagerAsync(pending.CountId, pending.Context);
            if (_disposed || _pendingDeletion != pending)
                return;

            if (result.IsSuccess)
            {
                _pendingDeletion = null;
                Navigation.NavigateTo(pending.ReturnUrl);
                return;
            }

            _operationError = result.Error?.Message ?? "Не удалось удалить черновик.";
            if (result.Error?.Type != OperationErrorType.Failure)
            {
                _pendingDeletion = null;
                await ReloadAsync();
            }
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to delete inventory count {InventoryCountId}.", pending.CountId);
            if (!_disposed && _pendingDeletion == pending)
                _operationError = "Результат удаления неизвестен. Повторите операцию.";
        }
        finally
        {
            if (!_disposed)
                _isBusy = false;
        }
    }

    private async Task<string?> GetUserIdAsync() =>
        (await Authentication.GetAuthenticationStateAsync()).User.FindFirstValue(ClaimTypes.NameIdentifier);

    private string FormatDate(DateTimeOffset? value) =>
        value is DateTimeOffset date ? Report.ToLocalTime(date).ToString("dd.MM.yyyy HH:mm") : "—";

    private string FormatExpiration(InventoryCountItem item) =>
        item.ExpirationDate?.ToString("dd.MM.yyyy")
        ?? (item.StockKeepingUnit is { } sku && _detail is { } detail
            && InventoryCountCommandService.RequiresExpiration(detail.Count, sku, item.ExpirationDate)
                ? "Неизвестен" : "—");

    private static string FormatQuantity(decimal? quantity) => quantity?.ToString("0.###") ?? "—";
    private static string FormatDifference(decimal? difference) => difference?.ToString("+0.###;-0.###;0") ?? "—";
    private string UserName(string? id) => _detail?.UserName(id) ?? "—";

    private static string EventLabel(InventoryCountReportAudit entry) => entry.EventType switch
    {
        "inventory-count.start" => entry.Resumed ? "Продолжение пересчёта" : "Открытие",
        "inventory-count.scan" => "Сканирование товара",
        "inventory-count.set-group" => "Ввод факта товарной группы",
        "inventory-count.set-quantity" => "Изменение факта",
        "inventory-count.remove-item" => "Удаление добавленной позиции",
        "inventory-count.post" => "Проведение",
        "inventory-count.delete-draft" => "Удаление черновика",
        "inventory-count.manager-delete-draft" => "Удаление черновика менеджером",
        _ => entry.EventType
    };

    private InventoryCountReportAudit? AuditSkuEntry(InventoryCountReportAudit entry) =>
        entry.SkuId.HasValue ? entry
            : _detail?.Audit.LastOrDefault(x => x.ItemId.HasValue && x.ItemId == entry.ItemId
                && x.SkuId.HasValue && x.OccurredAtUtc <= entry.OccurredAtUtc);

    private string? AuditSkuCode(InventoryCountReportAudit entry) =>
        AuditSkuEntry(entry)?.SkuId is Guid skuId ? _detail?.AuditSkuCodes.GetValueOrDefault(skuId) : null;

    private string AuditItem(InventoryCountReportAudit entry)
    {
        if (_detail is null)
            return "—";

        var recorded = AuditSkuEntry(entry);
        if (recorded?.SkuId is not Guid skuId)
            return entry.ItemId?.ToString() ?? "—";
        var skuName = _detail.AuditSkuNames.GetValueOrDefault(skuId, skuId.ToString());
        var expiration = recorded.ExpirationDate?.ToString("dd.MM.yyyy");
        return expiration is null ? skuName : $"{skuName} · {expiration}";
    }

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private sealed record PendingDeletion(Guid CountId, CommandContext Context, string ReturnUrl);
}
