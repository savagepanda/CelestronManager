namespace OpenGoTo.Core.Session;

/// <summary>
/// A repeating timer whose ticks run on a synchronization context (the session's thread), like
/// a UI framework's dispatcher timer. A tick that is still running when the next one is due is not doubled up:
/// the next tick waits for the interval after the previous one ends.
/// </summary>
public sealed class SessionTimer(SynchronizationContext context, TimeSpan interval, Func<Task> tick) : IDisposable
{
    private Timer? _active;
    private int _generation;

    public SessionTimer(SynchronizationContext context, TimeSpan interval, Action tick)
        : this(context, interval, () => { tick(); return Task.CompletedTask; })
    {
    }

    public bool IsEnabled { get; private set; }

    public void Start()
    {
        if (IsEnabled) return;
        IsEnabled = true;
        Schedule(++_generation);
    }

    public void Stop()
    {
        IsEnabled = false;
        _generation++;
        _active?.Dispose();
        _active = null;
    }

    private void Schedule(int generation)
    {
        _active?.Dispose();
        _active = new Timer(_ => context.Post(async _ =>
        {
            if (generation != _generation) return; // stopped (or restarted) meanwhile
            try
            {
                await tick();
            }
            finally
            {
                if (generation == _generation) Schedule(generation);
            }
        }, null), null, interval, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => Stop();
}
