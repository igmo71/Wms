using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileWarehouseSelection
{
    internal long Revision { get; private set; }
    public string? CurrentUserId { get; private set; }
    private Guid? _defaultWarehouseId;
    private Guid? _selectedWarehouseId;
    private string? _unavailableWarning;

    public void Initialize(MobileCurrentUserResponse user)
    {
        Revision++;
        CurrentUserId = user.Id;
        _defaultWarehouseId = user.DefaultWarehouseId;
        _selectedWarehouseId = user.DefaultWarehouseId;
        _unavailableWarning = null;
    }

    public void Clear()
    {
        Revision++;
        CurrentUserId = null;
        _defaultWarehouseId = null;
        _selectedWarehouseId = null;
        _unavailableWarning = null;
    }

    public void Select(Guid warehouseId)
    {
        if (_selectedWarehouseId != warehouseId) Revision++;
        _selectedWarehouseId = warehouseId;
        _unavailableWarning = null;
    }

    public (int Index, string? Warning) Resolve(IReadOnlyList<MobileWarehouseResponse> warehouses)
    {
        if (warehouses.Count == 0)
            return (-1, "Нет доступных адресных складов.");

        if (warehouses.Count == 1)
        {
            Select(warehouses[0].Id);
            return (0, null);
        }

        if (_selectedWarehouseId is Guid selectedWarehouseId)
        {
            for (var index = 0; index < warehouses.Count; index++)
            {
                if (warehouses[index].Id == selectedWarehouseId)
                {
                    _unavailableWarning = null;
                    return (index, null);
                }
            }

            Revision++;
            _selectedWarehouseId = null;
            _unavailableWarning = selectedWarehouseId == _defaultWarehouseId
                ? "Склад по умолчанию недоступен. Выберите другой склад."
                : "Выбранный склад недоступен. Выберите другой склад.";
            return (-1, _unavailableWarning);
        }

        if (_unavailableWarning is not null)
            return (-1, _unavailableWarning);

        if (_defaultWarehouseId is not null)
            return (-1, "Склад по умолчанию недоступен. Выберите другой склад.");

        return (-1, null);
    }
}
