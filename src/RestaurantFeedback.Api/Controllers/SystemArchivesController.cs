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
/// System Administrators only: setting a group's comments, its billing, or both aside once it has tried the site out,
/// so it starts clean, and recalling what was set aside. Nothing is deleted. The person types the word ARCHIVE to go
/// ahead, and can give the group free mailed cards, free uses of the assistant and a credit in the same step; each
/// of those is a line in its own account, and everything is in the audit log.
/// </summary>
[ApiController]
[Route("api/system/groups/{id:int}/archive")]
[Authorize(Roles = "SuperAdmin")]
public class SystemArchivesController(AppDbContext db, MailLedger ledger, FreeUses free, BillingService billing, AuditService audit, CurrentUserProvider users) : ControllerBase
{
    public const string Word = "ARCHIVE";
    public const int MostFree = 10_000;

    [HttpGet]
    public async Task<ActionResult<ArchivePlanDto>> Get(int id, CancellationToken ct) =>
        await db.Groups.AnyAsync(g => g.Id == id, ct) ? await PlanAsync(id, null, ct) : NotFound();

    /// <summary>
    /// Archives the group's comments, its billing, or both, and gives what was asked for at the same time. The key
    /// makes a repeated request archive nothing twice.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ArchivePlanDto>> Archive(int id, ArchiveRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (group is null) return NotFound();
        var reason = (req.Reason ?? "").Trim();
        if (!req.Comments && !req.Billing) return BadRequest(new { message = "Choose what to archive: the comments, the billing, or both." });
        if ((req.Confirm ?? "").Trim() != Word) return BadRequest(new { message = $"Type {Word} (in capitals) to go ahead. Nothing was archived." });
        if (reason.Length < 5) return BadRequest(new { message = "Say why, in a few words. It is kept with the archive and with anything given." });
        if (reason.Length > 300) return BadRequest(new { message = "Keep the reason to 300 characters." });
        if (req.FreeMailCards is < 0 or > MostFree || req.FreeAssistantUses is < 0 or > MostFree)
            return BadRequest(new { message = $"Free mailed cards and free uses of the assistant can each be from 0 to {MostFree:N0}." });
        if (req.CreditCents is < 0 or > SystemBillingController.MaxCreditCents)
            return BadRequest(new { message = $"The credit can be from nothing to {BillingService.Dollars(SystemBillingController.MaxCreditCents)}." });
        if (string.IsNullOrWhiteSpace(req.Key) || req.Key.Length > 64) return BadRequest(new { message = "This page is out of date. Reload it and try again." });
        var key = req.Key.Trim();
        if (await db.GroupArchives.AsNoTracking().AnyAsync(a => a.Key == key, ct))
            return await PlanAsync(id, "That was already archived. Nothing was done twice.", ct);

        var before = await PlanAsync(id, null, ct);
        if (req.Billing && before.PaymentOnItsWay)
            return BadRequest(new { message = $"A bank payment for one of {group.Name}'s bills is still on its way. Archive the billing once it has arrived (Billing shows it)." });

