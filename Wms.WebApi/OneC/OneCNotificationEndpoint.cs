using Microsoft.AspNetCore.Http;
using Wms.Application.OneCNotifications;
using Wms.Integration.OneS;

namespace Wms.WebApi.OneC;

internal static class OneCNotificationEndpoint
{
    internal static async Task<IResult> AcceptAsync(string resource, IEnumerable<string?> values,
        IOneCNotificationStore store, OneCNotificationSignal signal, CancellationToken ct)
    {
        var keys = new HashSet<Guid>();
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var key) || key == Guid.Empty)
                return TypedResults.BadRequest("Укажите корректные Ref_Key для всех объектов.");
            keys.Add(key);
        }
        try
        {
            await store.EnqueueAsync(resource, keys, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Results.Problem("Уведомления 1С не сохранены. Повторите отправку.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        signal.Pulse();
        return TypedResults.Ok();
    }
}
