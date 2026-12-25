using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

internal sealed class MobileMenuCounts(MobileReferenceDataClient client, MobileWarehouseSelection selection,
    CachedMobileSessionStore sessions)
{
    public async Task RefreshAsync(Action<MobileQueueCountsResponse> show, CancellationToken ct)
    {
        if (selection.CurrentUserId is null || sessions.SessionRevision is not long session) return;
        var revision = selection.Revision;
        var warehouses = await client.GetWarehousesAsync(ct);
        if (!IsCurrent()) return;

        var (index, _) = selection.Resolve(warehouses);
        if (index < 0) return;
        revision = selection.Revision;
        var counts = await client.GetQueueCountsAsync(warehouses[index].Id, ct);
        if (IsCurrent()) show(counts);

        bool IsCurrent() => !ct.IsCancellationRequested && revision == selection.Revision
            && session == sessions.SessionRevision;
    }
}
