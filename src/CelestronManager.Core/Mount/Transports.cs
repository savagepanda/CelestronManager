using System.IO.Ports;
using System.Net.Sockets;

namespace CelestronManager.Core.Mount;

/// <summary>A byte stream to the mount (serial port or TCP socket).</summary>
public interface ITransport : IAsyncDisposable
{
    string Description { get; }
    bool IsOpen { get; }
    Task OpenAsync(CancellationToken ct);
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>Reads at least one byte. Returns 0 when the connection was closed.</summary>
    Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct);

    /// <summary>Throws away anything already received but not yet read.</summary>
    void DiscardInput();
}

public sealed class TcpTransport(string host, int port) : ITransport
{
    private TcpClient? _client;
    private NetworkStream? _stream;

    public string Description => $"{host}:{port}";
    public bool IsOpen => _client?.Connected == true;

    public async Task OpenAsync(CancellationToken ct)
    {
        _client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await _client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _client.Dispose();
            _client = null;
            throw new IOException($"Timed out connecting to {host}:{port}. Check that this PC is on the telescope's WiFi network.");
        }
        _stream = _client.GetStream();
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) =>
        (_stream ?? throw new InvalidOperationException("Not connected.")).WriteAsync(data, ct).AsTask();

    public Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct) =>
        (_stream ?? throw new InvalidOperationException("Not connected.")).ReadAsync(buffer, ct).AsTask();

    public void DiscardInput()
    {
        if (_stream is null || _client is null) return;
        var scratch = new byte[256];
        while (_client.Available > 0)
            _stream.ReadExactly(scratch, 0, Math.Min(scratch.Length, _client.Available));
    }

    public ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        return ValueTask.CompletedTask;
    }
}

public sealed class SerialTransport(string portName, int baudRate) : ITransport
{
    private SerialPort? _port;

    public string Description => $"{portName} @ {baudRate}";
    public bool IsOpen => _port?.IsOpen == true;

    public static string[] AvailablePorts() => SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToArray();

    public Task OpenAsync(CancellationToken ct)
    {
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 2000,
            DtrEnable = false,
            RtsEnable = false,
        };
        _port.Open();
        _port.DiscardInBuffer();
        return Task.CompletedTask;
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var port = _port ?? throw new InvalidOperationException("Not connected.");
        await port.BaseStream.WriteAsync(data, ct).ConfigureAwait(false);
        await port.BaseStream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        var port = _port ?? throw new InvalidOperationException("Not connected.");
        // SerialPort.BaseStream ignores cancellation tokens, so close the wait from outside.
        var readTask = port.BaseStream.ReadAsync(buffer, CancellationToken.None).AsTask();
        var done = await Task.WhenAny(readTask, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
        if (done != readTask)
        {
            _ = readTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
        }
        return await readTask.ConfigureAwait(false);
    }

    public void DiscardInput() => _port?.DiscardInBuffer();

    public ValueTask DisposeAsync()
    {
        try { _port?.Close(); } catch (IOException) { }
        _port?.Dispose();
        _port = null;
        return ValueTask.CompletedTask;
    }
}
