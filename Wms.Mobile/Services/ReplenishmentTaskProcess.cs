using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class ReplenishmentTaskProcess(MobileReplenishmentClient client)
{
    private PendingCommand? _pending;
    private bool _executing;

    public bool HasPendingCommand => _pending is not null;
    public string? PendingLabel => _pending?.Label;
    public bool SourceNotStarted { get; private set; }

    public Task<MobileReplenishmentTaskResponse> StartSourceAsync(
        Guid taskId, Guid warehouseId, string sourceCode) =>
        Begin("Снять источник", taskId, warehouseId, async id =>
            (await client.StartSourceAsync(taskId, new(id, warehouseId, sourceCode))).Started);

    public Task<MobileReplenishmentTaskResponse> TransferAsync(
        Guid taskId, Guid warehouseId, Guid cycleId, string destinationCode,
        Guid skuId, DateOnly? expirationDate, decimal quantity) =>
        Begin("Провести Подпитку", taskId, warehouseId, async id =>
        {
            await client.TransferAsync(taskId, new(id, warehouseId, cycleId,
                destinationCode, skuId, expirationDate, quantity));
            return true;
        });

    public Task<MobileReplenishmentTaskResponse> CompleteSourceAsync(
        Guid taskId, Guid warehouseId, Guid cycleId, string sourceCode) =>
        Begin("Завершить работу с поддоном", taskId, warehouseId, async id =>
        {
            await client.CompleteSourceAsync(taskId, new(id, warehouseId, cycleId, sourceCode));
            return true;
        });

    private Task<MobileReplenishmentTaskResponse> Begin(string label,
        Guid taskId, Guid warehouseId,
        Func<Guid, Task<bool>> execute)
    {
        if (_pending is not null)
            throw new InvalidOperationException("Сначала повторите незавершённую команду.");
        _pending = new PendingCommand(Guid.NewGuid(), label, taskId,
            warehouseId, execute);
        return RetryAsync();
    }

    public async Task<MobileReplenishmentTaskResponse> RetryAsync()
    {
        if (_executing)
            throw new InvalidOperationException("Дождитесь результата текущей команды.");
        var pending = _pending ?? throw new InvalidOperationException("Нет команды для повтора.");
        _executing = true;
        try
        {
            try { SourceNotStarted = !await pending.Execute(pending.RequestId); }
            catch (MobileApiException)
            {
                _pending = null;
                throw;
            }
            var detail = await client.TaskAsync(pending.TaskId, pending.WarehouseId);
            _pending = null;
            return detail;
        }
        finally { _executing = false; }
    }

    private sealed record PendingCommand(Guid RequestId, string Label,
        Guid TaskId, Guid WarehouseId,
        Func<Guid, Task<bool>> Execute);
}
