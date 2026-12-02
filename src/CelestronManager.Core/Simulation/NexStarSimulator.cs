using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Mount;

namespace CelestronManager.Core.Simulation;

/// <summary>
/// Emulates an aligned NexStar+ hand controller speaking the serial protocol, served over TCP on localhost
/// (the same way a SkyFi-style serial bridge would). GoTos take a couple of seconds.
/// </summary>
public sealed class NexStarSimulator : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private EquatorialCoordinates _position = new(5.5, 20);
    private EquatorialCoordinates? _gotoTarget;
    private double _gotoStart;
    private Task? _acceptLoop;

    public NexStarSimulator(int port = 0) => _listener = new TcpListener(IPAddress.Loopback, port);

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public double GotoSeconds { get; set; } = 2;
    public byte TrackingMode { get; set; } = 1;

    /// <summary>Answer to the 'm' (model) command; 22 is the Evolution.</summary>
    public byte Model { get; set; } = 22;
    public EquatorialCoordinates? LastSync { get; private set; }
    public int[] AxisRates { get; } = new int[2];

    public EquatorialCoordinates Position
    {
        get { lock (_lock) { Advance(); return _position; } }
    }

    public void Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private void Advance()
    {
        if (_gotoTarget is { } t && _clock.Elapsed.TotalSeconds - _gotoStart >= GotoSeconds)
        {
            _position = t;
            _gotoTarget = null;
        }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var pending = new List<byte>();
        var buffer = new byte[256];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (n == 0) return;
                pending.AddRange(buffer.AsSpan(0, n));
                while (TryTakeCommand(pending, out var cmd))
                {
                    var reply = Handle(cmd);
                    await stream.WriteAsync(reply, _cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    private static int CommandLength(byte c) => c switch
    {
        (byte)'K' => 2,
        (byte)'T' => 2,
        (byte)'r' or (byte)'s' => 18,
        (byte)'P' => 8,
        _ => 1,
    };

    private static bool TryTakeCommand(List<byte> pending, out byte[] cmd)
    {
        cmd = [];
        if (pending.Count == 0) return false;
        int len = CommandLength(pending[0]);
        if (pending.Count < len) return false;
        cmd = pending.GetRange(0, len).ToArray();
        pending.RemoveRange(0, len);
        return true;
    }

    private byte[] Handle(byte[] cmd)
    {
        lock (_lock)
        {
            Advance();
            switch ((char)cmd[0])
            {
                case 'K': return [cmd[1], (byte)'#'];
                case 'V': return [5, 35, (byte)'#']; // minor version 35 == '#', like real firmware 5.35
                case 'e': return Encoding.ASCII.GetBytes(NexStarMount.FormatPreciseRaDec(_position) + "#");
                case 'L': return [_gotoTarget is null ? (byte)'0' : (byte)'1', (byte)'#'];
                case 't': return [TrackingMode, (byte)'#'];
                case 'm': return [Model, (byte)'#'];
                case 'J': return [1, (byte)'#'];
                case 'T': TrackingMode = cmd[1]; return "#"u8.ToArray();
                case 'M': _gotoTarget = null; return "#"u8.ToArray();
                case 'r':
                    _gotoTarget = NexStarMount.ParsePreciseRaDec(Encoding.ASCII.GetString(cmd, 1, 17));
                    _gotoStart = _clock.Elapsed.TotalSeconds;
                    return "#"u8.ToArray();
                case 's':
                    LastSync = NexStarMount.ParsePreciseRaDec(Encoding.ASCII.GetString(cmd, 1, 17));
                    _position = LastSync.Value;
                    return "#"u8.ToArray();
                case 'P':
                    int axis = cmd[2] == 16 ? 0 : 1;
                    AxisRates[axis] = cmd[3] == 36 ? cmd[4] : -cmd[4];
                    return "#"u8.ToArray();
                default:
                    return "#"u8.ToArray();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        if (_acceptLoop is not null) { try { await _acceptLoop.ConfigureAwait(false); } catch (Exception) { } }
        _cts.Dispose();
    }
}
