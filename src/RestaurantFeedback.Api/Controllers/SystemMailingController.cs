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
