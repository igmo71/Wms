using Wms.Common;

namespace Wms.Application.Catalogs;

internal static class CatalogImportBatches
{
    internal static async Task<OperationResult<T[]>> ProcessAsync<T>(
        int itemCount,
        int batchSize,
        Func<int, CancellationToken, Task<OperationResult<T>>> process,
        string failureMessage,
        CancellationToken ct)
    {
        var batchCount = (itemCount + batchSize - 1) / batchSize;
        using var slots = new SemaphoreSlim(10);
        var results = await Task.WhenAll(Enumerable.Range(0, batchCount).Select(ProcessBatchAsync));

        var failed = results.FirstOrDefault(result => !result.IsSuccess);
        if (failed is not null)
            return OperationError.Failure($"{failureMessage} Часть данных могла быть обновлена. {failed.Error?.Message}");

        return results.Select(result => result.Value!).ToArray();

        async Task<OperationResult<T>> ProcessBatchAsync(int index)
        {
            await slots.WaitAsync(ct);
            try
            {
                return await process(index, ct);
            }
            finally
            {
                slots.Release();
            }
        }
    }
}
