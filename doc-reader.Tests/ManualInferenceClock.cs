namespace doc_reader.Tests;

internal sealed class ManualInferenceClock : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() { lock (_sync) return _now; }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_sync)
        {
            var timer = new Timer(this, callback, state);
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
    }
    internal void Advance(TimeSpan amount)
    {
        Timer[] due;
        lock (_sync)
        {
            _now += amount;
            due = _timers.Where(timer => timer.Due <= _now).ToArray();
            foreach (var timer in due) timer.Due = DateTimeOffset.MaxValue;
        }
        foreach (var timer in due) timer.Fire();
    }
    private sealed class Timer(ManualInferenceClock owner, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;
        internal DateTimeOffset Due = DateTimeOffset.MaxValue;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("Only one-shot cancellation timers are expected.");
            lock (owner._sync)
            {
                if (_disposed) return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._now + dueTime;
                return true;
            }
        }
        internal void Fire()
        {
            lock (owner._sync) { if (_disposed) return; }
            callback(state);
        }
        public void Dispose() { lock (owner._sync) { _disposed = true; owner._timers.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
