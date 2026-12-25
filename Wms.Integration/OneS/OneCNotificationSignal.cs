using System.Threading.Channels;

namespace Wms.Integration.OneS;

// This bounded channel only wakes the reader. The database is the queue.
public sealed class OneCNotificationSignal(TimeProvider clock)
{
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
    public static readonly TimeSpan Fallback = TimeSpan.FromSeconds(30);

    public void Pulse() => _wake.Writer.TryWrite(true);

    public async Task WaitAsync(DateTimeOffset? nextAtUtc, CancellationToken ct)
    {
        var wait = nextAtUtc is { } next ? next - clock.GetUtcNow() : Fallback;
        if (wait <= TimeSpan.Zero) return;
        using var timer = new CancellationTokenSource(wait < Fallback ? wait : Fallback, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        try { await _wake.Reader.ReadAsync(linked.Token); }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested) { }
    }
}
