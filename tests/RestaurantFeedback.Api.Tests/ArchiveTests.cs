using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>
/// A group that tried the site out starts clean: the System Administrator sets its comments, its billing, or both
/// aside (nothing is deleted), gives free uses and credit in the same step, and can recall it all.
/// </summary>
[Collection(ApiCollection.Name)]
public class ArchiveTests(ApiFactory factory)
{
    private static int _n;

    private static CommentRequest Card(int rid, string last) => new()
    {
        RestaurantId = rid, Source = "Phone call", GuestFirstName = "Archie", GuestLastName = last, Phone = $"815-555-{5000 + Interlocked.Increment(ref _n)}",
        StreetAddress = "9 Archive Ave", City = "Joliet", State = "IL", Zip = "60431", VisitDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), Reason = "Order mistake", CouponOffer = "A free dessert", Force = true
    };

    private static ArchiveRequest Ask(bool comments, bool billing, string key, string word = "ARCHIVE", string reason = "Trial finished; starting for real", int cards = 0, int uses = 0, int credit = 0) =>
        new(comments, billing, word, reason, cards, uses, credit, key);

    [Fact]
    public async Task A_groups_comments_and_billing_are_archived_with_free_uses_and_credit_given_and_recalled()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var settings = (await site.GetFromJsonAsync<SystemBillingDto>("/api/system/billing"))!.Settings;
        var required = settings.RequirePaymentMethod;
        settings.RequirePaymentMethod = false;
        Assert.True((await site.PutAsJsonAsync("/api/system/billing/settings", settings)).IsSuccessStatusCode);
        Assert.True((await site.PutAsJsonAsync("/api/system/postgrid/mail", new PostGridMailKeyRequest("live_sk_made_up_for_the_archive_tests_01"))).IsSuccessStatusCode);
        try
        {
            var made = await site.PostAsJsonAsync("/api/groups", new GroupRequest
            {
                Name = "Archive Test Group",
                Admins = [new UserRequest { Username = "archive-admin", DisplayName = "Ari Archive", Password = "Archive!12345", Role = "GroupAdmin" }],
                Restaurants = [new RestaurantRequest { Name = "Archive Diner", StreetAddress = "1 Archive St", City = "Joliet", State = "IL", Zip = "60431", Phone = "815-555-0002" }]
            });
            Assert.True(made.IsSuccessStatusCode);
            var groupId = (await made.Content.ReadFromJsonAsync<GroupDto>())!.Id;
            var admin = await factory.LoginAsync("archive-admin", "Archive!12345");
            var rid = (await admin.GetFromJsonAsync<List<RestaurantDto>>("/api/restaurants"))!.Single().Id;
            var url = $"/api/system/groups/{groupId}/archive";

            async Task<PrintConfig> Print() => (await admin.GetFromJsonAsync<PrintConfig>("/api/comments/print-config"))!;
            async Task<CommentSummary> Make(string last) => (await (await admin.PostAsJsonAsync("/api/comments", Card(rid, last))).Content.ReadFromJsonAsync<CommentSummary>())!;
            async Task Mail(params int[] ids)
            {
                var sent = (await (await admin.PostAsJsonAsync("/api/comments/mail", new MailRequest(ids, ids.Length, (await Print()).MailCentsPerCard))).Content.ReadFromJsonAsync<List<MailOutcome>>())!;
                Assert.All(sent, s => Assert.True(s.Ok));
            }
            async Task<List<CommentSummary>> Comments() => (await admin.GetFromJsonAsync<PagedResult<CommentSummary>>("/api/comments?pageSize=200"))!.Items.ToList();
            async Task<GroupBillingDto> Billing() => (await admin.GetFromJsonAsync<GroupBillingDto>("/api/billing"))!;
            async Task<ArchivePlanDto> Plan() => (await site.GetFromJsonAsync<ArchivePlanDto>(url))!;
            async Task<T> Db<T>(Func<AppDbContext, Task<T>> read)
            {
                using var scope = factory.Services.CreateScope();
                return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            }

            // ---- The trial: four cards mailed (three of them the group's free ones), and an earlier bill that was paid.
            var price = (await Print()).MailCentsPerCard;
            var free = (await Print()).MailFreeCards;
            Assert.Equal(3, free);
            var cards = new[] { await Make("One"), await Make("Two"), await Make("Three"), await Make("Four") };
            await Mail(cards.Select(c => c.Id).ToArray());
            await Db(async db =>
            {
                db.MailInvoices.Add(new MailInvoice
                {
                    GroupId = groupId, Month = "2026-01", Number = $"202601-{groupId:000}", Cards = 2, TotalCents = 2 * price, DueOn = new DateOnly(2026, 2, 15),
                    Status = InvoiceStatuses.Paid, PaidAt = new DateTime(2026, 2, 3, 0, 0, 0, DateTimeKind.Utc), PaidHow = "check"
                });
                return await db.SaveChangesAsync();
            });
            var before = await Billing();
            Assert.Equal((4 * price, 3 * price), (before.UsedCents, before.CreditCents));
            Assert.Single(before.Invoices);

            // ---- Only the System Administrator, and only with the word typed and a reason.
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(url, Ask(true, true, "a0"))).StatusCode);
            var plan = await Plan();
            Assert.Equal((4, 1, 0, 4 * price, 0, 3 * price), (plan.Comments, plan.Bills, plan.OwedCents, plan.NotBilledCents, plan.FreeMailCards, plan.CreditCents));
            Assert.Empty(plan.Archives);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(false, false, "a1"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(true, true, "a2", word: "archive"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(true, true, "a3", word: ""))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(true, true, "a4", reason: "ok"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(true, true, "a5", cards: -1))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync(url, Ask(true, true, "a6", credit: SystemBillingDtoMax + 1))).StatusCode);
            Assert.Equal(4, (await Comments()).Count);
            Assert.Empty((await Plan()).Archives);

            // ---- Both at once, with five free cards, ten free uses of the assistant and $25 of credit.
            var usesBefore = plan.FreeAssistantUses;
            var ask = Ask(true, true, "a7", cards: 5, uses: 10, credit: 2500);
            var done = (await (await site.PostAsJsonAsync(url, ask)).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Contains("Archived Archive Test Group", done.Message);
            // The same press again records nothing twice.
            done = (await (await site.PostAsJsonAsync(url, ask)).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Equal((0, 0, 0, 0, 5, usesBefore + 10, 2500), (done.Comments, done.Bills, done.OwedCents, done.NotBilledCents, done.FreeMailCards, done.FreeAssistantUses, done.CreditCents));
            var archive = Assert.Single(done.Archives);
            Assert.Equal((true, true, 4, 1, 4 * price, 5, 10, 2500, 3 * price), (archive.Comments, archive.Billing, archive.CommentCount, archive.InvoiceCount, archive.SetAsideCents,
                archive.FreeMailCards, archive.FreeAssistantUses, archive.CreditCents, archive.FreeCardCreditCents));
            Assert.Null(archive.RecalledAt);

            // The group starts clean: no comments, no bills, nothing used, and what it was given.
            Assert.Empty(await Comments());
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/comments/{cards[0].Id}")).StatusCode);
            var clean = await Billing();
            Assert.Equal((0, 0, 2500, 0), (clean.UsedCents, clean.CardsThisMonth, clean.CreditCents, clean.OwedCents));
            Assert.Empty(clean.Invoices);
            Assert.Empty(clean.Months);
            // Its credit account shows the new credit only: what went before is not there to read.
            Assert.Equal(["bonus"], clean.Credits.Select(c => c.Kind));
            Assert.Equal(5, (await Print()).MailFreeCards);

            // Nothing was deleted, and it is all on record with the reason.
            await Db(async db =>
            {
                Assert.Equal(4, await db.Comments.IgnoreQueryFilters().CountAsync(c => c.ArchiveId == archive.Id && !c.IsDeleted));
                Assert.Equal(1, await db.MailInvoices.IgnoreQueryFilters().CountAsync(i => i.ArchiveId == archive.Id));
                var audits = await db.AuditLogs.Where(a => a.GroupId == groupId).ToListAsync();
                var row = Assert.Single(audits, a => a.Action == "GroupArchived");
                Assert.Contains("Trial finished", row.Details);
                Assert.Equal(2, audits.Count(a => a.Action == "FreeUsesAdjusted" && a.Details!.Contains("With archive")));
                Assert.Single(audits, a => a.Action == "GroupCreditAdded");
                Assert.Equal(2, await db.FreeUses.CountAsync(f => f.GroupId == groupId && f.Why == FreeWhys.Given && f.Reason.Contains("Trial finished")));
                return 0;
            });
            // The System Administrator still sees the bill (marked) and the cards in Mailing History.
            var system = (await site.GetFromJsonAsync<SystemBillingDto>($"/api/system/billing?groupId={groupId}"))!;
            Assert.True(Assert.Single(system.Invoices, i => i.GroupId == groupId).Archived);
            Assert.Equal(0, system.Groups.Single(g => g.GroupId == groupId).BilledThisMonthCents);
            var history = (await site.GetFromJsonAsync<MailHistoryPage>($"/api/system/mailing/history?groupId={groupId}"))!;
            Assert.Equal(4, history.Total);
            Assert.All(history.Items, r => Assert.True(r.Archived));
            // A card from before the archive is still genuine when it is scanned, to read only.
            var qr = (await Db(async db => await db.Comments.IgnoreQueryFilters().Where(c => c.Id == cards[0].Id).Select(c => c.PublicId).SingleAsync()));
            string code;
            using (var scope = factory.Services.CreateScope()) code = scope.ServiceProvider.GetRequiredService<CardCodes>().CodeFor(qr);
            var scanned = (await admin.GetFromJsonAsync<CardCheck>($"/api/cards/check/{Uri.EscapeDataString(code)}"))!;
            Assert.True(scanned.Genuine);
            Assert.Equal((false, false, "A free dessert"), (scanned.CanRedeem, scanned.Card!.CanOpen, scanned.Card.Offer));

            // ---- Afterwards: a new card is one of the free ones given, and the month is counted from the archive.
            var fresh = await Make("Fresh");
            await Mail(fresh.Id);
            Assert.Equal(4, (await Print()).MailFreeCards);
            var now = await Billing();
            Assert.Equal((price, 1, 2500 + price), (now.UsedCents, now.CardsThisMonth, now.CreditCents));

            // ---- Recalled: the comments and the bill are back, what was charged counts again, what was given stays.
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"{url}/{archive.Id}/recall", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await site.PostAsync($"{url}/999999/recall", null)).StatusCode);
            var back = (await (await site.PostAsync($"{url}/{archive.Id}/recall", null)).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Contains("4 comments are back", back.Message);
            back = (await (await site.PostAsync($"{url}/{archive.Id}/recall", null)).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Contains("already recalled", back.Message);
            Assert.NotNull(Assert.Single(back.Archives).RecalledAt);
            Assert.Equal(5, (await Comments()).Count);
            var again = await Billing();
            Assert.Equal((5 * price, 2500 + 4 * price), (again.UsedCents, again.CreditCents));
            Assert.Single(again.Invoices);
            Assert.Equal((4, usesBefore + 10), (back.FreeMailCards, back.FreeAssistantUses));
            Assert.Equal(1, await Db(db => db.AuditLogs.CountAsync(a => a.GroupId == groupId && a.Action == "GroupArchiveRecalled")));

            // ---- The comments alone: they leave the group's screens, and what they cost stays on the bill.
            var only = (await (await site.PostAsJsonAsync(url, Ask(true, false, "a8"))).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Equal((0, 1, 5 * price), (only.Comments, only.Bills, only.NotBilledCents));
            Assert.Empty(await Comments());
            var kept = await Billing();
            Assert.Equal((5 * price, 2500 + 4 * price), (kept.UsedCents, kept.CreditCents));
            Assert.Single(kept.Invoices);
            // ---- The billing alone: the comments stay where they are.
            var third = await Make("Third time");
            var bill = (await (await site.PostAsJsonAsync(url, Ask(false, true, "a9"))).Content.ReadFromJsonAsync<ArchivePlanDto>())!;
            Assert.Equal((1, 0, 0), (bill.Comments, bill.Bills, bill.NotBilledCents));
            Assert.Contains(await Comments(), c => c.Id == third.Id);
            Assert.Equal(0, (await Billing()).UsedCents);
            Assert.Equal(3, bill.Archives.Count);
        }
        finally
        {
            settings.RequirePaymentMethod = required;
            Assert.True((await site.PutAsJsonAsync("/api/system/billing/settings", settings)).IsSuccessStatusCode);
        }
    }

    private const int SystemBillingDtoMax = Controllers.SystemBillingController.MaxCreditCents;
}
