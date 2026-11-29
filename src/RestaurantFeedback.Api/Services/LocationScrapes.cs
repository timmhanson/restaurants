using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

public class MarketingOptions
{
    /// <summary>The pause between searches of culvers.com, in milliseconds.</summary>
    public int ScrapeDelayMs { get; set; } = 250;
    /// <summary>The pause between address checks, in milliseconds.</summary>
    public int VerifyDelayMs { get; set; } = 60;
    /// <summary>The first pause before asking culvers.com again after a failed search, in milliseconds.</summary>
    public int RetryPauseMs { get; set; } = 2000;
    /// <summary>How many finished runs are kept.</summary>
    public int KeepRuns { get; set; } = 10;
}

/// <summary>One restaurant as a run found it, with what the address check said when the run included one.</summary>
public record ScrapedLocation(string Number, string Name, string Street, string City, string State, string PostalCode,
    double? Latitude, double? Longitude, string OpenDate, bool TemporarilyClosed, string Url)
{
    /// <summary>The address check's answer (AddressStatuses), or null when the address was not checked.</summary>
    public string? Check { get; init; }
    public string? CheckSays { get; init; }
    /// <summary>The address as the checking service writes it, when it gave one.</summary>
    public string? CheckedAddress { get; init; }
}

/// <summary>Where a run that is going on has got to.</summary>
public record ScrapeProgress(int RunId, string Phase, int Searches, int Found, int Checked, int ToCheck, DateTime StartedAt, bool Stopping);

/// <summary>
/// Runs the collection of Culver's restaurant addresses for the System Administrator's Marketing page: one run at a
/// time, in the background, because it takes a minute or two (longer when every address is also checked). Each run is
/// kept in the database with its rows, so it is in the backups and can be downloaded again later.
/// </summary>
public class LocationScrapes(IServiceScopeFactory scopes, MarketingOptions options, ILogger<LocationScrapes> log)
{
    public const string Running = "running", Done = "done", Failed = "failed", Stopped = "stopped", Interrupted = "interrupted";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private ScrapeProgress? _now;
    private CancellationTokenSource? _stop;

    public ScrapeProgress? Now { get { lock (_gate) return _now; } }

    public static List<ScrapedLocation> Rows(LocationScrape run) =>
        string.IsNullOrEmpty(run.RowsJson) ? [] : JsonSerializer.Deserialize<List<ScrapedLocation>>(run.RowsJson, Json) ?? [];

