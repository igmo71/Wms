using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Inventory.Transfers;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryTransferPages;

public partial class Details
{
    [Parameter] public Guid Id { get; set; }

    [Inject] private TransferInventoryQueries Queries { get; set; } = null!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;

    private InventoryTransfer? _transfer;
    private IReadOnlyList<InventoryMovement> _movements = [];
    private IReadOnlyList<TransferStockGroup> _transitBalances = [];
    private string? _errorMessage;
    private bool _isLoading = true;
    private IReadOnlyDictionary<string, string> _userNames = new Dictionary<string, string>();

    protected override async Task OnParametersSetAsync()
    {
        _isLoading = true;
        var principal = (await AuthenticationStateProvider.GetAuthenticationStateAsync()).User;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = userId is null ? null : await Queries.GetDetailsAsync(Id, userId, allowManager: true);
        _errorMessage = result?.Error?.Message;
        _transfer = result?.Value?.Transfer;
        _movements = result?.Value?.Movements ?? [];
        _transitBalances = result?.Value?.TransitBalances ?? [];
        _userNames = result?.Value?.UserNames ?? new Dictionary<string, string>();
        _isLoading = false;
    }

    private static string FormatDateTimeOffset(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";

    private static string FormatQuantity(decimal value) => value.ToString("N3");

    private static string FormatExpiration(DateOnly? date) => date?.ToString("dd.MM.yyyy") ?? "Неизвестен";

    private string GetUserName(string? userId) => string.IsNullOrWhiteSpace(userId)
        ? "—"
        : _userNames.TryGetValue(userId, out var userName)
            ? userName
            : "Пользователь не найден";

    private double KnownPlacedWeightKg => _movements
        .Where(IsPlacedInStorage)
        .Sum(x => x.WeightKg ?? 0);

    private bool IsPlacedWeightComplete => _movements
        .Where(IsPlacedInStorage)
        .All(x => x.Quantity == 0 || x.WeightKg.HasValue);

    private static bool IsPlacedInStorage(InventoryMovement movement) =>
        movement.DestinationStorageLocation?.Zone?.Type is ZoneType.Storage or ZoneType.Reserve;
}
