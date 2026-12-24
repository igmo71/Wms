namespace Wms.Application.WarehouseEvents;

public sealed class WarehouseEventOptions
{
    public WarehouseEventOptions(int idleDelaySeconds = 1, int initialRetrySeconds = 5,
        int maxRetrySeconds = 300, int retentionDays = 30, int cleanupBatchSize = 500)
    {
        if (idleDelaySeconds <= 0 || initialRetrySeconds <= 0 || maxRetrySeconds < initialRetrySeconds
            || retentionDays <= 0 || cleanupBatchSize <= 0 || cleanupBatchSize > 1000)
            throw new ArgumentException("Настройки очереди складских событий недопустимы.");

        IdleDelay = TimeSpan.FromSeconds(idleDelaySeconds);
        InitialRetry = TimeSpan.FromSeconds(initialRetrySeconds);
        MaxRetry = TimeSpan.FromSeconds(maxRetrySeconds);
        RetentionDays = retentionDays;
        CleanupBatchSize = cleanupBatchSize;
    }

    public TimeSpan IdleDelay { get; }
    public TimeSpan InitialRetry { get; }
    public TimeSpan MaxRetry { get; }
    public int RetentionDays { get; }
    public int CleanupBatchSize { get; }

    public TimeSpan RetryDelay(long failedAttempts)
    {
        var delay = InitialRetry.TotalSeconds * Math.Pow(2, Math.Min(failedAttempts, 32));
        return TimeSpan.FromSeconds(Math.Min(MaxRetry.TotalSeconds, delay));
    }
}
