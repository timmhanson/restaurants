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
/// The System Administrator's own area: an overview of the whole site, security, system status, and directories of
/// every restaurant and person across investment groups. Nothing here is restaurant-level work (entering cards,
/// replying to guests); for that a System Administrator views a group as its administrator.
/// </summary>
[ApiController]
[Route("api/system")]
[Authorize(Roles = "SuperAdmin")]
public class SystemAdminController(AppDbContext db, AppInfo app, IWebHostEnvironment env, IGroupSettingsStore settingsStore, IEmailSender mail,
    InteractionLogOptions logOptions, AuditService audit, CurrentUserProvider users, IPostageProvider postage, CardFollowUps followUps,
    IAddressVerifier addressVerifier, IAddressSuggester addressSuggester, GeocodioAccountStore geocodioAccount, AddressServiceChoice addressChoice, DatabaseHealth databaseHealth, UspsAccountStore uspsAccount, PostGridAddressAccountStore postGridAccount, SiteMailing siteMailing, IPostGridMailer mailer,
    MailLedger ledger, PaymentAccountStore payAccount, IPaymentProvider payments, PaymentOptions paymentOptions, DatabaseBackups backups) : ControllerBase
{
    private const string SignIn = "Login";
    private const string SignInFailed = "LoginFailed";

    // ---- Overview -------------------------------------------------------------------------------------------

    [HttpGet("overview")]
    public async Task<SystemOverview> Overview()
    {
        var now = DateTime.UtcNow;
        var today = now.Date;
        var todayDate = DateOnly.FromDateTime(now);
        var weekAgo = now.AddDays(-7);
        var dayAgo = now.AddHours(-24);

        var groups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync();
        var restaurants = await db.Restaurants.AsNoTracking().ToListAsync();
        var people = await db.Users.AsNoTracking().Select(u => new { u.Id, u.Username, u.DisplayName, u.Role, u.GroupId, u.IsActive, u.MustChangePassword, u.LastLoginAt, u.CreatedAt }).ToListAsync();
        var assigned = (await db.UserRestaurants.AsNoTracking().Where(ur => ur.User.IsActive).Select(ur => ur.RestaurantId).Distinct().ToListAsync()).ToHashSet();
        var accounts = people.ToDictionary(p => p.Id);
        var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);

        // The last week's interactions per person and day (System Administrators' own visits don't count as use).
        var acts = await db.InteractionLogs.AsNoTracking().Where(l => l.At >= weekAgo && l.UserId != null && l.Role != UserRole.SuperAdmin)
            .GroupBy(l => new { l.UserId, l.GroupId, Day = l.At.Date })
            .Select(g => new { g.Key.UserId, g.Key.GroupId, g.Key.Day, Last = g.Max(l => l.At) }).ToListAsync();
        acts = acts.Where(a => accounts.ContainsKey(a.UserId!.Value)).ToList();

        var signIns = await db.InteractionLogs.AsNoTracking().Where(l => l.At >= weekAgo && (l.Action == SignIn || l.Action == SignInFailed))
            .OrderByDescending(l => l.At).Take(500).ToListAsync();
        var errors24h = await db.InteractionLogs.CountAsync(l => l.At >= dayAgo && l.Status >= 500);
        var stale24h = await db.InteractionLogs.CountAsync(l => l.At >= dayAgo && l.Status == 426);

        var cards = await db.Comments.AsNoTracking().Where(c => !c.Responded || c.CreatedAt >= weekAgo)
            .Select(c => new { c.Restaurant.GroupId, c.Responded, c.VisitDate, c.CreatedAt }).ToListAsync();
        bool OverAWeek(DateOnly visit) => todayDate.DayNumber - visit.DayNumber > 7;

        var attention = new List<AttentionItem>();
        // Money the site has paid the mail house for and is still owed, and groups about to hit their monthly limit.
        var billingRows = await db.GroupBilling.AsNoTracking().ToListAsync();
        var openBills = await db.MailInvoices.AsNoTracking().Where(i => i.Status == InvoiceStatuses.Open).ToListAsync();
        var overdue = openBills.Where(i => i.DueOn < todayDate).ToList();
        if (overdue.Count > 0)
            attention.Add(new("high", $"{overdue.Count} mailing bill{(overdue.Count == 1 ? " is" : "s are")} overdue ({BillingService.Dollars(overdue.Sum(BillingService.Due))})",
                "The site has already paid the mail house for these cards. Billing shows who owes what; mark each as paid when the money arrives.", "/system-billing?status=overdue"));
        var undelivered = openBills.Count(i => i.DeliveryError != null);
        if (undelivered > 0)
            attention.Add(new("medium", $"{undelivered} mailing bill{(undelivered == 1 ? " was" : "s were")} not sent", "Billing shows why for each one, with Send again.", "/system-billing"));
        // The database is copied every hour; say so when the last copy failed or is more than six hours old.
        if (await backups.StateAsync() is { } lastBackup)
        {
            if (!lastBackup.Ok)
                attention.Add(new("high", "The last backup of the database did not finish", lastBackup.Problem ?? "System Status shows what happened, with Back up now.", "/system"));
            else if (DateTime.UtcNow - lastBackup.At > TimeSpan.FromHours(6))
                attention.Add(new("high", $"The database has not been backed up since {lastBackup.At:MMM d, HH:mm} UTC", "A copy is made every hour. System Status shows the copies, with Back up now.", "/system"));
        }
        var since = DateTime.UtcNow.AddDays(-30);
        var moneyBack = await db.StripeEvents.AsNoTracking().CountAsync(e => e.ReceivedAt >= since && (e.Type == "charge.refunded" || e.Type == "charge.dispute.created"));
        if (moneyBack > 0)
            attention.Add(new("high", $"Stripe reported {moneyBack} refund{(moneyBack == 1 ? "" : "s")} or dispute{(moneyBack == 1 ? "" : "s")} in the last 30 days",
                "Money that came in has gone back out, or may. Billing lists each one under Payment notifications, with the bill it belongs to.", "/system-billing"));
        var failedPayments = openBills.Count(i => i.PaymentError != null);
        if (failedPayments > 0)
            attention.Add(new("medium", $"{failedPayments} mailing bill payment{(failedPayments == 1 ? "" : "s")} did not go through", "The group has been shown why on its Billing page. Billing lists them.", "/system-billing"));
        var monthFrom = MailLedger.MonthStart(now);
        // What counts against each group's limit: cards mailed for it this month (and since its billing was archived, if it was).
        var usedThisMonth = (await ledger.ChargesAsync()).Where(c => !c.Printed && c.At >= monthFrom).GroupBy(c => c.GroupId).ToDictionary(g => g.Key, g => g.Sum(c => c.Cents));
        foreach (var g in groups.Where(g => g.IsActive && usedThisMonth.ContainsKey(g.Id)))
        {
            var limit = billingRows.FirstOrDefault(b => b.GroupId == g.Id)?.MonthlyLimitCents ?? siteMailing.Billing.MonthlyLimitCents;
            if (limit > 0 && usedThisMonth[g.Id] * 10 >= limit * 9)
                attention.Add(new("info", $"{g.Name} has used {BillingService.Dollars(usedThisMonth[g.Id])} of its {BillingService.Dollars(limit)} mailing limit this month",
                    "Once it reaches the limit it cannot mail more cards until next month, unless you raise the limit on Billing.", "/system-billing"));
        }
        if (databaseHealth.Problem is { } damage)
            attention.Add(new("high", "The database reports damage", $"The check at the last start found: {damage}. Restore the latest backup or have the database repaired before more is written to it.", "/system"));
        if (errors24h > 0)
            attention.Add(new("high", $"{errors24h} server error{(errors24h == 1 ? "" : "s")} in the last 24 hours", "Something failed for someone. System status lists what and when.", "/system"));
        var failed24h = signIns.Where(s => s.Action == SignInFailed && s.At >= dayAgo).ToList();
        foreach (var burst in failed24h.GroupBy(s => (s.UserName ?? "").ToLowerInvariant()).Where(g => g.Count() >= 5))
            attention.Add(new("high", $"{burst.Count()} failed sign-ins for \"{burst.Key}\" in 24 hours", "Could be a forgotten password or someone guessing. Security shows where they came from.", "/security"));
        foreach (var g in groups.Where(g => g.IsActive))
        {
            if (!people.Any(u => u.GroupId == g.Id && u.Role == UserRole.GroupAdmin && u.IsActive))
                attention.Add(new("high", $"{g.Name} has no Investment Group Administrator", "Nobody can manage this group's people, restaurants and settings.", "/groups"));
            if (!restaurants.Any(r => r.GroupId == g.Id && r.IsActive))
                attention.Add(new("medium", $"{g.Name} has no restaurants", "Add its restaurants so cards can be entered.", "/groups"));
            // A group that has not finished getting started (see OnboardingController).
            var setUp = Onboarding.Status(await db.GroupOnboardings.AsNoTracking().FirstOrDefaultAsync(o => o.GroupId == g.Id));
            if (setUp != Onboarding.Done)
                attention.Add(new("info", $"{g.Name} has not finished setting up",
                    setUp == Onboarding.New ? "Its administrator has not opened the welcome page yet. Edit the group to leave them a welcome note."
                        : "Its administrator has started and not finished. Edit the group to see which steps they have confirmed.", "/groups"));
            var waiting = cards.Count(c => c.GroupId == g.Id && !c.Responded && OverAWeek(c.VisitDate));
            if (waiting > 0)
                attention.Add(new("medium", $"{waiting} card{(waiting == 1 ? " has" : "s have")} waited over a week at {g.Name}", "Guests who have not had a reply yet.", $"/reports?groupIds={g.Id}"));
            var dueFollowUps = (await followUps.DueAsync(g.Id, restaurants.Where(r => r.GroupId == g.Id).Select(r => r.Id))).Count;
            if (dueFollowUps > 0)
                attention.Add(new("info", $"{dueFollowUps} guest{(dueFollowUps == 1 ? " is" : "s are")} due a follow-up at {g.Name}", "Their coupon cards were sent and nobody has checked they arrived. The group's managers and owners see a reminder.", $"/reports?groupIds={g.Id}"));
        }
        var contactWaiting = await db.ContactRequests.CountAsync(c => c.Status == SelfSignUp.New);
        if (contactWaiting > 0)
            attention.Add(new("medium", $"{contactWaiting} contact request{(contactWaiting == 1 ? " is" : "s are")} waiting", "Sent from the public Contact Us page. Mark each one handled once you have answered it.", "/requests"));
        var signedUpSince = now.AddDays(-14);
        var signedUp = await db.SignUps.Where(s => s.CompletedAt >= signedUpSince).OrderByDescending(s => s.CompletedAt).Select(s => s.GroupName).ToListAsync();
        if (signedUp.Count > 0)
            attention.Add(new("info", $"{signedUp.Count} group{(signedUp.Count == 1 ? "" : "s")} signed up by {(signedUp.Count == 1 ? "itself" : "themselves")} in the last 14 days",
                $"{string.Join(", ", signedUp.Take(5))}{(signedUp.Count > 5 ? " and more" : "")}. Each started with what New Group Defaults says. Edit a group to change what it may do or its free uses.", "/groups"));
        var never = people.Count(u => u.IsActive && u.LastLoginAt == null && u.CreatedAt < now.AddDays(-2));
        if (never > 0)
            attention.Add(new("medium", $"{never} {(never == 1 ? "person has" : "people have")} never signed in", "Their accounts were created more than two days ago.", "/people?status=never"));
        if (!addressVerifier.Configured)
            attention.Add(new("info", "Guest addresses are not being checked", "Enter a Geocodio key, the site's USPS account or a PostGrid address verification key on Connected Systems to switch address checking on.", "/connected-systems"));
        // Said here and nowhere inside a group: which company does this is the site's business.
        if (!addressSuggester.Configured && (siteMailing.Live is not null || siteMailing.Test is not null))
            attention.Add(new("info", "Addresses are not offered as they are typed",
                "Restaurants that have cards mailed get addresses to pick from on Enter Card once PostGrid's Address Verification key is entered: Connected Systems, under PostGrid, \u201cChecking guest addresses\u201d. It is a different key from the Print & Mail keys.",
                "/connected-systems"));
        // The mail house in use: cards it cannot go on with, and card backs that reach into where it prints the address.
        var house = siteMailing.ServiceInfo;
        var heldUp = await db.Comments.AsNoTracking().Where(c => c.MailId != null && c.MailStatus == MailStatuses.Problem)
            .Select(c => new { c.MailProvider, Restaurant = c.Restaurant.Name }).ToListAsync();
        foreach (var held in heldUp.GroupBy(c => MailServices.Name(c.MailProvider)))
            attention.Add(new("high", $"{held.Count()} card{(held.Count() == 1 ? " is" : "s are")} held up at {held.Key}",
                $"{held.Key} has {(held.Count() == 1 ? "it" : "them")} and cannot go on (the artwork failed, or the order is on hold): {string.Join(", ", held.Select(c => c.Restaurant).Distinct().Take(5))}. "
                + $"Look in {held.Key}\u2019s own dashboard for the reason; the restaurant can send the card again from Sent Postcards.", "/connected-systems"));
        // Cards the post office sent back or sent on somewhere else in the last two months: the guest did not get them where they were addressed.
        var twoMonths = DateTime.UtcNow.AddDays(-60);
        var cameBack = await db.CardSends.AsNoTracking().Where(s => s.Method == SendMethods.Mail && s.Outcome == SendOutcomes.Sent && !s.Test && s.At >= twoMonths)
            .Where(MailTracking.SendInTrouble).Select(s => s.Comment.Restaurant.Name).ToListAsync();
        if (cameBack.Count > 0)
            attention.Add(new("medium", $"The post office returned or re-routed {cameBack.Count} mailed card{(cameBack.Count == 1 ? "" : "s")}",
                $"In the last 60 days, at {string.Join(", ", cameBack.Distinct().Take(5))}. Mailing History lists {(cameBack.Count == 1 ? "it" : "them")} with what the post office said; the restaurant sees it on the card too, and can correct the address and send it again.",
                "/mailing-history?tracking=trouble"));
        var inTheWay = await MailingChecks.CustomBacksInTheWayAsync(db, house.Key);
        if (inTheWay.Count > 0)
            attention.Add(new("medium", $"{inTheWay.Count} card design{(inTheWay.Count == 1 ? " has" : "s have")} something where {house.Name} prints the address",
                $"{string.Join(", ", inTheWay.Take(6))}{(inTheWay.Count > 6 ? " and more" : "")}: the back was laid out in the card designer, and part of it is in {house.Name}\u2019s address area, "
                + "where it will be covered. Each group can move it in Card design, where the area is shown, or go back to the classic card.", "/connected-systems"));
        if (mail is LoggingEmailSender)
            attention.Add(new("medium", "Email is not set up", "Password codes cannot be emailed, so nobody can change their own password.", "/system"));
        foreach (var r in restaurants.Where(r => r.IsActive && !assigned.Contains(r.Id) && groups.Any(g => g.Id == r.GroupId && g.IsActive)))
            attention.Add(new("info", $"{r.Name} has no owner, manager or team login yet", $"Only the administrators of {groupNames.GetValueOrDefault(r.GroupId)} can enter cards there.", "/all-restaurants"));
        var pending = people.Count(u => u.IsActive && u.MustChangePassword);
        if (pending > 0)
            attention.Add(new("info", $"{pending} {(pending == 1 ? "person still has" : "people still have")} a temporary password", "They will be asked to choose a new one when they next sign in.", "/people?status=temporary"));
        if (stale24h > 0)
            attention.Add(new("info", $"{stale24h} request{(stale24h == 1 ? "" : "s")} from out-of-date copies of the site", "Those browsers were told to reload. Nothing to do unless it keeps happening.", "/security"));
        if (people.Count(u => u.Role == UserRole.SuperAdmin && u.IsActive) == 1)
            attention.Add(new("info", "You are the only System Administrator", "Add a second one so the site can still be run if you lose access.", "/people?role=SuperAdmin"));

        var snapshots = groups.Select(g => new GroupSnapshot(g.Id, g.Name, g.IsActive, restaurants.Count(r => r.GroupId == g.Id),
            people.Count(u => u.GroupId == g.Id && u.IsActive), people.Count(u => u.GroupId == g.Id && u.IsActive && u.Role == UserRole.GroupAdmin),
            acts.Where(a => a.GroupId == g.Id).Select(a => a.UserId).Distinct().Count(),
            cards.Count(c => c.GroupId == g.Id && c.CreatedAt >= weekAgo), cards.Count(c => c.GroupId == g.Id && !c.Responded),
            cards.Count(c => c.GroupId == g.Id && !c.Responded && OverAWeek(c.VisitDate)),
            acts.Where(a => a.GroupId == g.Id).Select(a => (DateTime?)Utc(a.Last)).Max())).ToList();

        attention = await Attention.MarkAsync(db, (await users.GetAsync()).Id, attention);
        return new SystemOverview(now, groups.Count, groups.Count(g => g.IsActive), restaurants.Count(r => r.IsActive),
            people.Count(u => u.IsActive && u.Role != UserRole.SuperAdmin), people.Count(u => u.IsActive && u.Role == UserRole.SuperAdmin),
            acts.Where(a => a.Day == today).Select(a => a.UserId).Distinct().Count(), acts.Select(a => a.UserId).Distinct().Count(),
            signIns.Count(s => s.Action == SignIn && s.At >= today), failed24h.Count,
            cards.Count(c => c.CreatedAt >= today), cards.Count(c => c.CreatedAt >= weekAgo), cards.Count(c => !c.Responded),
            cards.Count(c => !c.Responded && OverAWeek(c.VisitDate)), errors24h,
            attention, snapshots, signIns.Take(12).Select(s => ToSignIn(s, accounts.GetValueOrDefault(s.UserId ?? 0)?.DisplayName, groupNames)).ToList());
    }

    /// <summary>
    /// Dismisses a "Needs your attention" item for this System Administrator. It comes back by itself if it changes
    /// (a different count, a different detail) or goes away and returns.
    /// </summary>
    [HttpPost("attention/dismiss")]
    public async Task<IActionResult> DismissAttention(AttentionDismissRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var row = await db.AttentionDismissals.FirstOrDefaultAsync(d => d.UserId == me.Id && d.Key == req.Key, ct);
        if (row is null) db.AttentionDismissals.Add(row = new AttentionDismissal { UserId = me.Id, Key = req.Key });
        (row.Fingerprint, row.Title, row.DismissedAt) = (req.Fingerprint, (req.Title ?? "").Trim(), DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "AttentionDismissed", details: new { row.Title });
        return NoContent();
    }

    /// <summary>Brings a dismissed item back onto the list.</summary>
    [HttpPost("attention/restore")]
    public async Task<IActionResult> RestoreAttention(AttentionRestoreRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var row = await db.AttentionDismissals.FirstOrDefaultAsync(d => d.UserId == me.Id && d.Key == req.Key, ct);
        if (row is null) return NoContent();
        db.AttentionDismissals.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "AttentionRestored", details: new { row.Title });
        return NoContent();
    }

    // ---- Security -------------------------------------------------------------------------------------------

    [HttpGet("security")]
    public async Task<SystemSecurity> Security([FromQuery] int days = 7)
    {
        days = Math.Clamp(days, 1, 365);
        var since = DateTime.UtcNow.AddDays(-days);
        var groupNames = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name);
        var people = await db.Users.AsNoTracking().Include(u => u.Group).Include(u => u.UserRestaurants).ToListAsync();
        var byId = people.ToDictionary(u => u.Id);
        var usernames = people.Select(u => u.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rows = await db.InteractionLogs.AsNoTracking()
            .Where(l => l.At >= since && (l.Action == SignIn || l.Action == SignInFailed || l.Status == 403 || l.Status == 426))
            .OrderByDescending(l => l.At).Take(5000).ToListAsync();
        var signIns = rows.Where(r => r.Action is SignIn or SignInFailed).ToList();
        var refused = rows.Where(r => r.Status == 403).ToList();

        var failed = signIns.Where(s => s.Action == SignInFailed).GroupBy(s => (s.UserName ?? "(blank)").ToLowerInvariant())
            .Select(g => new FailedSignInRow(g.Key, usernames.Contains(g.Key), g.Count(), Utc(g.Max(s => s.At)),
                g.Select(s => s.IpAddress).Where(ip => ip != null).Distinct().Take(5).ToArray()!))
            .OrderByDescending(f => f.Attempts).ThenByDescending(f => f.Last).Take(50).ToList();

        var refusedBy = refused.GroupBy(r => r.UserId).Select(g =>
        {
            var u = g.Key is int id ? byId.GetValueOrDefault(id) : null;
            return new RefusedRow(u?.Username ?? g.First().UserName, u?.DisplayName, u is null ? null : RoleTitles.Of(u.Role), u?.Group?.Name, g.Count(),
                Utc(g.Max(r => r.At)), g.OrderByDescending(r => r.At).Select(r => $"{r.Method} {r.Path.Split('?')[0]}").Distinct().Take(5).ToArray());
        }).OrderByDescending(r => r.Count).Take(50).ToList();

        var now = DateTime.UtcNow;
        var flags = new List<AccountFlag>();
        foreach (var u in people.OrderBy(u => u.DisplayName))
        {
            AccountFlag Flag(string issue, DateTime? since) => new(u.Id, u.DisplayName, u.Username, RoleTitles.Of(u.Role), u.GroupId, u.Group?.Name, issue, since);
            if (!u.IsActive) flags.Add(Flag("Suspended", null));
            else if (u.Group is { IsActive: false }) flags.Add(Flag("Their investment group is inactive, so they cannot sign in", null));
            else if (u.LastLoginAt is null) flags.Add(Flag("Has never signed in", Utc(u.CreatedAt)));
            else if (u.LastLoginAt < now.AddDays(-60)) flags.Add(Flag("Has not signed in for over 60 days", Utc(u.LastLoginAt.Value)));
            if (u.IsActive && u.MustChangePassword) flags.Add(Flag("Still has a temporary password", null));
            if (u.IsActive && u.Role != UserRole.TeamMember && string.IsNullOrWhiteSpace(u.Email)) flags.Add(Flag("No email on file, so they cannot change their own password", null));
        }

        return new SystemSecurity(days, signIns.Count(s => s.Action == SignIn), signIns.Count(s => s.Action == SignInFailed), refused.Count,
            rows.Count(r => r.Status == 426), failed, refusedBy, flags,
            people.Where(u => u.Role == UserRole.SuperAdmin).OrderBy(u => u.DisplayName).Select(UserDto.From).ToList(),
            signIns.Take(50).Select(s => ToSignIn(s, byId.GetValueOrDefault(s.UserId ?? 0)?.DisplayName, groupNames)).ToList());
    }

    // ---- System status --------------------------------------------------------------------------------------

    [HttpGet("status")]
    public async Task<SystemStatus> Status()
    {
        var me = await users.GetAsync();
        var myEmail = await db.Users.Where(u => u.Id == me.Id).Select(u => u.Email).FirstOrDefaultAsync();
        var dayAgo = DateTime.UtcNow.AddHours(-24);
        var groupNames = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name);
        var calls = await db.InteractionLogs.AsNoTracking().Where(l => l.At >= dayAgo && l.Kind == InteractionKinds.Api)
            .Select(l => new { l.Method, l.Path, l.Status, l.DurationMs }).ToListAsync();
        var times = calls.Where(c => c.DurationMs != null).Select(c => c.DurationMs!.Value).OrderBy(d => d).ToList();
        var slowest = calls.Where(c => c.DurationMs != null).GroupBy(c => $"{c.Method} {Endpoint(c.Path)}")
            .Select(g => new EndpointStat(g.Key, g.Count(), (int)g.Average(c => c.DurationMs!.Value), g.Max(c => c.DurationMs!.Value), g.Count(c => c.Status >= 500)))
            .OrderByDescending(e => e.AvgMs).Take(8).ToList();
        var recentErrors = (await db.InteractionLogs.AsNoTracking().Where(l => l.Status >= 500).OrderByDescending(l => l.At).Take(20).ToListAsync())
            .Select(l => new ErrorRow(Utc(l.At), l.UserName, l.GroupId is int g ? groupNames.GetValueOrDefault(g) : null, l.Method ?? "", l.Path, l.Status ?? 500, l.Detail)).ToList();
        var database = app.Database();
        var oldest = await db.InteractionLogs.OrderBy(l => l.At).Select(l => (DateTime?)l.At).FirstOrDefaultAsync();

        return new SystemStatus(app.Version, env.EnvironmentName, app.StartedAt, DateTime.UtcNow,
            database is null ? db.Database.ProviderName ?? "database" : $"SQLite ({database.Value.File})", database?.Bytes ?? 0,
            (await db.Database.GetAppliedMigrationsAsync()).LastOrDefault(),
            [
                new("Investment groups", await db.Groups.CountAsync()),
                new("Restaurants", await db.Restaurants.CountAsync()),
                new("People", await db.Users.CountAsync()),
                new("Guest cards", await db.Comments.CountAsync()),
                new("Follow-up entries", await db.CommentActivities.CountAsync()),
                new("Audit log entries", await db.AuditLogs.CountAsync()),
                new("Interaction log entries", await db.InteractionLogs.CountAsync())
            ],
            settingsStore.Description, mail.Description, mail is not LoggingEmailSender, myEmail, logOptions.RetentionDays, oldest is null ? null : Utc(oldest.Value),
            calls.Count, calls.Count(c => c.Status >= 500), calls.Count(c => c.Status is 401 or 403),
            times.Count == 0 ? 0 : (int)times.Average(), times.Count == 0 ? 0 : times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))],
            slowest, recentErrors)
        {
            AddressChecking = addressVerifier.Description,
            AddressCheckingConfigured = addressVerifier.Configured,
            AddressesConfirmed = await db.Comments.CountAsync(c => c.AddressStatus == AddressStatuses.Verified || c.AddressStatus == AddressStatuses.Corrected),
            AddressesNotFound = await db.Comments.CountAsync(c => c.AddressStatus == AddressStatuses.NotFound),
            Postage = postage.Description,
            PostageConfigured = postage.Configured,
            PostageGroupAccounts = await db.Groups.CountAsync(g => g.PostageKeyEncrypted != null),
            PostageCardsBought = await db.Comments.CountAsync(c => c.PostageId != null && !c.PostageTest),
            PostageCentsSpent = await db.Comments.Where(c => c.PostageId != null && !c.PostageTest).SumAsync(c => c.PostageCents ?? 0),
            PostageTestLabels = await db.Comments.CountAsync(c => c.PostageId != null && c.PostageTest)
        };
    }

    /// <summary>Sends a test message to the System Administrator's own address to prove the email service works.</summary>
    [HttpPost("test-email")]
    public async Task<IActionResult> TestEmail(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var to = await db.Users.Where(u => u.Id == me.Id).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(to)) return BadRequest(new { message = "Your account has no email address on file. Add one on People first." });
        if (mail is LoggingEmailSender) return BadRequest(new { message = "No email service is set up, so nothing can be sent." });
        try
        {
            await mail.SendAsync(to, "Next One On Us test email", "<p>This is a test from Next One On Us. Email is working.</p>", "This is a test from Next One On Us. Email is working.", ct);
        }
        catch (Exception ex)
        {
            await audit.LogAsync(me, "TestEmailFailed", details: new { error = ex.Message });
            return StatusCode(502, new { message = $"The email service refused the message: {ex.Message}" });
        }
        await audit.LogAsync(me, "TestEmailSent", details: new { to = AcsEmailSender.Mask(to) });
        return Ok(new { message = $"Test email sent to {AcsEmailSender.Mask(to)}." });
    }

    // ---- The site's USPS account for address checking ----------------------------------------------------------

    [HttpGet("usps-account")]
    public UspsAccountDto UspsAccount() => UspsDto();

    /// <summary>
    /// Saves the USPS developer app's Consumer Key and Secret. They are encrypted before they are stored and are
    /// never shown again or written to any log; changing them means typing both again.
    /// </summary>
    [HttpPut("usps-account")]
    public async Task<ActionResult<UspsAccountDto>> SetUspsAccount(UspsAccountRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var key = (req.ConsumerKey ?? "").Trim();
        var secret = (req.ConsumerSecret ?? "").Trim();
        if (key.Length is < 8 or > 200 || secret.Length is < 8 or > 200 || key.Any(char.IsWhiteSpace) || secret.Any(char.IsWhiteSpace))
            return BadRequest(new { message = "Enter both the Consumer Key and the Consumer Secret exactly as USPS shows them for your app, with no spaces." });
        await uspsAccount.SaveAsync(key, secret, req.TestEnvironment, me.DisplayName, ct);
        await audit.LogAsync(me, "UspsAccountSet", details: new { KeyEnding = key[^4..], req.TestEnvironment });
        return UspsDto();
    }

    [HttpDelete("usps-account")]
    public async Task<ActionResult<UspsAccountDto>> RemoveUspsAccount(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = uspsAccount.Current;
        await uspsAccount.RemoveAsync(ct);
        if (before?.Source == "Saved in the site") await audit.LogAsync(me, "UspsAccountRemoved", details: new { KeyEnding = before.ClientId[^4..] });
        return UspsDto();
    }

    /// <summary>Signs in to USPS with the saved details and checks one known address, to prove it works.</summary>
    [HttpPost("usps-account/test")]
    public async Task<ServiceTestResult> TestUspsAccount(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var (ok, message) = addressVerifier is AddressCheckers both ? await both.Usps.TestAsync(ct) : await addressVerifier.TestAsync(ct);
        await audit.LogAsync(me, ok ? "UspsAccountTestPassed" : "UspsAccountTestFailed", details: new { message });
        return new ServiceTestResult(ok, message);
    }

    private UspsAccountDto UspsDto()
    {
        var a = uspsAccount.Current;
        // CanEnter is false only when the address service is a stand-in (local development) that takes no account.
        var real = addressVerifier is AddressCheckers;
        return a is null
            ? new UspsAccountDto(false, "None", null, false, null, null, real)
            : new UspsAccountDto(true, a.Source, a.ClientId.Length >= 4 ? a.ClientId[^4..] : null, a.BaseUrl.Contains("-tem."), a.SavedAt, a.SavedBy, real);
    }

    // ---- Which service checks guest addresses, and the site's Geocodio key ------------------------------------------

    [HttpGet("address-checking")]
    public AddressCheckingDto AddressChecking() => AddressCheckingNow();

    /// <summary>
    /// Chooses the service that checks guest addresses: Geocodio, USPS or PostGrid. Only one that is set up can be
    /// chosen, and it then does every check: the others are not asked.
    /// </summary>
    [HttpPut("address-checking")]
    public async Task<ActionResult<AddressCheckingDto>> SetAddressChecking(AddressCheckingRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var first = (req.First ?? "").Trim().ToLowerInvariant();
        if (!AddressServices.All.Contains(first)) return BadRequest(new { message = "Choose Geocodio, USPS or PostGrid." });
        if (!ServiceSetUp(first)) return BadRequest(new { message = $"{AddressServices.Name(first)} is not set up yet. Enter its key below first." });
        var before = addressChoice.First;
        await addressChoice.SetAsync(first, me.DisplayName, ct);
        if (before != first) await audit.LogAsync(me, "AddressCheckOrderChanged", details: new { First = AddressServices.Name(first), Was = AddressServices.Name(before) });
        return AddressCheckingNow();
    }

    [HttpGet("geocodio")]
    public GeocodioDto Geocodio() => GeocodioNow();

    /// <summary>
    /// Saves the Geocodio API key, encrypted; it is never shown again or written to any log. Which service checks
    /// addresses is chosen separately (address-checking).
    /// </summary>
    [HttpPut("geocodio")]
    public async Task<ActionResult<GeocodioDto>> SetGeocodio(GeocodioKeyRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var key = (req.ApiKey ?? "").Trim();
        if (key.Length is < 12 or > 200 || key.Any(char.IsWhiteSpace))
            return BadRequest(new { message = "Enter the API key exactly as Geocodio shows it (dash.geocod.io, API Keys), with no spaces." });
        await geocodioAccount.SaveAsync(key, me.DisplayName, ct);
        await audit.LogAsync(me, "GeocodioKeySet", details: new { KeyEnding = key[^4..] });
        return GeocodioNow();
    }

    [HttpDelete("geocodio")]
    public async Task<ActionResult<GeocodioDto>> RemoveGeocodio(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = geocodioAccount.Current;
        await geocodioAccount.RemoveAsync(ct);
        if (before?.Source == "Saved in the site") await audit.LogAsync(me, "GeocodioKeyRemoved", details: new { KeyEnding = before.ApiKey[^4..] });
        return GeocodioNow();
    }

    /// <summary>Looks up one known address with the saved key, to prove it works. Uses two of the account's lookups.</summary>
    [HttpPost("geocodio/test")]
    public async Task<ServiceTestResult> TestGeocodio(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var (ok, message) = addressVerifier is AddressCheckers all
            ? await all.Geocodio.TestAsync(ct)
            : (false, "Geocodio cannot be tested on this copy of the site (it uses a stand-in address service).");
        await audit.LogAsync(me, ok ? "GeocodioTestPassed" : "GeocodioTestFailed", details: new { message });
        return new ServiceTestResult(ok, message);
    }

    private bool ServiceSetUp(string service) => addressChoice.IsSetUp(service);

    private AddressCheckingDto AddressCheckingNow()
    {
        static string? Ending(string? key) => key is { Length: >= 4 } ? key[^4..] : null;
        AddressServiceDto Service(string id)
        {
            var dto = new AddressServiceDto(id, AddressServices.Name(id), ServiceSetUp(id));
            return id switch
            {
                AddressServices.Geocodio when geocodioAccount.Current is { } g => dto with { Source = g.Source, KeyEnding = Ending(g.ApiKey), SavedAt = g.SavedAt, SavedBy = g.SavedBy },
                AddressServices.PostGrid when postGridAccount.Current is { } p => dto with { Source = p.Source, KeyEnding = Ending(p.ApiKey), SavedAt = p.SavedAt, SavedBy = p.SavedBy },
                AddressServices.Usps when uspsAccount.Current is { } u => dto with { Source = u.Source, KeyEnding = Ending(u.ClientId), SavedAt = u.SavedAt, SavedBy = u.SavedBy, TestEnvironment = u.BaseUrl.Contains("-tem.") },
                _ => dto
            };
        }
        return new(addressChoice.First, AddressServices.All.Select(Service).ToList(), addressVerifier is AddressCheckers) { OffersAddresses = postGridAccount.Current is not null };
    }

    private GeocodioDto GeocodioNow()
    {
        var a = geocodioAccount.Current;
        var real = addressVerifier is AddressCheckers;
        var inUse = a is not null && addressChoice.First == AddressServices.Geocodio;
        return a is null
            ? new GeocodioDto(false, "None", null, null, null, real, false)
            : new GeocodioDto(true, a.Source, a.ApiKey.Length >= 4 ? a.ApiKey[^4..] : null, a.SavedAt, a.SavedBy, real, inUse);
    }

    // ---- PostGrid: the site's address verification key, and how groups use PostGrid for mailing -------------------

    [HttpGet("postgrid")]
    public Task<PostGridSiteDto> PostGrid(CancellationToken ct) => PostGridDto(ct);

    /// <summary>Saves the PostGrid address verification key, encrypted; it is never shown again or written to any log.</summary>
    [HttpPut("postgrid")]
    public async Task<ActionResult<PostGridSiteDto>> SetPostGrid(PostGridAddressRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var key = (req.ApiKey ?? "").Trim();
        if (key.Length is < 12 or > 200 || key.Any(char.IsWhiteSpace))
            return BadRequest(new { message = "Enter the address verification API key exactly as PostGrid shows it (Address Verification, Developers), with no spaces." });
        // Saved for offering addresses as they are typed only: the service that checks addresses stays the one it
        // is, which is settled before the key exists so that the new key cannot become the checker by default.
        if (!req.UseFirst && addressChoice.First != AddressServices.PostGrid) await addressChoice.SetAsync(addressChoice.First, me.DisplayName, ct);
        await postGridAccount.SaveAsync(key, req.UseFirst, me.DisplayName, ct);
        await audit.LogAsync(me, "PostGridAddressKeySet", details: new { KeyEnding = key[^4..], req.UseFirst });
        await PostGridFirst(req.UseFirst, me, ct);
        return await PostGridDto(ct);
    }

    /// <summary>Changes which service checks addresses first, keeping the saved key.</summary>
    [HttpPut("postgrid/order")]
    public async Task<ActionResult<PostGridSiteDto>> SetPostGridOrder(PostGridAddressOrderRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (!await postGridAccount.SetUseFirstAsync(req.UseFirst, me.DisplayName, ct))
            return BadRequest(new { message = "Save a PostGrid address verification key first." });
        await PostGridFirst(req.UseFirst, me, ct);
        return await PostGridDto(ct);
    }

    /// <summary>"Ask PostGrid first" (or not), said the older way, becomes the one choice of which service checks addresses.</summary>
    private async Task PostGridFirst(bool first, CurrentUser me, CancellationToken ct)
    {
        var before = addressChoice.First;
        var now = first ? AddressServices.PostGrid : before == AddressServices.PostGrid ? AddressServices.Usps : before;
        if (now == before) return;
        await addressChoice.SetAsync(now, me.DisplayName, ct);
        await audit.LogAsync(me, "AddressCheckOrderChanged", details: new { First = AddressServices.Name(now), Was = AddressServices.Name(before) });
    }

    [HttpDelete("postgrid")]
    public async Task<ActionResult<PostGridSiteDto>> RemovePostGrid(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = postGridAccount.Current;
        await postGridAccount.RemoveAsync(ct);
        if (before?.Source == "Saved in the site") await audit.LogAsync(me, "PostGridAddressKeyRemoved", details: new { KeyEnding = before.ApiKey[^4..] });
        return await PostGridDto(ct);
    }

    /// <summary>Checks the key with PostGrid and looks up one known address.</summary>
    [HttpPost("postgrid/test")]
    public async Task<ServiceTestResult> TestPostGrid(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var (ok, message) = addressVerifier is AddressCheckers both
            ? await both.PostGrid.TestAsync(ct)
            : (false, "PostGrid address checking cannot be tested on this copy of the site (it uses a stand-in address service).");
        await audit.LogAsync(me, ok ? "PostGridAddressTestPassed" : "PostGridAddressTestFailed", details: new { message });
        return new ServiceTestResult(ok, message);
    }

    /// <summary>
    /// Checks the Print &amp; Mail key with PostGrid, then saves it encrypted. Every investment group's cards are
    /// printed and mailed on this account, so PostGrid bills the site; the site bills the groups (see Billing).
    /// </summary>
    [HttpPut("postgrid/mail")]
    public async Task<ActionResult<PostGridSiteDto>> SetPostGridMail(PostGridMailKeyRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var key = (req.ApiKey ?? "").Trim();
        if (key.Length is < 12 or > 200 || key.Any(char.IsWhiteSpace))
            return BadRequest(new { message = "That does not look like a PostGrid API key. Copy the whole Print & Mail key from PostGrid (Settings, API Keys), with no spaces." });
        var (ok, message) = await mailer.TestKeyAsync(key, ct);
        if (!ok)
        {
            await audit.LogAsync(me, "PostGridMailKeyRejected", details: new { KeyEnding = key[^4..], message });
            return BadRequest(new { message });
        }
        await siteMailing.SaveKeyAsync(key, me.DisplayName, ct);
        await audit.LogAsync(me, "PostGridMailKeySet", details: new { KeyEnding = key[^4..], TestKey = MailStatuses.IsKeyForTest(key) });
        return await PostGridDto(ct);
    }

    /// <param name="mode">"test" or "live": which of the two keys to check. Left out, the live key when there is one, else the test key.</param>
    [HttpPost("postgrid/mail/test")]
    public async Task<ServiceTestResult> TestPostGridMail(string? mode, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var (postGridTest, postGridLive) = (siteMailing.For(MailServices.PostGrid, false), siteMailing.For(MailServices.PostGrid, true));
        var account = mode switch { "test" => postGridTest, "live" => postGridLive, _ => postGridLive ?? postGridTest };
        if (account is null) return new ServiceTestResult(false, mode is "test" or "live" ? $"No PostGrid {mode} key has been entered." : "No PostGrid Print & Mail key has been entered.");
        var (ok, message) = await mailer.TestKeyAsync(account.ApiKey, ct);
        await audit.LogAsync(me, ok ? "PostGridMailTestPassed" : "PostGridMailTestFailed", details: new { message });
        return new ServiceTestResult(ok, message);
    }

    /// <param name="mode">"test" or "live": which key to remove. Left out, both.</param>
    [HttpDelete("postgrid/mail")]
    public async Task<ActionResult<PostGridSiteDto>> RemovePostGridMail(string? mode, CancellationToken ct)
    {
        var me = await users.GetAsync();
        bool? live = mode switch { "test" => false, "live" => true, _ => null };
        var before = new[] { live != true ? siteMailing.For(MailServices.PostGrid, false) : null, live != false ? siteMailing.For(MailServices.PostGrid, true) : null };
        await siteMailing.RemoveKeyAsync(live, ct);
        foreach (var key in before)
            if (key?.Source == "Saved in the site") await audit.LogAsync(me, "PostGridMailKeyRemoved", details: new { KeyEnding = key.ApiKey[^4..], TestKey = key.Test });
        return await PostGridDto(ct);
    }

    private async Task<PostGridSiteDto> PostGridDto(CancellationToken ct)
    {
        var a = postGridAccount.Current;
        static PostGridMailAccountDto Key(MailAccount? m, bool test) => m is null
            ? new PostGridMailAccountDto(false, "None", null, test, null, null)
            : new PostGridMailAccountDto(true, m.Source, m.ApiKey.Length >= 4 ? m.ApiKey[^4..] : null, m.Test, m.SavedAt, m.SavedBy);
        var (postGridTest, postGridLive) = (siteMailing.For(MailServices.PostGrid, false), siteMailing.For(MailServices.PostGrid, true));
        var mail = Key(postGridLive ?? postGridTest, false);
        var mailed = await ledger.Billed().CountAsync(ct);
        var month = MailLedger.MonthStart(DateTime.UtcNow);
        var thisMonth = await ledger.Billed().CountAsync(c => c.MailedAt >= month, ct);
        var tests = await db.Comments.CountAsync(c => c.MailId != null && c.MailTest && c.MailStatus != MailStatuses.Cancelled, ct);
        var real = addressVerifier is AddressCheckers;
        return a is null
            ? new PostGridSiteDto(false, "None", null, false, null, null, real, mail, mailed, tests, thisMonth) { MailTestKey = Key(postGridTest, true), MailLiveKey = Key(postGridLive, false) }
            : new PostGridSiteDto(true, a.Source, a.ApiKey.Length >= 4 ? a.ApiKey[^4..] : null, addressChoice.First == AddressServices.PostGrid, a.SavedAt, a.SavedBy, real, mail, mailed, tests, thisMonth)
            {
                MailTestKey = Key(postGridTest, true), MailLiveKey = Key(postGridLive, false)
            };
    }

    // ---- Stripe: the site's account that takes payment for mailing bills -----------------------------------------

    [HttpGet("stripe")]
    public Task<StripeAccountDto> Stripe(CancellationToken ct) => StripeDto(ct);

    /// <summary>
    /// Checks the secret key with Stripe, then saves it encrypted; it is never shown again or written to any log.
    /// Payment methods saved under a different Stripe account or mode cannot be used with this one, so they are cleared.
    /// </summary>
    [HttpPut("stripe")]
    public async Task<ActionResult<StripeAccountDto>> SetStripe(StripeKeyRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var key = (req.SecretKey ?? "").Trim();
        if (key.Length is < 20 or > 300 || key.Any(char.IsWhiteSpace) || !(key.StartsWith("sk_") || key.StartsWith("rk_")))
            return BadRequest(new { message = "Enter a Stripe restricted key (it begins rk_test_ or rk_live_) from Stripe's Developers, API keys page. A secret key (sk_…) also works; the publishable key (pk_…) does not." });
        var (ok, message) = await payments.TestKeyAsync(key, ct);
        if (!ok)
        {
            await audit.LogAsync(me, "StripeKeyRejected", details: new { KeyEnding = key[^4..], message });
            return BadRequest(new { message });
        }
        var before = payAccount.Current;
        await payAccount.SaveAsync(key, me.DisplayName, ct);
        var cleared = 0;
        if (before is not null && before.SecretKey != key)
        {
            var saved = await db.GroupBilling.Where(b => b.PayCustomerId != null).ToListAsync(ct);
            foreach (var b in saved)
            {
                b.PayCustomerId = null; b.PayMethodId = null; b.PayKind = null; b.PayFunding = null; b.PayLabel = null; b.PayMandateId = null; b.PaySetAt = null; b.PaySetBy = null; b.AutoPay = false;
            }
            // A bill's own method belongs to the old account too. The row goes: a new one is made when a method is saved again.
            var own = await db.BillPayers.ToListAsync(ct);
            db.BillPayers.RemoveRange(own);
            cleared = saved.Count + own.Count(p => p.PayMethodId is not null);
            await db.SaveChangesAsync(ct);
        }
        await audit.LogAsync(me, "StripeKeySet", details: new { KeyEnding = key[^4..], TestKey = StripePayments.IsKeyForTest(key), Restricted = key.StartsWith("rk_"), PaymentMethodsCleared = cleared });
        return await StripeDto(ct);
    }

    [HttpPost("stripe/test")]
    public async Task<ServiceTestResult> TestStripe(CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (payAccount.Current is not { } account) return new ServiceTestResult(false, "No Stripe key has been entered.");
        var (ok, message) = await payments.TestKeyAsync(account.SecretKey, ct);
        await audit.LogAsync(me, ok ? "StripeTestPassed" : "StripeTestFailed", details: new { message });
        return new ServiceTestResult(ok, message);
    }

    [HttpDelete("stripe")]
    public async Task<ActionResult<StripeAccountDto>> RemoveStripe(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = payAccount.Current;
        await payAccount.RemoveAsync(ct);
        if (before?.Source == "Saved in the site") await audit.LogAsync(me, "StripeKeyRemoved", details: new { KeyEnding = before.SecretKey[^4..] });
        return await StripeDto(ct);
    }

    /// <summary>
    /// Saves the signing secret of the webhook endpoint added in Stripe (whsec_…), encrypted. Stripe's notifications
    /// are checked against it; without it they are all refused and bank payments are only noticed by the hourly round.
    /// </summary>
    [HttpPut("stripe/webhook")]
    public async Task<ActionResult<StripeAccountDto>> SetStripeWebhook(StripeWebhookRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var secret = (req.Secret ?? "").Trim();
        if (secret.Length is < 20 or > 300 || secret.Any(char.IsWhiteSpace) || !secret.StartsWith("whsec_"))
            return BadRequest(new { message = "Enter the webhook's signing secret, which begins whsec_. Stripe shows it on the webhook's page after you add this site's address." });
        await payAccount.SaveWebhookSecretAsync(secret, me.DisplayName, ct);
        await audit.LogAsync(me, "StripeWebhookSecretSet", details: new { SecretEnding = secret[^4..] });
        return await StripeDto(ct);
    }

    [HttpDelete("stripe/webhook")]
    public async Task<ActionResult<StripeAccountDto>> RemoveStripeWebhook(CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = payAccount.WebhookSecret;
        await payAccount.RemoveWebhookSecretAsync(ct);
        if (before is not null) await audit.LogAsync(me, "StripeWebhookSecretRemoved", details: new { SecretEnding = before[^4..] });
        return await StripeDto(ct);
    }

    private async Task<StripeAccountDto> StripeDto(CancellationToken ct)
    {
        var a = payAccount.Current;
        var groups = await db.GroupBilling.CountAsync(b => b.PayMethodId != null, ct) + await db.BillPayers.CountAsync(p => p.PayMethodId != null, ct);
        var hook = payAccount.WebhookSecret;
        DateTime? last = payAccount.LastNotificationAt;
        return a is null
            ? new StripeAccountDto(false, "None", null, false, null, null, groups, true, false, hook is not null, hook?[^4..], last, paymentOptions.ApiVersion)
            : new StripeAccountDto(true, a.Source, a.SecretKey[^4..], a.Test, a.SavedAt, a.SavedBy, groups, true, a.Restricted, hook is not null, hook?[^4..], last, paymentOptions.ApiVersion);
    }

    // ---- Directories across every investment group ----------------------------------------------------------

    [HttpGet("restaurants")]
    public async Task<List<DirectoryRestaurant>> Restaurants()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var weekAgo = today.AddDays(-7);
        var restaurants = await db.Restaurants.AsNoTracking().Include(r => r.Group).ToListAsync();
        var staff = await db.UserRestaurants.AsNoTracking().Where(ur => ur.User.IsActive)
            .Select(ur => new { ur.RestaurantId, ur.User.Role, ur.User.DisplayName }).ToListAsync();
        var cards = (await db.Comments.AsNoTracking().GroupBy(c => c.RestaurantId)
            .Select(g => new { RestaurantId = g.Key, Cards = g.Count(), Waiting = g.Count(c => !c.Responded),
                Over = g.Count(c => !c.Responded && c.VisitDate < weekAgo), Last = g.Max(c => (DateOnly?)c.VisitDate) }).ToListAsync())
            .ToDictionary(c => c.RestaurantId);
        return restaurants.OrderBy(r => r.Group.Name).ThenBy(r => r.Name).Select(r =>
        {
            var mine = staff.Where(s => s.RestaurantId == r.Id).ToList();
            var c = cards.GetValueOrDefault(r.Id);
            return new DirectoryRestaurant(r.Id, r.Name, r.City, r.State, r.IsActive, r.GroupId, r.Group.Name, r.Group.IsActive,
                mine.Where(s => s.Role == UserRole.Owner).Select(s => s.DisplayName).OrderBy(n => n).ToArray(),
                mine.Count(s => s.Role == UserRole.Manager), mine.Count(s => s.Role == UserRole.TeamMember),
                c?.Cards ?? 0, c?.Waiting ?? 0, c?.Over ?? 0, c?.Last, Utc(r.CreatedAt));
        }).ToList();
    }

    [HttpGet("people")]
    public async Task<List<SystemPerson>> People()
    {
        var since = DateTime.UtcNow.AddDays(-30);
        var people = await db.Users.AsNoTracking().Include(u => u.Group).Include(u => u.UserRestaurants).OrderBy(u => u.DisplayName).ToListAsync();
        var names = await db.Restaurants.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
        var seen = (await db.InteractionLogs.AsNoTracking().Where(l => l.UserId != null).GroupBy(l => l.UserId)
            .Select(g => new { UserId = g.Key, Last = g.Max(l => l.At), Recent = g.Count(l => l.At >= since) }).ToListAsync())
            .ToDictionary(s => s.UserId!.Value);
        return people.Select(u => new SystemPerson(UserDto.From(u),
            u.UserRestaurants.Select(ur => names.GetValueOrDefault(ur.RestaurantId) ?? $"#{ur.RestaurantId}").OrderBy(n => n).ToArray(),
            seen.TryGetValue(u.Id, out var s) ? Utc(s.Last) : null, seen.TryGetValue(u.Id, out var r) ? r.Recent : 0)).ToList();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static SignInRow ToSignIn(InteractionLog l, string? displayName, Dictionary<int, string> groupNames) =>
        new(Utc(l.At), l.UserName, displayName ?? l.DisplayName, l.Role is { } r ? RoleTitles.Of(r) : null,
            l.GroupId is int g ? groupNames.GetValueOrDefault(g) : null, l.Action == SignIn, l.IpAddress, l.UserAgent);

    /// <summary>"/api/comments/12/followup?x=1" becomes "/api/comments/{id}/followup" so calls to one endpoint group together.</summary>
    private static string Endpoint(string path) =>
        string.Join('/', path.Split('?')[0].Split('/').Select(s => s.Length > 0 && s.All(char.IsDigit) ? "{id}" : s));

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
