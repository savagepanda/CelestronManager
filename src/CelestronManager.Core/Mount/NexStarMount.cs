using System.Globalization;
using System.Text;
using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Mount;

/// <summary>
/// Talks the Celestron NexStar serial protocol to a NexStar / NexStar+ hand controller
/// (USB or RS-232 on the hand controller, 9600 baud), or to a serial-over-TCP bridge such as SkyFi.
/// The hand controller does the pointing model, so it should be aligned (e.g. SkyAlign) first.
/// </summary>
public sealed class NexStarMount : IMount
{
    public const int DefaultBaudRate = 9600;
    private const byte AzmMotor = 16, AltMotor = 17;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3.5);

    private readonly ITransport _transport;
    private readonly Func<ObserverLocation> _site;
    private readonly Func<DateTime> _clock;
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly object _rxLock = new();
    private readonly List<byte> _rx = [];
    private readonly SemaphoreSlim _rxSignal = new(0);
    private ByteInbox? _inbox;
    private readonly int[] _axisRates = new int[2];
    private string _version = "?";
    private byte _trackingMode; // last non-zero mode the hand controller reported: 1 alt-az, 2 EQ north, 3 EQ south
    private bool _equatorialModel;

    /// <summary>Hand controller model numbers ('m' command) of Celestron's equatorial mounts:
    /// CGE, Advanced GT, CGE Pro, CGEM, AVX, CGX, CGX-L.</summary>
    private static readonly byte[] EquatorialModels = [5, 6, 13, 14, 20, 23, 24];

    public NexStarMount(ITransport transport, Func<ObserverLocation> site, Func<DateTime>? clock = null)
    {
        _transport = transport;
        _site = site;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public string Description => $"NexStar hand controller v{_version} via {_transport.Description}";
    public bool IsConnected { get; private set; }
    public bool IsEquatorial => _trackingMode is 2 or 3 || (_trackingMode == 0 && _equatorialModel);
    public event EventHandler<Exception>? ConnectionLost;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _transport.OpenAsync(ct).ConfigureAwait(false);
        _inbox = new ByteInbox(_transport);
        _inbox.BytesReceived += OnBytes;
        _inbox.Closed += ex => { IsConnected = false; ConnectionLost?.Invoke(this, ex); };
        _inbox.Start();

        // Echo test: "Kx" -> "x#".
        var echo = await CommandAsync("Kx"u8.ToArray(), ReplyKind.UntilHash, ct).ConfigureAwait(false);
        if (echo.Length < 1 || echo[0] != (byte)'x')
            throw new IOException("The hand controller did not answer the echo test. Check the cable/port and that the hand controller has finished starting up.");

        var v = await CommandAsync("V"u8.ToArray(), ReplyKind.Exact(3), ct).ConfigureAwait(false);
        _version = $"{v[0]}.{v[1]:00}";

        // Which way to track: keep the mode the hand controller is using; otherwise go by the mount model.
        var t = await CommandAsync("t"u8.ToArray(), ReplyKind.Exact(2), ct).ConfigureAwait(false);
        if (t[0] is >= 1 and <= 3) _trackingMode = t[0];
        if (v[0] > 2 || (v[0] == 2 && v[1] >= 2)) // 'm' arrived in hand controller version 2.2
        {
            try
            {
                var m = await CommandAsync("m"u8.ToArray(), ReplyKind.Exact(2), ct).ConfigureAwait(false);
                _equatorialModel = EquatorialModels.Contains(m[0]);
            }
            catch (TimeoutException) { }
        }
        IsConnected = true;
    }

    public async Task<MountStatus> GetStatusAsync(CancellationToken ct)
    {
        var e = await CommandAsync("e"u8.ToArray(), ReplyKind.UntilHash, ct).ConfigureAwait(false);
        var position = ParsePreciseRaDec(Encoding.ASCII.GetString(e));
        var gotoReply = await CommandAsync("L"u8.ToArray(), ReplyKind.Exact(2), ct).ConfigureAwait(false);
        var tracking = await CommandAsync("t"u8.ToArray(), ReplyKind.Exact(2), ct).ConfigureAwait(false);
        var aligned = await CommandAsync("J"u8.ToArray(), ReplyKind.Exact(2), ct).ConfigureAwait(false);

        if (tracking[0] is >= 1 and <= 3) _trackingMode = tracking[0];
        bool slewing = gotoReply[0] == (byte)'1' || _axisRates[0] != 0 || _axisRates[1] != 0;
        bool isAligned = aligned[0] == 1;
        var utc = _clock();
        var hz = Transforms.ToHorizontal(position, _site(), utc);
        return new MountStatus(position, hz, slewing, tracking[0] != 0, isAligned,
            isAligned ? "Aligned by hand controller" : "Hand controller is not aligned - run SkyAlign on the hand controller");
    }

    public async Task GotoAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        var reply = await CommandAsync(Encoding.ASCII.GetBytes("r" + FormatPreciseRaDec(target)), ReplyKind.UntilHash, ct).ConfigureAwait(false);
        if (reply.Length != 0) throw new InvalidOperationException("The hand controller rejected the GoTo.");
    }

    public async Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct)
    {
        await CommandAsync(Encoding.ASCII.GetBytes("s" + FormatPreciseRaDec(actual)), ReplyKind.UntilHash, ct).ConfigureAwait(false);
    }

    public async Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct)
    {
        rate = Math.Clamp(rate, -9, 9);
        byte motor = axis == MountAxis.Azimuth ? AzmMotor : AltMotor;
        byte direction = rate >= 0 ? (byte)36 : (byte)37; // 36 = positive, 37 = negative fixed-rate slew
        byte[] cmd = [(byte)'P', 2, motor, direction, (byte)Math.Abs(rate), 0, 0, 0];
        await CommandAsync(cmd, ReplyKind.UntilHash, ct).ConfigureAwait(false);
        _axisRates[(int)axis] = rate;
    }

    public async Task AbortAsync(CancellationToken ct)
    {
        await CommandAsync("M"u8.ToArray(), ReplyKind.UntilHash, ct).ConfigureAwait(false);
        await MoveAxisAsync(MountAxis.Azimuth, 0, ct).ConfigureAwait(false);
        await MoveAxisAsync(MountAxis.Altitude, 0, ct).ConfigureAwait(false);
    }

    public async Task SetTrackingAsync(bool enabled, CancellationToken ct)
    {
        // 0 = off, 1 = alt-az (the Evolution's mode), 2 = EQ north, 3 = EQ south.
        byte mode = !enabled ? (byte)0
            : _trackingMode != 0 ? _trackingMode
            : _equatorialModel ? (_site().LatitudeDeg >= 0 ? (byte)2 : (byte)3)
            : (byte)1;
        await CommandAsync([(byte)'T', mode], ReplyKind.UntilHash, ct).ConfigureAwait(false);
    }

    public void ClearAlignment() { /* alignment lives in the hand controller */ }

    // --- protocol helpers -------------------------------------------------------------

    public static string FormatPreciseRaDec(EquatorialCoordinates c)
    {
        uint ra = AngleToUInt32(AstroMath.Normalize24(c.RaHours) / 24.0);
        uint dec = AngleToUInt32(AstroMath.Normalize360(c.DecDeg) / 360.0);
        // Precise values: the hand controller only uses the top 24 bits.
        return string.Create(CultureInfo.InvariantCulture, $"{ra & 0xFFFFFF00:X8},{dec & 0xFFFFFF00:X8}");
    }

    public static EquatorialCoordinates ParsePreciseRaDec(string reply)
    {
        var parts = reply.TrimEnd('#').Split(',');
        if (parts.Length != 2) throw new FormatException($"Unexpected position reply '{reply}'.");
        uint ra = uint.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        uint dec = uint.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        double raHours = ra / 4294967296.0 * 24.0;
        double decDeg = AstroMath.Normalize180(dec / 4294967296.0 * 360.0);
        return new EquatorialCoordinates(raHours, decDeg);
    }

    private static uint AngleToUInt32(double fraction) => (uint)((ulong)Math.Round(fraction * 4294967296.0) & 0xFFFFFFFF);

    private readonly record struct ReplyKind(int Count)
    {
        public static ReplyKind UntilHash => new(-1);
        public static ReplyKind Exact(int count) => new(count);
    }

    private void OnBytes(ReadOnlyMemory<byte> data)
    {
        lock (_rxLock) _rx.AddRange(data.Span);
        _rxSignal.Release();
    }

    /// <summary>Sends a command and returns the reply without the trailing '#'.</summary>
    private async Task<byte[]> CommandAsync(byte[] command, ReplyKind reply, CancellationToken ct)
    {
        await _commandLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_rxLock) _rx.Clear();
            await _transport.WriteAsync(command, ct).ConfigureAwait(false);

            var deadline = DateTime.UtcNow + ReplyTimeout;
            while (true)
            {
                lock (_rxLock)
                {
                    int end = reply.Count < 0 ? _rx.IndexOf((byte)'#') + 1 : (_rx.Count >= reply.Count ? reply.Count : 0);
                    if (end > 0)
                    {
                        var result = _rx.GetRange(0, end - 1).ToArray();
                        _rx.RemoveRange(0, end);
                        return result;
                    }
                }
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException($"No reply from the hand controller to '{(char)command[0]}'.");
                await _rxSignal.WaitAsync(remaining, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _commandLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        IsConnected = false;
        if (_inbox is not null) await _inbox.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
