using System.Threading.Channels;

namespace Wms.Integration.OneS;

internal sealed record NotifyRecord(string Ref_Key, string Type);

public sealed class NotifyChannel
{
    private readonly Channel<NotifyRecord> channel = Channel.CreateUnbounded<NotifyRecord>(
        new UnboundedChannelOptions { SingleReader = true });

    internal ChannelReader<NotifyRecord> Reader => channel.Reader;

    public ValueTask EnqueueAsync(string type, string refKey, CancellationToken ct) =>
        channel.Writer.WriteAsync(new NotifyRecord(refKey, type), ct);
}
