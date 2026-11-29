// Collects the address of every Culver's restaurant from culvers.com's own "Find a Location" search.
//
// This one file is compiled into two programs: the site (the System Administrator's Marketing page runs it) and
// the console tool in tools/CulversAddresses. It therefore uses nothing but the base class library.
//
// How it works: the "Find a Location" page asks its own server for the restaurants near a point:
//
//   GET https://www.culvers.com/api/locator/getLocations?lat=43.07&long=-89.37&radius=40233&limit=10
//
// The answer lists each restaurant with its street, city, state and ZIP. One call returns at most 100 restaurants
// and the radius may be at most 600 km, so the country is covered in boxes: a box that comes back full is cut in two
// and asked again, until every box holds fewer than 100. The result is then checked against the restaurant pages
// listed in the site's sitemap, so a restaurant the search missed is reported.

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RestaurantFeedback.Api.Services;

public record CulversRestaurant(
    string Key, string Number, string Name, string Street, string City, string State, string PostalCode,
    double? Latitude, double? Longitude, string OpenDate, bool TemporarilyClosed, string Slug, string Url);

/// <summary>
/// What one run found. TooDense: small areas that still came back full, where some restaurants may be missing.
/// SitemapPages is null when the sitemap could not be read (SitemapProblem says why); MissedPages are restaurant
/// pages in the sitemap that the search did not return.
/// </summary>
public record CulversScrape(List<CulversRestaurant> Restaurants, int Searches, int TooDense, int? SitemapPages, List<string> MissedPages, string? SitemapProblem);

public class CulversLocator
{
    public const string Site = "https://www.culvers.com";
    private const int MostPerCall = 100;          // the site never returns more than this, whatever limit is asked for
    private const double LargestRadius = 600_000; // metres; the site refuses anything larger
    private const double SmallestBox = 0.02;      // degrees; a box this small is never cut again

    private readonly HttpClient _http;

