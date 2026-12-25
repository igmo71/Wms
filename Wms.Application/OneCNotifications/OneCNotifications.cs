using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.OneCNotifications;

public sealed record OneCNotificationClaim(string Resource, Guid RefKey, Guid ClaimId,
    IAsyncDisposable Lease) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Lease.DisposeAsync();
}

public sealed record OneCNotificationPoll(OneCNotificationClaim? Work, DateTimeOffset? NextAtUtc);

public sealed record OneCNotificationError(string Resource, Guid RefKey, DateTimeOffset AtUtc,
    int Attempts, OneCNotificationFailure Reason, DateTimeOffset? RetryAtUtc)
{
    public string Description => Reason switch
    {
        OneCNotificationFailure.Invalid => "Некорректные данные. Проверьте объект в 1С и повторите обработку.",
        OneCNotificationFailure.Busy => "Объект занят или его текущее состояние не позволяет выполнить синхронизацию.",
        OneCNotificationFailure.NotFound => "Объект или связанные данные пока не найдены.",
        _ => "Не удалось прочитать или сохранить данные. Проверьте доступность 1С и WMS."
    };
}

public sealed record OneCNotificationStatus(int Pending, int Failed, DateTimeOffset? OldestAtUtc,
    OneCNotificationError? LastError);

public interface IOneCNotificationStore
{
    Task EnqueueAsync(string resource, IReadOnlyCollection<Guid> keys, CancellationToken ct);
    Task<OneCNotificationPoll> PollAsync(CancellationToken ct);
    Task CompleteAsync(OneCNotificationClaim claim, OneCNotificationFailure? failure, CancellationToken ct);
    Task<OneCNotificationStatus> StatusAsync(CancellationToken ct);
    Task<int> RetryFailedAsync(CancellationToken ct);
}

public sealed class ManageOneCNotifications(IOneCNotificationStore store, IWarehouseAdministratorPermissionStore rights)
{
    public async Task<OperationResult<OneCNotificationStatus>> StatusAsync(string? userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || !await rights.HasAdministratorRoleAsync(userId, ct))
            return OperationError.Conflict("Просмотр очереди 1С доступен администратору.");
        return await store.StatusAsync(ct);
    }

    public async Task<OperationResult<int>> RetryFailedAsync(string? userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || !await rights.HasAdministratorRoleAsync(userId, ct))
            return OperationError.Conflict("Повтор уведомлений 1С доступен администратору.");
        return await store.RetryFailedAsync(ct);
    }
}
