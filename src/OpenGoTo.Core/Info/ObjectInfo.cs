using System.Globalization;
using System.Text.RegularExpressions;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.Info;

public enum InfoSubject { Star, DeepSky, SolarSystem, Satellite, Aircraft }

/// <summary>
/// What to look up about an object on the web: what it is, and the names and numbers the services
/// know it by. <see cref="Key"/> is the object's id ("M 42", "sat:25544", "ac:a1b2c3").
/// </summary>
/// <param name="Titles">Wikipedia article titles to try, best first.</param>
/// <param name="SimbadId">A name SIMBAD resolves (stars and deep-sky objects).</param>
/// <param name="Norad">A satellite's catalogue number.</param>
/// <param name="Hex">An aircraft's ICAO address.</param>
/// <param name="Facts">Facts already known, shown first.</param>
public sealed record InfoQuery(
    string Key, InfoSubject Subject, string Name, IReadOnlyList<string> Titles,
    string? SimbadId = null, int? Norad = null, string? Hex = null, string? Registration = null,
    string? AircraftModel = null, IReadOnlyList<InfoFact>? Facts = null, ObjectKind? Kind = null)
{
    /// <summary>A star, deep-sky object, planet, the Moon or the Sun from the catalogue.</summary>
    public static InfoQuery ForObject(CelestialObject obj) => obj.Kind switch
    {
        ObjectKind.Star or ObjectKind.DoubleStar when obj.Id.StartsWith("HR ", StringComparison.Ordinal) =>
            new(obj.Id, InfoSubject.Star, obj.Name, InfoTitles.ForStar(obj), SimbadId: obj.Id, Kind: obj.Kind),
        ObjectKind.Planet or ObjectKind.Moon or ObjectKind.Sun =>
            new(obj.Id, InfoSubject.SolarSystem, obj.Name, InfoTitles.ForSolarSystem(obj.Name), Kind: obj.Kind),
        _ => new(obj.Id, InfoSubject.DeepSky, obj.Name, InfoTitles.ForDeepSky(obj), SimbadId: obj.Id, Kind: obj.Kind),
    };

    /// <summary>A satellite by its catalogue number and the name in its element set.</summary>
    public static InfoQuery ForSatellite(int norad, string name) =>
        new($"sat:{norad}", InfoSubject.Satellite, name, InfoTitles.ForSatellite(name), Norad: norad);

    /// <summary>An aircraft by its ICAO address, with what is known of it (the model only when looked up at adsbdb).</summary>
    public static InfoQuery ForAircraft(string hex, string name, string? registration, string? typeCode, string? model, string? owner)
    {
        var facts = new List<InfoFact>();
        if (model is { Length: > 0 }) facts.Add(new("Model", typeCode is { Length: > 0 } && !model.Contains(typeCode, StringComparison.OrdinalIgnoreCase) ? $"{model} ({typeCode})" : model));
        else if (typeCode is { Length: > 0 }) facts.Add(new("Type code", typeCode));
        if (registration is { Length: > 0 }) facts.Add(new("Registration", registration));
        if (owner is { Length: > 0 }) facts.Add(new("Registered to", owner));
        facts.Add(new("ICAO address", hex.ToUpperInvariant()));
        return new($"ac:{hex.ToLowerInvariant()}", InfoSubject.Aircraft, name, [], Hex: hex, Registration: registration,
            AircraftModel: model, Facts: facts);
    }
}

/// <summary>What the web says about an object, for the Info card.</summary>
/// <param name="Found">Something beyond <paramref name="Facts"/> was found.</param>
/// <param name="Message">Why there is little or nothing to show ("Couldn't reach ..."), else empty.</param>
/// <param name="Description">A one-line description ("Brightest star in the constellation Lyra").</param>
/// <param name="Summary">The opening of its Wikipedia article.</param>
public sealed record ObjectInfo(
    bool Found, string Message, string? Title, string? Description, string? Summary, string? ArticleUrl,
    IReadOnlyList<InfoFact> Facts, InfoImage? Image, IReadOnlyList<InfoSource> Sources)
{
    public static ObjectInfo Nothing(string message, IReadOnlyList<InfoFact>? facts = null) =>
        new(false, message, null, null, null, null, facts ?? [], null, []);
}

public sealed record InfoFact(string Name, string Value);

/// <summary>A picture as a data: URI (so it shows even where the browser itself has no internet), and whose it is.</summary>
public sealed record InfoImage(string DataUri, string Credit, string? CreditUrl);

public sealed record InfoSource(string Name, string Url);

