using Wms.Application.WarehouseEvents;

namespace Wms.WebApi;

internal sealed class WarehouseEventBackgroundService(IServiceScopeFactory factory, WarehouseEventOptions options,
    TimeProvider clock, ILogger<WarehouseEventBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long? lastCleanup = null;
        var cleanupDelay = TimeSpan.Zero;
        long? lastCalendarCheck = null;
        var calendarDelay = TimeSpan.Zero;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var now = clock.GetUtcNow();
                if (lastCalendarCheck is null || clock.GetElapsedTime(lastCalendarCheck.Value) >= calendarDelay)
                {
                    lastCalendarCheck = clock.GetTimestamp();
                    try
                    {
                        var calendar = await scope.ServiceProvider.GetRequiredService<ProcessWarehouseCalendar>()
                            .ExecuteAsync(stoppingToken);
                        calendarDelay = calendar.IsSuccess ? TimeSpan.FromMinutes(1) : options.MaxRetry;
                        if (!calendar.IsSuccess)
                            logger.LogWarning("Обновление календаря сроков отложено. {Reason}", calendar.Error?.Message);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        calendarDelay = options.MaxRetry;
                        logger.LogError(exception, "Не удалось обновить календарь сроков годности.");
                    }
                }
                if (lastCleanup is null || clock.GetElapsedTime(lastCleanup.Value) >= cleanupDelay)
                {
                    lastCleanup = clock.GetTimestamp();
                    try
                    {
                        var deleted = await scope.ServiceProvider.GetRequiredService<IWarehouseEventStore>()
                            .CleanupAsync(now.AddDays(-options.RetentionDays), options.CleanupBatchSize, stoppingToken);
                        cleanupDelay = deleted < options.CleanupBatchSize ? TimeSpan.FromDays(1) : TimeSpan.Zero;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        cleanupDelay = options.MaxRetry;
                        logger.LogError(exception, "Не удалось очистить завершённые складские события.");
                    }
                }

                var result = await scope.ServiceProvider.GetRequiredService<ProcessWarehouseEvent>()
                    .ExecuteAsync(stoppingToken);
                if (result.IsSuccess && result.Value)
                    continue;
                if (!result.IsSuccess)
                    logger.LogWarning("Обработка складского события отложена. {Reason}", result.Error?.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Ошибка обработки складских событий.");
            }

            try
            {
                await Task.Delay(options.IdleDelay, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
