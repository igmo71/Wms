using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Commands;
using Wms.Application.LicensePlateNumbers;
using Wms.Data;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.LicensePlateNumberPages;

public partial class Index
{
    [Inject] private IssueLicensePlateNumberBatch IssueBatch { get; set; } = null!;
    [Inject] private LicensePlateNumberQueries Labels { get; set; } = null!;
    [Inject] private ApplicationUserQueryService Users { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;
    private MudTable<IGrouping<Guid, LicensePlateNumber>> _table = null!;
    private int _quantity = 10;
    private bool _busy;
    private bool InputsLocked => _busy || _pending is not null;
    private (int Quantity, CommandContext Context)? _pending;
    private bool _issued;
    private string? _error;
    private string? _search;
    private bool _includeClosed;
    private IReadOnlyDictionary<string, string> _userNames = new Dictionary<string, string>();

    private async Task<TableData<IGrouping<Guid, LicensePlateNumber>>> LoadAsync(TableState state, CancellationToken ct)
    {
        var result = await Labels.ListByBatchAsync(_search, _includeClosed, state.Page * state.PageSize, state.PageSize, ct);
        _userNames = await Users.GetUserNamesAsync(result.Items.Select(x => x.Batch.IssuedBy), ct);
        return new() { Items = result.Items.GroupBy(x => x.BatchId), TotalItems = result.TotalBatches };
    }

    private string UserName(string id) => _userNames.TryGetValue(id, out var name) ? name : id;
    private Task SearchAsync(string? value)
    {
        _search = value;
        return ReloadFirstPageAsync();
    }

    private Task OnIncludeClosedChangedAsync(bool includeClosed)
    {
        _includeClosed = includeClosed;
        return ReloadFirstPageAsync();
    }

    private Task ReloadFirstPageAsync()
    {
        if (_table.CurrentPage == 0)
            return _table.ReloadServerData();

        _table.NavigateTo(Page.First);
        return Task.CompletedTask;
    }

    private async Task IssueAsync()
    {
        if (InputsLocked) return;
        _busy = true;
        try
        {
            var user = (await Authentication.GetAuthenticationStateAsync()).User;
            _pending = (_quantity, new(Guid.NewGuid(), user.FindFirstValue(ClaimTypes.NameIdentifier) ?? ""));
        }
        finally { _busy = false; }
        await ExecuteAsync();
    }

    private async Task ExecuteAsync()
    {
        if (_busy || _pending is not { } attempt) return;
        _busy = true;
        _error = null;
        _issued = false;
        try
        {
            var result = await IssueBatch.ExecuteAsync(attempt.Quantity, attempt.Context);
            _pending = null;
            _issued = result.IsSuccess;
            if (!_issued)
                _error = result.Error!.Message;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "LPN label issuance failed for request {RequestId}", attempt.Context.RequestId);
            _error = "Результат выпуска неизвестен. Нажмите «Повторить выпуск»: исходное количество сохранено, второй пакет не появится.";
        }
        finally { _busy = false; }

        if (_issued)
        {
            _search = null;
            try { await ReloadFirstPageAsync(); }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Failed to refresh issued LPN labels");
                _error = "Пакет выпущен, но список не обновился. Обновите страницу для печати.";
            }
        }
    }
}