    public CulversLocator(HttpClient http)
    {
        _http = http;
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0) _http.DefaultRequestHeaders.UserAgent.ParseAdd("CulversAddresses/1.0");
        if (_http.DefaultRequestHeaders.Accept.Count == 0) _http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/xml, */*");
    }

    /// <summary>The pause between searches, so the site is asked gently.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long to wait before asking again when the site is busy or the connection drops (doubled, then tripled).</summary>
    public TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Every restaurant, in order of state, city and street. <paramref name="progress"/> is told the number of
    /// searches made and restaurants found so far. Throws (HttpRequestException, TaskCanceledException,
    /// JsonException, InvalidOperationException) when the site cannot be read; nothing partial is returned.
    /// </summary>
    public async Task<CulversScrape> ScrapeAsync(Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var found = new Dictionary<string, CulversRestaurant>();
        var searches = 0;
        var tooDense = 0;

        // The lower 48 states. Culver's has no restaurants in Alaska or Hawaii today; if that changes, the sitemap
        // check says which ones were missed and these boxes need widening.
        var waiting = new Stack<Box>();
        waiting.Push(new Box(South: 24.0, West: -125.0, North: 49.5, East: -66.5));

        while (waiting.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var box = waiting.Pop();
            var radius = box.RadiusMetres();
            if (radius > LargestRadius)
            {
                foreach (var half in box.Halves()) waiting.Push(half);
                continue;
            }

            var here = await NearAsync(box.CentreLat, box.CentreLong, radius, ct);
            searches++;
            foreach (var r in here) found[r.Key] = r;
            progress?.Invoke(searches, found.Count);

            if (here.Count >= MostPerCall)
            {
                // Full: there may be more than the site returned, so look closer.
                if (box.North - box.South > SmallestBox || box.East - box.West > SmallestBox)
                    foreach (var half in box.Halves()) waiting.Push(half);
                else
                    tooDense++;
            }
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        }

        var all = found.Values
            .OrderBy(r => r.State, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.City, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Street, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var (pages, missed, problem) = await CheckAgainstSitemapAsync(all, ct);
        return new CulversScrape(all, searches, tooDense, pages, missed, problem);
    }

    private async Task<List<CulversRestaurant>> NearAsync(double lat, double lng, double radiusMetres, CancellationToken ct)
    {
        var url = string.Create(CultureInfo.InvariantCulture,
            $"{Site}/api/locator/getLocations?lat={lat:F5}&long={lng:F5}&radius={Math.Ceiling(radiusMetres):F0}&limit={MostPerCall}");

        using var doc = JsonDocument.Parse(await GetAsync(url, ct));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The site's answer was not in the expected form (no \"data\").");

        if (data.TryGetProperty("meta", out var meta) && meta.TryGetProperty("code", out var code) && code.GetInt32() != 200)
            throw new InvalidOperationException($"The site refused the search: {Text(meta, "message")}");

        var list = new List<CulversRestaurant>();
        if (!data.TryGetProperty("geofences", out var fences) || fences.ValueKind != JsonValueKind.Array) return list;

        foreach (var f in fences.EnumerateArray())
        {
            if (!f.TryGetProperty("metadata", out var m) || m.ValueKind != JsonValueKind.Object) continue;

            double? latitude = null, longitude = null;
            if (f.TryGetProperty("geometryCenter", out var centre) && centre.TryGetProperty("coordinates", out var c)
                && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 2)
            {
                longitude = c[0].GetDouble();
                latitude = c[1].GetDouble();
            }

            var slug = Text(m, "slug");
            var number = Text(m, "restaurantNumber");
            list.Add(new CulversRestaurant(
                Key: Text(f, "externalId") is { Length: > 0 } id ? id : number + "|" + slug,
                Number: number,
                Name: Text(f, "description"),
                Street: Text(m, "street"),
                City: Text(m, "city"),
                State: Text(m, "state"),
                PostalCode: Text(m, "postalCode"),
                Latitude: latitude,
                Longitude: longitude,
                OpenDate: Text(m, "openDate"),
                TemporarilyClosed: m.TryGetProperty("isTemporarilyClosed", out var closed) && closed.ValueKind == JsonValueKind.True,
                Slug: slug,
                Url: slug.Length > 0 ? $"{Site}/restaurants/{slug}" : ""));
        }
        return list;
    }

    // One GET, tried again (after a pause) when the site is busy or the connection drops.
    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync(url, ct);
                var busy = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                if (!busy || attempt == 4)
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync(ct);
                }
            }
            catch (Exception ex) when (attempt < 4 && !ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
            {
            }
            await Task.Delay(RetryPause * attempt, ct);
        }
    }

    // Every restaurant has a page (/restaurants/<slug>) listed in the sitemap: say which ones the search missed.
    private async Task<(int? Pages, List<string> Missed, string? Problem)> CheckAgainstSitemapAsync(List<CulversRestaurant> found, CancellationToken ct)
    {
        try
        {
            var xml = await GetAsync($"{Site}/sitemap.xml", ct);
            // The sitemap writes a hyphen where a few older restaurants' addresses have an underscore
            // (fort_wayne is listed as fort-wayne), so the two are compared with hyphens throughout.
            // One page, cfs-lab, is Culver's own test restaurant and is never returned by the search.
            var pages = Regex.Matches(xml, @"<loc>\s*https?://[^/<]+/restaurants/([^/<\s]+)\s*</loc>", RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value.Replace('_', '-'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var slugs = found.Select(r => r.Slug.Replace('_', '-')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (pages.Count, pages.Where(p => !slugs.Contains(p)).Order().Select(slug => $"{Site}/restaurants/{slug}").ToList(), null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
        {
            return (null, [], ex.Message);
        }
    }

    private static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => (v.GetString() ?? "").Trim(),
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                _ => v.GetRawText(),
            }
            : "";

    private record Box(double South, double West, double North, double East)
    {
        public double CentreLat => (South + North) / 2;
        public double CentreLong => (West + East) / 2;

        // A circle round the centre that reaches every corner (plus a little), so circles of neighbouring boxes
        // overlap and nothing between them is missed.
        public double RadiusMetres() =>
            1.02 * new[] { (South, West), (South, East), (North, West), (North, East) }
                .Max(corner => Metres(CentreLat, CentreLong, corner.Item1, corner.Item2)) + 500;

        // Cut across the longer side, so the pieces stay roughly square.
        public Box[] Halves()
        {
            var tall = Metres(South, CentreLong, North, CentreLong);
            var wide = Metres(CentreLat, West, CentreLat, East);
            return tall >= wide
                ? [this with { North = CentreLat }, this with { South = CentreLat }]
                : [this with { East = CentreLong }, this with { West = CentreLong }];
        }

        private static double Metres(double lat1, double lng1, double lat2, double lng2)
        {
            const double Earth = 6_371_000;
            static double Rad(double degrees) => degrees * Math.PI / 180;
            var a = Math.Pow(Math.Sin(Rad(lat2 - lat1) / 2), 2)
                  + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(Rad(lng2 - lng1) / 2), 2);
            return 2 * Earth * Math.Asin(Math.Sqrt(a));
        }
    }
}
