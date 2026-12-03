using System.Globalization;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// What a satellite is, in a few words, and the facts its element set gives: when it was launched
/// and how high its orbit is. Worked out from the name and the two lines alone (no other download), so
/// it is short: "Rocket body: a spent Zenit-2 second stage (USSR)".
/// </summary>
public sealed record SatelliteInfo(string What, string Launch, string Orbit)
{
    private const double EarthRadiusKm = 6378.135;
    private const double Mu = 398600.8; // km³/s², WGS-72 as SGP4 uses

    public static SatelliteInfo For(Tle tle) => new(Describe(tle.Name), LaunchText(tle), OrbitText(tle));

    /// <summary>"Launched in 1998 (1998-067A), NORAD 25544".</summary>
    private static string LaunchText(Tle tle)
    {
        string norad = $"NORAD {tle.CatalogNumber}";
        string field = tle.Line1.Length >= 17 ? tle.Line1.Substring(9, 8).Trim() : "";
        if (field.Length < 5 || !int.TryParse(field[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int yy)) return norad;
        int year = yy < 57 ? 2000 + yy : 1900 + yy;
        return $"Launched in {year} ({year}-{field[2..]}), {norad}";
    }

    /// <summary>"Orbits about 420 km up, tilted 52° to the equator, once every 93 min".</summary>
    private static string OrbitText(Tle tle)
    {
        double n = tle.MeanMotionRevPerDay * 2 * Math.PI / 86400;
        if (n <= 0) return "";
        double a = Math.Cbrt(Mu / (n * n));
        double perigee = a * (1 - tle.Eccentricity) - EarthRadiusKm, apogee = a * (1 + tle.Eccentricity) - EarthRadiusKm;
        string height = apogee - perigee < 20 ? $"about {Round((perigee + apogee) / 2):#,0} km up" : $"{Round(perigee):#,0}-{Round(apogee):#,0} km up";
        string period = tle.PeriodMinutes < 120 ? $"{tle.PeriodMinutes:0} min" : $"{tle.PeriodMinutes / 60:0.0} h";
        string tilt = tle.InclinationDeg > 90 ? $"tilted {tle.InclinationDeg:0}° (going east to west)" : $"tilted {tle.InclinationDeg:0}° to the equator";
        return $"Orbits {height}, {tilt}, once every {period}";
    }

    private static double Round(double km) => Math.Round(km / 10) * 10;

    // Rocket stages by their US (Sheldon) designation or name, and who launched them.
    private static readonly (string Prefix, string Text)[] Rockets =
    [
        ("SL-16", "a spent Zenit-2 second stage (USSR/Ukraine), about 11 m long"),
        ("SL-14", "a spent Tsyklon-3 third stage (USSR)"),
        ("SL-12", "a spent Proton upper stage (USSR/Russia)"),
        ("SL-8", "a spent Kosmos-3M second stage (USSR/Russia)"),
        ("SL-6", "a spent Molniya upper stage (USSR)"),
        ("SL-4", "a spent Soyuz upper stage (USSR/Russia)"),
        ("SL-3", "a spent Vostok upper stage (USSR)"),
        ("CZ-", "a spent Long March stage (China)"),
        ("ARIANE", "a spent Ariane stage (Europe)"),
        ("DELTA", "a spent Delta stage (USA)"),
        ("ATLAS", "a spent Atlas-Centaur stage (USA)"),
        ("TITAN", "a spent Titan stage (USA)"),
        ("THOR", "a spent Thor-Agena stage (USA)"),
        ("H-2A", "a spent H-IIA stage (Japan)"),
        ("GSLV", "a spent GSLV stage (India)"),
        ("FALCON", "a spent Falcon 9 stage (USA)"),
    ];

    // Well-known satellites, by name or the start of one.
    private static readonly (string Prefix, string Text)[] Known =
    [
        ("ISS", "Space station: the International Space Station"),
        ("CSS", "Space station: China's Tiangong"),
        ("HST", "Space telescope: Hubble (NASA/ESA)"),
        ("PROGRESS", "Cargo ship to the ISS (Russia)"),
        ("SOYUZ", "Crew ship to the ISS (Russia)"),
        ("CREW DRAGON", "Crew ship (SpaceX)"),
        ("DRAGON", "Cargo ship (SpaceX)"),
        ("TIANZHOU", "Cargo ship to Tiangong (China)"),
        ("SZ-", "Part of a Shenzhou crew ship (China)"),
        ("SHENZHOU", "Crew ship to Tiangong (China)"),
        ("STARLINK", "Internet satellite (SpaceX Starlink)"),
        ("SPACEMOBILE", "Phone-network satellite (AST SpaceMobile) with a large flat antenna"),
        ("ENVISAT", "Earth-observation satellite (ESA), out of contact since 2012"),
        ("AQUA", "Earth-observation satellite (NASA)"),
        ("TERRA", "Earth-observation satellite (NASA)"),
        ("AJISAI", "Geodetic satellite (Japan): a ball of mirrors that flashes"),
        ("XRISM", "X-ray space telescope (JAXA/NASA)"),
        ("COSMOS", "Soviet or Russian satellite"),
        ("USA ", "US government satellite"),
        ("YAOGAN", "Chinese reconnaissance satellite"),
    ];

    /// <summary>What it is, from its name; "Satellite" when the name says nothing.</summary>
    public static string Describe(string name)
    {
        string n = name.Trim().ToUpperInvariant();
        bool rocket = n.Contains(" R/B", StringComparison.Ordinal);
        if (rocket)
        {
            foreach (var (prefix, text) in Rockets)
                if (n.StartsWith(prefix, StringComparison.Ordinal) || n.Contains(" " + prefix, StringComparison.Ordinal))
                    return "Rocket body: " + text;
            return "Rocket body: a spent rocket stage left in orbit";
        }
        if (n.Contains(" DEB", StringComparison.Ordinal)) return "Debris: a piece from an earlier launch or break-up";
        foreach (var (prefix, text) in Known)
            if (n.StartsWith(prefix, StringComparison.Ordinal)) return text;
        return "Satellite";
    }
}
