using System.Collections.Concurrent;

namespace Servera.Core.Tests;

/// <summary>A time that goes on only when it is told to, and everything that waits for it, one after the other.</summary>
internal sealed class Clock(DateTimeOffset now) : TimeProvider
{
    private readonly List<Alarm> _alarms = [];
    // What is called off goes on from another thread.
    private readonly ConcurrentQueue<Action> _next = [];
    public DateTimeOffset At { get; private set; } = now;

    public override DateTimeOffset GetUtcNow() => At;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var alarm = new Alarm(this, () => callback(state));
        alarm.Change(dueTime, period);
        return alarm;
    }

    /// <summary>Runs something here, with all that goes on from it.</summary>
    public void Do(Action what)
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new Line(this));
        try { for (what(); _next.TryDequeue(out var next);) next(); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    public void Later(double seconds)
    {
        var until = At.AddSeconds(seconds);
        while (_alarms.Where(one => one.At <= until).MinBy(one => one.At) is { } alarm)
        {
            At = alarm.At > At ? alarm.At : At;
            _alarms.Remove(alarm);
            Do(alarm.Ring);
        }
        At = until;
    }

    private sealed class Alarm(Clock clock, Action ring) : ITimer
    {
        public DateTimeOffset At { get; private set; }
        public Action Ring => ring;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            clock._alarms.Remove(this);
            if (dueTime == Timeout.InfiniteTimeSpan) return true;
            At = clock.At + dueTime;
            clock._alarms.Add(this);
            return true;
        }
        public void Dispose() => clock._alarms.Remove(this);
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    private sealed class Line(Clock clock) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback what, object? state) => clock._next.Enqueue(() => what(state));
    }
}