/// <summary>Which Wikipedia articles to try for an object, best first.</summary>
public static partial class InfoTitles
{
    public static IReadOnlyList<string> ForSolarSystem(string name) => name switch
    {
        "Mercury" => ["Mercury (planet)"],
        "Moon" => ["Moon"],
        "Sun" => ["Sun"],
        _ => [$"{name} (planet)", name],
    };

    /// <summary>"Castor (star)", "Alpha Geminorum", "66 Geminorum", "Castor": a name alone is often shared with other things.</summary>
    public static IReadOnlyList<string> ForStar(CelestialObject star)
    {
        var titles = new List<string>();
        string name = ParenRegex().Replace(star.Name, "").Trim();
        bool proper = name != star.Id && !BayerNameRegex().IsMatch(name);
        if (proper) titles.Add($"{name} (star)");
        string? genitive = Genitive(star.Constellation);
        if (genitive is not null)
        {
            string? digit = BayerNameRegex().Match(name) is { Success: true } m && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
            foreach (string alias in star.Aliases)
                if (GreekAliasRegex().Match(alias) is { Success: true } g && Greek.Contains(g.Groups[1].Value))
                {
                    titles.Add($"{char.ToUpperInvariant(g.Groups[1].Value[0])}{g.Groups[1].Value[1..]}{digit} {genitive}");
                    break;
                }
            foreach (string alias in star.Aliases)
                if (FlamsteedRegex().Match(alias) is { Success: true } f)
                {
                    titles.Add($"{f.Groups[1].Value} {genitive}");
                    break;
                }
        }
        if (proper) titles.Add(name);
        titles.Add(star.Id);
        return titles.Distinct().ToList();
    }

    /// <summary>"Messier 42", "NGC 1976", "Orion Nebula".</summary>
    public static IReadOnlyList<string> ForDeepSky(CelestialObject obj)
    {
        var titles = new List<string>();
        foreach (string alias in obj.Aliases.Prepend(obj.Id))
            if (alias.StartsWith("M ", StringComparison.Ordinal)) titles.Add("Messier " + alias[2..].Trim());
        foreach (string alias in obj.Aliases.Prepend(obj.Id))
            if (alias.StartsWith("NGC ", StringComparison.Ordinal) || alias.StartsWith("IC ", StringComparison.Ordinal)) titles.Add(alias);
        if (obj.Name != obj.Id) titles.Add(obj.Name);
        titles.AddRange(obj.Aliases.Where(a => !CatalogNumberRegex().IsMatch(a)));
        titles.Add(obj.Id);
        return titles.Distinct().ToList();
    }

    // Satellites in a constellation share one article: "STARLINK-1234" is in "Starlink".
    private static readonly (string Prefix, string Title)[] Families =
    [
        ("STARLINK", "Starlink"), ("ONEWEB", "OneWeb satellite constellation"), ("IRIDIUM", "Iridium satellite constellation"),
        ("GLOBALSTAR", "Globalstar"), ("FLOCK", "Planet Labs"), ("LEMUR", "Spire Global"), ("ORBCOMM", "Orbcomm"),
        ("KUIPER", "Project Kuiper"), ("QIANFAN", "Qianfan"), ("GPS", "Global Positioning System"), ("NAVSTAR", "Global Positioning System"),
        ("GLONASS", "GLONASS"), ("GALILEO", "Galileo (satellite navigation)"), ("BEIDOU", "BeiDou"), ("O3B", "O3b"), ("SPACEMOBILE", "AST SpaceMobile"), ("BLUEBIRD", "AST SpaceMobile"),
    ];

    // Spent rocket stages ("SL-16 R/B") have no article of their own: the rocket's.
    private static readonly (string Prefix, string Title)[] Rockets =
    [
        ("SL-16", "Zenit-2"), ("SL-14", "Tsyklon-3"), ("SL-12", "Proton (rocket family)"), ("SL-8", "Kosmos-3M"),
        ("SL-6", "Molniya (rocket)"), ("SL-4", "Soyuz (rocket family)"), ("SL-3", "Vostok (rocket family)"),
        ("CZ-", "Long March (rocket family)"), ("ARIANE", "Ariane (rocket family)"), ("DELTA", "Delta (rocket family)"),
        ("ATLAS", "Atlas (rocket family)"), ("TITAN", "Titan (rocket family)"), ("THOR", "Thor-Agena"), ("H-2A", "H-IIA"),
        ("GSLV", "Geosynchronous Satellite Launch Vehicle"), ("FALCON", "Falcon 9"),
    ];