        // Where the group's billing started from until now (an earlier archive), read before this one is there to answer.
        var since = await ledger.BillingFromAsync(id, ct) ?? DateTime.MinValue;
        await using var work = await db.Database.BeginTransactionAsync(ct);
        var archive = new GroupArchive
        {
            GroupId = id, At = DateTime.UtcNow, By = me.DisplayName, ByUserId = me.Id, Comments = req.Comments, Billing = req.Billing, Reason = reason, Key = key,
            FreeMailCards = req.FreeMailCards, FreeAssistantUses = req.FreeAssistantUses, CreditCents = req.CreditCents,
            SetAsideCents = req.Billing ? before.OwedCents + before.NotBilledCents : 0
        };
        db.GroupArchives.Add(archive);
        await db.SaveChangesAsync(ct);
        if (req.Comments)
        {
            var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == id).Select(r => r.Id).ToListAsync(ct);
            archive.CommentCount = await db.Comments.Where(c => restaurants.Contains(c.RestaurantId)).ExecuteUpdateAsync(u => u.SetProperty(c => c.ArchiveId, archive.Id), ct);
        }
        if (req.Billing)
        {
            // A free mailed card is a charge with a credit of the same amount beside it. Where the charge is set aside
            // before it reached a bill, its credit goes with it, as a line of its own: never more than the group has.
            var billedMonths = (await db.MailInvoices.AsNoTracking().Where(i => i.GroupId == id).Select(i => i.Month).ToListAsync(ct)).ToHashSet();
            var freeCredit = (await db.GroupCredits.AsNoTracking().Where(c => c.GroupId == id && c.Kind == CreditKinds.Free && c.CreatedAt >= since && c.CreatedAt < archive.At)
                    .Select(c => new { c.CreatedAt, c.AmountCents }).ToListAsync(ct))
                .Where(c => !billedMonths.Contains(MailLedger.MonthKey(c.CreatedAt))).Sum(c => c.AmountCents);
            archive.FreeCardCreditCents = Math.Clamp(freeCredit, 0, Math.Max(0, before.CreditCents));
            if (archive.FreeCardCreditCents > 0)
                db.GroupCredits.Add(new GroupCredit
                {
                    GroupId = id, AmountCents = -archive.FreeCardCreditCents, Kind = CreditKinds.TakenBack, Details = $"Set aside with archive {archive.Id}: credit for free cards mailed before it",
                    CreatedBy = me.DisplayName, CreatedByUserId = me.Id, Key = $"archive-free:{key}",
                    // Dated the moment before the archive, so the group sees it folded into what was carried over.
                    CreatedAt = archive.At.AddTicks(-1)
                });
            archive.InvoiceCount = await db.MailInvoices.Where(i => i.GroupId == id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ArchiveId, archive.Id), ct);
        }

        // What is given with it: each a line in its own account, with the reason, like any other time it is given.
        var why = $"With archive {archive.Id}: {reason}";
        var left = (Mail: before.FreeMailCards, Assistant: before.FreeAssistantUses);
        await free.AddAsync(id, FreeKinds.Mail, req.FreeMailCards, FreeWhys.Given, why, me.DisplayName, me.Id, $"archive:{key}:{FreeKinds.Mail}", ct: ct);
        await free.AddAsync(id, FreeKinds.Assistant, req.FreeAssistantUses, FreeWhys.Given, why, me.DisplayName, me.Id, $"archive:{key}:{FreeKinds.Assistant}", ct: ct);
        GroupCredit? credit = null;
        if (req.CreditCents > 0)
            db.GroupCredits.Add(credit = new GroupCredit { GroupId = id, AmountCents = req.CreditCents, Kind = CreditKinds.Bonus, Details = why, CreatedBy = me.DisplayName, CreatedByUserId = me.Id, Key = $"archive:{key}" });
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(me, "GroupArchived", "Group", id, new
        {
            Group = group.Name, ArchiveId = archive.Id, archive.Comments, archive.Billing, archive.CommentCount, Bills = archive.InvoiceCount,
            OwedCentsSetAside = req.Billing ? before.OwedCents : 0, NotBilledCentsSetAside = req.Billing ? before.NotBilledCents : 0,
            FreeCardCreditCentsSetAside = archive.FreeCardCreditCents, archive.FreeMailCards, archive.FreeAssistantUses, archive.CreditCents, Reason = reason
        }, groupId: id);
        if (req.FreeMailCards > 0)
            await audit.LogAsync(me, "FreeUsesAdjusted", "Group", id, new { Kind = FreeKinds.Mail, Change = req.FreeMailCards, Before = left.Mail, After = left.Mail + req.FreeMailCards, Reason = why }, groupId: id);
        if (req.FreeAssistantUses > 0)
            await audit.LogAsync(me, "FreeUsesAdjusted", "Group", id, new { Kind = FreeKinds.Assistant, Change = req.FreeAssistantUses, Before = left.Assistant, After = left.Assistant + req.FreeAssistantUses, Reason = why }, groupId: id);
        if (credit is not null)
        {
            await audit.LogAsync(me, "GroupCreditAdded", "GroupCredit", credit.Id, new { Group = group.Name, credit.AmountCents, credit.Kind, credit.Details }, groupId: id);
            // As with any credit: it comes straight off bills that are waiting (none are, when the billing was archived).
            await billing.ApplyCreditAsync(id, me.DisplayName, ct);
        }
        await work.CommitAsync(ct);

        var what = req.Comments && req.Billing ? "comments and billing" : req.Comments ? "comments" : "billing";
        var given = new[]
        {
            req.FreeMailCards > 0 ? $"{req.FreeMailCards} {FreeKinds.Label(FreeKinds.Mail, req.FreeMailCards)}" : null,
            req.FreeAssistantUses > 0 ? $"{req.FreeAssistantUses} {FreeKinds.Label(FreeKinds.Assistant, req.FreeAssistantUses)}" : null,
            req.CreditCents > 0 ? $"a credit of {BillingService.Dollars(req.CreditCents)}" : null
        }.Where(x => x is not null).ToList();
        return await PlanAsync(id, $"Archived {group.Name}'s {what}." + (given.Count > 0 ? $" Given: {string.Join(", ", given)}." : ""), ct);
    }

    /// <summary>
    /// Puts back what an archive set aside: its comments show again, its bills are bills again, and what was charged
    /// before it counts again. What was given with the archive stays given.
    /// </summary>
    [HttpPost("{archiveId:int}/recall")]
    public async Task<ActionResult<ArchivePlanDto>> Recall(int id, int archiveId, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
        var archive = await db.GroupArchives.FirstOrDefaultAsync(a => a.Id == archiveId && a.GroupId == id, ct);
        if (group is null || archive is null) return NotFound();
        if (archive.RecalledAt is not null) return await PlanAsync(id, "That archive was already recalled.", ct);

        await using var work = await db.Database.BeginTransactionAsync(ct);
        var comments = await db.Comments.IgnoreQueryFilters().Where(c => c.ArchiveId == archiveId).ExecuteUpdateAsync(u => u.SetProperty(c => c.ArchiveId, 0), ct);
        // A month that has been billed afresh since keeps its new bill: the archived one for it stays set aside.
        var bills = 0;
        var kept = new List<string>();
        var current = (await db.MailInvoices.AsNoTracking().Where(i => i.GroupId == id).Select(i => new { i.Month, i.Unit }).ToListAsync(ct)).Select(i => (i.Month, i.Unit)).ToHashSet();
        foreach (var invoice in await db.MailInvoices.IgnoreQueryFilters().Where(i => i.ArchiveId == archiveId).ToListAsync(ct))
        {
            if (current.Contains((invoice.Month, invoice.Unit))) { kept.Add(invoice.Number); continue; }
            invoice.ArchiveId = 0;
            bills++;
        }
        // The cards' charges count again, so the credit that paid for the free ones comes back with them.
        if (archive.FreeCardCreditCents > 0 && !await db.GroupCredits.AnyAsync(c => c.Key == $"archive-recall:{archiveId}", ct))
            db.GroupCredits.Add(new GroupCredit
            {
                GroupId = id, AmountCents = archive.FreeCardCreditCents, Kind = CreditKinds.Correction, Details = $"Archive {archiveId} recalled: credit for its free mailed cards put back",
                CreatedBy = me.DisplayName, CreatedByUserId = me.Id, Key = $"archive-recall:{archiveId}"
            });
        archive.RecalledAt = DateTime.UtcNow;
        archive.RecalledBy = me.DisplayName;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "GroupArchiveRecalled", "Group", id, new { Group = group.Name, ArchiveId = archiveId, archive.Comments, archive.Billing, CommentsBack = comments, BillsBack = bills, BillsLeftArchived = kept, FreeCardCreditCentsBack = archive.FreeCardCreditCents }, groupId: id);
        await work.CommitAsync(ct);
        var message = $"Recalled. {comments} comment{(comments == 1 ? " is" : "s are")} back" + (archive.Billing ? $", and {bills} bill{(bills == 1 ? "" : "s")}" : "") + $" for {group.Name}."
                      + (kept.Count > 0 ? $" Bill {string.Join(", ", kept)} stays archived, because its month has been billed again since." : "")
                      + (archive.FreeMailCards + archive.FreeAssistantUses + archive.CreditCents > 0 ? " What was given with the archive stays; if it should not, take free uses back with Edit on Investment groups, and credit back on Billing." : "");
        return await PlanAsync(id, message, ct);
    }

    private async Task<ArchivePlanDto> PlanAsync(int id, string? message, CancellationToken ct)
    {
        var name = await db.Groups.AsNoTracking().Where(g => g.Id == id).Select(g => g.Name).FirstAsync(ct);
        var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == id).Select(r => r.Id).ToListAsync(ct);
        var comments = await db.Comments.CountAsync(c => restaurants.Contains(c.RestaurantId), ct);
        var bills = await db.MailInvoices.AsNoTracking().Where(i => i.GroupId == id).ToListAsync(ct);
        var billedMonths = bills.Select(i => i.Month).ToHashSet();
        // Charged and not on a bill yet: cards and prints, and the assistant's requests, since any earlier archive.
        var notBilled = (await ledger.ChargesAsync(id, ct)).Where(c => !billedMonths.Contains(MailLedger.MonthKey(c.At))).Sum(c => c.Cents);
        var from = await ledger.BillingFromAsync(id, ct) ?? DateTime.MinValue;
        var assistant = (await db.AiRequests.AsNoTracking().Where(r => r.GroupId == id && r.Outcome == AiOutcomes.Ok && r.PriceMills > 0 && r.At >= from).Select(r => new { r.At, r.PriceMills }).ToListAsync(ct))
            .Where(r => !billedMonths.Contains(MailLedger.MonthKey(r.At))).Sum(r => r.PriceMills);
        var terms = await ledger.TermsAsync(id, ct);
        var archives = await db.GroupArchives.AsNoTracking().Where(a => a.GroupId == id).OrderByDescending(a => a.Id).ToListAsync(ct);
        return new ArchivePlanDto(id, name, comments, bills.Count, bills.Where(i => i.Status == InvoiceStatuses.Open).Sum(BillingService.Due), notBilled + AiLevels.Cents(assistant),
            bills.Any(i => i.Status == InvoiceStatuses.Processing), await free.LeftAsync(id, FreeKinds.Mail, ct), await free.LeftAsync(id, FreeKinds.Assistant, ct),
            await billing.CreditBalanceAsync(id, ct), terms.PriceCents, SystemBillingController.MaxCreditCents,
            archives.Select(a => new GroupArchiveDto(a.Id, DateTime.SpecifyKind(a.At, DateTimeKind.Utc), a.By, a.Comments, a.Billing, a.Reason, a.CommentCount, a.InvoiceCount, a.SetAsideCents,
                a.FreeMailCards, a.FreeAssistantUses, a.CreditCents, a.RecalledAt is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null, a.RecalledBy) { FreeCardCreditCents = a.FreeCardCreditCents }).ToList())
        { Message = message };
    }
}
