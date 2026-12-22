using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Mobile;

internal enum PickingSection { Sku, Route, Shortages, Sources }

internal static class PickingSectionNavigation
{
    public static async Task SwitchAsync(ContentPage current, IServiceProvider services,
        MobilePickingAssemblyResponse assembly, PickingAssemblyProcess process,
        PickingSection section, bool openShortagesAfterStart = false)
    {
        using var measurement = MobilePerformanceDiagnostics.Load("Смена раздела");
        ContentPage page = section switch
        {
            PickingSection.Sku or PickingSection.Shortages => services.GetRequiredService<PickingSkuPage>(),
            PickingSection.Route => services.GetRequiredService<PickingRoutePage>(),
            PickingSection.Sources => services.GetRequiredService<PickingSourcesPage>(),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };
        switch (page)
        {
            case PickingSkuPage sku:
                sku.Show(assembly, process, section, useSuppliedAssembly: openShortagesAfterStart,
                    openShortagesAfterStart: openShortagesAfterStart);
                break;
            case PickingRoutePage route: route.Show(assembly, process); break;
            case PickingSourcesPage sources: sources.Show(assembly, process); break;
        }
        await current.Navigation.PushAsync(page);
        current.Navigation.RemovePage(current);
    }
}
