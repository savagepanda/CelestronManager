using System.Net;
using System.Net.Sockets;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Simulation;

namespace OpenGoTo.Tests;

public class EvolutionFinderTests
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task AMount_AnswersWithItsMotorVersion()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        var version = await EvolutionFinder.ProbeAsync("127.0.0.1", sim.Port, Quick, Quick, CancellationToken.None);
        Assert.NotNull(version);
        Assert.Matches(@"^\d+\.\d\d$", version);
    }

    [Fact]
    public async Task SomethingElseOnThePort_IsNotAMount()
    {
        // A router's or printer's service that opens the port, reads, and says something that isn't AUX.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.ReadAsync(new byte[64]);
            await stream.WriteAsync("HTTP/1.0 400 Bad Request\r\n\r\n"u8.ToArray());
            await Task.Delay(3000);
        });
        try
        {
            Assert.Null(await EvolutionFinder.ProbeAsync("127.0.0.1", port, Quick, TimeSpan.FromMilliseconds(500), CancellationToken.None));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task NothingListening_IsNotAMount()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        Assert.Null(await EvolutionFinder.ProbeAsync("127.0.0.1", port, Quick, Quick, CancellationToken.None));
    }

    [Fact]
    public void ASmallNetwork_IsTriedWhole_ButNotThisComputer()
    {
        var tried = EvolutionFinder.AddressesToTry([(IPAddress.Parse("192.168.8.100"), 24)]);
        Assert.Equal(253, tried.Count);
        Assert.Equal("192.168.8.1", tried[0].ToString());
        Assert.Equal("192.168.8.254", tried[^1].ToString());
        Assert.DoesNotContain(IPAddress.Parse("192.168.8.100"), tried);
    }

    [Fact]
    public void ABigNetwork_IsTriedNearThisComputer()
    {
        var tried = EvolutionFinder.AddressesToTry([(IPAddress.Parse("10.20.30.40"), 8)]);
        Assert.Equal(253, tried.Count);
        Assert.All(tried, a => Assert.StartsWith("10.20.30.", a.ToString()));
    }

    [Fact]
    public void NoRealNetwork_IsNotTried()
    {
        var tried = EvolutionFinder.AddressesToTry([
            (IPAddress.Parse("169.254.10.20"), 16),
            (IPAddress.Loopback, 8),
            (IPAddress.IPv6Loopback, 128),
        ]);
        Assert.Empty(tried);
    }

    [Fact]
    public void TwoAddressesOnOneNetwork_TryEachAddressOnce_AndNeitherOfThem()
    {
        var tried = EvolutionFinder.AddressesToTry([(IPAddress.Parse("192.168.1.10"), 24), (IPAddress.Parse("192.168.1.11"), 24)]);
        Assert.Equal(252, tried.Count);
        Assert.Equal(tried.Count, tried.Distinct().Count());
        Assert.DoesNotContain(IPAddress.Parse("192.168.1.10"), tried);
        Assert.DoesNotContain(IPAddress.Parse("192.168.1.11"), tried);
    }

    [Fact]
    public void VirtualMachineNetworks_AreSkipped_WhenThereIsARouter()
    {
        var router = (IPAddress.Parse("192.168.8.20"), 24, true);
        var vmware = (IPAddress.Parse("192.168.194.1"), 24, false);
        Assert.Equal([(router.Item1, 24)], EvolutionFinder.WorthTrying([router, vmware]).ToList());
        Assert.Single(EvolutionFinder.WorthTrying([vmware]));
    }

    [Fact]
    public async Task MountsInUseHere_AreListed()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        var transport = new TcpTransport("127.0.0.1", sim.Port);
        await transport.OpenAsync(CancellationToken.None);
        Assert.Contains("127.0.0.1", TcpTransport.OpenHosts(sim.Port));
        await transport.DisposeAsync();
        Assert.DoesNotContain("127.0.0.1", TcpTransport.OpenHosts(sim.Port));
    }
}
