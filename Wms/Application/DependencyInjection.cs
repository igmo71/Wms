using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wms.Application.DeliveryDirections;
using Wms.Application.Individuals;
using Wms.Application.Commands;
using Wms.Application.OrganizationalUnits;
using Wms.Application.Parties;
using Wms.Application.Partners;
using Wms.Application.SkuBarcodes;
using Wms.Application.StockKeepingUnits;
using Wms.Application.UnitsOfMeasure;
using Wms.Application.Warehouses;
using Wms.Common;

namespace Wms.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<DeliveryDirectionService>();
        services.AddScoped<IndividualService>();
        services.AddScoped<CommandExecutor>();
        services.AddScoped<Wms.Application.LicensePlateNumbers.LicensePlateNumberService>();
        services.AddScoped<OrganizationalUnitService>();
        services.AddScoped<PartyQueryService>();
        services.AddScoped<PartnerService>();
        services.AddScoped<StockKeepingUnitService>();
        services.AddScoped<UnitOfMeasureService>();
        services.AddScoped<WarehouseService>();

        services.Configure<WmsSettings>(configuration.GetSection(nameof(WmsSettings)));

        return services;
    }
}
