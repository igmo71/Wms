using Microsoft.Extensions.DependencyInjection;
using Wms.Integration.OneS;

namespace Wms.Integration;

public static class NotificationIntegrationRegistration
{
    public static IServiceCollection AddOneCNotifications(this IServiceCollection services)
    {
        services.AddSingleton<OneCNotificationSignal>();
        services.AddHostedService<NotifyBackgroundService>();
        return services;
    }
}
