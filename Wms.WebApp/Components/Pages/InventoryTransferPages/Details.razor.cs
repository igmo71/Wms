using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Inventory.Transfers;

namespace Wms.WebApp.Components.Pages.InventoryTransferPages;

public partial class Details
{
    [Parameter] public Guid Id { get; set; }
    [Inject] private TransferInventoryQueries Queries { get; set; } = null!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;

    private TransferInventoryDetails? _details;
    private string? _errorMessage;
    private bool _isLoading = true;

    protected override async Task OnParametersSetAsync()
    {
        _isLoading = true;
        var principal = (await AuthenticationStateProvider.GetAuthenticationStateAsync()).User;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = userId is null ? null : await Queries.GetDetailsAsync(Id, userId);
        _details = result?.Value;
        _errorMessage = result?.Error?.Message;
        _isLoading = false;
    }
}