    /// <summary>"ISS (ZARYA)" → "ISS (ZARYA)", "ISS"; "COSMOS 2251" → "Kosmos 2251"; "STARLINK-1234" → "Starlink".</summary>
    public static IReadOnlyList<string> ForSatellite(string name)
    {
        string n = name.Trim().ToUpperInvariant();
        var titles = new List<string>();
        if (n.EndsWith(" R/B", StringComparison.Ordinal) || n.Contains(" R/B(", StringComparison.Ordinal))
        {
            foreach (var (prefix, title) in Rockets)
                if (n.StartsWith(prefix, StringComparison.Ordinal)) { titles.Add(title); break; }
            return titles;
        }
        if (n.Contains(" DEB", StringComparison.Ordinal)) return titles; // debris
        foreach (var (prefix, title) in Families)
            if (n.StartsWith(prefix, StringComparison.Ordinal) && (n.Length == prefix.Length || !char.IsLetter(n[prefix.Length])))
                return [title];
        string bare = ParenRegex().Replace(n, "").Trim();
        foreach (string s in new[] { n, bare }.Distinct())
        {
            if (s.Length == 0) continue;
            string spaced = s.Replace('-', ' ');
            titles.Add(s);
            titles.Add(Title(s));
            if (spaced != s) titles.Add(Title(spaced));
            if (s.StartsWith("COSMOS ", StringComparison.Ordinal)) titles.Add("Kosmos " + s[7..]);
        }
        // "(ZARYA)" or "(TIANHE)": the module's own name.
        if (ParenRegex().Match(n) is { Success: true } p) titles.Add(Title(p.Value.Trim('(', ')', ' ')));
        return titles.Distinct().ToList();
    }

    /// <summary>Whether the satellite's article is one it shares (its constellation's, its rocket's), so its picture isn't of it.</summary>
    public static bool IsSharedArticle(string name)
    {
        string n = name.Trim().ToUpperInvariant();
        return n.Contains(" R/B", StringComparison.Ordinal)
            || Families.Any(f => n.StartsWith(f.Prefix, StringComparison.Ordinal) && (n.Length == f.Prefix.Length || !char.IsLetter(n[f.Prefix.Length])));
    }

    /// <summary>"NOAA 19" stays, "TIANHE" → "Tianhe": words of four or more letters in title case.</summary>
    private static string Title(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(w => w.Length >= 4 && w.All(char.IsLetter) ? w[0] + w[1..].ToLowerInvariant() : w));

    /// <summary>"Boeing 737-8H4" → "Boeing 737-800": Boeing's customer codes replace the variant's last two digits.</summary>
    public static string AircraftSearch(string model)
    {
        string m = model.Trim();
        m = BoeingCustomerRegex().Replace(m, x => $"{x.Groups[1].Value}-{x.Groups[2].Value}00");
        return m;
    }

    /// <summary>
    /// Articles to try for an aircraft model, most exact first: "Boeing 777 323ER" → "Boeing 777";
    /// "Bombardier CRJ 900 LR NG" → "Bombardier CRJ900", "CRJ900"; "Boeing 737NG 8CT/W" → "Boeing 737NG", "Boeing 737".
    /// </summary>
    public static IReadOnlyList<string> ForAircraftModel(string model)
    {
        string m = AircraftSearch(model);
        string[] words = m.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var titles = new List<string> { m };
        int k = Array.FindIndex(words, w => w.Any(char.IsDigit));
        if (k >= 0)
        {
            string maker = words[0], first = words[k];
            // "CRJ 900": a short capitals-only word just before the number is part of it.
            string? prefix = k >= 2 && words[k - 1].Length <= 4 && words[k - 1].All(char.IsUpper) ? words[k - 1] : null;
            if (prefix is not null)
            {
                titles.Add($"{maker} {prefix}{first}");
                titles.Add($"{prefix}{first}");
            }
            titles.Add(string.Join(' ', words.Take(k + 1)));
            if (k > 0) titles.Add($"{maker} {first}");
            if (CoreDesignationRegex().Match(first) is { Success: true } core && core.Value != first)
            {
                if (k > 0) titles.Add($"{maker} {core.Value}");
                titles.Add(core.Value);
            }
            titles.Add(first);
        }
        return titles.Where(t => t.Any(char.IsLetter)).Distinct().ToList();
    }

