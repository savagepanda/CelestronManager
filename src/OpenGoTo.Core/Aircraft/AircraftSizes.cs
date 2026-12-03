namespace OpenGoTo.Core.Aircraft;

/// <summary>
/// Wingspans (metres) of common aircraft, by ICAO type code, to say how big one looks. Families share
/// a span closely enough (A319/A320/A321 are all ~35.8 m); unknown types give null.
/// </summary>
public static class AircraftSizes
{
    // Exact codes first (light aircraft whose codes would clash with an airliner family's prefix).
    private static readonly Dictionary<string, double> Exact = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C150"] = 10.2, ["C152"] = 10.1, ["C172"] = 11.0, ["C182"] = 11.0, ["C206"] = 11.0, ["C208"] = 15.9,
        ["C25A"] = 15.5, ["C25B"] = 16.3, ["C510"] = 13.2, ["C56X"] = 16.9, ["C68A"] = 22.0, ["C700"] = 21.0,
        ["SR20"] = 11.7, ["SR22"] = 11.7, ["PA28"] = 10.7, ["PA32"] = 11.0, ["PA34"] = 11.9, ["PA44"] = 11.8,
        ["PC12"] = 16.3, ["PC24"] = 17.0, ["BE20"] = 16.6, ["B350"] = 17.7, ["BE36"] = 10.2, ["BE58"] = 11.5,
        ["DA40"] = 11.9, ["DA42"] = 13.4, ["TBM9"] = 12.8, ["TBM8"] = 12.8, ["E55P"] = 16.2, ["E50P"] = 12.3,
        ["CL35"] = 21.0, ["CL60"] = 19.6, ["GLF5"] = 28.5, ["GLF6"] = 30.4, ["GLEX"] = 28.7, ["GL7T"] = 31.7,
        ["F900"] = 19.3, ["FA7X"] = 26.2, ["FA8X"] = 26.3, ["LJ45"] = 14.6, ["LJ75"] = 15.5,
        ["C130"] = 40.4, ["C30J"] = 40.4, ["C17"] = 51.7, ["C5M"] = 67.9, ["K35R"] = 39.9, ["KC2"] = 39.9,
        ["B788"] = 60.1, ["B789"] = 60.1, ["B78X"] = 60.1, ["B772"] = 60.9, ["B77L"] = 64.8, ["B77W"] = 64.8,
        ["B748"] = 68.4, ["B752"] = 38.1, ["B753"] = 38.1, ["B762"] = 47.6, ["B763"] = 47.6, ["B764"] = 51.9,
        ["A332"] = 60.3, ["A333"] = 60.3, ["A338"] = 64.0, ["A339"] = 64.0, ["A359"] = 64.8, ["A35K"] = 64.8,
        ["A388"] = 79.8, ["A306"] = 44.8, ["A310"] = 43.9, ["MD11"] = 51.7, ["DC10"] = 50.4,
        ["E170"] = 26.0, ["E75L"] = 26.0, ["E75S"] = 26.0, ["E190"] = 28.7, ["E195"] = 28.7, ["E290"] = 33.7, ["E295"] = 35.1,
        ["E135"] = 20.0, ["E145"] = 20.0, ["CRJ2"] = 21.2, ["CRJ7"] = 23.2, ["CRJ9"] = 24.9, ["CRJX"] = 26.2,
        ["DH8A"] = 25.9, ["DH8C"] = 27.4, ["DH8D"] = 28.4, ["AT43"] = 24.6, ["AT45"] = 24.6, ["AT72"] = 27.1, ["AT76"] = 27.1,
        ["SF34"] = 21.4, ["JS41"] = 18.4, ["B190"] = 17.7, ["SW4"] = 17.4, ["DHC6"] = 19.8,
        ["BCS1"] = 35.1, ["BCS3"] = 35.1, ["A221"] = 35.1, ["A223"] = 35.1,
        ["EC35"] = 10.2, ["EC45"] = 11.0, ["AS50"] = 10.7, ["R44"] = 10.1, ["R22"] = 7.7, ["B06"] = 10.2, ["S76"] = 13.4,
    };

    // Families by prefix.
    private static readonly (string Prefix, double Metres)[] Families =
    [
        ("A31", 35.8), ("A32", 35.8), ("A20N", 35.8), ("A21N", 35.8), ("A19N", 35.8),
        ("B73", 35.9), ("B37M", 35.9), ("B38M", 35.9), ("B39M", 35.9), ("B3XM", 35.9),
        ("B74", 64.4), ("A34", 63.5), ("B77", 64.8), ("B78", 60.1),
    ];

    /// <summary>The wingspan for an ICAO type code ("A320", "B77W"), or null if not known.</summary>
    public static double? WingspanM(string? typeCode)
    {
        if (string.IsNullOrWhiteSpace(typeCode)) return null;
        string t = typeCode.Trim().ToUpperInvariant();
        if (Exact.TryGetValue(t, out double span)) return span;
        foreach (var (prefix, metres) in Families)
            if (t.StartsWith(prefix, StringComparison.Ordinal)) return metres;
        return null;
    }
}
