using System.Threading.Channels;

namespace Laywerty.Windows.SystemInput;

/// <summary>Ограниченная очередь между потоком перехвата и рабочим потоком.</summary>
internal sealed class SystemInputQueue(int capacity = 64)
{
    private readonly Channel<Observation> channel = Channel.CreateBounded<Observation>(new BoundedChannelOptions(capacity)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest,
        AllowSynchronousContinuations = false
    });

    private long written;
    private long read;
    private long latestTimestamp = long.MinValue;

    private readonly record struct Observation(long Sequence, SystemInputEvent Event);

    public void Enqueue(SystemInputEvent e)
    {
        if (e.IsInjected && e.IsOwnCorrection)
            return;
        long timestamp = e.HookTimestamp ?? TimeProvider.System.GetTimestamp();
        Volatile.Write(ref latestTimestamp, timestamp);
        channel.Writer.TryWrite(new Observation(++written, e with { HookTimestamp = timestamp }));
    }

    public bool HasNewerInput(long timestamp) => Volatile.Read(ref latestTimestamp) > timestamp;

    public bool TryRead(out SystemInputEvent e, out bool gap)
    {
        if (channel.Reader.TryRead(out var entry))
        {
            gap = entry.Sequence != read + 1;
            read = entry.Sequence;
            e = entry.Event;
            return true;
        }

        e = default;
        gap = false;
        return false;
    }

    public bool HasPendingInput => channel.Reader.TryPeek(out _);

    public ValueTask<bool> WaitToReadAsync(CancellationToken token) => channel.Reader.WaitToReadAsync(token);
}
