using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Mount;

namespace OpenGoTo.Core.Simulation;

/// <summary>How a simulated motor controller's GoTo gets from one 24-bit position count to another.</summary>
public enum AuxGotoPath
{
    /// <summary>The short way round, across the wrap-around point if need be.</summary>
    Shortest,
    /// <summary>Counts are plain numbers 0..2^24: never crosses 0, so it may go nearly a whole turn the other way.</summary>
    Unsigned,
    /// <summary>Counts are signed, -2^23..2^23: never crosses half a turn.</summary>
    Signed,
}

/// <summary>
/// Emulates the Evolution's AUX motor controllers behind the WiFi module: a TCP server on localhost
/// that echoes every packet (as the real WiFi bridge does) and answers motor commands.
/// </summary>
public sealed class AuxSimulator : IAsyncDisposable
{
    private static readonly double[] MoveRatesDegPerSec = [0, 0.0084, 0.0167, 0.033, 0.067, 0.133, 0.5, 1, 2, 4];

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _lock = new();
    private readonly Motor[] _motors = [new(), new()];
    private Task? _acceptLoop;

    public AuxSimulator(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public double GotoFastDegPerSec { get; set; } = 4;
    public double GotoSlowDegPerSec { get; set; } = 0.5;
    public int PacketsReceived { get; private set; }

    /// <summary>How a GoTo gets to its target (it isn't known which the real controllers do).</summary>
    public AuxGotoPath GotoPath { get; set; } = AuxGotoPath.Shortest;

    /// <summary>The longest turn any GoTo has asked of a motor (degrees), to catch a GoTo that goes the long way round.</summary>
    public double LongestGotoDeg { get; private set; }

    public void Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>Motor shaft angle in degrees (azimuth [0,360), altitude [-180,180)).</summary>
    public double GetMotorDegrees(MountAxis axis)
    {
        lock (_lock)
        {
            Advance();
            double deg = _motors[(int)axis].PositionDeg;
            return axis == MountAxis.Azimuth ? AstroMath.Normalize360(deg) : AstroMath.Normalize180(deg);
        }
    }

    public void SetMotorDegrees(MountAxis axis, double deg)
    {
        lock (_lock)
        {
            Advance();
            var m = _motors[(int)axis];
            m.PositionDeg = deg;
            m.GotoTargetDeg = null;
        }
    }

    public bool IsMoving(MountAxis axis)
    {
        lock (_lock)
        {
            Advance();
            var m = _motors[(int)axis];
            return m.GotoTargetDeg is not null || m.MoveRateDegPerSec != 0;
        }
    }

    /// <summary>Current guide (tracking) rate in arcsec/s.</summary>
    public double GetGuideRateArcsecPerSec(MountAxis axis)
    {
        lock (_lock) return _motors[(int)axis].GuideRateDegPerSec * 3600;
    }

    private sealed class Motor
    {
        public double PositionDeg;
        public double? GotoTargetDeg;
        public double GotoSpeed;
        public double MoveRateDegPerSec;
        public double GuideRateDegPerSec;
    }

    private double _lastAdvance;

    private void Advance()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastAdvance;
        _lastAdvance = now;
        foreach (var m in _motors)
        {
            if (m.GotoTargetDeg is { } target)
            {
                double diff = GotoDistance(m.PositionDeg, target);
                double step = m.GotoSpeed * dt;
                if (Math.Abs(diff) <= step) { m.PositionDeg = target; m.GotoTargetDeg = null; }
                else m.PositionDeg += Math.Sign(diff) * step;
            }
            else if (m.MoveRateDegPerSec != 0)
            {
                m.PositionDeg += m.MoveRateDegPerSec * dt;
            }
            else
            {
                m.PositionDeg += m.GuideRateDegPerSec * dt;
            }
            m.PositionDeg = AstroMath.Normalize360(m.PositionDeg);
        }
    }

    /// <summary>How far (degrees, sign = direction) a GoTo turns from one position to another.</summary>
    private double GotoDistance(double fromDeg, double toDeg) => GotoPath switch
    {
        AuxGotoPath.Unsigned => AstroMath.Normalize360(toDeg) - AstroMath.Normalize360(fromDeg),
        AuxGotoPath.Signed => AstroMath.Normalize180(toDeg) - AstroMath.Normalize180(fromDeg),
        _ => AstroMath.Normalize180(toDeg - fromDeg),
    };

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeClientAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task ServeClientAsync(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var parser = new AuxPacketParser();
        var buffer = new byte[1024];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (n == 0) return;
                foreach (var packet in parser.Feed(buffer.AsSpan(0, n)))
                {
                    PacketsReceived++;
                    await stream.WriteAsync(packet.Encode(), _cts.Token).ConfigureAwait(false); // bus echo
                    var reply = Handle(packet);
                    if (reply is not null)
                        await stream.WriteAsync(reply.Encode(), _cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    private AuxPacket? Handle(AuxPacket p)
    {
        int axis = p.Destination switch { AuxDevice.AzmMotor => 0, AuxDevice.AltMotor => 1, _ => -1 };
        if (axis < 0) return null;
        byte[] data = [];
        lock (_lock)
        {
            Advance();
            var m = _motors[axis];
            switch (p.Command)
            {
                case AuxCommand.GetVersion:
                    data = [7, 11];
                    break;
                case AuxCommand.GetPosition:
                    data = AuxPacket.Int24(AuxMount.DegreesToSteps(m.PositionDeg));
                    break;
                case AuxCommand.SetPosition:
                    m.PositionDeg = AuxMount.StepsToDegrees(p.DataAsInt());
                    break;
                case AuxCommand.GotoFast:
                case AuxCommand.GotoSlow:
                    m.GotoTargetDeg = AuxMount.StepsToDegrees(p.DataAsInt());
                    LongestGotoDeg = Math.Max(LongestGotoDeg, Math.Abs(GotoDistance(m.PositionDeg, m.GotoTargetDeg.Value)));
                    m.GotoSpeed = p.Command == AuxCommand.GotoFast ? GotoFastDegPerSec : GotoSlowDegPerSec;
                    m.MoveRateDegPerSec = 0;
                    m.GuideRateDegPerSec = 0;
                    break;
                case AuxCommand.SlewDone:
                    data = [m.GotoTargetDeg is null ? (byte)0xFF : (byte)0x00];
                    break;
                case AuxCommand.MovePos:
                case AuxCommand.MoveNeg:
                    int rate = p.Data.Length > 0 ? Math.Min((int)p.Data[0], 9) : 0;
                    m.MoveRateDegPerSec = MoveRatesDegPerSec[rate] * (p.Command == AuxCommand.MovePos ? 1 : -1);
                    m.GotoTargetDeg = null;
                    break;
                case AuxCommand.SetPosGuideRate:
                case AuxCommand.SetNegGuideRate:
                    double arcsec = p.DataAsInt() / 1024.0;
                    m.GuideRateDegPerSec = arcsec / 3600 * (p.Command == AuxCommand.SetPosGuideRate ? 1 : -1);
                    break;
                default:
                    return null; // unknown commands are not answered
            }
        }
        return new AuxPacket(p.Destination, p.Source, p.Command, data);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        if (_acceptLoop is not null) { try { await _acceptLoop.ConfigureAwait(false); } catch (Exception) { } }
        _cts.Dispose();
    }
}
