using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.Info;

/// <summary>
/// Looks up more about an object on the web when asked (the Info button): the opening of its
/// Wikipedia article and its picture for everything; for stars and deep-sky objects, SIMBAD's
/// spectral type, distance and motion; for satellites, Wikidata's and SatNOGS's launch, operator and
/// maker; for aircraft, a photo of that very aircraft from Planespotters.net. Answers are kept for a
/// while so asking again is instant. Nothing is sent about the observer, only what names the object.
/// </summary>
public sealed partial class ObjectInfoLookup
{
    private static readonly TimeSpan Keep = TimeSpan.FromHours(12);
    private static readonly TimeSpan KeepFailed = TimeSpan.FromMinutes(2);
    private const int MaxImageBytes = 2_000_000;

    public static ObjectInfoLookup Shared { get; } = new(CreateHttp());

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (DateTime Until, Task<ObjectInfo> Task)> _cache = new();

    public ObjectInfoLookup(HttpClient http) => _http = http;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return http;
    }

    /// <summary>What the web says about the object; never throws for a network problem (the answer says so).</summary>
    public Task<ObjectInfo> GetAsync(InfoQuery query)
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(query.Key, out var hit) && (!hit.Task.IsCompleted || now < hit.Until)) return hit.Task;
        if (_cache.Count > 300)
            foreach (var old in _cache.Where(e => e.Value.Task.IsCompleted && now >= e.Value.Until).Select(e => e.Key).ToList())
                _cache.TryRemove(old, out _);
        var task = LookUpAsync(query);
        _cache[query.Key] = (DateTime.MaxValue, task);
        _ = task.ContinueWith(t =>
        {
            var keep = t.IsCompletedSuccessfully && t.Result.Message.Length == 0 ? Keep : KeepFailed;
            _cache[query.Key] = (DateTime.UtcNow + keep, t);
        }, TaskScheduler.Default);
        return task;
    }

    /// <summary>Notes which services could not be reached, so the answer can say so.</summary>
    private sealed class Run
    {
        public int Failed;
        public int Asked;
    }

    private async Task<ObjectInfo> LookUpAsync(InfoQuery q)
    {
        var run = new Run();
        try
        {
            return q.Subject switch
            {
                InfoSubject.Satellite => await SatelliteAsync(q, run).ConfigureAwait(false),
                InfoSubject.Aircraft => await AircraftAsync(q, run).ConfigureAwait(false),
                _ => await SkyObjectAsync(q, run).ConfigureAwait(false),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return ObjectInfo.Nothing("Couldn't look it up: " + ex.Message, q.Facts);
        }
    }

    // --- stars, deep-sky objects, planets ---------------------------------------------------------

    private async Task<ObjectInfo> SkyObjectAsync(InfoQuery q, Run run)
    {
        Func<WikiPage, bool> accept = q.Subject switch
        {
            InfoSubject.Star => p => Mentions(p, "star", "binary", "system"),
            InfoSubject.DeepSky => p => Mentions(p, "nebula", "galaxy", "galaxies", "cluster", "star", "remnant", "constellation", "asterism", "object"),
            _ => _ => true,
        };
        var wikiTask = Try(run, () => WikiAsync(q.Titles, accept));
        var simbadTask = q.SimbadId is null ? Task.FromResult<Simbad?>(null) : Try(run, () => SimbadAsync(q.SimbadId));
        var page = await wikiTask.ConfigureAwait(false);
        var simbad = await simbadTask.ConfigureAwait(false);

        var facts = new List<InfoFact>(q.Facts ?? []);
        var sources = new List<InfoSource>();
        if (simbad is not null)
        {
            if (simbad.SpType is { Length: > 0 } sp)
                facts.Add(new("Spectral type", InfoWords.SpectralClass(sp) is { } words ? $"{sp}: {words}" : sp));
            if (simbad.MorphType is { Length: > 0 } mt) facts.Add(new("Galaxy type", mt));
            if (simbad.Parallax is { } plx && InfoWords.DistanceFromParallax(plx, simbad.ParallaxError) is { } d)
                facts.Add(new("Distance", d + " (from its parallax)"));
            if (simbad.Velocity is { } v)
            {
                var (motion, far) = InfoWords.Velocity(v, q.Kind == ObjectKind.Galaxy);
                if (far is not null && simbad.Parallax is null) facts.Add(new("Distance", far));
                facts.Add(new("Motion", motion));
            }
            sources.Add(new("SIMBAD", "https://simbad.cds.unistra.fr/simbad/sim-id?Ident=" + Uri.EscapeDataString(q.SimbadId!)));
        }
        InfoImage? image = null;
        if (page is not null)
        {
            sources.Insert(0, new("Wikipedia", page.Url));
            image = await WikiImageAsync(page, run).ConfigureAwait(false);
        }
        return Finish(q, run, page, facts, image, sources);
    }

    private static bool Mentions(WikiPage p, params string[] words)
    {
        string text = ((p.Description ?? "") + " " + (p.Extract ?? "")).ToLowerInvariant();
        return words.Any(text.Contains);
    }

    // --- satellites -------------------------------------------------------------------------------

    private async Task<ObjectInfo> SatelliteAsync(InfoQuery q, Run run)
    {
        int norad = q.Norad ?? 0;
        // A number can be on more than one item (the ISS and its first module): the best known wins.
        var wikidataTask = Try(run, () => WikidataSatelliteAsync(norad));
        var satnogsTask = Try(run, () => SatnogsAsync(norad));
        var wd = await wikidataTask.ConfigureAwait(false);
        var sn = await satnogsTask.ConfigureAwait(false);

        var titles = new List<string>();
        if (wd?.ArticleTitle is { } own) titles.Add(own);
        titles.AddRange(q.Titles);
        var page = titles.Count == 0 ? null : await Try(run, () => WikiAsync(titles,
            p => (wd?.ArticleTitle is { } t && p.Title == t)
                 || Mentions(p, "satellite", "spacecraft", "space station", "telescope", "rocket", "launch vehicle", "orbit", "probe", "module"))).ConfigureAwait(false);

        var facts = new List<InfoFact>(q.Facts ?? []);
        var sources = new List<InfoSource>();
        string? launched = wd?.Launched ?? sn?.Launched;
        if (launched is not null || wd?.Rockets is { Length: > 0 })
            facts.Add(new("Launched", string.Join(" on ", new[] { launched, wd?.Rockets is { Length: > 0 } r ? $"{("AEIOU".Contains(char.ToUpperInvariant(r[0])) ? "an" : "a")} {r}" : null }.Where(s => s is not null))));
        if (wd?.Operators is { Length: > 0 } ops) facts.Add(new("Operated by", ops));
        else if (sn?.Operator is { Length: > 0 } sop) facts.Add(new("Operated by", sop));
        if (wd?.Makers is { Length: > 0 } makers) facts.Add(new("Built by", makers));
        if (wd?.Countries is { Length: > 0 } c) facts.Add(new("Country", c));
        else if (sn?.Countries is { Length: > 0 } sc) facts.Add(new("Country", sc));
        if (wd?.MassKg is { } kg) facts.Add(new("Mass", kg >= 10_000 ? $"{kg / 1000:#,0} tonnes" : $"{kg:#,0.#} kg"));
        if (sn?.Status is { Length: > 0 } status) facts.Add(new("Status", status));
        if (q.Name.Contains(" R/B", StringComparison.OrdinalIgnoreCase) && page is not null)
            facts.Insert(0, new("Note", $"A spent rocket stage: the article is about its rocket, the {Regex.Replace(page.Title, @"\s*\(.*\)$", "")}."));
        if (page is not null) sources.Add(new("Wikipedia", page.Url));
        if (wd is not null) sources.Add(new("Wikidata", wd.ItemUrl));
        if (sn is not null) sources.Add(new("SatNOGS", sn.Url));
        if (sn?.Website is { Length: > 0 } site) sources.Add(new("Website", site));

        // Its own picture first: the article's (when the article is its own), then Wikidata's, then SatNOGS's.
        InfoImage? image = null;
        bool ownArticle = page is not null && (wd?.ArticleTitle == page.Title || !InfoTitles.IsSharedArticle(q.Name));
        if (page is not null && ownArticle) image = await WikiImageAsync(page, run).ConfigureAwait(false);
        if (image is null && wd?.ImageName is { } file)
            image = await ImageAsync($"https://commons.wikimedia.org/wiki/Special:FilePath/{Uri.EscapeDataString(file)}?width=480",
                "Wikimedia Commons", $"https://commons.wikimedia.org/wiki/File:{Uri.EscapeDataString(file)}", run).ConfigureAwait(false);
        if (image is null && sn?.ImageUrl is { } snImage) image = await ImageAsync(snImage, "SatNOGS", sn.Url, run).ConfigureAwait(false);
        if (image is null && page is not null) image = await WikiImageAsync(page, run).ConfigureAwait(false);
        return Finish(q, run, page, facts, image, sources);
    }

    private sealed record WikidataSatellite(string ItemUrl, string? ArticleTitle, string? Launched, double? MassKg, string? ImageName,
        string? Operators, string? Makers, string? Countries, string? Rockets);

    /// <summary>
    /// The satellite's Wikidata item: found by its number (a quick query, the best-known item first),
    /// then its statements read whole, then the names of the things they point to. (One query joining
    /// it all multiplies out and takes seconds for something as well described as the ISS.)
    /// </summary>
    private async Task<WikidataSatellite?> WikidataSatelliteAsync(int norad)
    {
        string n = norad.ToString(CultureInfo.InvariantCulture), padded = norad.ToString("00000", CultureInfo.InvariantCulture);
        string sparql = $$"""
            SELECT ?item ?links WHERE { VALUES ?n { "{{n}}" "{{padded}}" } ?item wdt:P377 ?n; wikibase:sitelinks ?links. }
            ORDER BY DESC(?links) LIMIT 1
            """;
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://query.wikidata.org/sparql?query=" + Uri.EscapeDataString(sparql));
        request.Headers.Accept.ParseAdd("application/sparql-results+json");
        string? itemUrl;
        using (var response = await _http.SendAsync(request).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            using var found = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            var rows = found.RootElement.GetProperty("results").GetProperty("bindings");
            if (rows.GetArrayLength() == 0) return null;
            itemUrl = rows[0].GetProperty("item").GetProperty("value").GetString();
        }
        string? qid = itemUrl?[(itemUrl.LastIndexOf('/') + 1)..];
        if (qid is null || !QidRegex().IsMatch(qid)) return null;

        using var doc = JsonDocument.Parse(await _http.GetStringAsync(
            $"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&ids={qid}&props=claims|sitelinks&sitefilter=enwiki").ConfigureAwait(false));
        var entity = doc.RootElement.GetProperty("entities").GetProperty(qid);
        string? title = entity.TryGetProperty("sitelinks", out var links) && links.TryGetProperty("enwiki", out var en) ? Str(en, "title") : null;
        var claims = entity.TryGetProperty("claims", out var c) ? c : default;

        // The statements' values, best rank first, deprecated ones left out.
        IEnumerable<JsonElement> Values(string property)
        {
            if (claims.ValueKind != JsonValueKind.Object || !claims.TryGetProperty(property, out var list)) return [];
            return list.EnumerateArray()
                .Where(x => Str(x, "rank") != "deprecated")
                .OrderBy(x => Str(x, "rank") == "preferred" ? 0 : 1)
                .Select(x => x.TryGetProperty("mainsnak", out var snak) && snak.TryGetProperty("datavalue", out var dv) && dv.TryGetProperty("value", out var v) ? v : default)
                .Where(v => v.ValueKind != JsonValueKind.Undefined)
                .ToList();
        }
        List<string> Items(string property, int max) => Values(property)
            .Select(v => v.ValueKind == JsonValueKind.Object ? Str(v, "id") : null).OfType<string>().Distinct().Take(max).ToList();

        string? launched = Values("P619").Select(v => Str(v, "time")).OfType<string>().Select(WikidataDate).OfType<string>().FirstOrDefault();
        double? kg = Values("P2067").Select(v => Str(v, "amount") is { } a && double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                ? (Str(v, "unit") ?? "") switch
                {
                    var u when u.EndsWith("/Q11570", StringComparison.Ordinal) => x,          // kilogram
                    var u when u.EndsWith("/Q191118", StringComparison.Ordinal) => x * 1000,  // tonne
                    var u when u.EndsWith("/Q41803", StringComparison.Ordinal) => x / 1000,   // gram
                    _ => (double?)null,
                } : null)
            .FirstOrDefault(x => x > 0);
        string? image = Values("P18").Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null).OfType<string>().FirstOrDefault();
        var operators = Items("P137", 5);
        var makers = Items("P176", 4);
        var countries = Items("P495", 5);
        var rockets = Items("P375", 2);

        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var ids = operators.Concat(makers).Concat(countries).Concat(rockets).Distinct().Take(50).ToList();
        if (ids.Count > 0)
        {
            using var named = JsonDocument.Parse(await _http.GetStringAsync(
                $"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=labels&languages=en&ids={string.Join('|', ids)}").ConfigureAwait(false));
            foreach (var e in named.RootElement.GetProperty("entities").EnumerateObject())
                if (e.Value.TryGetProperty("labels", out var l) && l.TryGetProperty("en", out var label) && Str(label, "value") is { } text)
                    labels[e.Name] = text;
        }
        string? Names(List<string> items) => items.Select(i => labels.GetValueOrDefault(i)).OfType<string>().ToList() is { Count: > 0 } names
            ? string.Join(", ", names) : null;
        return new WikidataSatellite($"https://www.wikidata.org/wiki/{qid}", title, launched, kg, image,
            Names(operators), Names(makers), Names(countries), Names(rockets));
    }

    /// <summary>"+1998-11-20T00:00:00Z" → "20 November 1998" (or just the year when that is all it says).</summary>
    private static string? WikidataDate(string time)
    {
        var m = WikidataTimeRegex().Match(time);
        if (!m.Success) return null;
        int year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (year < 1957) return null;
        if (month == 0) return year.ToString(CultureInfo.InvariantCulture);
        var date = new DateTime(year, month, Math.Max(day, 1), 0, 0, 0, DateTimeKind.Utc);
        return day == 0 ? date.ToString("MMMM yyyy", CultureInfo.InvariantCulture) : date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^Q\d+$")] private static partial Regex QidRegex();
    [GeneratedRegex(@"^\+(\d{4})-(\d{2})-(\d{2})T")] private static partial Regex WikidataTimeRegex();

    private sealed record Satnogs(string Url, string? Launched, string? Operator, string? Countries, string? Status, string? Website, string? ImageUrl);

    private async Task<Satnogs?> SatnogsAsync(int norad)
    {
        using var response = await _http.GetAsync($"https://db.satnogs.org/api/satellites/?norad_cat_id={norad}&format=json").ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
        var s = doc.RootElement[0];
        string? launched = Str(s, "launched") is { } l && DateTime.TryParse(l, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)
            ? when.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : null;
        string? countries = Str(s, "countries") is { } cs ? string.Join(", ", cs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CountryName)) : null;
        string? op = Str(s, "operator") is { } o && o != "None" ? o : null;
        string? status = Str(s, "status") switch
        {
            "alive" => "Working (radio heard)",
            "dead" => "No longer working",
            "re-entered" => "Re-entered",
            "future" => "Not launched yet",
            _ => null,
        };
        string? image = Str(s, "image") is { } img ? "https://db-satnogs.freetls.fastly.net/media/" + img.TrimStart('/') : null;
        string url = Str(s, "sat_id") is { } id ? $"https://db.satnogs.org/satellite/{id}" : "https://db.satnogs.org/";
        string? website = Str(s, "website") is { } w && w.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? w : null;
        return new Satnogs(url, launched, op, countries, status, website, image);
    }

    private static string CountryName(string code)
    {
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }

    // --- aircraft ---------------------------------------------------------------------------------

    private async Task<ObjectInfo> AircraftAsync(InfoQuery q, Run run)
    {
        var photoTask = Try(run, () => PlanespottersAsync(q.Hex, q.Registration));
        var pageTask = q.AircraftModel is { Length: > 0 } model ? Try(run, async () =>
        {
            var page = await WikiAsync(InfoTitles.ForAircraftModel(model), IsAircraft).ConfigureAwait(false);
            if (page is not null) return page;
            var results = await WikiSearchAsync(InfoTitles.AircraftSearch(model)).ConfigureAwait(false);
            return InfoTitles.PickAircraftArticle(model, results) is { } title ? await WikiAsync([title], IsAircraft).ConfigureAwait(false) : null;
        }) : Task.FromResult<WikiPage?>(null);
        var photo = await photoTask.ConfigureAwait(false);
        var page = await pageTask.ConfigureAwait(false);

        var sources = new List<InfoSource>();
        InfoImage? image = null;
        if (photo is not null)
        {
            image = await ImageAsync(photo.Src, $"Photo © {photo.Photographer} / Planespotters.net", photo.Link, run).ConfigureAwait(false);
            sources.Add(new("Planespotters.net", photo.Link));
        }
        if (page is not null)
        {
            sources.Insert(0, new("Wikipedia", page.Url));
            if (image is null && await WikiImageAsync(page, run).ConfigureAwait(false) is { } typeImage)
                image = typeImage with { Credit = "Wikipedia: a " + page.Title + ", not this aircraft" };
        }
        // The heading is the aircraft; the article is about its type.
        var info = Finish(q, run, page, [.. q.Facts ?? []], image, sources, foundExtra: photo is not null);
        return info with
        {
            Title = q.Registration is { Length: > 0 } reg && reg != q.Name ? $"{q.Name} ({reg})" : q.Name,
            Description = page is null ? null : page.Description is { Length: > 0 } d ? $"{page.Title}: {d}" : page.Title,
        };
    }

    private static bool IsAircraft(WikiPage p) =>
        Mentions(p, "aircraft", "airliner", "jet", "airplane", "aeroplane", "helicopter", "turboprop", "glider", "plane");

    private sealed record Photo(string Src, string Link, string Photographer);

    private async Task<Photo?> PlanespottersAsync(string? hex, string? registration)
    {
        foreach (string url in new[]
                 {
                     hex is { Length: > 0 } ? $"https://api.planespotters.net/pub/photos/hex/{Uri.EscapeDataString(hex)}" : null,
                     registration is { Length: > 0 } ? $"https://api.planespotters.net/pub/photos/reg/{Uri.EscapeDataString(registration)}" : null,
                 }.OfType<string>())
        {
            using var response = await _http.GetAsync(url).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("photos", out var photos) || photos.ValueKind != JsonValueKind.Array || photos.GetArrayLength() == 0) continue;
            var p = photos[0];
            string? src = p.TryGetProperty("thumbnail_large", out var big) ? Str(big, "src") : p.TryGetProperty("thumbnail", out var small) ? Str(small, "src") : null;
            if (src is null || Str(p, "link") is not { } link) continue;
            return new Photo(src, link, Str(p, "photographer") ?? "the photographer");
        }
        return null;
    }

    // --- Wikipedia --------------------------------------------------------------------------------

    private sealed record WikiPage(string Title, string? Description, string? Extract, string? ThumbUrl, string? ImageName, string Url);

    private const string WikiApi = "https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2";

    /// <summary>The first of the titles that is an article (not a disambiguation page) and that <paramref name="accept"/> takes.</summary>
    private async Task<WikiPage?> WikiAsync(IReadOnlyList<string> titles, Func<WikiPage, bool> accept)
    {
        if (titles.Count == 0) return null;
        string url = WikiApi + "&redirects=1&prop=extracts|pageimages|description|pageprops|info&inprop=url" +
                     "&exintro=1&explaintext=1&exsentences=5&exlimit=20&piprop=thumbnail|name&pithumbsize=480&pilimit=20&ppprop=disambiguation" +
                     "&titles=" + Uri.EscapeDataString(string.Join('|', titles.Take(20)));
        using var doc = JsonDocument.Parse(await _http.GetStringAsync(url).ConfigureAwait(false));
        var query = doc.RootElement.GetProperty("query");
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string list in new[] { "normalized", "redirects" })
            if (query.TryGetProperty(list, out var items))
                foreach (var item in items.EnumerateArray())
                    if (Str(item, "from") is { } from && Str(item, "to") is { } to) renamed[from] = to;
        var pages = new Dictionary<string, WikiPage>(StringComparer.Ordinal);
        foreach (var p in query.GetProperty("pages").EnumerateArray())
        {
            if (p.TryGetProperty("missing", out _) || p.TryGetProperty("invalid", out _)) continue;
            if (p.TryGetProperty("pageprops", out var props) && props.TryGetProperty("disambiguation", out _)) continue;
            string title = Str(p, "title")!;
            pages[title] = new WikiPage(title, Str(p, "description"), CleanExtract(Str(p, "extract")),
                p.TryGetProperty("thumbnail", out var th) ? Str(th, "source") : null, Str(p, "pageimage"),
                Str(p, "canonicalurl") ?? Str(p, "fullurl") ?? $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}");
        }
        foreach (string t in titles)
        {
            string resolved = t;
            for (int i = 0; i < 3 && renamed.TryGetValue(resolved, out var next); i++) resolved = next;
            if (pages.TryGetValue(resolved, out var page) && page.Extract is { Length: > 0 } && accept(page)) return page;
        }
        return null;
    }

    private async Task<IReadOnlyList<string>> WikiSearchAsync(string text)
    {
        string url = WikiApi + "&list=search&srlimit=6&srprop=&srsearch=" + Uri.EscapeDataString(text);
        using var doc = JsonDocument.Parse(await _http.GetStringAsync(url).ConfigureAwait(false));
        return doc.RootElement.GetProperty("query").GetProperty("search").EnumerateArray()
            .Select(r => Str(r, "title")).OfType<string>().ToList();
    }

    private Task<InfoImage?> WikiImageAsync(WikiPage page, Run run) =>
        page.ThumbUrl is null ? Task.FromResult<InfoImage?>(null)
            : ImageAsync(page.ThumbUrl, "Wikipedia", page.ImageName is { } name
                ? $"https://en.wikipedia.org/wiki/File:{Uri.EscapeDataString(name)}" : page.Url, run);

    /// <summary>"Betelgeuse ( ; ) is a red supergiant": what is left of the pronunciations once the text is plain.</summary>
    public static string? CleanExtract(string? extract)
    {
        if (extract is null) return null;
        string s = EmptyParensRegex().Replace(extract, "");
        s = LeadingSemicolonRegex().Replace(s, "(");
        s = SpaceBeforePunctuationRegex().Replace(s, "$1");
        return s.Trim();
    }

    [GeneratedRegex(@"\s*\(\s*[;,]?\s*\)")] private static partial Regex EmptyParensRegex();
    [GeneratedRegex(@"\(\s*[;,]\s*")] private static partial Regex LeadingSemicolonRegex();
    [GeneratedRegex(@"[ \t]+([,.;:])")] private static partial Regex SpaceBeforePunctuationRegex();

    // --- SIMBAD -----------------------------------------------------------------------------------

    private sealed record Simbad(string? MainId, string? SpType, string? MorphType, double? Parallax, double? ParallaxError, double? Velocity);

    /// <summary>What SIMBAD knows of a name, through CDS's Sesame name resolver (one small XML answer).</summary>
    private async Task<Simbad?> SimbadAsync(string id)
    {
        string xml = await _http.GetStringAsync("https://cds.unistra.fr/cgi-bin/nph-sesame/-oxp/S?" + Uri.EscapeDataString(id)).ConfigureAwait(false);
        return ParseSesame(xml) is { } s ? new Simbad(s.MainId, s.SpType, s.MorphType, s.Parallax, s.ParallaxError, s.Velocity) : null;
    }

    /// <summary>Reads Sesame's -oxp answer; null when SIMBAD didn't know the name.</summary>
    public static (string? MainId, string? SpType, string? MorphType, double? Parallax, double? ParallaxError, double? Velocity)? ParseSesame(string xml)
    {
        XElement? r;
        try { r = XDocument.Parse(xml).Descendants("Resolver").FirstOrDefault(); }
        catch (System.Xml.XmlException) { return null; }
        if (r is null || r.Element("oname") is null && r.Element("jradeg") is null) return null;
        static double? Num(XElement? e) => e is not null && double.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
        string? main = r.Element("oname")?.Value is { } o ? SpacesRegex().Replace(o, " ").Trim() : null;
        return (main, r.Element("spType")?.Value.Trim(), r.Element("MType")?.Value.Trim(),
            Num(r.Element("plx")?.Element("v")), Num(r.Element("plx")?.Element("e")), Num(r.Element("Vel")?.Element("v")));
    }

    [GeneratedRegex(@"\s+")] private static partial Regex SpacesRegex();

    // --- shared -----------------------------------------------------------------------------------

    private async Task<InfoImage?> ImageAsync(string url, string credit, string? creditUrl, Run run)
    {
        return await Try(run, async () =>
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!type.StartsWith("image/", StringComparison.Ordinal) || type.Contains("svg", StringComparison.Ordinal)) return null;
            if (response.Content.Headers.ContentLength > MaxImageBytes) return null;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length > MaxImageBytes) return null;
            return new InfoImage($"data:{type};base64,{Convert.ToBase64String(bytes)}", credit, creditUrl);
        }).ConfigureAwait(false);
    }

    private static async Task<T?> Try<T>(Run run, Func<Task<T?>> work) where T : class
    {
        Interlocked.Increment(ref run.Asked);
        try { return await work().ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Interlocked.Increment(ref run.Failed);
            return null;
        }
    }

    private static ObjectInfo Finish(InfoQuery q, Run run, WikiPage? page, List<InfoFact> facts, InfoImage? image,
        List<InfoSource> sources, bool foundExtra = false)
    {
        bool found = page is not null || image is not null || foundExtra || facts.Count > (q.Facts?.Count ?? 0);
        string message = run.Failed == 0 ? (found ? "" : "Nothing more about it on Wikipedia or the other sources.")
            : run.Failed >= run.Asked && !found ? "Couldn't reach the web to look it up. Is this computer online?"
            : "Some sources didn't answer; try again later for more.";
        return new ObjectInfo(found, message, page?.Title ?? q.Name, page?.Description, page?.Extract, page?.Url, facts, image, sources);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
