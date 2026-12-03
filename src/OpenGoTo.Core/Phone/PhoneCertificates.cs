using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpenGoTo.Core.Phone;

/// <summary>
/// Certificates for the phone page. Phone browsers only give a page the compass and motion sensors
/// when it is served over HTTPS, so this app makes its own small certificate authority (kept on
/// disk, so the phone only has to accept or install it once) and from it a server certificate
/// for this PC's current network addresses.
///
/// The phone is asked to trust the authority, so it is limited (an X.509 name constraint) to
/// local network addresses and local names. Even if someone copied its key off this PC, it could
/// not vouch for a website on the internet. Its key files are readable only by their owner.
/// </summary>
public static class PhoneCertificates
{
    public const string AuthorityName = "OpenGoTo local certificate";

    private const string NameConstraintsOid = "2.5.29.30";

    /// <summary>The address ranges the authority may vouch for: private, carrier-grade NAT (Tailscale), link-local and loopback.</summary>
    private static readonly (IPAddress Network, int PrefixLength)[] LocalRanges =
    [
        (IPAddress.Parse("10.0.0.0"), 8),
        (IPAddress.Parse("172.16.0.0"), 12),
        (IPAddress.Parse("192.168.0.0"), 16),
        (IPAddress.Parse("100.64.0.0"), 10),
        (IPAddress.Parse("169.254.0.0"), 16),
        (IPAddress.Parse("127.0.0.0"), 8),
        (IPAddress.Parse("fc00::"), 7),
        (IPAddress.Parse("fe80::"), 10),
        (IPAddress.IPv6Loopback, 128),
    ];

    /// <summary>The names the authority may vouch for (each also covers names ending in "." + it).</summary>
    private static readonly string[] LocalNames = ["localhost", "local", "lan", "home.arpa"];

    /// <summary>Loads the authority from <paramref name="folder"/>, or makes one and saves it there.</summary>
    public static X509Certificate2 LoadOrCreateAuthority(string folder)
    {
        string path = Path.Combine(folder, "phone-ca.pfx");
        if (File.Exists(path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.Exportable);
                // Authorities from before the name constraint are replaced; the phone has to accept the new one once.
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(30) && IsNameConstrained(existing))
                {
                    MakeOwnerOnly(path);
                    return existing;
                }
            }
            catch (CryptographicException)
            {
                // Unreadable: make a new one below. The phone will have to accept it again.
            }
        }
        var ca = CreateAuthority();
        Directory.CreateDirectory(folder);
        WriteOwnerOnly(path, ca.Export(X509ContentType.Pfx));
        return ca;
    }

    public static X509Certificate2 CreateAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={AuthorityName}, O=OpenGoTo", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(new X509Extension(NameConstraintsOid, EncodeLocalNameConstraints(), critical: true));
        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return Reload(cert);
    }

    /// <summary>True if <paramref name="authority"/> carries a name constraint (made by this version or later).</summary>
    public static bool IsNameConstrained(X509Certificate2 authority) =>
        authority.Extensions.Cast<X509Extension>().Any(e => e.Oid?.Value == NameConstraintsOid);

    /// <summary>True for an address the authority may vouch for (a private, CGNAT, link-local or loopback one).</summary>
    public static bool IsLocalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        foreach (var (network, prefix) in LocalRanges)
        {
            byte[] net = network.GetAddressBytes();
            if (net.Length != bytes.Length) continue;
            int full = prefix / 8, rest = prefix % 8;
            bool match = bytes.AsSpan(0, full).SequenceEqual(net.AsSpan(0, full));
            if (match && rest > 0)
            {
                int mask = 0xff << (8 - rest) & 0xff;
                match = (bytes[full] & mask) == (net[full] & mask);
            }
            if (match) return true;
        }
        return false;
    }

    /// <summary>True for a name the authority may vouch for ("localhost", or one ending in .local, .lan or .home.arpa).</summary>
    public static bool IsLocalName(string name) =>
        LocalNames.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + n, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// NameConstraints ::= SEQUENCE { permittedSubtrees [0] GeneralSubtrees } (RFC 5280 4.2.1.10), with a
    /// dNSName [2] subtree per local name and an iPAddress [7] subtree (address then mask) per local range.
    /// </summary>
    private static byte[] EncodeLocalNameConstraints()
    {
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, isConstructed: true)))
        {
            foreach (string name in LocalNames)
                using (writer.PushSequence())
                    writer.WriteCharacterString(System.Formats.Asn1.UniversalTagNumber.IA5String, name,
                        new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 2));
            foreach (var (network, prefix) in LocalRanges)
            {
                byte[] net = network.GetAddressBytes();
                byte[] value = new byte[net.Length * 2];
                net.CopyTo(value, 0);
                for (int i = 0; i < net.Length; i++)
                {
                    int bits = Math.Clamp(prefix - i * 8, 0, 8);
                    value[net.Length + i] = (byte)(0xff << (8 - bits) & 0xff);
                }
                using (writer.PushSequence())
                    writer.WriteOctetString(value, new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 7));
            }
        }
        return writer.Encode();
    }

    /// <summary>
    /// A server certificate for <paramref name="hostNames"/> and <paramref name="addresses"/>, signed by
    /// <paramref name="authority"/>. Valid for 397 days, the most iPhones accept. Names and addresses
    /// outside the authority's name constraint are left out: phones reject a certificate naming any.
    /// </summary>
    public static X509Certificate2 CreateServerCertificate(X509Certificate2 authority, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=OpenGoTo phone page", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in hostNames.Where(IsLocalName).Distinct(StringComparer.OrdinalIgnoreCase)) san.AddDnsName(name);
        foreach (var ip in addresses.Where(IsLocalAddress).Distinct()) san.AddIpAddress(ip);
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
                if (existing.HasPrivateKey && IsSignedBy(existing, authority) && Covers(existing, addresses.Where(IsLocalAddress)))
                {
                    MakeOwnerOnly(path);
                    return existing;
                }
            }
            catch (CryptographicException)
            {
            }
        }
        string host = Dns.GetHostName();
        var cert = CreateServerCertificate(authority, ["localhost", host + ".local"], addresses.Append(IPAddress.Loopback));
        Directory.CreateDirectory(folder);
        WriteOwnerOnly(path, cert.Export(X509ContentType.Pfx));
        return cert;
    }

    /// <summary>
    /// True if <paramref name="cert"/> was issued by this <paramref name="authority"/>'s key. The subject
    /// name alone is not enough: a replaced authority keeps the same name.
    /// </summary>
    private static bool IsSignedBy(X509Certificate2 cert, X509Certificate2 authority)
    {
        if (cert.Issuer != authority.Subject) return false;
        var aki = cert.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault()?.KeyIdentifier;
        var ski = authority.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()?.SubjectKeyIdentifierBytes;
        return aki is { } a && ski is { } s && a.Span.SequenceEqual(s.Span);
    }

    /// <summary>Writes a key file that only its owner can read (on Linux and macOS; on Windows the folder is in the user's profile).</summary>
    private static void WriteOwnerOnly(string path, byte[] bytes)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(path, bytes);
            return;
        }
        File.Delete(path); // UnixCreateMode only applies to a new file
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using var stream = new FileStream(path, options);
        stream.Write(bytes);
    }

    /// <summary>Tightens a key file saved by an earlier version, which the umask may have left readable by everyone.</summary>
    private static void MakeOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
                if (!IsLocalAddress(ua.Address)) continue; // a public address: the certificate cannot name it
                list.Add((ua.Address, rank));
            }
        }
        return list.OrderBy(x => x.rank).Select(x => x.ip).Distinct().ToList();
    }
}
