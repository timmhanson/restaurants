using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RestaurantFeedback.Api.Services;

/// <summary>A problem with a mail house, in words fit to show the person mailing (after <see cref="MailStatuses.ForClients"/> for a group).</summary>
/// <param name="answered">The mail house gave a definite answer (so trying again needs a new idempotency key); false when it could not be reached.</param>
public class MailException(string message, bool answered) : Exception(message)
{
    public bool Answered { get; } = answered;
}

/// <summary>
/// The two sides of one card as finished PDFs, for a mail house that prints files. Each is drawn only when asked for:
/// one service wants the sides apart, another wants them as two pages of one document.
/// </summary>
public record CardFiles(Func<byte[]> Front, Func<byte[]> Back, Func<bool, byte[]> Both);

/// <summary>
/// Prints and mails cards through whichever mail house an account belongs to. Everything that sends, checks or
/// cancels a card goes through here with the account of the service that has (or will have) the card.
/// </summary>
public interface ICardMailer
{
    Task<(bool Ok, string Message)> TestAsync(MailAccount account, CancellationToken ct = default);
    /// <param name="idempotencyKey">The same key again returns the first card instead of mailing a second one.</param>
    Task<MailedPostcard> CreatePostcardAsync(MailAccount account, MailPostcardRequest request, string idempotencyKey, CancellationToken ct = default);
    Task<MailedPostcard> GetPostcardAsync(MailAccount account, string id, CancellationToken ct = default);
    /// <summary>Cancels a card that has not started printing.</summary>
    Task<MailedPostcard> CancelPostcardAsync(MailAccount account, string id, CancellationToken ct = default);
    /// <summary>Prints and posts a letter (a monthly bill).</summary>
    Task<MailedPostcard> CreateLetterAsync(MailAccount account, MailLetterRequest request, string idempotencyKey, CancellationToken ct = default);
}

public class CardMailers(IPostGridMailer postGrid, LobMailer lob, Click2MailMailer click2Mail, PostGridOptions options) : ICardMailer
{
    // Local development with sample mailing: nothing leaves this computer, whichever service is chosen.
    private bool Sample => options.Sample && postGrid is SamplePostGridMailer;
    private static string SampleKey(MailAccount a) => a.Test ? "test_sample" : "live_sample";

    public Task<(bool Ok, string Message)> TestAsync(MailAccount a, CancellationToken ct = default) =>
        Sample ? postGrid.TestKeyAsync(SampleKey(a), ct)
        : a.Service == MailServices.Lob ? lob.TestAsync(a, ct)
        : a.Service == MailServices.Click2Mail ? click2Mail.TestAsync(a, ct)
        : postGrid.TestKeyAsync(a.ApiKey, ct);

    public Task<MailedPostcard> CreatePostcardAsync(MailAccount a, MailPostcardRequest request, string idempotencyKey, CancellationToken ct = default) =>
        Sample ? postGrid.CreatePostcardAsync(SampleKey(a), request, idempotencyKey, ct)
        : a.Service == MailServices.Lob ? lob.CreatePostcardAsync(a, request, idempotencyKey, ct)
        : a.Service == MailServices.Click2Mail ? click2Mail.CreatePostcardAsync(a, request, idempotencyKey, ct)
        : postGrid.CreatePostcardAsync(a.ApiKey, request, idempotencyKey, ct);

    public Task<MailedPostcard> GetPostcardAsync(MailAccount a, string id, CancellationToken ct = default) =>
        Sample ? postGrid.GetPostcardAsync(SampleKey(a), id, ct)
        : a.Service == MailServices.Lob ? lob.GetPostcardAsync(a, id, ct)
        : a.Service == MailServices.Click2Mail ? click2Mail.GetPostcardAsync(a, id, ct)
        : postGrid.GetPostcardAsync(a.ApiKey, id, ct);

