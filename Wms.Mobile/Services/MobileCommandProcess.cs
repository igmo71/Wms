namespace Wms.Mobile.Services;

// One live page flow owns the command. A confirmed write leaves only the read needed to resume it.
public abstract class MobileCommandProcess<T>
{
    private sealed record Command(Guid RequestId, Func<Guid, Task<Guid>> Send, Func<Guid, Task<T>> Read);

    private Command? _pending;
    private Func<Task<T>>? _refresh;
    private bool _executing;

    public string? PendingLabel { get; private set; }
    public bool HasPendingCommand => _pending is not null;
    public bool NeedsRefresh => _refresh is not null;
    public bool HasPendingAction => HasPendingCommand || NeedsRefresh;
    public string RecoveryButtonText => NeedsRefresh ? "Обновить данные" : $"Повторить: {PendingLabel}";
    public string RecoveryMessage => NeedsRefresh
        ? "Команда выполнена. Не удалось обновить экран. Обновите данные."
        : "Ответ не подтверждён. Повторите ту же команду.";

    protected void EnsureReady()
    {
        if (_executing || HasPendingAction)
            throw new InvalidOperationException(_executing ? "Дождитесь результата текущей команды." : RecoveryMessage);
    }

    protected Task<T> BeginCommandAsync(string label, Func<Guid, Task<Guid>> send, Func<Guid, Task<T>> read)
    {
        EnsureReady();
        PendingLabel = label;
        _pending = new Command(Guid.NewGuid(), send, read);
        return RetryAsync();
    }

    public async Task<T> RetryAsync()
    {
        if (_executing)
            throw new InvalidOperationException("Дождитесь результата текущей команды.");
        _executing = true;
        try
        {
            if (_pending is { } command)
            {
                Guid resourceId;
                try { resourceId = await command.Send(command.RequestId); }
                catch (MobileApiException)
                {
                    _pending = null;
                    PendingLabel = null;
                    throw;
                }

                _pending = null;
                var load = command.Read;
                _refresh = () => load(resourceId);
            }

            var read = _refresh ?? throw new InvalidOperationException("Нет действия для повтора.");
            var result = await read();
            _refresh = null;
            PendingLabel = null;
            return result;
        }
        catch (MobileApiException ex) when (NeedsRefresh)
        {
            throw new MobileApiException(ex.StatusCode, ex.Code, $"{RecoveryMessage}\n{ex.Message}");
        }
        finally { _executing = false; }
    }

    // A page may need more data after the control GET, e.g. the status of a held pallet.
    internal async Task UpdateScreenAsync(Func<Task> update, Func<Task<T>> reload)
    {
        EnsureReady();
        _executing = true;
        try { await update(); }
        catch (Exception ex) when (ex is HttpRequestException or MobileApiException or OperationCanceledException)
        {
            _refresh = reload;
            if (ex is MobileApiException api)
                throw new MobileApiException(api.StatusCode, api.Code, $"{RecoveryMessage}\n{api.Message}");
            throw;
        }
        finally { _executing = false; }
    }
}
