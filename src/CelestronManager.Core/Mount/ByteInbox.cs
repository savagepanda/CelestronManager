namespace CelestronManager.Core.Mount;

/// <summary>
/// Owns the single read loop on a transport. Incoming bytes go to <see cref="BytesReceived"/>;
/// a dropped connection is reported through <see cref="Closed"/>.
/// </summary>
internal sealed class ByteInbox : IAsyncDisposable
{
    private readonly ITransport _transport;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public ByteInbox(ITransport transport) => _transport = transport;

    public event Action<ReadOnlyMemory<byte>>? BytesReceived;
    public event Action<Exception>? Closed;

    public void Start() => _loop = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        var buffer = new byte[4096];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await _transport.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (n <= 0) throw new IOException("The telescope closed the connection.");
                BytesReceived?.Invoke(buffer.AsMemory(0, n));
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Closed?.Invoke(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception) { /* shutting down */ }
        }
        _cts.Dispose();
    }
}
