using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace CelestronManager.Server;

/// <summary>What the whole server shares: its data folder, settings, certificate authority and addresses.</summary>
public sealed record ServerContext(string DataFolder, ServerConfig Config, X509Certificate2 Authority, IReadOnlyList<IPAddress> Addresses)
{
    /// <summary>IPv6 addresses go in brackets in a URL.</summary>
    public static string HostText(IPAddress a) => a.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{a}]" : a.ToString();

    /// <summary>
    /// The telescope's pages, with its key: the browser UI on this computer (plain HTTP), and the phone
    /// page on the network (HTTPS, one per address this computer has; the browser UI also works there).
    /// The browser's own address comes first when it is one of them.
    /// </summary>
    public RigLinks LinksFor(Rig rig, HttpRequest request)
    {
        string page = $"/r/{Uri.EscapeDataString(rig.Id)}/";
        string path = $"{page}#k={rig.Key}";
        var phone = Addresses.Select(a => $"https://{HostText(a)}:{Config.HttpsPort}{page}phone#k={rig.Key}").ToList();
        string host = request.Host.Host;
        int first = phone.FindIndex(u => new Uri(u).Host.Trim('[', ']') == host.Trim('[', ']'));
        if (first > 0) (phone[0], phone[first]) = (phone[first], phone[0]);
        return new RigLinks($"http://localhost:{Config.HttpPort}{path}", phone);
    }
}

public sealed record RigLinks(string Local, IReadOnlyList<string> Phone);
