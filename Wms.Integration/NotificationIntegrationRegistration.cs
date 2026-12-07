using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wms.Integration.OneS;

namespace Wms.Integration;

internal sealed class OneCNotificationOptions
{
    public int ImportDelay { get; set; }
}

public static class NotificationIntegrationRegistration
{
    public static IServiceCollection AddOneCNotifications(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OneCNotificationOptions>(configuration.GetSection("WmsSettings"));
        services.AddSingleton<NotifyChannel>();
        services.AddHostedService<NotifyBackgroundService>();
        return services;
    }
}
