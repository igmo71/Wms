using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Data;
using Wms.Domain;

namespace Wms.WebApp;

internal sealed class CurrentUserWarehouse(
    AuthenticationStateProvider authentication,
    WarehouseQueries warehouses)
{
    public async Task<Warehouse?> ReadAddressedAsync(CancellationToken ct = default)
    {
        var warehouse = await ReadAsync(ct);
        return warehouse is { IsAddressed: true } ? warehouse : null;
    }

    public async Task<Warehouse?> ReadAsync(CancellationToken ct = default)
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        var id = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return id is null ? null : await warehouses.GetDefaultAsync(id, ct);
    }
}
