using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

internal sealed class ScheduledClock(DateTimeOffset start, TimeZoneInfo? timeZone = null) : TimeProvider
{
    private readonly Channel<ScheduledTimer> timers = Channel.CreateUnbounded<ScheduledTimer>();
    private long elapsed;
    public override TimeZoneInfo LocalTimeZone => timeZone ?? TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => start.AddTicks(GetTimestamp());
    public override long GetTimestamp() => Interlocked.Read(ref elapsed);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert.AreEqual(Timeout.InfiniteTimeSpan, period);
        var timer = new ScheduledTimer(callback, state, dueTime);
        timers.Writer.TryWrite(timer);
        return timer;
    }

    internal async Task Tick(TimeSpan expected, CancellationToken token)
    {
        var timer = await timers.Reader.ReadAsync(token);
        Assert.AreEqual(expected, timer.Delay);
        Interlocked.Add(ref elapsed, expected.Ticks);
        timer.Fire();
    }

    internal async Task WaitForDelay(TimeSpan expected, CancellationToken token)
    {
        var timer = await timers.Reader.ReadAsync(token);
        Assert.AreEqual(expected, timer.Delay);
    }

    private sealed class ScheduledTimer(TimerCallback callback, object? state, TimeSpan delay) : ITimer
    {
        internal TimeSpan Delay => delay;
        internal void Fire() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
