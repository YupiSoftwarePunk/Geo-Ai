using System.Diagnostics;

namespace doc_reader.Infrastructure.Health;

// Process-local liveness; it is not proof that an individual document can be processed.
public sealed class QueueWorkerState
{
    private long _lastProgress;
    private int _running;
    private int _pollHealthy;
    public void Started() => Volatile.Write(ref _running, 1);
    public void PollSucceeded() { Volatile.Write(ref _lastProgress, Stopwatch.GetTimestamp()); Volatile.Write(ref _pollHealthy, 1); }
    public void PollFailed() { Volatile.Write(ref _pollHealthy, 0); Volatile.Write(ref _lastProgress, 0); }
    public void Progress() { if (Volatile.Read(ref _pollHealthy) == 1) Volatile.Write(ref _lastProgress, Stopwatch.GetTimestamp()); }
    public void Stopped() { Volatile.Write(ref _running, 0); PollFailed(); }
    public bool IsResponsive(TimeSpan maximumAge)
    {
        var progress = Volatile.Read(ref _lastProgress);
        return Volatile.Read(ref _running) == 1 && Volatile.Read(ref _pollHealthy) == 1 && progress != 0 && Stopwatch.GetElapsedTime(progress) <= maximumAge;
    }
}