    /// <summary>Starts a run and returns it. Null when one is already going on.</summary>
    public async Task<LocationScrape?> StartAsync(int? userId, string by, bool verify, CancellationToken ct = default)
    {
        CancellationTokenSource stop;
        lock (_gate)
        {
            if (_now is not null) return null;
            _now = new ScrapeProgress(0, "starting", 0, 0, 0, 0, DateTime.UtcNow, false);
            _stop = stop = new CancellationTokenSource();
        }
        LocationScrape run;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // A run the site was restarted in the middle of never finished.
            foreach (var old in await db.LocationScrapes.Where(r => r.Status == Running).ToListAsync(ct))
                (old.Status, old.FinishedAt, old.Error) = (Interrupted, DateTime.UtcNow, "The site restarted while this run was going on.");
            var verifier = scope.ServiceProvider.GetRequiredService<IAddressVerifier>();
            run = new LocationScrape { StartedBy = by, StartedByUserId = userId, Verify = verify && verifier.Configured, VerifiedWith = verify && verifier.Configured ? verifier.Description : null };
            db.LocationScrapes.Add(run);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            lock (_gate) { _now = null; _stop = null; }
            throw;
        }
        lock (_gate) _now = _now! with { RunId = run.Id, Phase = "searching" };
        _ = Task.Run(() => RunAsync(run.Id, stop.Token));
        return run;
    }

    /// <summary>Asks the run that is going on to stop. What it has found so far is not kept.</summary>
    public bool Stop()
    {
        lock (_gate)
        {
            if (_now is null || _stop is null) return false;
            _now = _now with { Stopping = true };
            _stop.Cancel();
            return true;
        }
    }

    private void Tell(Func<ScrapeProgress, ScrapeProgress> change)
    {
        lock (_gate) if (_now is not null) _now = change(_now);
    }

    private async Task RunAsync(int runId, CancellationToken stop)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var run = await db.LocationScrapes.FirstAsync(r => r.Id == runId, CancellationToken.None);
        try
        {
            var locator = scope.ServiceProvider.GetRequiredService<CulversLocator>();
            locator.Delay = TimeSpan.FromMilliseconds(Math.Max(0, options.ScrapeDelayMs));
            locator.RetryPause = TimeSpan.FromMilliseconds(Math.Max(0, options.RetryPauseMs));
            var found = await locator.ScrapeAsync((searches, count) => Tell(p => p with { Searches = searches, Found = count }), stop);
            var rows = found.Restaurants.Select(r => new ScrapedLocation(r.Number, r.Name, r.Street, r.City, r.State, r.PostalCode, r.Latitude, r.Longitude, r.OpenDate, r.TemporarilyClosed, r.Url)).ToList();
            (run.Searches, run.Count) = (found.Searches, rows.Count);

            var notes = new List<string>();
            if (found.TooDense > 0) notes.Add($"{found.TooDense} small area{(found.TooDense == 1 ? "" : "s")} still returned 100 restaurants; some there may be missing.");
            // One page in the site's list, cfs-lab, is Culver's own test restaurant: the search never returns it, and it is not missed.
            var missed = found.MissedPages.Where(p => !p.EndsWith("/cfs-lab", StringComparison.OrdinalIgnoreCase)).ToList();
            var listed = found.SitemapPages - (found.MissedPages.Count - missed.Count);
            notes.Add(found.SitemapPages is null ? $"The list could not be checked against the site's own list of restaurant pages: {found.SitemapProblem}"
                : missed.Count == 0 ? $"Checked against the site's own list of restaurant pages: all {listed} are here."
                : $"Checked against the site's own list of restaurant pages: {missed.Count} of {listed} are not here ({string.Join(", ", missed.Take(8))}{(missed.Count > 8 ? ", and more" : "")}).");

            if (run.Verify)
            {
                Tell(p => p with { Phase = "checking", ToCheck = rows.Count });
                var verifier = scope.ServiceProvider.GetRequiredService<IAddressVerifier>();
                var unavailable = 0;
                for (var i = 0; i < rows.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var r = rows[i];
                    AddressCheck check;
                    try { check = await verifier.CheckAsync(new AddressInput(r.Street, r.City, r.State, r.PostalCode), stop); }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested)
                    {
                        check = new AddressCheck(AddressStatuses.Unavailable, "The address service could not be reached.");
                    }
                    var s = check.Suggested;
                    rows[i] = r with
                    {
                        // The service's own words are written for someone entering a card; here it simply did not answer.
                        Check = check.Status, CheckSays = check.Status == AddressStatuses.Unavailable ? "The address service did not answer." : check.Message,
                        CheckedAddress = s is null ? null : string.Join(", ", new[] { s.StreetAddress, s.City, $"{s.State} {s.Zip}".Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)))
                    };
                    run.Verified = i + 1;
                    Tell(p => p with { Checked = i + 1 });
                    // The service is down or has refused: stop asking, and say how far the checking got.
                    unavailable = check.Status == AddressStatuses.Unavailable ? unavailable + 1 : 0;
                    if (unavailable >= 8)
                    {
                        notes.Add($"Address checking stopped after {i + 1} of {rows.Count}: the address service stopped answering. The rest were not checked.");
                        break;
                    }
                    if (options.VerifyDelayMs > 0) await Task.Delay(options.VerifyDelayMs, stop);
                }
            }

            (run.RowsJson, run.Note, run.Status, run.FinishedAt) = (JsonSerializer.Serialize(rows, Json), string.Join(" ", notes), Done, DateTime.UtcNow);
            // Older runs make way, so the database does not grow without end.
            var keep = await db.LocationScrapes.OrderByDescending(r => r.Id).Select(r => r.Id).Take(Math.Max(1, options.KeepRuns)).ToListAsync(CancellationToken.None);
            db.LocationScrapes.RemoveRange(db.LocationScrapes.Where(r => !keep.Contains(r.Id) && r.Id != run.Id));
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.LogRawAsync(run.StartedByUserId, run.StartedBy, UserRole.SuperAdmin, null, "CulversAddressesCollected", "LocationScrape", run.Id,
                new { run.Count, run.Searches, AddressesChecked = run.Verify ? run.Verified : (int?)null, CheckedWith = run.VerifiedWith });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            (run.Status, run.FinishedAt, run.Error) = (Stopped, DateTime.UtcNow, "Stopped before it finished. Nothing from this run was kept.");
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.LogRawAsync(run.StartedByUserId, run.StartedBy, UserRole.SuperAdmin, null, "CulversAddressesStopped", "LocationScrape", run.Id);
        }
        catch (Exception ex)
        {
            log.LogWarning("Collecting Culver's addresses (run {RunId}) failed: {Error}", runId, ex.GetType().Name);
            (run.Status, run.FinishedAt, run.Error) = (Failed, DateTime.UtcNow, ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
                ? $"culvers.com could not be read: {ex.Message} Nothing was kept; try again in a few minutes."
                : $"The run failed ({ex.GetType().Name}). Nothing was kept.");
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                await audit.LogRawAsync(run.StartedByUserId, run.StartedBy, UserRole.SuperAdmin, null, "CulversAddressesFailed", "LocationScrape", run.Id, new { Error = ex.GetType().Name });
            }
            catch (Exception saving) { log.LogError(saving, "The failed run {RunId} could not be recorded", runId); }
        }
        finally
        {
            lock (_gate) { _now = null; _stop?.Dispose(); _stop = null; }
        }
    }

    /// <summary>What the address check said, in a word or two, for the grid and the spreadsheet.</summary>
    public static string CheckLabel(string? status) => status switch
    {
        null => "",
        AddressStatuses.Verified => "Verified",
        AddressStatuses.Corrected => "Corrected",
        AddressStatuses.NeedsUnit => "Needs a unit number",
        AddressStatuses.UnitNotConfirmed => "Unit not confirmed",
        AddressStatuses.NotFound => "Not found",
        AddressStatuses.Incomplete => "Incomplete",
        AddressStatuses.Unavailable => "Not checked",
        _ => status
    };

    /// <summary>The run as an Excel workbook: one sheet, a heading row, a row for each restaurant.</summary>
    public static byte[] Excel(LocationScrape run)
    {
        var rows = Rows(run);
        var headers = new List<string> { "Restaurant number", "Name", "Street", "City", "State", "ZIP", "Latitude", "Longitude", "Open date", "Temporarily closed", "Page" };
        if (run.Verify) headers.AddRange(["Address check", "What the check said", "Address as checked"]);
        return SimpleXlsx.Write("Culver's restaurants", headers, rows.Select(r =>
        {
            var cells = new List<object?> { r.Number, r.Name, r.Street, r.City, r.State, r.PostalCode, r.Latitude, r.Longitude, r.OpenDate, r.TemporarilyClosed ? "yes" : "no", r.Url };
            if (run.Verify) cells.AddRange([CheckLabel(r.Check), r.CheckSays, r.CheckedAddress]);
            return cells;
        }));
    }
}

