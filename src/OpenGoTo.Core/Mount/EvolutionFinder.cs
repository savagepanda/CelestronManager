using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OpenGoTo.Core.Mount;

/// <summary>A Celestron mount that answered on the network.</summary>
public sealed record FoundMount(string Host, string Versions)
{
    public override string ToString() => Versions.Length > 0 ? $"{Host}  (motors v{Versions})" : Host;
}

/// <summary>
/// Finds Evolution mounts (and other Celestron WiFi modules that pass the AUX bus through) on the
/// networks this computer is on: every address is tried on port 2000, and those that open it are
/// asked for the azimuth motor's version. Only a mount answers that, so a router or printer that
/// happens to listen on port 2000 isn't listed. Asking for the version doesn't move anything.
/// </summary>
public static class EvolutionFinder
{
    /// <summary>The most addresses tried on one network. Larger networks are tried only near this computer's own address.</summary>
    public const int MaxAddressesPerNetwork = 1022;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(1500);
    private const int Parallel = 128;

    /// <summary>Looks for mounts on every network this computer is on, leaving out <paramref name="skipHosts"/>.</summary>
    public static async Task<IReadOnlyList<FoundMount>> FindAsync(IEnumerable<string> skipHosts, CancellationToken ct)
    {
        var skip = new HashSet<string>(skipHosts, StringComparer.OrdinalIgnoreCase);
        var addresses = AddressesToTry(WorthTrying(LocalNetworks().ToList())).Where(a => !skip.Contains(a.ToString())).ToList();
        using var gate = new SemaphoreSlim(Parallel);
        var probes = addresses.Select(async address =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var versions = await ProbeAsync(address.ToString(), AuxMount.DefaultWifiPort, ConnectTimeout, ReplyTimeout, ct).ConfigureAwait(false);
                return versions is null ? null : new FoundMount(address.ToString(), versions);
            }
            finally
            {
                gate.Release();
            }
        });
        var found = await Task.WhenAll(probes).ConfigureAwait(false);
        return found.OfType<FoundMount>().OrderBy(m => IPAddress.Parse(m.Host).GetAddressBytes(), ByteOrder.Instance).ToList();
    }

    /// <summary>
    /// Whether a Celestron mount answers at <paramref name="host"/>: its azimuth motor's version
    /// (such as "7.11"), or null if nothing there opens the port or answers like a mount.
    /// </summary>
    public static async Task<string?> ProbeAsync(string host, int port, TimeSpan connectTimeout, TimeSpan replyTimeout, CancellationToken ct)
    {
        using var client = new TcpClient { NoDelay = true };
        using (var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connecting.CancelAfter(connectTimeout);
            try
            {
                await client.ConnectAsync(host, port, connecting.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return null;
            }
        }

        using var replying = CancellationTokenSource.CreateLinkedTokenSource(ct);
        replying.CancelAfter(replyTimeout);
        try
        {
            var stream = client.GetStream();
            var ask = new AuxPacket(AuxDevice.App, AuxDevice.AzmMotor, AuxCommand.GetVersion, []).Encode();
            await stream.WriteAsync(ask, replying.Token).ConfigureAwait(false);
            var parser = new AuxPacketParser();
            var buffer = new byte[256];
            while (true)
            {
                int n = await stream.ReadAsync(buffer, replying.Token).ConfigureAwait(false);
                if (n <= 0) return null;
                // The bus echoes the question back (from the app); the answer comes from the motor.
                foreach (var p in parser.Feed(buffer.AsSpan(0, n)))
                    if (p.Source == AuxDevice.AzmMotor && p.Command == AuxCommand.GetVersion)
                        return p.Data.Length >= 2 ? $"{p.Data[0]}.{p.Data[1]:00}" : "";
                if (parser.BadPackets > 8) return null; // not speaking AUX
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// The addresses to try on these networks (each a computer's own address and its prefix length):
    /// every host address but the computer's own addresses. A network too big to try whole is tried only in the
    /// /24 around the computer's address, where a small router puts its devices.
    /// </summary>
    public static IReadOnlyList<IPAddress> AddressesToTry(IEnumerable<(IPAddress Own, int PrefixLength)> networks)
    {
        var list = networks.ToList();
        var result = new List<IPAddress>();
        var seen = list.Where(n => n.Own.AddressFamily == AddressFamily.InterNetwork).Select(n => ToUInt(n.Own)).ToHashSet(); // never this computer
        foreach (var (own, prefixLength) in list)
        {
            if (own.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(own)) continue;
            uint self = ToUInt(own);
            if ((self & 0xFFFF0000) == 0xA9FE0000) continue; // 169.254.x.x: no router gave this computer an address
            int prefix = prefixLength;
            if (prefix is < 1 or > 30) continue;
            if ((1L << (32 - prefix)) - 2 > MaxAddressesPerNetwork) prefix = 24;
            uint mask = uint.MaxValue << (32 - prefix);
            uint network = self & mask, broadcast = network | ~mask;
            for (uint a = network + 1; a < broadcast; a++)
                if (seen.Add(a)) result.Add(FromUInt(a));
        }
        return result;
    }

    /// <summary>
    /// The networks with a gateway: a router's network has one, while the networks virtual machines,
    /// WSL and Docker make on this computer don't (and can hold no mount). With no gateway anywhere,
    /// all of them, in case the router gives none.
    /// </summary>
    public static IEnumerable<(IPAddress Own, int PrefixLength)> WorthTrying(IReadOnlyList<(IPAddress Own, int PrefixLength, bool HasGateway)> networks) =>
        (networks.Any(n => n.HasGateway) ? networks.Where(n => n.HasGateway) : networks).Select(n => (n.Own, n.PrefixLength));

    private static IEnumerable<(IPAddress, int, bool)> LocalNetworks()
    {
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }
        foreach (var nic in interfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            UnicastIPAddressInformationCollection addresses;
            bool hasGateway;
            try
            {
                var properties = nic.GetIPProperties();
                addresses = properties.UnicastAddresses;
                hasGateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            }
            catch (NetworkInformationException)
            {
                continue;
            }
            foreach (var a in addresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return (a.Address, a.PrefixLength, hasGateway);
        }
    }

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress FromUInt(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y)
        {
            if (x is null || y is null) return Comparer<byte[]?>.Default.Compare(x, y);
            for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return x.Length.CompareTo(y.Length);
        }
    }
}
