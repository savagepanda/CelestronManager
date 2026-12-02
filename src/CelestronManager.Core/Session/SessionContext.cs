using System.Collections.Concurrent;

namespace CelestronManager.Core.Session;

/// <summary>
/// A synchronization context with one thread of its own, for running a <see cref="TelescopeSession"/>
/// without a UI thread (the headless service, tests). Everything posted runs in order on that thread,
/// and awaits inside it continue there, so the session never needs locks.
/// </summary>
public sealed class SessionContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly Thread _thread;

    public SessionContext(string name = "Telescope session")
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public bool IsOnThread => Thread.CurrentThread == _thread;

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            try
            {
                callback(state);
            }
            catch (Exception ex)
            {
                // An exception escaping a posted callback must not kill the session's only thread.
                UnhandledException?.Invoke(this, ex);
            }
        }
    }

    /// <summary>Raised (on the session thread) when a posted callback throws.</summary>
    public event EventHandler<Exception>? UnhandledException;

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (!_queue.IsAddingCompleted) _queue.Add((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (IsOnThread)
        {
            d(state);
            return;
        }
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        Post(_ =>
        {
            try { d(state); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        }, null);
        done.Wait();
        if (error is not null) throw new AggregateException(error);
    }

    public override SynchronizationContext CreateCopy() => this;

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (!IsOnThread) _thread.Join(TimeSpan.FromSeconds(5));
    }
}

/// <summary>Runs work on a synchronization context and hands back its result.</summary>
public static class SynchronizationContextExtensions
{
    public static Task<T> InvokeAsync<T>(this SynchronizationContext context, Func<T> f)
    {
        if (SynchronizationContext.Current == context) return RunNow(f);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }, null);
        return tcs.Task;
    }

    public static Task<T> InvokeAsync<T>(this SynchronizationContext context, Func<Task<T>> f) =>
        context.InvokeAsync<Task<T>>(f).Unwrap();

    public static Task InvokeAsync(this SynchronizationContext context, Func<Task> f) =>
        context.InvokeAsync<Task>(f).Unwrap();

    private static Task<T> RunNow<T>(Func<T> f)
    {
        try { return Task.FromResult(f()); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }
}
