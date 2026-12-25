using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public sealed class InventoryCountItemViewState : INotifyPropertyChanged
{
    private string _quantityText = string.Empty;

    public Guid? ItemId { get; private set; }
    public Guid StockKeepingUnitId { get; private set; }
    public DateOnly? ExpirationDate { get; private set; }
    public bool RequiresExpiration { get; private set; }
    public bool ExpirationConfirmed { get; private set; }
    public string? SkuCode { get; private set; }
    public string SkuName { get; private set; } = string.Empty;
    public string? UnitOfMeasure { get; private set; }
    public decimal AccountingQuantity { get; private set; }
    public decimal? RouteReservedQuantity { get; private set; }
    public decimal ConfirmedPickQuantity { get; private set; }
    public decimal ExpectedPhysicalQuantity { get; private set; }
    public decimal? CountedQuantity { get; private set; }
    public decimal? DifferenceQuantity { get; private set; }
    public bool IsExpected { get; private set; }
    public bool IsPending { get; private set; }
    public bool CanEdit { get; private set; }
    public bool IsEditing { get; private set; }
    public bool IsAccented { get; private set; }
    public string? AccentText { get; private set; }
    public bool HasQuantityError { get; private set; }
    public bool ActionsEnabled { get; private set; }
    public bool IsQuantityLocked { get; private set; }

    public string? ExpirationText => RequiresExpiration && CountedQuantity > 0 && !ExpirationConfirmed
        ? "Подтвердите срок годности"
        : ExpirationDate is DateOnly date
            ? $"Срок: {date:dd.MM.yyyy}" : RequiresExpiration ? "Срок неизвестен" : null;
    public bool HasExpirationText => ExpirationText is not null;
    public string UnitText => string.IsNullOrWhiteSpace(UnitOfMeasure) ? "—" : UnitOfMeasure;
    public string AccountingQuantityText => Format(AccountingQuantity);
    public bool HasRouteReservationQuantity => RouteReservedQuantity.HasValue;
    public string RouteReservedQuantityText => Format(RouteReservedQuantity);
    public string ConfirmedPickQuantityText => Format(ConfirmedPickQuantity);
    public string ExpectedPhysicalQuantityText => Format(ExpectedPhysicalQuantity);
    private bool FactMatches => CountedQuantity.HasValue && CountedQuantity == ExpectedPhysicalQuantity;
    public string CountedQuantityText => FactMatches ? $"✓ {Format(CountedQuantity)}" : Format(CountedQuantity);
    public string CountedQuantityDescription => FactMatches
        ? $"Факт {Format(CountedQuantity)}, совпадает с ожидаемым количеством на полке"
        : $"Факт {Format(CountedQuantity)}";
    public Color CountedQuantityColor => DocumentStatusSymbols.ColorFor(
        FactMatches ? DocumentStatusTone.Success : DocumentStatusTone.Neutral);
    public string DifferenceQuantityText => Format(DifferenceQuantity);
    public bool HasAccentText => !string.IsNullOrEmpty(AccentText);
    public bool ShowActions => CanEdit && !IsEditing;
    public bool ShowRemoveAction => ShowActions && !IsExpected;

    public string QuantityText
    {
        get => _quantityText;
        set
        {
            if (_quantityText == value)
                return;

            var hadQuantityError = HasQuantityError;
            _quantityText = value;
            HasQuantityError = false;
            OnPropertyChanged();
            if (hadQuantityError)
                OnPropertyChanged(nameof(HasQuantityError));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static InventoryCountItemViewState FromItem(
        MobileInventoryCountItemResponse item,
        bool canEdit)
    {
        var state = new InventoryCountItemViewState();
        state.Update(item, canEdit);
        return state;
    }

    public static InventoryCountItemViewState FromPendingSku(
        MobileInventoryCountSkuSearchResponse sku, DateOnly? expirationDate, bool requiresExpiration)
    {
        var state = new InventoryCountItemViewState
        {
            StockKeepingUnitId = sku.Id,
            ExpirationDate = expirationDate,
            RequiresExpiration = requiresExpiration,
            SkuName = sku.Name,
            SkuCode = sku.Code,
            UnitOfMeasure = sku.UnitOfMeasure,
            RouteReservedQuantity = 0,
            CountedQuantity = null,
            DifferenceQuantity = null,
            IsExpected = false,
            IsPending = true,
            CanEdit = true
        };
        return state;
    }

    public void Update(MobileInventoryCountItemResponse item, bool canEdit)
    {
        var changed = ItemId != item.Id
            || StockKeepingUnitId != item.StockKeepingUnitId
            || ExpirationDate != item.ExpirationDate
            || RequiresExpiration != item.RequiresExpiration
            || ExpirationConfirmed != item.ExpirationConfirmed
            || SkuName != item.SkuName
            || SkuCode != item.SkuCode
            || UnitOfMeasure != item.UnitOfMeasure
            || AccountingQuantity != item.ExpectedQuantity
            || RouteReservedQuantity != item.RouteReservedQuantity
            || ConfirmedPickQuantity != item.ConfirmedPickQuantity
            || ExpectedPhysicalQuantity != item.ExpectedPhysicalQuantity
            || CountedQuantity != item.CountedQuantity
            || DifferenceQuantity != item.DifferenceQuantity
            || IsExpected != item.IsExpected
            || IsPending
            || CanEdit != canEdit;

        ItemId = item.Id;
        StockKeepingUnitId = item.StockKeepingUnitId;
        ExpirationDate = item.ExpirationDate;
        RequiresExpiration = item.RequiresExpiration;
        ExpirationConfirmed = item.ExpirationConfirmed;
        SkuName = item.SkuName;
        SkuCode = item.SkuCode;
        UnitOfMeasure = item.UnitOfMeasure;
        AccountingQuantity = item.ExpectedQuantity;
        RouteReservedQuantity = item.RouteReservedQuantity;
        ConfirmedPickQuantity = item.ConfirmedPickQuantity;
        ExpectedPhysicalQuantity = item.ExpectedPhysicalQuantity;
        CountedQuantity = item.CountedQuantity;
        DifferenceQuantity = item.DifferenceQuantity;
        IsExpected = item.IsExpected;
        IsPending = false;
        CanEdit = canEdit;
        if (changed)
            OnPropertyChanged(string.Empty);
    }

    public void BeginEditing()
    {
        QuantityText = CountedQuantity?.ToString("0.###", CultureInfo.CurrentCulture)
            ?? string.Empty;
        IsEditing = true;
        ClearQuantityError();
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(ShowActions));
        OnPropertyChanged(nameof(ShowRemoveAction));
    }

    public void EndEditing()
    {
        IsEditing = false;
        ClearQuantityError();
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(ShowActions));
        OnPropertyChanged(nameof(ShowRemoveAction));
    }

    public void SetAccent(bool isAccented, string? text)
    {
        var accentText = isAccented ? text : null;
        if (IsAccented == isAccented && AccentText == accentText)
            return;

        IsAccented = isAccented;
        AccentText = accentText;
        OnPropertyChanged(nameof(IsAccented));
        OnPropertyChanged(nameof(AccentText));
        OnPropertyChanged(nameof(HasAccentText));
    }

    public void SetActionsEnabled(bool enabled)
    {
        if (ActionsEnabled == enabled)
            return;

        ActionsEnabled = enabled;
        OnPropertyChanged(nameof(ActionsEnabled));
    }

    public void SetQuantityLocked(bool locked)
    {
        IsQuantityLocked = locked;
        OnPropertyChanged(nameof(IsQuantityLocked));
    }

    public void MarkQuantityInvalid()
    {
        HasQuantityError = true;
        OnPropertyChanged(nameof(HasQuantityError));
    }

    private void ClearQuantityError()
    {
        if (!HasQuantityError)
            return;

        HasQuantityError = false;
        OnPropertyChanged(nameof(HasQuantityError));
    }

    private static string Format(decimal? value) => value?.ToString("0.###") ?? "—";

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
