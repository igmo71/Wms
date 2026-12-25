using System.ComponentModel.DataAnnotations;

namespace Wms.Domain.Enums;

public enum WarehouseType
{
    [Display(Name = "Адресный склад")]
    Addressed = 1,

    [Display(Name = "Магазин")]
    Store = 2
}
