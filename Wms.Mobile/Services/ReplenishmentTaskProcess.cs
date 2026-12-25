using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class ReplenishmentTaskProcess(MobileReplenishmentClient client)
    : MobileCommandProcess<MobileReplenishmentTaskResponse>
{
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
        EnsureReady();
        SourceNotStarted = false;
        return BeginCommandAsync(label, async id =>
        {
            SourceNotStarted = !await execute(id);
            return taskId;
        }, id => client.TaskAsync(id, warehouseId));
    }
}
