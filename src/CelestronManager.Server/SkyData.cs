using System.Globalization;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Session;
using CelestronManager.Core.Weather;

namespace CelestronManager.Server;

/// <summary>
/// What the browser's sky view draws. The catalogue and constellation figures come once (positions
/// precessed to today); the browser turns them to the observer's sky itself for any time on the slider.
/// The Sun, Moon and planets move, so the browser asks for them at the time shown.
/// </summary>
public static class SkyData
{
    public static void Map(RouteGroupBuilder desk)
    {
        desk.MapGet("/sky/catalog", (HttpContext c, CancellationToken _) =>
        {
            c.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Ok(Catalog(DeskApi.Of(c).Session.Catalog));
        });
        desk.MapGet("/sky/bodies", (HttpContext c, string? utc) =>
        {
            var rig = DeskApi.Of(c);
            var when = DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : DateTime.UtcNow;
            return rig.Context.InvokeAsync(() => Bodies(rig.Session.Site, when));
        });
        desk.MapGet("/sky/weather", (HttpContext c, CancellationToken _) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() => Weather(rig.Session.Weather));
        });
    }

    private static object? _catalog;
    private static readonly Lock Gate = new();

    /// <summary>
    /// Fixed objects as rows [id, name, kind, raHours, decDeg, mag, messier, starName], RA/Dec of
    /// date, rounded to ~1″; and the constellation figures as flat [ra, dec, ra, dec, ...] lines.
    /// </summary>
    private static object Catalog(ObjectCatalog catalog)
    {
        lock (Gate)
        {
            if (_catalog is not null) return _catalog;
            var now = DateTime.UtcNow;
            var rows = new List<object?[]>();
            foreach (var o in catalog.Objects.OfType<FixedObject>())
            {
                bool isStar = o.Kind is ObjectKind.Star or ObjectKind.DoubleStar;
                string? messier = o.Aliases.FirstOrDefault(a => a.StartsWith("M ", StringComparison.Ordinal));
                string? starName = isStar && o.Name != o.Id && !o.Name.StartsWith("HR", StringComparison.Ordinal) ? o.Name : null;
                var eq = Transforms.PrecessFromJ2000(o.J2000, now);
                rows.Add([o.Id, o.Name, o.Kind.ToString(), Math.Round(eq.RaHours, 6), Math.Round(eq.DecDeg, 5),
                    o.Magnitude is { } m ? Math.Round(m, 2) : null, messier, starName]);
            }
            var lines = Constellations.All.SelectMany(f => f.Lines).Select(strip => strip.SelectMany(p =>
            {
                var eq = Transforms.PrecessFromJ2000(p, now);
                return new[] { Math.Round(eq.RaHours, 5), Math.Round(eq.DecDeg, 4) };
            }).ToArray()).ToList();
            var labels = Constellations.All.SelectMany(f => f.Labels).Select(l =>
            {
                var eq = Transforms.PrecessFromJ2000(l.Position, now);
                return new object[] { l.Name.ToUpperInvariant(), Math.Round(eq.RaHours, 4), Math.Round(eq.DecDeg, 3) };
            }).ToList();
            return _catalog = new { epochUtc = now, objects = rows, constellations = new { lines, labels } };
        }
    }

    private static object Bodies(ObserverLocation site, DateTime utc) => new
    {
        utc,
        bodies = Enum.GetValues<SolarSystemBody>().Select(b =>
        {
            var p = SolarSystem.Compute(b, utc, site);
            var obj = new SolarSystemObject(b);
            return new
            {
                id = obj.Id,
                name = obj.Name,
                body = b.ToString(),
                ra = Math.Round(p.EquatorialOfDate.RaHours, 6),
                dec = Math.Round(p.EquatorialOfDate.DecDeg, 5),
                mag = Math.Round(p.Magnitude, 2),
                illum = Math.Round(p.IlluminatedFraction, 4),
            };
        }).ToList(),
    };

    /// <summary>The hourly forecast, with how far the wind has carried the clouds by each hour (for their drift).</summary>
    private static object? Weather(WeatherForecast? f) => f is null ? null : new
    {
        hours = f.Hours.Select(h =>
        {
            var drift = f.DriftKm(h.TimeUtc);
            return new
            {
                t = h.TimeUtc,
                cover = h.CloudCoverPct, low = h.CloudLowPct, mid = h.CloudMidPct, high = h.CloudHighPct,
                visibility = h.VisibilityM, humidity = h.HumidityPct,
                precipProb = h.PrecipitationProbabilityPct, precipMm = h.PrecipitationMm,
                windKmh = h.WindSpeedKmh, windDir = h.WindDirectionDeg,
                foggy = h.IsFoggy, precipitating = h.IsPrecipitating, kind = h.PrecipitationKind.ToString(),
                line = WeatherFormat.SkyLine(h),
                driftE = Math.Round(drift.East, 3), driftN = Math.Round(drift.North, 3),
            };
        }).ToList(),
    };
}
