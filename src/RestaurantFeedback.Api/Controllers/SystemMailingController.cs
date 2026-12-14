using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Auth;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Controllers;

/// <summary>
/// Which company prints and mails the cards, and the site's accounts with each (Connected Systems). System
/// Administrators only: investment groups never learn which company it is. A key or password is checked with the
/// service before it is saved, stored encrypted, and never returned, logged or audited beyond its last four characters.
/// </summary>
[ApiController]
[Route("api/system/mailing")]
[Authorize(Roles = "SuperAdmin")]
public class SystemMailingController(AppDbContext db, AuditService audit, CurrentUserProvider users, SiteMailing site, ICardMailer mailer) : ControllerBase
{
    [HttpGet]
    public Task<MailingSetupDto> Get(CancellationToken ct) => Dto(ct);

    /// <summary>Chooses the mail house new cards go to. Cards already sent stay with the one that has them.</summary>
    [HttpPut("service")]
    public async Task<ActionResult<MailingSetupDto>> Choose(MailServiceChoiceRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!MailServices.IsKnown(req.Service)) return BadRequest(new { message = "Choose PostGrid, Lob or Click2Mail." });
        var house = MailServices.For(req.Service);
        if (site.For(house.Key, true) is null && site.For(house.Key, false) is null)
            return BadRequest(new { message = $"Enter {house.Name}’s {(house.KeyLogin ? "key" : "account")} below first. Until it has one, no card could be mailed." });
        var before = site.Service;
        if (before != house.Key)
        {
            await site.SaveServiceAsync(house.Key, me.DisplayName, ct);
            await audit.LogAsync(me, "MailServiceChosen", details: new { From = MailServices.Name(before), To = house.Name });
        }
        return await Dto(ct);
    }

    /// <summary>Checks a key with its service (Lob, PostGrid), then saves it as that service's test key or live key, whichever the key is.</summary>
    [HttpPut("{service}/key")]
    public async Task<ActionResult<MailingSetupDto>> SetKey(string service, MailServiceKeyRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!MailServices.IsKnown(service) || !MailServices.For(service).KeyLogin) return NotFound();
        var house = MailServices.For(service);
        var key = (req.ApiKey ?? "").Trim();
        if (key.Length is < 12 or > 200 || key.Any(char.IsWhiteSpace))
            return BadRequest(new { message = $"That does not look like a {house.Name} API key. Copy the whole key, with no spaces." });
        if (!key.StartsWith("test_", StringComparison.OrdinalIgnoreCase) && !key.StartsWith("live_", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = $"{house.Name}’s keys begin test_ or live_. Copy the secret key again." });
        var account = new MailAccount(key, "Saved in the site", null, null) { Service = house.Key };
        var (ok, message) = await mailer.TestAsync(account, ct);
        if (!ok)
        {
            await audit.LogAsync(me, "MailKeyRejected", details: new { Service = house.Name, KeyEnding = key[^4..], message });
            return BadRequest(new { message });
        }
        await site.SaveKeyAsync(house.Key, key, me.DisplayName, ct);
        await audit.LogAsync(me, "MailKeySet", details: new { Service = house.Name, KeyEnding = key[^4..], TestKey = account.Test });
        return await Dto(ct);
    }

    /// <summary>
    /// Checks a user name and password with its service (Click2Mail), then saves them: for its staging site (test
    /// mailing) or for real mailing. Paying by invoice is what lets a card be cancelled before it prints.
    /// </summary>
    [HttpPut("{service}/login")]
    public async Task<ActionResult<MailingSetupDto>> SetLogin(string service, MailServiceLoginRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!MailServices.IsKnown(service) || MailServices.For(service).KeyLogin) return NotFound();
        var house = MailServices.For(service);
        if (req.Mode is not ("test" or "live")) return BadRequest(new { message = "Say whether this account is for test mailing or for real mailing." });
        var live = req.Mode == "live";
        var username = (req.Username ?? "").Trim();
        var password = req.Password ?? "";
        if (username.Length == 0 || password.Length == 0) return BadRequest(new { message = $"Enter both the user name and the password of the {house.Name} account." });
        var payWith = Click2MailMailer.PayWithChoices.FirstOrDefault(p => p == req.PayWith) ?? Click2MailMailer.DefaultPayWith;
        var account = new MailAccount(password, "Saved in the site", null, null) { Service = house.Key, Username = username, Staging = !live, PayWith = payWith };
        var (ok, message) = await mailer.TestAsync(account, ct);
        if (!ok)
        {
            await audit.LogAsync(me, "MailKeyRejected", details: new { Service = house.Name, UserEnding = account.Ending, Test = !live, message });
            return BadRequest(new { message });
        }
        await site.SaveLoginAsync(house.Key, live, username, password, payWith, me.DisplayName, ct);
        await audit.LogAsync(me, "MailKeySet", details: new { Service = house.Name, UserEnding = account.Ending, TestKey = !live, PayWith = payWith });
        return await Dto(ct);
    }

    /// <param name="mode">"test" or "live": which of the service's two accounts to check.</param>
    [HttpPost("{service}/test")]
    public async Task<ActionResult<ServiceTestResult>> Test(string service, string? mode, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!MailServices.IsKnown(service) || mode is not ("test" or "live")) return NotFound();
        var house = MailServices.For(service);
        if (site.For(house.Key, mode == "live") is not { } account) return new ServiceTestResult(false, $"No {house.Name} {mode} {(house.KeyLogin ? "key" : "account")} has been entered.");
        var (ok, message) = await mailer.TestAsync(account, ct);
        await audit.LogAsync(me, ok ? "MailKeyTestPassed" : "MailKeyTestFailed", details: new { Service = house.Name, Test = mode == "test", message });
        return new ServiceTestResult(ok, message);
    }

    /// <param name="mode">"test" or "live": which of the service's two accounts to remove.</param>
    [HttpDelete("{service}")]
    public async Task<ActionResult<MailingSetupDto>> Remove(string service, string? mode, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!MailServices.IsKnown(service) || mode is not ("test" or "live")) return NotFound();
        var house = MailServices.For(service);
        var live = mode == "live";
        var before = site.For(house.Key, live);
        await site.RemoveKeyAsync(house.Key, live, ct);
        if (before?.Source == "Saved in the site")
            await audit.LogAsync(me, "MailKeyRemoved", details: new { Service = house.Name, KeyEnding = before.Ending, TestKey = !live });
        return await Dto(ct);
    }

    // ---- Mailing history -----------------------------------------------------------------------------------

    private const int ExportLimit = 20_000;

    /// <summary>
    /// Every time a card was sent to a mail house, newest first: which investment group and restaurant, when it was
    /// submitted, the guest, where it stands now and which company has it. Cards a restaurant printed itself are not
    /// mailing by the site and are left out. A card whose comment was later removed still shows: it was mailed.
    /// </summary>
    [HttpGet("history")]
    public async Task<MailHistoryPage> History([FromQuery] MailHistoryQuery q, CancellationToken ct)
    {
        var rows = Filter(q);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var page = Math.Max(q.Page, 1);
        var counts = await rows.GroupBy(s => new { s.MailService, s.Outcome, s.MailStatus }).Select(g => new { g.Key.MailService, g.Key.Outcome, g.Key.MailStatus, Count = g.Count() }).ToListAsync(ct);
        var items = await Rows(rows.OrderByDescending(s => s.At).ThenByDescending(s => s.Id).Skip((page - 1) * size).Take(size), ct);
        return new MailHistoryPage(counts.Sum(c => c.Count), page, size, items,
            counts.GroupBy(c => MailServices.Name(c.MailService)).Select(g => new SourceCount(g.Key, g.Sum(c => c.Count))).OrderByDescending(c => c.Count).ThenBy(c => c.Name).ToList(),
            counts.GroupBy(c => StatusOf(c.Outcome, c.MailStatus)).Select(g => new SourceCount(g.Key, g.Sum(c => c.Count))).OrderByDescending(c => c.Count).ThenBy(c => c.Name).ToList());
    }

    [HttpGet("history/export")]
    public async Task<IActionResult> ExportHistory([FromQuery] MailHistoryQuery q, CancellationToken ct)
    {
        var items = await Rows(Filter(q).OrderByDescending(s => s.At).ThenByDescending(s => s.Id).Take(ExportLimit), ct);
        var sb = new StringBuilder();
        sb.AppendLine("Submitted (UTC),Investment Group,Restaurant,Guest,Offer,Mailing Platform,Status,USPS Tracking,Tracking Place,Tracking Day,Test Order,Sent Again,In The Mail (UTC),Status Checked (UTC),Sent By,Reference,Mailed To,Billed,Problem");
        foreach (var r in items)
            sb.AppendLine(string.Join(',', r.At.ToString("yyyy-MM-dd HH:mm:ss"), Csv(r.Group), Csv(r.Restaurant), Csv(r.Guest), Csv(r.Offer), r.Platform, StatusWords(r.Status), Csv(r.Track?.Status), Csv(r.Track?.Place), r.Track?.On?.ToString("yyyy-MM-dd") ?? "", r.Test ? "Yes" : "", r.Resend ? "Yes" : "",
                r.InMailAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "", r.StatusCheckedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "", Csv(r.SentBy), Csv(r.Reference), Csv(r.Address),
                (r.BilledCents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), Csv(r.Error)));
        // What was looked for and how much came out, never the guests themselves.
        await audit.LogAsync(await users.GetAsync(), "MailingHistoryExported", details: new { q.From, q.To, q.GroupId, q.RestaurantId, q.Service, q.Status, q.Kind, searched = !string.IsNullOrWhiteSpace(q.Search), rows = items.Count },
            restaurantId: q.RestaurantId);
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"mailing-history-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    /// <summary>Asks the mail houses where the cards they have not finished with are, now, instead of waiting for the half-hourly round.</summary>
    [HttpPost("history/refresh")]
    public async Task<object> RefreshHistory([FromServices] MailStatusRefresher refresher, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var changed = await refresher.RefreshAsync(null, 500, ct);
        await audit.LogAsync(me, "MailingStatusesChecked", details: new { changed });
        return new { changed };
    }

    private IQueryable<CardSend> Filter(MailHistoryQuery q)
    {
        // Removed comments are still part of what was mailed, so the usual "not removed" rule is set aside here.
        var rows = db.CardSends.AsNoTracking().IgnoreQueryFilters().Where(s => s.Method == SendMethods.Mail);
        if (q.From is { } from) { var start = from.ToDateTime(TimeOnly.MinValue); rows = rows.Where(s => s.At >= start); }
        if (q.To is { } to) { var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue); rows = rows.Where(s => s.At < end); }
        if (q.GroupId is { } gid) rows = rows.Where(s => s.Comment.Restaurant.GroupId == gid);
        if (q.RestaurantId is { } rid) rows = rows.Where(s => s.Comment.RestaurantId == rid);
        if (MailServices.IsKnown(q.Service))
            // Attempts from before there was a choice name no company: they were PostGrid's.
            rows = q.Service == MailServices.PostGrid ? rows.Where(s => s.MailService == null || s.MailService == MailServices.PostGrid) : rows.Where(s => s.MailService == q.Service);
        if (q.Kind is "real") rows = rows.Where(s => !s.Test);
        else if (q.Kind is "test") rows = rows.Where(s => s.Test);
        rows = q.Status switch
        {
            null or "" => rows,
            Refused => rows.Where(s => s.Outcome == SendOutcomes.Refused),
            MailStatuses.Cancelled => rows.Where(s => s.Outcome == SendOutcomes.Cancelled || (s.Outcome == SendOutcomes.Sent && s.MailStatus == MailStatuses.Cancelled)),
            MailStatuses.Ready => rows.Where(s => s.Outcome == SendOutcomes.Sent && (s.MailStatus == null || s.MailStatus == MailStatuses.Ready)),
            var status => rows.Where(s => s.Outcome == SendOutcomes.Sent && s.MailStatus == status)
        };
        rows = q.Tracking switch
        {
            "any" => rows.Where(s => s.TrackStatus != null),
            "none" => rows.Where(s => s.TrackStatus == null && s.Outcome == SendOutcomes.Sent && !s.Test && (s.MailStatus == "processed_for_delivery" || s.MailStatus == "completed")),
            "trouble" => rows.Where(MailTracking.SendInTrouble),
            _ => rows
        };
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var like = "%" + q.Search.Trim().Replace("%", "").Replace("_", "") + "%";
            rows = rows.Where(s => EF.Functions.Like(s.Comment.GuestFirstName + " " + s.Comment.GuestLastName, like) || EF.Functions.Like(s.Comment.CouponOffer ?? "", like));
        }
        return rows;
    }

    private const string Refused = "refused";

    /// <summary>Where an attempt stands: refused or called off by what came of it, otherwise the mail house's latest status.</summary>
    private static string StatusOf(string outcome, string? mailStatus) =>
        outcome == SendOutcomes.Refused ? Refused : outcome == SendOutcomes.Cancelled ? MailStatuses.Cancelled : string.IsNullOrEmpty(mailStatus) ? MailStatuses.Ready : mailStatus;

    private static string StatusWords(string status) => status switch
    {
        MailStatuses.Ready => "Waiting to print", "printing" => "Printing", "processed_for_delivery" => "Handed to USPS", "completed" => "Mailed", MailStatuses.Delivered => "Delivered",
        MailStatuses.Cancelled => "Cancelled", MailStatuses.Problem => "Held up", Refused => "Refused", _ => status
    };

    private static async Task<List<MailHistoryRow>> Rows(IQueryable<CardSend> rows, CancellationToken ct)
    {
        var found = await rows.Select(s => new
        {
            s.Id, s.CommentId, s.Number, s.At, s.Comment.Restaurant.GroupId, Group = s.Comment.Restaurant.Group.Name, s.Comment.RestaurantId, Restaurant = s.Comment.Restaurant.Name,
            s.Comment.GuestFirstName, s.Comment.GuestLastName, s.Comment.CouponOffer, s.Comment.IsDeleted, s.Comment.ArchiveId, s.ByName, s.MailService, s.Outcome, s.MailStatus, s.Test, s.Resend, s.InMailAt, s.StatusCheckedAt, s.MailId, s.TrackStatus, s.TrackPlace, s.TrackOn,
            s.StreetAddress, s.City, s.State, s.Zip, s.Error, s.CostCents, s.FeeCents
        }).ToListAsync(ct);
        static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
        return found.Select(s =>
        {
            var house = MailServices.For(s.MailService);
            var cityLine = string.Join(" ", new[] { string.IsNullOrWhiteSpace(s.City) ? null : s.City + ",", s.State, s.Zip }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var address = string.Join(", ", new[] { s.StreetAddress, cityLine }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return new MailHistoryRow(s.Id, s.CommentId, s.Number, Utc(s.At), s.GroupId, s.Group, s.RestaurantId, s.Restaurant, $"{s.GuestFirstName} {s.GuestLastName}".Trim(), s.IsDeleted,
                s.ByName, house.Key, house.Name, StatusOf(s.Outcome, s.MailStatus), s.Test, s.Resend, s.InMailAt is { } m ? Utc(m) : null, s.StatusCheckedAt is { } c ? Utc(c) : null, s.MailId,
                address.Length > 0 ? address : null, s.Error, s.CostCents + s.FeeCents) { Offer = string.IsNullOrWhiteSpace(s.CouponOffer) ? null : s.CouponOffer.Trim(), Track = MailTrackDto.From(s.TrackStatus, s.TrackPlace, s.TrackOn), Archived = s.ArchiveId != 0 };
        }).ToList();
    }

    /// <summary>Quotes a CSV field and stops spreadsheet apps treating what a person typed as a formula.</summary>
    private static string Csv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if ("=+-@".Contains(s[0])) s = "'" + s;
        return s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private async Task<MailingSetupDto> Dto(CancellationToken ct)
    {
        static MailServiceAccountDto Account(MailAccount? m, bool test) => m is null
            ? new MailServiceAccountDto(false, "None", null, test, null, null, null)
            : new MailServiceAccountDto(true, m.Source, m.Ending.Length == 4 ? m.Ending : null, m.Test, m.SavedAt, m.SavedBy, m.PayWith);
        var cards = await db.Comments.AsNoTracking().Where(c => c.MailId != null && c.MailStatus != MailStatuses.Cancelled)
            .GroupBy(c => new { c.MailProvider, c.MailTest, c.MailStatus }).Select(g => new { g.Key.MailProvider, g.Key.MailTest, g.Key.MailStatus, Count = g.Count() }).ToListAsync(ct);
        var services = MailServices.All.Select(MailServices.For).Select(h =>
        {
            var mine = cards.Where(c => MailServices.For(c.MailProvider).Key == h.Key).ToList();
            return new MailServiceDto(h.Key, h.Name, h.About, h.CardSize, h.KeyLogin, h.NarrowBack, Account(site.For(h.Key, false), true), Account(site.For(h.Key, true), false),
                mine.Where(c => !c.MailTest).Sum(c => c.Count), mine.Where(c => !MailStatusRefresher.IsFinal(c.MailStatus)).Sum(c => c.Count));
        }).ToList();
        return new MailingSetupDto(site.Service, services, Click2MailMailer.PayWithChoices, await MailingChecks.CustomBacksInTheWayAsync(db, site.Service, ct), site.Billing.CostCents,
            cards.Where(c => c.MailStatus == MailStatuses.Problem).Sum(c => c.Count));
    }
}

/// <summary>Things about the chosen mail house that a System Administrator should look at.</summary>
public static class MailingChecks
{
    /// <summary>
    /// The investment groups (and restaurants) whose own card back, laid out in the designer, has something in the
    /// chosen service's address area: that part would be covered by the address. The standard backs always fit.
    /// Words are measured roughly, a line at a time, which is enough to say "look at this one".
    /// </summary>
    public static async Task<List<string>> CustomBacksInTheWayAsync(AppDbContext db, string service, CancellationToken ct = default)
    {
        var areas = MailServices.For(service).AddressAreas;
        var designs = await db.CardDesigns.AsNoTracking().Where(d => d.BackStyle == CardBacks.Custom && d.BackLayoutJson != null)
            .Select(d => new { d.GroupId, d.RestaurantId, d.BackLayoutJson }).ToListAsync(ct);
        var groups = await db.Groups.AsNoTracking().Where(g => g.IsActive).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var restaurants = await db.Restaurants.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var found = new List<string>();
        foreach (var d in designs.Where(d => groups.ContainsKey(d.GroupId)))
        {
            if (CardElements.Parse(d.BackLayoutJson) is not { Count: > 0 } layout || !layout.Any(e => InTheWay(e, areas))) continue;
            found.Add(d.RestaurantId is int rid && restaurants.TryGetValue(rid, out var name) ? $"{groups[d.GroupId]} ({name})" : groups[d.GroupId]);
        }
        return found.Distinct().OrderBy(n => n).ToList();
    }

    public static bool InTheWay(CardElement e, CardArea[] areas)
    {
        var lines = Math.Max(1, (e.Text ?? "").Count(ch => ch == '\n') + 1);
        var h = e.Type switch
        {
            CardElements.Image or CardElements.Box => Math.Max(e.H, .05),
            CardElements.Qr => e.W,
            CardElements.Line => e.Thickness / 72,
            _ => lines * e.Size * e.LineHeight / 72
        };
        return areas.Any(a => a.Touches(e.X + .005, e.Y + .005, e.W - .01, h - .01));
    }
}