    public Task<MailedPostcard> CancelPostcardAsync(MailAccount a, string id, CancellationToken ct = default) =>
        Sample ? postGrid.CancelPostcardAsync(SampleKey(a), id, ct)
        : a.Service == MailServices.Lob ? lob.CancelPostcardAsync(a, id, ct)
        : a.Service == MailServices.Click2Mail ? click2Mail.CancelPostcardAsync(a, id, ct)
        : postGrid.CancelPostcardAsync(a.ApiKey, id, ct);

    public Task<MailedPostcard> CreateLetterAsync(MailAccount a, MailLetterRequest request, string idempotencyKey, CancellationToken ct = default) =>
        Sample ? postGrid.CreateLetterAsync(SampleKey(a), request, idempotencyKey, ct)
        : a.Service == MailServices.Lob ? lob.CreateLetterAsync(a, request, idempotencyKey, ct)
        : a.Service == MailServices.Click2Mail ? click2Mail.CreateLetterAsync(a, request, idempotencyKey, ct)
        : postGrid.CreateLetterAsync(a.ApiKey, request, idempotencyKey, ct);
}

// ---- Lob ------------------------------------------------------------------------------------------------------

/// <summary>Settings section "Lob".</summary>
public class LobOptions
{
    public string BaseUrl { get; set; } = "https://api.lob.com/v1/";
}

/// <summary>
/// Lob (lob.com) prints and mails 4x6 postcards from finished PDFs: each side 6.25 x 4.25 inches with bleed, drawn
/// by this site (CardPdf). A test key (test_…) makes a proof only; a live key (live_…) prints, mails and charges.
/// Lob keeps an idempotency key for 24 hours. A card can be cancelled until its send date, which is a few minutes
/// to a few hours after it was created, as the Lob account is set.
/// </summary>
public class LobMailer
{
    private readonly HttpClient _http;

