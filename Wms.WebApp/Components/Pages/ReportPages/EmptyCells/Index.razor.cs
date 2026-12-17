using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Reports;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.ReportPages.EmptyCells;

public partial class Index : IDisposable
{
    [Inject] private GetCellStockStatement Report { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyCollection<ZoneType> _zoneTypes = [ZoneType.Reserve, ZoneType.Storage];
    private IReadOnlyList<CellStockWarehouse> _warehouses = [];
    private string? _userId;
    private DateTime? _asOf;
    private Guid? _warehouseId;
    private CellStockLocation? _location;
    private EmptyCellsReportResult? _report;
    private CancellationTokenSource? _reportRequest;
    private string? _warehouseError;
    private string? _reportError;
    private bool _loadingWarehouses;

    protected override Task OnInitializedAsync()
    {
        _asOf = Report.Today.ToDateTime(TimeOnly.MinValue);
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
            Logger.LogError(exception, "Failed to load warehouses for the empty cells report.");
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

    private void ClearReport()
    {
        var request = _reportRequest;
        _reportRequest = null;
        request?.Cancel();
        _report = null;
        _reportError = null;
    }

    private async Task GenerateAsync()
    {
        ClearReport();
        if (_warehouseId is not Guid warehouseId || _asOf is not DateTime asOf)
        {
            _reportError = "Выберите склад и укажите дату.";
            return;
        }

        var filter = new EmptyCellsReportFilter(warehouseId, DateOnly.FromDateTime(asOf), _location?.Id, _zoneTypes.ToArray());
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reportRequest = request;
        try
        {
            var result = await Report.ReadEmptyCellsAsync(_userId, filter, request.Token);
            if (!ReferenceEquals(_reportRequest, request))
                return;

            if (result.IsSuccess)
            {
                _report = result.Value!;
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

            Logger.LogError(exception, "Failed to generate the empty cells report.");
            _reportError = "Не удалось сформировать отчёт по пустым ячейкам. Повторите попытку.";
        }
        finally
        {
            if (ReferenceEquals(_reportRequest, request))
                _reportRequest = null;
        }
    }

    public void Dispose()
    {
        _reportRequest = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}