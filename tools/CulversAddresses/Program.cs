// Collects the address of every Culver's restaurant into a CSV file.
//
// How it works: the "Find a Location" page on culvers.com asks its own server for the restaurants near
// a point:
//
//   GET https://www.culvers.com/api/locator/getLocations?lat=43.07&long=-89.37&radius=40233&limit=10
//
// (the page sends location=<what was typed>; lat and long work the same way). The answer lists each
// restaurant with its street, city, state and ZIP. One call returns at most 100 restaurants and the
// radius may be at most 600 km, so the country is covered in boxes: a box that comes back full is cut
// in two and asked again, until every box holds fewer than 100. The result is then checked against the
// restaurant pages listed in the site's sitemap, so a restaurant the search missed is reported.
//
//   dotnet run --project tools/CulversAddresses -- [--out culvers-addresses.csv] [--json file] [--delay 250]

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

const string Site = "https://www.culvers.com";
const int MostPerCall = 100;        // the site never returns more than this, whatever limit is asked for
const double LargestRadius = 600_000; // metres; the site refuses anything larger
const double SmallestBox = 0.02;    // degrees; a box this small is never cut again

var outPath = "culvers-addresses.csv";
string? jsonPath = null;
var delay = TimeSpan.FromMilliseconds(250);

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--out" when i + 1 < args.Length: outPath = args[++i]; break;
        case "--json" when i + 1 < args.Length: jsonPath = args[++i]; break;
        case "--delay" when i + 1 < args.Length && int.TryParse(args[i + 1], out var ms) && ms >= 0:
            delay = TimeSpan.FromMilliseconds(ms); i++; break;
        default:
            Console.WriteLine("Usage: CulversAddresses [--out file.csv] [--json file.json] [--delay milliseconds]");
            return args[i] is "--help" or "-h" ? 0 : 1;
    }
}

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("CulversAddresses/1.0");
http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/xml, */*");

var found = new Dictionary<string, Restaurant>();
var calls = 0;
var tooDense = 0;

// The lower 48 states. Culver's has no restaurants in Alaska or Hawaii today; if that changes, the
// sitemap check below says which ones were missed and these boxes need widening.
var waiting = new Stack<Box>();
waiting.Push(new Box(South: 24.0, West: -125.0, North: 49.5, East: -66.5));

try
{
    while (waiting.Count > 0)
    {
        var box = waiting.Pop();
        var radius = box.RadiusMetres();

        if (radius > LargestRadius)
        {
            foreach (var half in box.Halves()) waiting.Push(half);
            continue;
        }

        var here = await NearAsync(box.CentreLat, box.CentreLong, radius);
        calls++;
        foreach (var r in here) found[r.Key] = r;
        Console.Write($"\r{calls} searches, {found.Count} restaurants   ");

        if (here.Count >= MostPerCall)
        {
            // Full: there may be more than the site returned, so look closer.
            if (box.North - box.South > SmallestBox || box.East - box.West > SmallestBox)
                foreach (var half in box.Halves()) waiting.Push(half);
            else
                tooDense++;
        }

        await Task.Delay(delay);
    }
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
{
    Console.WriteLine();
    Console.Error.WriteLine($"Stopped after {calls} searches: {ex.Message}");
    Console.Error.WriteLine("Nothing was written.");
    return 1;
}

Console.WriteLine();

var all = found.Values
    .OrderBy(r => r.State, StringComparer.OrdinalIgnoreCase)
    .ThenBy(r => r.City, StringComparer.OrdinalIgnoreCase)
    .ThenBy(r => r.Street, StringComparer.OrdinalIgnoreCase)
    .ToList();

var csv = new StringBuilder();
csv.AppendLine("RestaurantNumber,Name,Street,City,State,PostalCode,Latitude,Longitude,OpenDate,TemporarilyClosed,Url");
foreach (var r in all)
{
    csv.AppendLine(string.Join(',', new[]
    {
        r.Number, r.Name, r.Street, r.City, r.State, r.PostalCode,
        r.Latitude?.ToString("F6", CultureInfo.InvariantCulture) ?? "",
        r.Longitude?.ToString("F6", CultureInfo.InvariantCulture) ?? "",
        r.OpenDate, r.TemporarilyClosed ? "yes" : "no", r.Url,
    }.Select(Csv)));
}
await File.WriteAllTextAsync(outPath, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
Console.WriteLine($"{all.Count} restaurants in {all.Select(r => r.State).Distinct(StringComparer.OrdinalIgnoreCase).Count()} states written to {Path.GetFullPath(outPath)}");

if (jsonPath is not null)
{
    await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Also written as JSON to {Path.GetFullPath(jsonPath)}");
}

if (tooDense > 0)
    Console.WriteLine($"Warning: {tooDense} small area(s) still returned {MostPerCall} restaurants; some there may be missing.");

await CheckAgainstSitemapAsync();
return 0;

// ---------------------------------------------------------------------------------------------------

async Task<List<Restaurant>> NearAsync(double lat, double lng, double radiusMetres)
{
    var url = string.Create(CultureInfo.InvariantCulture,
        $"{Site}/api/locator/getLocations?lat={lat:F5}&long={lng:F5}&radius={Math.Ceiling(radiusMetres):F0}&limit={MostPerCall}");

    using var doc = JsonDocument.Parse(await GetAsync(url));
    if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        throw new InvalidOperationException("The site's answer was not in the expected form (no \"data\").");

    if (data.TryGetProperty("meta", out var meta) && meta.TryGetProperty("code", out var code) && code.GetInt32() != 200)
        throw new InvalidOperationException($"The site refused the search: {Text(meta, "message")}");

    var list = new List<Restaurant>();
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
        list.Add(new Restaurant(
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
async Task<string> GetAsync(string url)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            using var response = await http.GetAsync(url);
            var busy = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!busy || attempt == 4)
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
        }
        catch (Exception ex) when (attempt < 4 && ex is HttpRequestException or TaskCanceledException)
        {
        }
        await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
    }
}

// Every restaurant has a page (/restaurants/<slug>) listed in the sitemap: say which ones the search missed.
async Task CheckAgainstSitemapAsync()
{
    try
    {
        var xml = await GetAsync($"{Site}/sitemap.xml");
        // The sitemap writes a hyphen where a few older restaurants' addresses have an underscore
        // (fort_wayne is listed as fort-wayne), so the two are compared with hyphens throughout.
        // One page, cfs-lab, is Culver's own test restaurant and is never returned by the search.
        var pages = Regex.Matches(xml, @"<loc>\s*https?://[^/<]+/restaurants/([^/<\s]+)\s*</loc>", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.Replace('_', '-'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slugs = found.Values.Select(r => r.Slug.Replace('_', '-')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missed = pages.Where(p => !slugs.Contains(p)).Order().ToList();

        if (missed.Count == 0)
        {
            Console.WriteLine($"Checked against the sitemap: all {pages.Count} restaurant pages are in the file.");
            return;
        }
        Console.WriteLine($"Checked against the sitemap: {missed.Count} of {pages.Count} restaurant pages are not in the file:");
        foreach (var slug in missed) Console.WriteLine($"  {Site}/restaurants/{slug}");
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        Console.WriteLine($"Could not check against the sitemap: {ex.Message}");
    }
}

static string Text(JsonElement parent, string name) =>
    parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
        ? v.ValueKind switch
        {
            JsonValueKind.String => (v.GetString() ?? "").Trim(),
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => v.GetRawText(),
        }
        : "";

static string Csv(string value) =>
    value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

record Restaurant(
    string Key, string Number, string Name, string Street, string City, string State, string PostalCode,
    double? Latitude, double? Longitude, string OpenDate, bool TemporarilyClosed, string Slug, string Url);

record Box(double South, double West, double North, double East)
{
    public double CentreLat => (South + North) / 2;
    public double CentreLong => (West + East) / 2;

    // A circle round the centre that reaches every corner (plus a little), so circles of neighbouring
    // boxes overlap and nothing between them is missed.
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

    static double Metres(double lat1, double lng1, double lat2, double lng2)
    {
        const double Earth = 6_371_000;
        static double Rad(double degrees) => degrees * Math.PI / 180;
        var a = Math.Pow(Math.Sin(Rad(lat2 - lat1) / 2), 2)
              + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(Rad(lng2 - lng1) / 2), 2);
        return 2 * Earth * Math.Asin(Math.Sqrt(a));
    }
}