    /// <summary>
    /// Picks an aircraft model's article from search results: the first naming both its maker and its
    /// number ("Gulfstream G650/G700/G800" for a G650ER), else the first naming its maker and no other
    /// model number; never a list or accident.
    /// </summary>
    public static string? PickAircraftArticle(string model, IReadOnlyList<string> results)
    {
        string maker = model.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        string? number = NumberRegex().Match(model) is { Success: true } x ? x.Value : null;
        var ok = results.Where(t => !t.StartsWith("List of", StringComparison.OrdinalIgnoreCase)
            && !t.Contains("accident", StringComparison.OrdinalIgnoreCase) && !t.Contains("Flight ", StringComparison.Ordinal)
            && !t.Contains("crash", StringComparison.OrdinalIgnoreCase)
            && maker.Length > 0 && t.Contains(maker, StringComparison.OrdinalIgnoreCase)).ToList();
        if (number is null) return ok.FirstOrDefault();
        return ok.FirstOrDefault(t => t.Contains(number, StringComparison.Ordinal))
            ?? ok.FirstOrDefault(t => !NumberRegex().IsMatch(t)); // "Boeing 767" is not a 777
    }

    /// <summary>"Lyr" → "Lyrae".</summary>
    public static string? Genitive(string abbreviation) => Genitives.TryGetValue(abbreviation, out var g) ? g : null;

    private static readonly HashSet<string> Greek =
    [
        "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa", "lambda", "mu",
        "nu", "xi", "omicron", "pi", "rho", "sigma", "tau", "upsilon", "phi", "chi", "psi", "omega",
    ];

    private static readonly Dictionary<string, string> Genitives = new(StringComparer.Ordinal)
    {
        ["And"] = "Andromedae", ["Ant"] = "Antliae", ["Aps"] = "Apodis", ["Aql"] = "Aquilae", ["Aqr"] = "Aquarii",
        ["Ara"] = "Arae", ["Ari"] = "Arietis", ["Aur"] = "Aurigae", ["Boo"] = "Boötis", ["CMa"] = "Canis Majoris",
        ["CMi"] = "Canis Minoris", ["CVn"] = "Canum Venaticorum", ["Cae"] = "Caeli", ["Cam"] = "Camelopardalis",
        ["Cap"] = "Capricorni", ["Car"] = "Carinae", ["Cas"] = "Cassiopeiae", ["Cen"] = "Centauri", ["Cep"] = "Cephei",
        ["Cet"] = "Ceti", ["Cha"] = "Chamaeleontis", ["Cir"] = "Circini", ["Cnc"] = "Cancri", ["Col"] = "Columbae",
        ["Com"] = "Comae Berenices", ["CrA"] = "Coronae Australis", ["CrB"] = "Coronae Borealis", ["Crt"] = "Crateris",
        ["Cru"] = "Crucis", ["Crv"] = "Corvi", ["Cyg"] = "Cygni", ["Del"] = "Delphini", ["Dor"] = "Doradus",
        ["Dra"] = "Draconis", ["Equ"] = "Equulei", ["Eri"] = "Eridani", ["For"] = "Fornacis", ["Gem"] = "Geminorum",
        ["Gru"] = "Gruis", ["Her"] = "Herculis", ["Hor"] = "Horologii", ["Hya"] = "Hydrae", ["Hyi"] = "Hydri",
        ["Ind"] = "Indi", ["LMi"] = "Leonis Minoris", ["Lac"] = "Lacertae", ["Leo"] = "Leonis", ["Lep"] = "Leporis",
        ["Lib"] = "Librae", ["Lup"] = "Lupi", ["Lyn"] = "Lyncis", ["Lyr"] = "Lyrae", ["Men"] = "Mensae",
        ["Mic"] = "Microscopii", ["Mon"] = "Monocerotis", ["Mus"] = "Muscae", ["Nor"] = "Normae", ["Oct"] = "Octantis",
        ["Oph"] = "Ophiuchi", ["Ori"] = "Orionis", ["Pav"] = "Pavonis", ["Peg"] = "Pegasi", ["Per"] = "Persei",
        ["Phe"] = "Phoenicis", ["Pic"] = "Pictoris", ["PsA"] = "Piscis Austrini", ["Psc"] = "Piscium", ["Pup"] = "Puppis",
        ["Pyx"] = "Pyxidis", ["Ret"] = "Reticuli", ["Scl"] = "Sculptoris", ["Sco"] = "Scorpii", ["Sct"] = "Scuti",
        ["Ser"] = "Serpentis", ["Sex"] = "Sextantis", ["Sge"] = "Sagittae", ["Sgr"] = "Sagittarii", ["Tau"] = "Tauri",
        ["Tel"] = "Telescopii", ["TrA"] = "Trianguli Australis", ["Tri"] = "Trianguli", ["Tuc"] = "Tucanae",
        ["UMa"] = "Ursae Majoris", ["UMi"] = "Ursae Minoris", ["Vel"] = "Velorum", ["Vir"] = "Virginis",
        ["Vol"] = "Volantis", ["Vul"] = "Vulpeculae",
    };

