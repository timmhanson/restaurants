using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestaurantFeedback.Api.Auth;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

public static class SendMethods
{
    /// <summary>Printed and mailed for the restaurant by the mailing service.</summary>
    public const string Mail = "mail";
    /// <summary>Printed in the restaurant, for a stamp by hand (or with postage bought here).</summary>
    public const string Stamp = "stamp";
}

public static class SendOutcomes
{
    public const string Sent = "sent", Refused = "refused", Cancelled = "cancelled";
}

/// <summary>
/// The history of every attempt to send a card (CardSend): when, how, by whom, to which address, and what came of
/// it. A card can be sent more than once (it never arrived, or the address was wrong), so the card itself only
/// says how its latest send stands; this is the whole story. Rows are added, and a mailed row's status is kept up
/// to date; nothing else on a row changes, so the address each attempt used stays on record whatever the card's
/// address is changed to later.
/// </summary>
public class SendHistory(AppDbContext db)
{
    /// <summary>Adds an attempt to the card's history, with the address as it is on the card at this moment.</summary>
    public async Task<CardSend> AddAsync(GuestComment c, CurrentUser me, string method, string outcome, bool resend, CancellationToken ct = default)
    {
        var earlier = await db.CardSends.CountAsync(s => s.CommentId == c.Id, ct);
        var send = new CardSend
        {
            CommentId = c.Id, Number = earlier + 1, At = DateTime.UtcNow, ByUserId = me.Id, ByName = me.DisplayName, Method = method, Outcome = outcome, Resend = resend,
            StreetAddress = c.StreetAddress, City = c.City, State = c.State, Zip = c.Zip, AddressStatus = c.AddressStatus
        };
        db.CardSends.Add(send);
        return send;
    }

    /// <summary>Whether the card has been sent before, by any way, and not cancelled.</summary>
    public Task<bool> SentBeforeAsync(int commentId, CancellationToken ct = default) =>
        db.CardSends.AnyAsync(s => s.CommentId == commentId && s.Outcome == SendOutcomes.Sent, ct);

