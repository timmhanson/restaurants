// Collects the address of every Culver's restaurant into a CSV file.
//
// The collecting itself is done by CulversLocator, which this tool shares with the site (the same file,
// src/RestaurantFeedback.Api/Services/CulversLocator.cs, is compiled into both): see there for how it works.
// The System Administrator can run the same thing from the site's Marketing page.
//
//   dotnet run --project tools/CulversAddresses -- [--out culvers-addresses.csv] [--json file] [--delay 250]

using System.Globalization;
using System.Text;
using System.Text.Json;
using RestaurantFeedback.Api.Services;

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
var locator = new CulversLocator(http) { Delay = delay };

CulversScrape result;
var searches = 0;
try
{
    result = await locator.ScrapeAsync((calls, found) =>
    {
        searches = calls;
        Console.Write($"\r{calls} searches, {found} restaurants   ");
    });
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
{
    Console.WriteLine();
    Console.Error.WriteLine($"Stopped after {searches} searches: {ex.Message}");
    Console.Error.WriteLine("Nothing was written.");
    return 1;
}

Console.WriteLine();
var all = result.Restaurants;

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

if (result.TooDense > 0)
    Console.WriteLine($"Warning: {result.TooDense} small area(s) still returned 100 restaurants; some there may be missing.");

if (result.SitemapPages is not { } pages)
    Console.WriteLine($"Could not check against the sitemap: {result.SitemapProblem}");
else if (result.MissedPages.Count == 0)
    Console.WriteLine($"Checked against the sitemap: all {pages} restaurant pages are in the file.");
else
{
    Console.WriteLine($"Checked against the sitemap: {result.MissedPages.Count} of {pages} restaurant pages are not in the file:");
    foreach (var page in result.MissedPages) Console.WriteLine($"  {page}");
}
return 0;

static string Csv(string value) =>
    value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
