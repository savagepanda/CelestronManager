using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Info;

namespace OpenGoTo.Core.Session;

/// <summary>The Info button: what to look up on the web about an object, a satellite or an aircraft.</summary>
public partial class TelescopeSession
{
    /// <summary>
    /// What to look up about the object with this id (a catalogue id, "sat:25544" or "ac:a1b2c3");
    /// null when there is no such object (a satellite no longer listed, an aircraft gone).
    /// </summary>
    public InfoQuery? InfoQueryFor(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 60) return null;
        if (id.StartsWith("sat:", StringComparison.Ordinal))
            return int.TryParse(id.AsSpan(4), out int number) && _elements.FirstOrDefault(e => e.CatalogNumber == number) is { } tle
                ? InfoQuery.ForSatellite(number, tle.Name)
                : null;
        if (id.StartsWith("ac:", StringComparison.Ordinal))
        {
            if (!_aircraft.TryGetValue(id, out var target)) return null;
            var r = target.Report;
            var about = AboutAircraft(r);
            var details = AircraftLookupsEnabled ? AircraftLookup.Shared.Get(r.Hex, r.Callsign) : null;
            return InfoQuery.ForAircraft(r.Hex, r.Name, r.Registration, r.Type, about?.Model, details?.Owner);
        }
        return Catalog.Find(id) is { } obj ? InfoQuery.ForObject(obj) : null;
    }
}
