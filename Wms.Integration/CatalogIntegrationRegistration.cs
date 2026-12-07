using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wms.Application.Catalogs;
using Wms.Application.SkuBarcodes;
using Wms.Application.StockKeepingUnits;
using Wms.Domain;
using Wms.Integration.OneS;
using Wms.Integration.OneS.Models;

namespace Wms.Integration;

public static class CatalogIntegrationRegistration
{
    public static IServiceCollection AddOneCCatalogImports(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient<OneCClient>(client => OneCClientConfiguration.Configure(client, configuration));

        AddCatalog<Catalog_ЗоныДоставки, DeliveryDirection>(services,
            Catalog_ЗоныДоставки.GetUri, Catalog_ЗоныДоставки.GetListUri, item => item.ToDomain(),
            "направление доставки отсутствует", "список направлений доставки отсутствует");
        AddCatalog<Catalog_Склады, Warehouse>(services,
            Catalog_Склады.GetUri, Catalog_Склады.GetListUri, item => item.ToDomain(),
            "склад отсутствует", "список складов отсутствует");
        AddCatalog<Catalog_ФизическиеЛица, Individual>(services,
            Catalog_ФизическиеЛица.GetUri, Catalog_ФизическиеЛица.GetListUri, item => item.ToDomain(),
            "физическое лицо отсутствует", "список физических лиц отсутствует");
        AddCatalog<Catalog_СтруктураПредприятия, OrganizationalUnit>(services,
            Catalog_СтруктураПредприятия.GetUri, Catalog_СтруктураПредприятия.GetListUri, item => item.ToDomain(),
            "подразделение отсутствует", "структура предприятия отсутствует");
        AddCatalog<Catalog_УпаковкиЕдиницыИзмерения, UnitOfMeasure>(services,
            Catalog_УпаковкиЕдиницыИзмерения.GetUri, Catalog_УпаковкиЕдиницыИзмерения.GetListUri,
            item => item.ToDomain(), "единица измерения отсутствует", "список единиц измерения отсутствует");

        services.AddScoped<IPartnerCatalogSource, OneCPartnerCatalogSource>();
        services.AddScoped<ImportPartners>();
        services.AddScoped<IStockKeepingUnitCatalogSource, OneCStockKeepingUnitCatalogSource>();
        services.AddScoped<ImportStockKeepingUnits>();
        services.AddScoped(sp => new ImportOneCSkuBarcodes(
            sp.GetRequiredService<OneCClient>(), sp.GetRequiredService<SynchronizeSkuBarcodes>()));
        return services;
    }

    private static void AddCatalog<TModel, TItem>(
        IServiceCollection services,
        Func<string, string> itemUri,
        string listUri,
        Func<TModel, TItem> map,
        string missingItem,
        string missingList) where TItem : class
    {
        services.AddScoped<ICatalogSource<TItem>>(sp => new OneCCatalogSource<TModel, TItem>(
            sp.GetRequiredService<OneCClient>(), itemUri, listUri, map,
            $"1С вернула некорректный ответ: {missingItem}.",
            $"1С вернула некорректный ответ: {missingList}."));
        services.AddScoped<ImportCatalog<TItem>>();
    }
}
