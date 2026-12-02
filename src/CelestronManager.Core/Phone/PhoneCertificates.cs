using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CelestronManager.Core.Phone;

/// <summary>
/// Certificates for the phone page. Phone browsers only give a page the compass and motion sensors
/// when it is served over HTTPS, so this app makes its own small certificate authority (kept on
/// disk, so the phone only has to accept or install it once) and from it a server certificate
/// for this PC's current network addresses.
/// </summary>
public static class PhoneCertificates
{
    public const string AuthorityName = "Celestron Manager local certificate";

    /// <summary>Loads the authority from <paramref name="folder"/>, or makes one and saves it there.</summary>
    public static X509Certificate2 LoadOrCreateAuthority(string folder)
    {
        string path = Path.Combine(folder, "phone-ca.pfx");
        if (File.Exists(path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.Exportable);
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(30)) return existing;
            }
            catch (CryptographicException)
            {
                // Unreadable: make a new one below. The phone will have to accept it again.
            }
        }
        var ca = CreateAuthority();
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, ca.Export(X509ContentType.Pfx));
        return ca;
    }

    public static X509Certificate2 CreateAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={AuthorityName}, O=Celestron Manager", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return Reload(cert);
    }

    /// <summary>
    /// A server certificate for <paramref name="hostNames"/> and <paramref name="addresses"/>, signed by
    /// <paramref name="authority"/>. Valid for 397 days, the most iPhones accept.
    /// </summary>
    public static X509Certificate2 CreateServerCertificate(X509Certificate2 authority, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Celestron Manager phone page", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in hostNames.Distinct(StringComparer.OrdinalIgnoreCase)) san.AddDnsName(name);
        foreach (var ip in addresses.Distinct()) san.AddIpAddress(ip);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // server authentication
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));

        var now = DateTimeOffset.UtcNow;
        var notAfter = now.AddDays(397);
        if (notAfter > authority.NotAfter) notAfter = authority.NotAfter;
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7f; // keep it positive
        using var signed = request.Create(authority, now.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        return Reload(withKey);
    }

    /// <summary>
    /// Round-trips through PFX so the private key is stored the way Windows' TLS stack needs
    /// (it cannot use the in-memory keys <see cref="CertificateRequest"/> makes).
    /// </summary>
    private static X509Certificate2 Reload(X509Certificate2 cert) =>
        X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

    /// <summary>True if <paramref name="cert"/> names every one of <paramref name="addresses"/> and is not about to expire.</summary>
    public static bool Covers(X509Certificate2 cert, IEnumerable<IPAddress> addresses)
    {
        if (cert.NotAfter < DateTime.Now.AddDays(7)) return false;
        var ext = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (ext is null) return false;
        var have = ext.EnumerateIPAddresses().ToHashSet();
        return addresses.All(have.Contains);
    }

    /// <summary>
    /// Loads the saved server certificate if it still covers this PC's addresses, or makes a new one.
    /// Reusing it means the phone does not have to accept a new certificate every time.
    /// </summary>
    public static X509Certificate2 LoadOrCreateServerCertificate(string folder, X509Certificate2 authority, IReadOnlyList<IPAddress> addresses)
    {
        string path = Path.Combine(folder, "phone-server.pfx");
        if (File.Exists(path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                if (existing.HasPrivateKey && existing.Issuer == authority.Subject && Covers(existing, addresses)) return existing;
            }
            catch (CryptographicException)
            {
            }
        }
        string host = Dns.GetHostName();
        var cert = CreateServerCertificate(authority, ["localhost", host, host + ".local"], addresses.Append(IPAddress.Loopback));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return cert;
    }

    /// <summary>
    /// This PC's IPv4 addresses, most likely reachable from a phone first: networks with a gateway
    /// (the home or telescope WiFi; this includes a Hyper-V switch bridged to the WiFi), then Wi-Fi
    /// and wired adapters, then virtual ones (WSL, VMware, VPNs), which a phone usually cannot reach.
    /// </summary>
    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        var list = new List<(IPAddress ip, int rank)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            string text = (nic.Name + " " + nic.Description).ToLowerInvariant();
            bool looksVirtual = text.Contains("virtual") || text.Contains("hyper-v") || text.Contains("vethernet") || text.Contains("wsl")
                || text.Contains("vpn") || text.Contains("bluetooth") || text.Contains("vmware") || text.Contains("virtualbox");
            int rank = hasGateway ? 0 : !looksVirtual ? 1 : 2;
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue; // no DHCP answer
                list.Add((ua.Address, rank));
            }
        }
        return list.OrderBy(x => x.rank).Select(x => x.ip).Distinct().ToList();
    }
}
