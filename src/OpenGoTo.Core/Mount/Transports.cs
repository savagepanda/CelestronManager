using System.Collections.Concurrent;
using System.IO.Ports;
using System.Net.Sockets;

namespace OpenGoTo.Core.Mount;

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
    private static readonly ConcurrentDictionary<TcpTransport, string> Open = new();
    private TcpClient? _client;
    private NetworkStream? _stream;

    /// <summary>The hosts this program has a connection open to on <paramref name="port"/>, e.g. mounts other telescopes here use.</summary>
    public static IReadOnlyList<string> OpenHosts(int port) =>
        Open.Where(o => o.Key.Port == port).Select(o => o.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private int Port => port;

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
        Open[this] = host.Trim();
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
        Open.TryRemove(this, out _);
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

    public static string[] AvailablePorts() =>
        PickPorts(SerialPort.GetPortNames(), OperatingSystem.IsLinux() ? StableLinuxNames() : []).ToArray();

    /// <summary>
    /// The ports worth offering. Windows: COM ports in order. Linux: the stable /dev/serial/by-id names
    /// first (they survive replugging), then USB adapters (ttyUSB, ttyACM), the Raspberry Pi's UART
    /// (ttyAMA) and the first two built-in ports; the kernel lists 32 ttyS ports whether or not they exist.
    /// macOS: the call-out devices (cu.*), since opening tty.* waits for a carrier that never comes.
    /// </summary>
    public static IEnumerable<string> PickPorts(IEnumerable<string> names, IEnumerable<string> stableLinuxNames)
    {
        var all = names.Distinct().ToList();
        if (all.Any(n => n.StartsWith("/dev/cu.", StringComparison.Ordinal)))
            return all.Where(n => n.StartsWith("/dev/cu.", StringComparison.Ordinal) && !n.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal);
        if (!all.Any(n => n.StartsWith("/dev/", StringComparison.Ordinal)))
            return all.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal);
        static int Rank(string n) =>
            n.StartsWith("/dev/ttyUSB", StringComparison.Ordinal) ? 0 :
            n.StartsWith("/dev/ttyACM", StringComparison.Ordinal) ? 1 :
            n.StartsWith("/dev/ttyAMA", StringComparison.Ordinal) || n == "/dev/serial0" ? 2 :
            n is "/dev/ttyS0" or "/dev/ttyS1" ? 3 : 9;
        return stableLinuxNames.Order(StringComparer.Ordinal)
            .Concat(all.Where(n => Rank(n) < 9).OrderBy(Rank).ThenBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal));
    }

    private static IEnumerable<string> StableLinuxNames()
    {
        try
        {
            return Directory.Exists("/dev/serial/by-id") ? Directory.GetFileSystemEntries("/dev/serial/by-id") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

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
        try
        {
            _port.Open();
        }
        catch (UnauthorizedAccessException) when (!OperatingSystem.IsWindows())
        {
            throw new UnauthorizedAccessException(
                $"No permission to open {portName}. Add the user running OpenGoTo to the serial port's group " +
                "(usually dialout: sudo usermod -aG dialout <user>), then log in again or restart the service.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException($"{portName} is in use by another program (or a hand controller app is still connected).");
        }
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