/// <summary>
/// Writes a plain Excel workbook (.xlsx) with one sheet, using nothing but the base class library: a heading row in
/// bold that stays in view, a filter on it, numbers as numbers and everything else as text.
/// </summary>
public static class SimpleXlsx
{
    public static byte[] Write(string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows)
    {
        var sheet = new StringBuilder();
        var widths = headers.Select(h => h.Length).ToArray();
        var count = 1;
        void Row(IReadOnlyList<object?> cells, bool heading)
        {
            sheet.Append($"<row r=\"{count}\">");
            for (var c = 0; c < cells.Count; c++)
            {
                var at = $"{Column(c)}{count}";
                switch (cells[c])
                {
                    case null: break;
                    case double d when !double.IsNaN(d) && !double.IsInfinity(d): sheet.Append($"<c r=\"{at}\"><v>{d.ToString("R", CultureInfo.InvariantCulture)}</v></c>"); break;
                    case int n: sheet.Append($"<c r=\"{at}\"><v>{n.ToString(CultureInfo.InvariantCulture)}</v></c>"); break;
                    default:
                        var text = Convert.ToString(cells[c], CultureInfo.InvariantCulture) ?? "";
                        if (text.Length == 0) break;
                        if (c < widths.Length) widths[c] = Math.Max(widths[c], Math.Min(60, text.Length));
                        sheet.Append($"<c r=\"{at}\" t=\"inlineStr\"{(heading ? " s=\"1\"" : "")}><is><t xml:space=\"preserve\">{Clean(text)}</t></is></c>");
                        break;
                }
            }
            sheet.Append("</row>");
            count++;
        }
        Row(headers.Cast<object?>().ToList(), true);
        foreach (var r in rows) Row(r, false);

        var last = $"{Column(Math.Max(0, headers.Count - 1))}{Math.Max(1, count - 1)}";
        var cols = string.Concat(widths.Select((w, i) => $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{Math.Max(8, w + 2)}\" customWidth=\"1\"/>"));
        var sheetXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
            + "<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>"
            + $"<cols>{cols}</cols><sheetData>{sheet}</sheetData><autoFilter ref=\"A1:{last}\"/></worksheet>";

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Part("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Part("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Part("xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" "
                + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>"
                + $"<sheet name=\"{Clean(SheetName(sheetName))}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Part("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
                + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
                + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>"
                + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
                + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
                + "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>"
                + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>"
                + "</styleSheet>");
            Part("xl/worksheets/sheet1.xml", sheetXml);
        }
        return stream.ToArray();
    }

    /// <summary>A, B … Z, AA, AB …</summary>
    private static string Column(int index)
    {
        var name = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    // Escaped for XML, without the control characters XML does not allow.
    private static string Clean(string s) => SecurityElement.Escape(new string(s.Where(ch => ch >= ' ' || ch is '\t' or '\n' or '\r').ToArray())) ?? "";

    // A sheet's name: at most 31 characters, and none of the ones Excel refuses.
    private static string SheetName(string s)
    {
        var name = new string(s.Where(ch => ch is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).ToArray()).Trim('\'', ' ');
        return name.Length == 0 ? "Sheet1" : name.Length > 31 ? name[..31] : name;
    }
}