    /// <summary>
    /// Puts what the mailing service just said on the card: its status, and the post office's latest word when it
    /// passed one on. Nothing the post office said earlier is wiped when it has nothing new, and a test order has no
    /// tracking. Returns whether anything changed. Follow it with SyncStatusAsync so the history keeps in step.
    /// </summary>
    public static bool Note(GuestComment c, MailedPostcard now)
    {
        // Delivered is the post office's word, not the mailing service's: a card in the mail becomes "delivered" when its
        // scan says so, and stays so when the mailing service has no scan to pass on this time.
        var delivered = MailStatuses.InTheMail(now.Status) && !c.MailTest
            && (MailTracking.Delivered(now.Track?.Status) || (now.Track is null && c.MailStatus == MailStatuses.Delivered));
        var status = delivered ? MailStatuses.Delivered : now.Status;
        var changed = c.MailStatus != status;
        c.MailStatus = status;
        if (now.Track is { } t && !c.MailTest && (t.Status != c.TrackStatus || t.Place != c.TrackPlace || t.On != c.TrackOn))
        {
            (c.TrackStatus, c.TrackPlace, c.TrackOn) = (t.Status, t.Place, t.On);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Brings the history row of a mailed card in line with the card's latest status from the mailing service, and
    /// notes when the card really went into the mail: the first time the mailing service says it has handed the
    /// card to the post office. The mailing service keeps no time for that, so it is the time it last changed the
    /// order (<paramref name="changedAt"/>) when that is believable, else when this site first saw the status.
    /// A test order is never in the mail.
    /// </summary>
    public async Task SyncStatusAsync(GuestComment c, CancellationToken ct = default, DateTime? changedAt = null)
    {
        if (c.MailId is null) return;
        var now = DateTime.UtcNow;
        var rows = await db.CardSends.Where(s => s.CommentId == c.Id && s.MailId == c.MailId).ToListAsync(ct);
        if (MailStatuses.InTheMail(c.MailStatus) && !c.MailTest && c.InMailAt is null)
        {
            // When this site first saw the card in the mail, if that was before today's check.
            var seen = rows.Where(s => MailStatuses.InTheMail(s.MailStatus) && s.StatusCheckedAt is not null).Min(s => s.StatusCheckedAt);
            var said = changedAt is { } at && at <= now && (c.MailedAt is null || at >= c.MailedAt) ? changedAt : null;
            c.InMailAt = new[] { said, seen }.Where(t => t is not null).Min() ?? now;
        }
        foreach (var s in rows)
        {
            s.MailStatus = c.MailStatus;
            (s.TrackStatus, s.TrackPlace, s.TrackOn) = (c.TrackStatus, c.TrackPlace, c.TrackOn);
            s.StatusCheckedAt = now;
            if (c.MailStatus == MailStatuses.Cancelled) s.Outcome = SendOutcomes.Cancelled;
            if (MailStatuses.InTheMail(c.MailStatus)) s.InMailAt ??= c.InMailAt;
        }
    }

    /// <summary>
    /// Marks the card as sent by its latest send that went, or as not sent when none did (its only send was cancelled).
    /// <paramref name="except"/> is a send to leave out: the one being cancelled.
    /// </summary>
    public async Task RestoreSentAsync(GuestComment c, string? except, CancellationToken ct = default)
    {
        var last = await db.CardSends.Where(s => s.CommentId == c.Id && s.Outcome == SendOutcomes.Sent && s.MailId != except)
            .OrderByDescending(s => s.Number).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        (c.SentAt, c.SentByName, c.InMailAt) = (last?.At, last?.ByName, last?.InMailAt);
        (c.TrackStatus, c.TrackPlace, c.TrackOn) = (last?.TrackStatus, last?.TrackPlace, last?.TrackOn);
    }
}

/// <summary>
/// Asks the mailing service where each card is, for the cards it has not finished with, so nobody has to press
/// "Check status". Run for everything by a background worker, and for a person's own restaurants when they open
/// Sent Postcards. A card is asked about at most once every ten minutes.
/// </summary>
public class MailStatusRefresher(AppDbContext db, SiteMailing site, ICardMailer mailer, SendHistory history, IMemoryCache cache, ILogger<MailStatusRefresher> log)
{
    /// <summary>Statuses that will not change again.</summary>
    public static bool IsFinal(string? status) => status is "completed" or MailStatuses.Delivered or MailStatuses.Cancelled;
    /// <summary>How long after it was sent a card in the mail is still asked about: the post office has nothing more to say after that.</summary>
    public const int DaysTracked = 45;

    /// <param name="restaurantIds">Only these restaurants' cards; null for every restaurant.</param>
    /// <returns>How many cards' statuses changed.</returns>
    public async Task<int> RefreshAsync(IReadOnlyCollection<int>? restaurantIds, int most = 200, CancellationToken ct = default)
    {
        // Cards the mailing service has not finished with, and finished ones whose day in the mail is not known yet.
        // A real card in the mail is asked about for some weeks, for what the post office says of it: also once it is
        // called "completed", unless that word itself means the post office delivered it (Lob's does).
        var since = DateTime.UtcNow.AddDays(-DaysTracked);
        // The site's own check goes on asking about archived cards, so Mailing History stays true; a group's check sees only its own.
        var from = restaurantIds is null ? db.Comments.IgnoreQueryFilters().Where(c => !c.IsDeleted) : db.Comments;
        var q = from.Where(c => c.MailId != null && c.MailStatus != MailStatuses.Cancelled && c.MailStatus != MailStatuses.Delivered
            && (c.MailStatus != "completed" || (!c.MailTest && (c.InMailAt == null || (c.MailedAt >= since && c.MailProvider != "Lob"))))
            && (c.MailStatus != "processed_for_delivery" || c.InMailAt == null || c.MailedAt == null || c.MailedAt >= since));
        if (restaurantIds is not null) q = q.Where(c => restaurantIds.Contains(c.RestaurantId));
        var cards = await q.OrderBy(c => c.MailedAt).Take(most).ToListAsync(ct);
        var changed = 0;
        foreach (var c in cards)
        {
            if (cache.TryGetValue($"mail-status:{c.Id}", out _)) continue;
            // A card is asked about where it was sent, with the key it was sent with: the test key for a test order, the live key for a real one.
            if (site.For(c.MailProvider, !c.MailTest) is not { } account) continue;
            try
            {
                var now = await mailer.GetPostcardAsync(account, c.MailId!, ct);
                cache.Set($"mail-status:{c.Id}", true, TimeSpan.FromMinutes(10));
                var dayMissing = MailStatuses.InTheMail(now.Status) && !c.MailTest && c.InMailAt is null;
                if (!SendHistory.Note(c, now) && !dayMissing) continue;
                await history.SyncStatusAsync(c, ct, now.UpdatedAt);
                changed++;
            }
            catch (MailException ex)
            {
                log.LogWarning("The status of card {CardId} could not be fetched: {Message}", c.Id, ex.Message);
                if (!ex.Answered) break; // the mailing service cannot be reached: try again next time
            }
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }
}

/// <summary>Keeps mailed cards' statuses up to date in the background, every half hour.</summary>
public class MailStatusWorker(IServiceScopeFactory scopes, ILogger<MailStatusWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var changed = await scope.ServiceProvider.GetRequiredService<MailStatusRefresher>().RefreshAsync(null, 500, stoppingToken);
                if (changed > 0) log.LogInformation("Mailing statuses brought up to date for {Count} cards", changed);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { log.LogError(ex, "Mailing statuses could not be brought up to date"); }
            try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
