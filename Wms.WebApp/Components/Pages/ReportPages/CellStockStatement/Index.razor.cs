using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.ReportPages.CellStockStatement;

public partial class Index : IDisposable
{
    [Inject] private GetCellStockStatement Report { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyCollection<ZoneType> _zoneTypes = [ZoneType.Reserve, ZoneType.Storage];
    private IReadOnlyList<CellStockWarehouse> _warehouses = [];
    private IReadOnlyList<CellStockSku> _selectedSkus = [];
    private string? _userId;
    private DateTime? _from;
    private DateTime? _to;
    private Guid? _warehouseId;
    private CellStockLocation? _location;
    private CellStockStatementMode? _mode = CellStockStatementMode.Statement;
    private CellStockClosingFilter? _closingFilter = CellStockClosingFilter.Any;
    private CellStockStatementResult? _report;
    private IReadOnlyList<StatementGridRow> _statementRows = [];
    private CancellationTokenSource? _reportRequest;
    private string? _warehouseError;
    private string? _reportError;
    private bool _loadingWarehouses;
    private bool IsEmptyMode => _mode == CellStockStatementMode.EmptyCells;
    private string SkuSelectionLabel => _selectedSkus.Count switch
    {
        0 => "Все SKU",
        1 => CellStockSkuPicker.Label(_selectedSkus[0]),
        _ => $"Выбрано SKU: {_selectedSkus.Count}"
    };
    private string LocationSelectionLabel => _location is not null ? CellStockLocationPicker.Label(_location)
        : _warehouseId is not null ? "Весь склад" : "Выберите склад";

    protected override Task OnInitializedAsync()
    {
        _from = _to = Report.Today.ToDateTime(TimeOnly.MinValue);
        return LoadWarehousesAsync();
    }

    private async Task LoadWarehousesAsync()
    {
        _loadingWarehouses = true;
        _warehouseError = null;
        var ct = _lifetime.Token;

        try
        {
            var authentication = await Authentication.GetAuthenticationStateAsync();
            _userId = authentication.User.FindFirstValue(ClaimTypes.NameIdentifier);
            var result = await Report.ReadWarehousesAsync(_userId, ct);
            if (!result.IsSuccess)
            {
                _warehouseError = result.Error!.Message;
                return;
            }

            _warehouses = result.Value!;
            var preferred = await CurrentUserWarehouse.ReadAsync(ct);
            if (preferred is not null && _warehouses.Any(x => x.Id == preferred.Id))
                ChangeWarehouse(preferred.Id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to load warehouses for the cell stock statement.");
            _warehouseError = "Не удалось загрузить список складов.";
        }
        finally
        {
            _loadingWarehouses = false;
        }
    }

    private void ChangeWarehouse(Guid? warehouseId)
    {
        _warehouseId = warehouseId;
        _location = null;
        ClearReport();
    }

    private async Task PickLocationAsync()
    {
        if (_warehouseId is not Guid warehouseId)
            return;

        var parameters = new DialogParameters<CellStockLocationPicker>
        {
            { x => x.UserId, _userId },
            { x => x.WarehouseId, warehouseId },
            { x => x.InitialLocationId, _location?.Id }
        };
        var dialog = await DialogService.ShowAsync<CellStockLocationPicker>("Адресная область", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseOnEscapeKey = true });
        var result = await dialog.Result;
        if (result is { Canceled: false } && _warehouseId == warehouseId
            && _location?.Id != (result.Data as CellStockLocation)?.Id)
        {
            _location = result.Data as CellStockLocation;
            ClearReport();
        }
    }

    private async Task PickSkusAsync()
    {
        var parameters = new DialogParameters<CellStockSkuPicker>
        {
            { x => x.UserId, _userId },
            { x => x.InitialSelection, _selectedSkus }
        };
        var dialog = await DialogService.ShowAsync<CellStockSkuPicker>("Подбор SKU", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseOnEscapeKey = true });
        var result = await dialog.Result;
        if (result is { Canceled: false, Data: IReadOnlyList<CellStockSku> selected } && !_selectedSkus.SequenceEqual(selected))
        {
            _selectedSkus = selected;
            ClearReport();
        }
    }

    private void ClearLocation()
    {
        _location = null;
        ClearReport();
    }

    private void ClearSkus()
    {
        _selectedSkus = [];
        ClearReport();
    }

    private void ClearReport()
    {
        var request = _reportRequest;
        _reportRequest = null;
        request?.Cancel();
        _report = null;
        _reportError = null;
        _statementRows = [];
    }

    private async Task GenerateAsync()
    {
        ClearReport();
        if (_warehouseId is not Guid warehouseId || _from is not DateTime from || _to is not DateTime to)
        {
            _reportError = "Выберите склад и укажите обе даты периода.";
            return;
        }

        var filter = new CellStockStatementFilter(warehouseId, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
            _location?.Id, _zoneTypes.ToArray(), _selectedSkus.Select(x => x.Id).ToArray(),
            _closingFilter ?? CellStockClosingFilter.Any, _mode ?? CellStockStatementMode.Statement);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reportRequest = request;
        try
        {
            var result = await Report.ExecuteAsync(_userId, filter, request.Token);
            if (!ReferenceEquals(_reportRequest, request))
                return;

            if (result.IsSuccess)
            {
                _report = result.Value!;
                _statementRows = CreateStatementRows(_report);
            }
            else
            {
                _reportError = result.Error!.Message;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!ReferenceEquals(_reportRequest, request))
                return;

            Logger.LogError(exception, "Failed to generate the cell stock statement.");
            _reportError = "Не удалось сформировать ведомость. Повторите попытку.";
        }
        finally
        {
            if (ReferenceEquals(_reportRequest, request))
                _reportRequest = null;
        }
    }

    private static IReadOnlyList<StatementGridRow> CreateStatementRows(CellStockStatementResult report)
    {
        if (report.Groups.Count == 0)
            return report.Rows.Select(ToGridRow).ToArray();

        return report.Groups.Select(group => group.Locations.Count == 1
            ? ToGridRow(group.Locations[0])
            : new StatementGridRow(group.SkuId, null, null, group.SkuCode ?? "—",
                group.SkuName ?? group.SkuCode ?? group.SkuId.ToString(), group.Unit ?? "Не указана",
                group.Quantities, group.Locations)).ToArray();
    }

    private static StatementGridRow ToGridRow(CellStockStatementRow row) =>
        new(row.SkuId, row.LocationCode, row.ZoneType.GetDisplayName(), row.SkuCode ?? "—",
            row.SkuName ?? row.SkuCode ?? row.SkuId.ToString(), row.Unit ?? "Не указана", row.Quantities, []);

    private sealed record StatementGridRow(
        Guid SkuId,
        string? LocationCode,
        string? ZoneName,
        string SkuCode,
        string SkuName,
        string Unit,
        CellStockQuantities Quantities,
        IReadOnlyList<CellStockStatementRow> Children);

    public void Dispose()
    {
        _reportRequest = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}