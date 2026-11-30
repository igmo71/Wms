using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.WarehouseQueueReasonPages;

public partial class Index
{
    private static readonly WarehouseQueueReasonApplicability[] Applicabilities = Enum.GetValues<WarehouseQueueReasonApplicability>();

    [Inject] private WarehouseQueueReasonCatalog Catalog { get; set; } = default!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private ILogger<Index> Logger { get; set; } = default!;

    private IReadOnlyList<WarehouseQueueDiscrepancyReason> _reasons = [];
    private string? _userId;
    private string? _error;
    private bool _includeDeleted;
    private bool _busy;
    private bool _editorOpen;
    private Guid? _editingId;
    private long _revision;
    private string? _name;
    private WarehouseQueueReasonApplicability _applicability;

    protected override async Task OnInitializedAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        _userId = state.User.FindFirstValue(ClaimTypes.NameIdentifier);
        await UpdateCatalogAsync();
    }

    private void OpenNew() => Edit(null);

    private void Edit(WarehouseQueueDiscrepancyReason? reason)
    {
        _editingId = reason?.Id;
        _revision = reason?.OperationalRevision ?? 0;
        _name = reason?.Name;
        _applicability = reason?.Applicability ?? WarehouseQueueReasonApplicability.Both;
        _editorOpen = true;
        _error = null;
    }

    private void CloseEditor() => _editorOpen = false;

    private Task SetIncludeDeletedAsync(bool includeDeleted)
    {
        _includeDeleted = includeDeleted;
        return UpdateCatalogAsync();
    }

    private Task SaveAsync() => UpdateCatalogAsync(
        () => Catalog.SaveAsync(_userId, _editingId, _revision, _name, _applicability), closeEditor: true);

    private Task MarkDeletedAsync(WarehouseQueueDiscrepancyReason reason) => UpdateCatalogAsync(
        () => Catalog.MarkDeletedAsync(_userId, reason.Id, reason.OperationalRevision),
        closeEditor: _editingId == reason.Id);

    private async Task UpdateCatalogAsync(Func<Task<OperationResult>>? command = null, bool closeEditor = false)
    {
        if (_busy)
            return;
        _busy = true;
        _error = null;
        var failureMessage = "Не удалось загрузить причины расхождений.";
        try
        {
            if (command is not null)
            {
                failureMessage = "Не удалось изменить причину расхождения.";
                var result = await command();
                if (!result.IsSuccess)
                {
                    _error = result.Error!.Message;
                    if (result.Error.Type != OperationErrorType.Conflict)
                        return;
                }
                else if (closeEditor)
                {
                    CloseEditor();
                }
            }

            failureMessage = "Не удалось загрузить причины расхождений.";
            var listed = await Catalog.ListAsync(_userId, _includeDeleted);
            _reasons = listed.Value ?? [];
            _error ??= listed.Error?.Message;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to update the warehouse queue reason catalog.");
            _error = failureMessage;
        }
        finally
        {
            _busy = false;
        }
    }

    private static string ApplicabilityLabel(WarehouseQueueReasonApplicability applicability) => applicability switch
    {
        WarehouseQueueReasonApplicability.Receiving => "Приёмка",
        WarehouseQueueReasonApplicability.Shipping => "Отгрузка",
        WarehouseQueueReasonApplicability.Both => "Приёмка и отгрузка",
        _ => "—"
    };
}