    public LobMailer(HttpClient http, LobOptions options)
    {
        _http = http;
        _http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    public async Task<(bool Ok, string Message)> TestAsync(MailAccount account, CancellationToken ct = default)
    {
        try
        {
            using var req = Request(HttpMethod.Get, "postcards?limit=1", account.ApiKey);
            using var res = await _http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
                return (true, account.Test
                    ? "Lob accepted the test key. Cards sent with it are not printed, mailed or charged; Lob makes a proof of each one."
                    : "Lob accepted the live key. Cards sent with it are printed, mailed and charged to this Lob account.");
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (false, $"Lob did not accept this key ({(int)res.StatusCode}{PostGridMailer.Said(body)}). Copy the secret API key again from Lob (Settings, API Keys). It starts with test_ or live_; a publishable key (…_pub_…) will not do.");
            return (false, $"Lob answered with an error ({(int)res.StatusCode}{PostGridMailer.Said(body)}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Lob could not be reached. Try again in a minute.");
        }
    }

    public async Task<MailedPostcard> CreatePostcardAsync(MailAccount account, MailPostcardRequest r, string idempotencyKey, CancellationToken ct = default)
    {
        var files = r.Files ?? throw new MailException("This card was not drawn for Lob. Send it again.", answered: false);
        using var form = new MultipartFormDataContent();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) form.Add(new StringContent(value.Trim(), Encoding.UTF8), name);
        }
        Address(Add, "to", r.To);
        Address(Add, "from", r.From);
        Add("size", "4x6");
        Add("mail_type", "usps_first_class");
        // A card answering one guest about one visit, not an advertisement.
        Add("use_type", "operational");
        Add("description", Short(r.Description, 255));
        foreach (var (k, v) in r.Metadata.Take(20)) Add($"metadata[{Short(k, 40)}]", Short(v.Replace("\"", "'").Replace("\\", "/"), 500));
        form.Add(Pdf(files.Front()), "front", "front.pdf");
        form.Add(Pdf(files.Back()), "back", "back.pdf");
        using var req = Request(HttpMethod.Post, "postcards", account.ApiKey);
        req.Content = form;
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        return Read(await SendAsync(req, ct), account);
    }

    public async Task<MailedPostcard> GetPostcardAsync(MailAccount account, string id, CancellationToken ct = default)
    {
        using var req = Request(HttpMethod.Get, $"postcards/{Uri.EscapeDataString(id)}", account.ApiKey);
        return Read(await SendAsync(req, ct), account);
    }

    public async Task<MailedPostcard> CancelPostcardAsync(MailAccount account, string id, CancellationToken ct = default)
    {
        using var req = Request(HttpMethod.Delete, $"postcards/{Uri.EscapeDataString(id)}", account.ApiKey);
        var e = await SendAsync(req, ct);
        if (!(e.TryGetProperty("deleted", out var deleted) && deleted.ValueKind == JsonValueKind.True))
            throw new MailException("Lob did not cancel the card.", answered: true);
        return new MailedPostcard(Text(e, "id") ?? id, MailStatuses.Cancelled, !account.Test, null, null);
    }

    public async Task<MailedPostcard> CreateLetterAsync(MailAccount account, MailLetterRequest r, string idempotencyKey, CancellationToken ct = default)
    {
        if (r.Html.Length >= 10_000)
            throw new MailException("Lob takes a letter of up to 10,000 characters and this one is longer, so no printed copy was posted.", answered: true);
        using var form = new MultipartFormDataContent();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) form.Add(new StringContent(value.Trim(), Encoding.UTF8), name);
        }
        Address(Add, "to", r.To);
        Address(Add, "from", r.From);
        Add("file", r.Html);
        Add("color", "false");
        Add("double_sided", "false");
        Add("address_placement", "insert_blank_page");
        Add("mail_type", "usps_first_class");
        Add("use_type", "operational");
        Add("description", Short(r.Description, 255));
        foreach (var (k, v) in r.Metadata.Take(20)) Add($"metadata[{Short(k, 40)}]", Short(v.Replace("\"", "'").Replace("\\", "/"), 500));
        using var req = Request(HttpMethod.Post, "letters", account.ApiKey);
        req.Content = form;
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        return Read(await SendAsync(req, ct), account);
    }

    private static string Short(string s, int most) => s.Length <= most ? s : s[..most];

    /// <summary>An address written into the request itself (Lob: to[name], to[address_line1] and so on). A name or a company is needed; both are kept to 40 characters.</summary>
    private static void Address(Action<string, string?> add, string field, MailContact c)
    {
        var name = $"{c.FirstName} {c.LastName}".Trim();
        if (name.Length > 0) add($"{field}[name]", Short(name, 40));
        if (!string.IsNullOrWhiteSpace(c.CompanyName)) add($"{field}[company]", Short(c.CompanyName.Trim(), 40));
        add($"{field}[address_line1]", Short(c.AddressLine1, 64));
        add($"{field}[address_line2]", c.AddressLine2 is null ? null : Short(c.AddressLine2, 64));
        add($"{field}[address_city]", c.City);
        add($"{field}[address_state]", c.State);
        add($"{field}[address_zip]", c.Zip);
        add($"{field}[address_country]", "US");
    }

    private static ByteArrayContent Pdf(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return content;
    }

    /// <summary>Lob signs in with the key as the user name of HTTP Basic, and no password.</summary>
    private static HttpRequestMessage Request(HttpMethod method, string path, string key)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(key + ":")));
        return req;
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new MailException("Lob could not be reached. Nothing was charged that this site knows of; try again in a minute.", answered: false);
        }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
            {
                try { return JsonDocument.Parse(text).RootElement.Clone(); }
                catch (JsonException) { throw new MailException($"Lob gave an unexpected answer ({(int)res.StatusCode}).", answered: true); }
            }
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new MailException("Lob did not accept the site's mailing key. The System Administrator can check it on Connected Systems.", answered: true);
            // Too many requests at once, or trouble at Lob: nothing was created, so the same key may be tried again.
            if (res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500)
                throw new MailException($"Lob had a problem ({(int)res.StatusCode}{PostGridMailer.Said(text)}). Try again in a few minutes.", answered: false);
            throw new MailException($"Lob refused it ({(int)res.StatusCode}{PostGridMailer.Said(text)}).", answered: true);
        }
    }

    /// <summary>
    /// Lob's own status only says whether its proof is drawn, so where the card is comes from the rest of its answer:
    /// cancelled once deleted; waiting to print until its send date (it can still be cancelled); printing after that;
    /// handed to the post office at its first tracking event, and mailed once one says it was delivered.
    /// </summary>
    public static MailedPostcard Read(JsonElement e, MailAccount account, DateTime? nowUtc = null)
    {
        var id = Text(e, "id") ?? throw new MailException("Lob did not say which card it created. Check the Lob dashboard before trying again.", answered: true);
        var events = e.TryGetProperty("tracking_events", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => Text(x, "name") ?? "").ToList() : [];
        var sendAt = Date(Text(e, "send_date"));
        var deleted = e.TryGetProperty("deleted", out var d) && d.ValueKind == JsonValueKind.True;
        var status = deleted ? MailStatuses.Cancelled
            : Text(e, "status") == "failed" ? MailStatuses.Problem
            : events.Any(n => n.Equals("Delivered", StringComparison.OrdinalIgnoreCase)) ? "completed"
            : events.Count > 0 ? "processed_for_delivery"
            : sendAt is { } at && at <= (nowUtc ?? DateTime.UtcNow) ? "printing"
            : MailStatuses.Ready;
        // The post office's latest scan: Lob lists them oldest first, each with its name ("In Local Area"), a time and a zip code.
        var last = e.TryGetProperty("tracking_events", out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().Where(x => !string.IsNullOrWhiteSpace(Text(x, "name"))).Select((x, i) => (Event: x, At: Date(Text(x, "time")), i)).OrderBy(x => x.At ?? DateTime.MinValue).ThenBy(x => x.i).Select(x => (JsonElement?)x.Event).LastOrDefault()
            : null;
        var track = last is { } scan && !deleted
            ? MailTracking.Of(Text(scan, "name"), Text(scan, "location") is { Length: > 0 } where ? (Regex.IsMatch(where, @"^\d{5}(-\d{4})?$") ? "ZIP " + where : where) : null, Date(Text(scan, "time")) is { } when ? MailTracking.UsDay(when) : null)
            : null;
        return new MailedPostcard(id, status, !account.Test, Text(e, "url"), sendAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) { UpdatedAt = Date(Text(e, "date_modified")), Track = track };
    }

    private static DateTime? Date(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

// ---- Click2Mail -----------------------------------------------------------------------------------------------

/// <summary>
/// Settings section "Click2Mail". The product names are Click2Mail's own words for its 4.25 x 6 inch postcard and can
/// be corrected in App Service settings if Click2Mail renames one.
/// </summary>
public class Click2MailOptions
{
    public string BaseUrl { get; set; } = "https://rest.click2mail.com/molpro/";
    /// <summary>The staging site: jobs are accepted and can be proofed, and nothing is printed, mailed or charged.</summary>
    public string StagingBaseUrl { get; set; } = "https://stage-rest.click2mail.com/molpro/";
    public string DocumentClass { get; set; } = "Postcard 4.25 x 6";
    public string Layout { get; set; } = "Double Sided Postcard";
    public string ProductionTime { get; set; } = "Next Day";
    public string Color { get; set; } = "Full Color";
    public string PaperType { get; set; } = "White Matte with Gloss UV Finish";
    public string PrintOption { get; set; } = "Printing both sides";
    public string MailClass { get; set; } = "First Class";
    /// <summary>Which page of the PDF is the side with the address: the second, as Click2Mail's own template has it, or (true) the first.</summary>
    public bool AddressSideFirst { get; set; }
    /// <summary>How long to wait, a second at a time, for Click2Mail to finish checking an address.</summary>
    public int AddressWaitSeconds { get; set; } = 20;
}

/// <summary>
/// Click2Mail (click2mail.com) prints and mails a postcard as a job: the artwork is uploaded as a document (one PDF,
/// both sides, drawn by this site), the guest's address as a one-line address list, then a job joins the two and is
/// submitted for payment. It signs in with the account's user name and password; its staging site takes the same
/// calls with a separate account and sends nothing. Click2Mail has no idempotency key, so each job carries ours as
/// its "appSignature" and is looked for by it before a new one is made. A submitted job can be cancelled only before
/// production starts, and only when the account pays by invoice.
/// </summary>
public class Click2MailMailer(HttpClient http, Click2MailOptions options, ILogger<Click2MailMailer>? log = null)
{
    /// <summary>Click2Mail's other ways to pay need a card or bank number sent with every job, and those never touch this site.</summary>
    public static readonly string[] PayWithChoices = ["User Credit", "Invoice"];
    public const string DefaultPayWith = "User Credit";

    public async Task<(bool Ok, string Message)> TestAsync(MailAccount account, CancellationToken ct = default)
    {
        try
        {
            using var req = Request(HttpMethod.Get, "credit", account);
            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
            {
                var balance = Xml(body)?.Descendants("balance").FirstOrDefault()?.Value;
                var has = decimal.TryParse(balance, NumberStyles.Number, CultureInfo.InvariantCulture, out var b) ? $" Its credit balance is {b.ToString("C", CultureInfo.GetCultureInfo("en-US"))}." : "";
                return (true, account.Test
                    ? $"Click2Mail's staging site accepted the account. Cards sent with it are not printed, mailed or charged.{has}"
                    : $"Click2Mail accepted the account. Cards sent with it are printed, mailed and charged to it.{has}");
            }
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (false, $"Click2Mail did not accept this user name and password ({(int)res.StatusCode}). "
                               + (account.Test ? "The staging site has its own accounts: create one at stage.click2mail.com. " : "")
                               + "API access must also be switched on for the account (My Account, Profile).");
            return (false, $"Click2Mail answered with an error ({(int)res.StatusCode}{Said(body)}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Click2Mail could not be reached. Try again in a minute.");
        }
    }

    public async Task<MailedPostcard> CreatePostcardAsync(MailAccount account, MailPostcardRequest r, string idempotencyKey, CancellationToken ct = default)
    {
        var files = r.Files ?? throw new MailException("This card was not drawn for Click2Mail. Send it again.", answered: false);
        // The same request arriving again finds the job the first one made. One that was made but never ordered
        // (the connection dropped, or the account was short of credit) is ordered now instead of being made twice.
        var payWith = string.IsNullOrWhiteSpace(account.PayWith) ? DefaultPayWith : account.PayWith;
        if (await FindAsync(account, idempotencyKey, ct) is { } already)
            return already.Ordered ? already.Card : await SubmitAsync(account, already.Card.Id, payWith, ct);

        // 1. The artwork: one PDF, a page for each side.
        using var upload = new MultipartFormDataContent
        {
            { new StringContent("PDF"), "documentFormat" },
            { new StringContent($"{idempotencyKey}-{Guid.NewGuid():N}"[..Math.Min(idempotencyKey.Length + 9, 60)]), "documentName" },
            { new StringContent(options.DocumentClass), "documentClass" }
        };
        var pdf = new ByteArrayContent(files.Both(options.AddressSideFirst));
        pdf.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        upload.Add(pdf, "file", "card.pdf");
        var document = await SendAsync(HttpMethod.Post, "documents", account, upload, "the card's artwork", ct);
        var documentId = Value(document, "id") ?? throw new MailException("Click2Mail did not say which document it stored.", answered: true);

        // 2. Where it goes: an address list of one.
        var list = new XElement("addressList",
            new XElement("addressListName", $"{idempotencyKey}-{Guid.NewGuid():N}"[..Math.Min(idempotencyKey.Length + 9, 60)]),
            new XElement("addressMappingId", 1),
            new XElement("addresses", new XElement("address",
                new XElement("Firstname", r.To.FirstName ?? ""), new XElement("Lastname", r.To.LastName ?? ""), new XElement("Organization", r.To.CompanyName ?? ""),
                new XElement("Address1", r.To.AddressLine1), new XElement("Address2", r.To.AddressLine2 ?? ""), new XElement("Address3", ""),
                new XElement("City", r.To.City), new XElement("State", r.To.State), new XElement("Postalcode", r.To.Zip), new XElement("Country", ""))));
        var listContent = new StringContent(list.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/xml");
        var address = await SendAsync(HttpMethod.Post, "addressLists", account, listContent, "the guest's address", ct);
        var addressId = Value(address, "id") ?? throw new MailException("Click2Mail did not say which address list it stored.", answered: true);
        // Click2Mail checks the address against postal records before the list can be used: 3 means ready, 9 an error.
        for (var waited = 0; Value(address, "status") is not "3"; waited++)
        {
            if (Value(address, "status") == "9")
                throw new MailException($"Click2Mail refused it: the recipient's address could not be used{After(Value(address, "description"))}.", answered: true);
            if (waited >= options.AddressWaitSeconds)
                throw new MailException("Click2Mail is still checking the address. Nothing was sent; try again in a minute.", answered: false);
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            address = await SendAsync(HttpMethod.Get, $"addressLists/{Uri.EscapeDataString(addressId)}", account, null, "the guest's address", ct);
        }

        // 3. The job: this artwork to that address, on the 4.25 x 6 inch card, First-Class.
        var job = await SendAsync(HttpMethod.Post, "jobs", account, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["documentClass"] = options.DocumentClass, ["layout"] = options.Layout, ["productionTime"] = options.ProductionTime, ["envelope"] = "",
            ["color"] = options.Color, ["paperType"] = options.PaperType, ["printOption"] = options.PrintOption, ["mailClass"] = options.MailClass,
            ["documentId"] = documentId, ["addressId"] = addressId, ["appSignature"] = idempotencyKey,
            ["rtnName"] = "", ["rtnOrganization"] = r.From.CompanyName ?? "", ["rtnaddress1"] = r.From.AddressLine1, ["rtnaddress2"] = r.From.AddressLine2 ?? "",
            ["rtnCity"] = r.From.City, ["rtnState"] = r.From.State, ["rtnZip"] = r.From.Zip
        }), "the job", ct);
        var jobId = Value(job, "id") ?? throw new MailException("Click2Mail did not say which job it created.", answered: true);

        return await SubmitAsync(account, jobId, payWith, ct);
    }

    /// <summary>4. Submitting a job is what orders the printing, paid for the way the account is set up on Connected Systems.</summary>
    private async Task<MailedPostcard> SubmitAsync(MailAccount account, string jobId, string payWith, CancellationToken ct)
    {
        var submitted = await SendAsync(HttpMethod.Post, $"jobs/{Uri.EscapeDataString(jobId)}/submit", account,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["billingType"] = payWith }), "the order", ct);
        if (Value(submitted, "status") is { } s && s != "0")
            throw new MailException($"Click2Mail refused it{After(Value(submitted, "description"))}.", answered: true);
        return new MailedPostcard(jobId, MailStatuses.Ready, !account.Test, null, null);
    }

    public async Task<MailedPostcard> GetPostcardAsync(MailAccount account, string id, CancellationToken ct = default)
    {
        var job = await SendAsync(HttpMethod.Get, $"jobs/{Uri.EscapeDataString(id)}", account, null, "the card", ct);
        var status = StatusOf(Value(job, "description"));
        // Once a real card is mailed, Click2Mail passes on the post office's scans of its barcode.
        var track = MailStatuses.InTheMail(status) && !account.Test ? await TrackAsync(account, id, ct) : null;
        return new MailedPostcard(Value(job, "id") ?? id, status, !account.Test, null, null) { Track = track };
    }

    /// <summary>
    /// The post office's latest word on the job's one card (Intelligent Mail barcode tracking). It is extra: when
    /// Click2Mail has nothing yet, or cannot be asked, the card's status stands as it is.
    /// </summary>
    private async Task<MailTrack?> TrackAsync(MailAccount account, string id, CancellationToken ct)
    {
        try
        {
            var answer = await SendAsync(HttpMethod.Get, $"jobs/{Uri.EscapeDataString(id)}/tracking?trackingType=IMB&trackingDetail=false", account, null, "the card's tracking", ct);
            var track = ReadTracking(answer);
            // Its shape is not written down anywhere: when nothing in it can be read, note the names of its parts (never what they hold) so it can be put right.
            if (track is null && answer.Descendants().Any(d => !d.HasElements && d.Name.LocalName is not ("status" or "description")))
                log?.LogWarning("Click2Mail's tracking answer for a job had nothing this site could read. Its parts: {Parts}",
                    string.Join(", ", answer.DescendantsAndSelf().Select(d => string.Join('/', d.AncestorsAndSelf().Reverse().Select(a => a.Name.LocalName))).Distinct().Take(40)));
            return track;
        }
        catch (MailException ex)
        {
            // Usual for a job the post office has not scanned yet. Click2Mail's own words, which name no guest.
            log?.LogInformation("Click2Mail had no tracking for a job: {Why}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The latest scan in Click2Mail's tracking answer. Each mail piece is a group of values with its barcode; the
    /// names are matched loosely (status, statusLocation, dateTime and their like) because Click2Mail does not
    /// publish them.
    /// </summary>
    public static MailTrack? ReadTracking(XElement answer)
    {
        static string? Leaf(XElement piece, params string[] names) =>
            piece.Elements().Where(x => !x.HasElements && names.Contains(x.Name.LocalName, StringComparer.OrdinalIgnoreCase)).Select(x => x.Value.Trim()).FirstOrDefault(v => v.Length > 0);
        static bool HasBarcode(XElement x) => x.Elements().Any(c => !c.HasElements && c.Name.LocalName.Contains("barcode", StringComparison.OrdinalIgnoreCase));
        // A mail piece is told by its barcode; failing that, by a status that comes with a place or a day.
        var all = answer.DescendantsAndSelf().ToList();
        foreach (var needsBarcode in new[] { true, false })
        {
            var found = new List<(MailTrack Track, int Order)>();
            foreach (var piece in all.Where(x => !needsBarcode || HasBarcode(x)))
            {
                var said = Leaf(piece, "status", "statusDescription", "trackingStatus", "event", "eventDescription", "scanEvent");
                // A number here is Click2Mail's own answer code, not a scan.
                if (said is null || Regex.IsMatch(said, @"^-?\d+$")) continue;
                var where = Leaf(piece, "statusLocation", "location", "eventLocation", "scanLocation");
                if (where is null && Leaf(piece, "city") is { } city) where = string.Join(", ", new[] { city, Leaf(piece, "state") }.Where(x => x is not null));
                var day = MailTracking.Day(Leaf(piece, "dateTime", "statusDate", "date", "eventDate", "scanDate", "lastUpdate", "statusDateTime"));
                if (!needsBarcode && where is null && day is null) continue;
                if (MailTracking.Of(said, where, day) is { } track) found.Add((track, found.Count));
            }
            if (found.Count > 0) return found.OrderBy(f => f.Track.On ?? DateOnly.MinValue).ThenBy(f => f.Order).Last().Track;
        }
        return null;
    }

    public async Task<MailedPostcard> CancelPostcardAsync(MailAccount account, string id, CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Post, $"jobs/{Uri.EscapeDataString(id)}/cancel", account, new FormUrlEncodedContent(new Dictionary<string, string>()), "the cancellation", ct);
        if (Value(answer, "status") is { } s && s != "0")
            throw new MailException($"Click2Mail refused the cancellation{After(Value(answer, "description"))}. It cancels a card only before printing starts, and only on an account that pays by invoice.", answered: true);
        return new MailedPostcard(id, MailStatuses.Cancelled, !account.Test, null, null);
    }

    public Task<MailedPostcard> CreateLetterAsync(MailAccount account, MailLetterRequest request, string idempotencyKey, CancellationToken ct = default) =>
        throw new MailException("Click2Mail is not set up to post letters from this site, so no printed copy was posted. Bills can still be emailed.", answered: true);

    /// <summary>Click2Mail's words for where a job is, as the site's own.</summary>
    public static string StatusOf(string? description) => (description ?? "").Trim().ToUpperInvariant().Replace(' ', '_') switch
    {
        "IN_PRODUCTION" or "PRINTING" => "printing",
        "MAILED" or "COMPLETED" or "COMPLETE" => "processed_for_delivery",
        "CANCELLED" or "CANCELED" => MailStatuses.Cancelled,
        "ERROR" or "ON_HOLD" or "REJECTED" => MailStatuses.Problem,
        // EDITING, PROOF_ACCEPTED, ORDER_SUBMITTED, ORDER_PROCESSING, AWAITING_PRODUCTION: with Click2Mail, not yet printing.
        _ => MailStatuses.Ready
    };

    /// <summary>The job already made with this signature, if there is one, and whether it was ordered (submitted) as well as made.</summary>
    private async Task<(MailedPostcard Card, bool Ordered)?> FindAsync(MailAccount account, string signature, CancellationToken ct)
    {
        try
        {
            using var req = Request(HttpMethod.Get, $"jobs/appSignature?appid={Uri.EscapeDataString(signature)}", account);
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            var job = Xml(await res.Content.ReadAsStringAsync(ct))?.Descendants("job").FirstOrDefault(j => !string.IsNullOrWhiteSpace(j.Element("id")?.Value));
            if (job?.Element("id")?.Value.Trim() is not { } id) return null;
            var said = (job.Element("description")?.Value ?? "").Trim().ToUpperInvariant().Replace(' ', '_');
            var status = StatusOf(said);
            // A job that was called off or went wrong does not stand in the way of a new one.
            if (status is MailStatuses.Cancelled or MailStatuses.Problem) return null;
            return (new MailedPostcard(id, status, !account.Test, null, null), said is not ("EDITING" or "CREATED" or "PROOF_ACCEPTED" or "PENDINGPROOFACCEPTANCE" or ""));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new MailException("Click2Mail could not be reached. Nothing was charged that this site knows of; try again in a minute.", answered: false);
        }
    }

    private HttpRequestMessage Request(HttpMethod method, string path, MailAccount account)
    {
        var root = (account.Test ? options.StagingBaseUrl : options.BaseUrl).TrimEnd('/') + "/";
        var req = new HttpRequestMessage(method, new Uri(new Uri(root), path));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{account.Username}:{account.ApiKey}")));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        return req;
    }

    private async Task<XElement> SendAsync(HttpMethod method, string path, MailAccount account, HttpContent? content, string what, CancellationToken ct)
    {
        using var req = Request(method, path, account);
        req.Content = content;
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new MailException("Click2Mail could not be reached. Nothing was charged that this site knows of; try again in a minute.", answered: false);
        }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
                return Xml(text) ?? throw new MailException($"Click2Mail gave an unexpected answer about {what} ({(int)res.StatusCode}).", answered: true);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new MailException("Click2Mail did not accept the site's account. The System Administrator can check it on Connected Systems.", answered: true);
            if ((int)res.StatusCode >= 500)
                throw new MailException($"Click2Mail had a problem with {what} ({(int)res.StatusCode}{Said(text)}). Try again in a few minutes.", answered: false);
            throw new MailException($"Click2Mail refused {what} ({(int)res.StatusCode}{Said(text)}).", answered: true);
        }
    }

    private static XElement? Xml(string text)
    {
        try { return XDocument.Parse(text).Root; }
        catch (System.Xml.XmlException) { return null; }
    }

    private static string? Value(XElement e, string name) => e.Element(name)?.Value.Trim() is { Length: > 0 } v ? v : null;
    private static string After(string? said) => string.IsNullOrWhiteSpace(said) ? "" : $": {(said.Length > 300 ? said[..300] : said)}";

    /// <summary>Click2Mail's own explanation from an error reply (its description element), as ": words", or "".</summary>
    public static string Said(string body) => After(Xml(body)?.DescendantsAndSelf().FirstOrDefault(x => x.Name.LocalName is "description" or "message")?.Value);
}