    [GeneratedRegex(@"\s*\([^)]*\)")] private static partial Regex ParenRegex();
    // "π3 Ori", "ι Aur": a Greek letter, maybe a number, the constellation.
    [GeneratedRegex(@"^[α-ω](\d?)\s+\w+$")] private static partial Regex BayerNameRegex();
    [GeneratedRegex(@"^([a-z]+)\s+[A-Za-z]{3}$")] private static partial Regex GreekAliasRegex();
    [GeneratedRegex(@"^(\d+)\s*[A-Za-z]")] private static partial Regex FlamsteedRegex();
    [GeneratedRegex(@"\b(7[0-9]7)-(\d)[A-Z0-9]{2}\b")] private static partial Regex BoeingCustomerRegex();
    [GeneratedRegex(@"\d{2,}")] private static partial Regex NumberRegex();
    // "737NG" → "737", "PA-28-140" → "PA-28".
    [GeneratedRegex(@"^[A-Z]*-?\d+")] private static partial Regex CoreDesignationRegex();
    [GeneratedRegex(@"^(M|NGC|IC|C|Cr|Mel|Tr|Sh2|UGC|PGC|LBN|LDN|B|vdB|Abell|Stock|Harvard|Ced|ESO)\s*-?\d")] private static partial Regex CatalogNumberRegex();
}

/// <summary>Plain words for what SIMBAD says about a star or deep-sky object.</summary>
public static partial class InfoWords
{
    /// <summary>"A0V" → "White main-sequence star"; null when it can't be read.</summary>
    public static string? SpectralClass(string spType)
    {
        var m = SpectralRegex().Match(spType.Trim());
        if (!m.Success) return null;
        string colour = m.Groups[1].Value switch
        {
            "O" => "Blue", "B" => "Blue-white", "A" => "White", "F" => "Yellow-white",
            "G" => "Yellow", "K" => "Orange", _ => "Red",
        };
        string? size = m.Groups[2].Value switch
        {
            "V" => "main-sequence star (like the Sun)",
            "IV" => "subgiant",
            "III" => "giant",
            "II" => "bright giant",
            "I" or "Ia" or "Iab" or "Ib" => "supergiant",
            _ => null,
        };
        if (size is null) return $"{colour} star";
        if (m.Groups[2].Value == "V" && m.Groups[1].Value != "G") size = "main-sequence star";
        return $"{colour} {size}";
    }

    /// <summary>"25 light-years" from a parallax in milliarcseconds; null when too small or uncertain to mean much.</summary>
    public static string? DistanceFromParallax(double plxMas, double? errorMas)
    {
        if (plxMas <= 0.2 || (errorMas is { } e && e > plxMas * 0.2)) return null;
        double ly = 1000.0 / plxMas * 3.26156;
        return LightYears(ly);
    }

    public static string LightYears(double ly) => ly switch
    {
        < 10 => $"{ly.ToString("0.0", CultureInfo.InvariantCulture)} light-years",
        < 1_000_000 => $"{Round(ly).ToString("#,0", CultureInfo.InvariantCulture)} light-years",
        < 1_000_000_000 => $"{(ly / 1e6).ToString(ly < 1e7 ? "0.0" : "#,0", CultureInfo.InvariantCulture)} million light-years",
        _ => $"{(ly / 1e9).ToString("0.0", CultureInfo.InvariantCulture)} billion light-years",
    };

    private static double Round(double x)
    {
        if (x < 100) return Math.Round(x);
        double unit = Math.Pow(10, Math.Floor(Math.Log10(x)) - 1);
        return Math.Round(x / unit) * unit;
    }

    /// <summary>"Coming towards us at 14 km/s"; for a galaxy far enough that it is the universe's expansion, roughly how far that puts it.</summary>
    public static (string Motion, string? Distance) Velocity(double kmPerS, bool galaxy)
    {
        string speed = Math.Abs(kmPerS).ToString("#,0", CultureInfo.InvariantCulture);
        string motion = kmPerS < 0 ? $"Coming towards us at {speed} km/s" : $"Moving away at {speed} km/s";
        string? distance = galaxy && kmPerS > 1500 ? $"Roughly {LightYears(kmPerS / 70.0 * 3.26156e6)} (from its redshift)" : null;
        return (motion, distance);
    }

    [GeneratedRegex(@"^([OBAFGKM])(?:[\d.]|[-/+][OBAFGKM]?)*\s*(Iab|Ia|Ib|IV|V|III|II|I)?")] private static partial Regex SpectralRegex();
}
