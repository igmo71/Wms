using Wms.Application.Replenishment;

namespace Wms.WebApi;

internal sealed class ReplenishmentBackgroundService(IServiceScopeFactory factory,
    ILogger<ReplenishmentBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ProcessReplenishmentRecheck>()
                    .ExecuteAsync(stoppingToken);
                if (result.IsSuccess && result.Value)
                    continue;
                if (!result.IsSuccess)
                    logger.LogWarning("Пересчёт подпитки отложен. {Reason}", result.Error?.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Ошибка пересчёта подпитки. Событие будет повторено.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
