using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Pdf.IO;
using RestaurantFeedback.Api.Controllers;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>
/// The mail houses a System Administrator can choose between (PostGrid, Lob, Click2Mail): choosing one, its accounts,
/// what each is sent, and that a card stays with the one that mailed it. Lob and Click2Mail are stood in for at the
/// HTTP level, so everything the site would really send them is exercised.
/// </summary>
[Collection(ApiCollection.Name)]
public class MailHouseTests(ApiFactory factory)
{
    private const string PostGridTestKey = "test_sk_0123456789abcdefPGKEYwxyz";
    private const string LobTestKey = "test_0123456789abcdef0123456789abLOBK";
    private const string LobLiveKey = "live_0123456789abcdef0123456789abLIVE";
    private const string StagingUser = "nextone-staging";
    private const string StagingPassword = "Staging-Pass-For-Tests-1";
    private static readonly Regex Names = new(@"PostGrid|Click2Mail|\bLob\b", RegexOptions.IgnoreCase);
    private static int _n;

    private static CommentRequest Card(int rid, string last, string street = "9 Mailer Rd") => new()
    {
        RestaurantId = rid, Source = "SMG survey", GuestFirstName = "House", GuestLastName = last, Phone = $"815-555-{6000 + Interlocked.Increment(ref _n)}",
        StreetAddress = street, City = "Joliet", State = "IL", Zip = "60431",
        VisitDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), Reason = "Order mistake", CouponOffer = "a free ButterBurger value basket", AuthorizedBy = "M. Smith", Force = true
    };

    /// <summary>The owner, a System Administrator in their own area, and the restaurant: its group mails as tests, with PostGrid's test key on the site.</summary>
    private async Task<(HttpClient Owner, HttpClient Site, int Rid, int GroupId)> SetUpAsync()
    {
        var owner = await factory.LoginAsync(ApiFactory.OwnerUser, ApiFactory.OwnerPassword);
        var r = (await owner.GetFromJsonAsync<List<RestaurantDto>>("/api/restaurants"))!.First();
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/restaurants/{r.Id}", new RestaurantRequest
        {
            Name = r.Name, StreetAddress = "1 Test St", City = "Joliet", State = "IL", Zip = "60431", Phone = "815-555-0000"
        })).StatusCode);
        var groupId = (await owner.GetFromJsonAsync<UserDto>("/api/auth/me"))!.GroupId!.Value;
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/postgrid/mail", new PostGridMailKeyRequest(PostGridTestKey))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync($"/api/system/billing/groups/{groupId}", new GroupBillingTermsRequest(null, null, true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync($"/api/system/groups/{groupId}/settings", new GroupSettingsRequest("on", "test", "each", null, null, null))).StatusCode);
        var billing = (await site.GetFromJsonAsync<SystemBillingDto>("/api/system/billing"))!.Settings;
        billing.RequirePaymentMethod = false;
        Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/billing/settings", billing)).StatusCode);
        return (owner, site, r.Id, groupId);
    }

    /// <summary>Puts the site back on PostGrid with no other accounts, whatever a test did, so the other test classes find it as they expect.</summary>
    private async Task BackToPostGridAsync()
    {
        var mailing = factory.Services.GetRequiredService<SiteMailing>();
        await mailing.SaveServiceAsync(MailServices.PostGrid, "tests");
        await mailing.RemoveKeyAsync(MailServices.Lob, null);
        await mailing.RemoveKeyAsync(MailServices.Click2Mail, null);
        // A card left "held up" would stand on every System Administrator's Overview.
        await Db(async db =>
        {
            foreach (var c in await db.Comments.Where(c => c.MailStatus == MailStatuses.Problem).ToListAsync()) c.MailStatus = MailStatuses.Cancelled;
            return await db.SaveChangesAsync();
        });
    }

    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static async Task<CommentSummary> Create(HttpClient client, CommentRequest card)
    {
        var res = await client.PostAsJsonAsync("/api/comments", card);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CommentSummary>())!;
    }

    /// <summary>Mails the cards and returns what the group was told, as text too, to check no company is named in it.</summary>
    private static async Task<(List<MailOutcome> Outcomes, string Raw)> Mail(HttpClient client, params int[] ids)
    {
        var price = (await client.GetFromJsonAsync<PrintConfig>("/api/comments/print-config"))!.MailCentsPerCard;
        var res = await client.PostAsJsonAsync("/api/comments/mail", new MailRequest(ids, ids.Length, price));
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, raw);
        return (JsonSerializer.Deserialize<List<MailOutcome>>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web))!, raw);
    }

    private static async Task<MailingSetupDto> Setup(HttpClient site) => (await site.GetFromJsonAsync<MailingSetupDto>("/api/system/mailing"))!;

    private static async Task<string> Status(HttpClient owner, int id) =>
        (await (await owner.PostAsJsonAsync("/api/comments/mail/status", new CardIdsRequest([id]))).Content.ReadFromJsonAsync<List<MailStatusDto>>())!.Single().Status!;

    /// <summary>The size of each page of a PDF, in inches.</summary>
    private static List<(double W, double H)> Pages(byte[] pdf)
    {
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        using var doc = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        return doc.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(p => (Math.Round(p.Width.Point / 72, 3), Math.Round(p.Height.Point / 72, 3))).ToList();
    }

    [Fact]
    public async Task Only_the_System_Administrator_chooses_the_mail_house_and_it_needs_an_account_first()
    {
        var (owner, site, _, _) = await SetUpAsync();
        try
        {
            // Nobody inside a group may even look.
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/mailing")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobTestKey))).StatusCode);

            var start = await Setup(site);
            Assert.Equal("postgrid", start.Service);
            Assert.Equal(["postgrid", "lob", "click2mail"], start.Services.Select(s => s.Key));
            Assert.Equal(["User Credit", "Invoice"], start.PayWithChoices);

            // A company cannot be chosen until the site has an account with it, and an unknown one never.
            var early = await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"));
            Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
            Assert.Contains("Enter Lob", await early.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("quantum"))).StatusCode);

            // Lob's key is checked with Lob before it is saved: a publishable key and a refused key are turned away.
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest("test_pub_bad_0123456789abcdef"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest("sk_0123456789abcdef0123456789"))).StatusCode);
            var saved = await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobTestKey));
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.DoesNotContain(LobTestKey, await saved.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobLiveKey))).StatusCode);
            var lob = (await Setup(site)).Services.Single(s => s.Key == "lob");
            Assert.True(lob.Test is { Configured: true, Test: true, Ending: "LOBK" } && lob.Live is { Configured: true, Test: false, Ending: "LIVE" });
            Assert.True((await (await site.PostAsync("/api/system/mailing/lob/test?mode=test", null)).Content.ReadFromJsonAsync<ServiceTestResult>())!.Ok);

            // Click2Mail signs in with a user name and a password, one account for its staging site and one for real mailing.
            Assert.Equal(HttpStatusCode.NotFound, (await site.PutAsJsonAsync("/api/system/mailing/click2mail/key", new MailServiceKeyRequest(LobTestKey))).StatusCode);
            var wrong = await site.PutAsJsonAsync("/api/system/mailing/click2mail/login", new MailServiceLoginRequest("test", StagingUser, "a-bad-password", "User Credit"));
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Contains("did not accept", await wrong.Content.ReadAsStringAsync());
            // A way of paying that would send a card number is never taken: it falls back to prepaid credit.
            var login = await site.PutAsJsonAsync("/api/system/mailing/click2mail/login", new MailServiceLoginRequest("test", StagingUser, StagingPassword, "Credit Card"));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var loginRaw = await login.Content.ReadAsStringAsync();
            Assert.DoesNotContain(StagingPassword, loginRaw);
            Assert.DoesNotContain(StagingUser, loginRaw);
            var c2m = (await Setup(site)).Services.Single(s => s.Key == "click2mail");
            Assert.True(c2m.Test is { Configured: true, Test: true, Ending: "ging", PayWith: "User Credit" } && !c2m.Live.Configured && !c2m.KeyLogin);
            var tested = (await (await site.PostAsync("/api/system/mailing/click2mail/test?mode=test", null)).Content.ReadFromJsonAsync<ServiceTestResult>())!;
            Assert.True(tested.Ok);
            Assert.Contains("$25.00", tested.Message);
            // It asked the staging site, signed in as that account.
            Assert.Contains(factory.Click2Mail.Calls, c => c.Host == "stage-rest.click2mail.com" && c.Path.EndsWith("/credit") && c.User == StagingUser);
            Assert.DoesNotContain(factory.Click2Mail.Calls, c => c.Host == "rest.click2mail.com");

            // Stored encrypted, and nothing of a key or password in the audit log.
            var (rows, audit) = await Db(async db => (
                await db.SiteSettings.Where(s => s.Key.StartsWith("lob.mail") || s.Key.StartsWith("click2mail.mail")).Select(s => s.Value).ToListAsync(),
                string.Join("\n", await db.AuditLogs.Where(a => a.Action.StartsWith("Mail")).Select(a => a.Details ?? "").ToListAsync())));
            Assert.Equal(3, rows.Count);
            Assert.All(new[] { LobTestKey, LobLiveKey, StagingPassword, StagingUser }, secret => Assert.DoesNotContain(secret, string.Join("\n", rows) + audit));
            Assert.Contains("LOBK", audit);

            // Now Lob can be chosen, and the choice is audited with both names.
            var chosen = await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"));
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
            Assert.Equal("lob", (await Setup(site)).Service);
            Assert.True(await Db(db => db.AuditLogs.AnyAsync(a => a.Action == "MailServiceChosen" && a.Details!.Contains("PostGrid") && a.Details.Contains("Lob"))));
            // The card designer is told where Lob prints the address, and starts a back from the arrangement that fits it.
            var design = (await owner.GetFromJsonAsync<CardDesignDto>("/api/card-designs/group"))!;
            Assert.Equal(MailServices.For("lob").AddressAreas.Single(), design.AddressAreas.Single());
            Assert.DoesNotContain(design.StandardBack, e => MailingChecks.InTheWay(e, MailServices.For("lob").AddressAreas));

            // Removing an account is audited by its last four characters only.
            Assert.Equal(HttpStatusCode.OK, (await site.DeleteAsync("/api/system/mailing/lob?mode=live")).StatusCode);
            Assert.False((await Setup(site)).Services.Single(s => s.Key == "lob").Live.Configured);
            Assert.True(await Db(db => db.AuditLogs.AnyAsync(a => a.Action == "MailKeyRemoved" && a.Details!.Contains("LIVE"))));
        }
        finally
        {
            await BackToPostGridAsync();
        }
    }

    [Fact]
    public async Task A_card_mailed_by_Lob_is_sent_as_finished_PDFs_and_stays_with_Lob_when_the_service_changes()
    {
        var (owner, site, rid, _) = await SetUpAsync();
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobTestKey))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            var card = await Create(owner, Card(rid, "Lobster"));
            var postGridBefore = factory.Mail.Created;

            var (outcomes, raw) = await Mail(owner, card.Id);
            Assert.True(outcomes.Single() is { Ok: true, Test: true, AlreadyMailed: false, Status: MailStatuses.Ready }, raw);
            Assert.DoesNotMatch(Names, raw);
            Assert.Equal(postGridBefore, factory.Mail.Created);

            // What Lob was sent: the guest and the restaurant, a 4x6 First-Class card, and each side as a PDF of its artwork size.
            var sent = factory.Lob.Postcards.Last();
            Assert.Equal(LobTestKey, sent.Key);
            Assert.Equal("House Lobster", sent.Fields["to[name]"]);
            Assert.Equal("9 Mailer Rd", sent.Fields["to[address_line1]"]);
            Assert.Equal("60431", sent.Fields["to[address_zip]"]);
            Assert.Equal("1 Test St", sent.Fields["from[address_line1]"]);
            Assert.Equal(("4x6", "usps_first_class", "operational"), (sent.Fields["size"], sent.Fields["mail_type"], sent.Fields["use_type"]));
            Assert.Contains($"card{card.Id}-", sent.IdempotencyKey);
            Assert.Equal([(6.25, 4.25)], Pages(sent.Files["front"]));
            Assert.Equal([(6.25, 4.25)], Pages(sent.Files["back"]));
            Assert.All(sent.Files.Values, f => Assert.InRange(f.Length, 2_000, 5_000_000));

            // The card and its send both remember who has it. The group sees neither name.
            var (provider, service) = await Db(async db => ((await db.Comments.FindAsync(card.Id))!.MailProvider, (await db.CardSends.OrderBy(s => s.Id).LastAsync(s => s.CommentId == card.Id)).MailService));
            Assert.Equal(("Lob", "lob"), (provider, service));
            Assert.DoesNotMatch(Names, await (await owner.GetAsync($"/api/comments?ids={card.Id}")).Content.ReadAsStringAsync());
            Assert.DoesNotMatch(Names, await (await owner.GetAsync($"/api/comments/{card.Id}/activity")).Content.ReadAsStringAsync());

            // Mailing it again is not a second card.
            Assert.True((await Mail(owner, card.Id)).Outcomes.Single().AlreadyMailed);
            Assert.Single(factory.Lob.Postcards, p => p.Fields["to[name]"] == "House Lobster");

            // The site goes back to PostGrid. The card is still asked about, and cancelled, at Lob.
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("postgrid"))).StatusCode);
            var setup = await Setup(site);
            Assert.Equal(1, setup.Services.Single(s => s.Key == "lob").CardsWithIt);
            var id = sent.Id;
            Assert.Equal(MailStatuses.Ready, await Status(owner, card.Id));
            factory.Lob.Change(id, send: DateTime.UtcNow.AddMinutes(-5));
            Assert.Equal("printing", await Status(owner, card.Id));
            factory.Lob.Change(id, events: ["Mailed"]);
            Assert.Equal("processed_for_delivery", await Status(owner, card.Id));
            // Lob could not make the artwork: the card is "held up", and the System Administrator is told where.
            factory.Lob.Change(id, events: [], status: "failed");
            Assert.Equal(MailStatuses.Problem, await Status(owner, card.Id));
            Assert.Equal(1, (await Setup(site)).HeldUp);
            var overview = await (await site.GetAsync("/api/system/overview")).Content.ReadAsStringAsync();
            Assert.Contains("held up at Lob", overview);

            // A second card, sent while Lob was the service and cancelled after it no longer is.
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            var second = await Create(owner, Card(rid, "Second"));
            Assert.True((await Mail(owner, second.Id)).Outcomes.Single().Ok);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("postgrid"))).StatusCode);
            var cancel = await owner.PostAsync($"/api/comments/{second.Id}/mail/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            Assert.Contains(factory.Lob.Calls, c => c.Method == "DELETE" && c.Path.EndsWith("/postcards/" + factory.Lob.Postcards.Last().Id));
            // Sent again, it goes to the service in use now.
            Assert.True((await Mail(owner, second.Id)).Outcomes.Single() is { Ok: true, AlreadyMailed: false });
            Assert.Equal(postGridBefore + 1, factory.Mail.Created);
            Assert.Equal("PostGrid", await Db(async db => (await db.Comments.FindAsync(second.Id))!.MailProvider));

            // Lob refusing a card reaches the group without Lob's name, and the card is not marked sent.
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            var refused = await Create(owner, Card(rid, "Nowhere", "1 Nowhere Pl"));
            var (bad, badRaw) = await Mail(owner, refused.Id);
            Assert.True(bad.Single() is { Ok: false, AddressProblem: true }, badRaw);
            Assert.Contains("The mailing service refused", bad.Single().Error);
            Assert.DoesNotMatch(Names, badRaw);
            Assert.Null((await owner.GetFromJsonAsync<PagedResult<CommentSummary>>($"/api/comments?ids={refused.Id}"))!.Items.Single().SentAt);
        }
        finally
        {
            await BackToPostGridAsync();
        }
    }

    [Fact]
    public async Task A_card_mailed_by_Click2Mail_is_one_PDF_on_its_own_sheet_ordered_once_and_paid_from_the_account()
    {
        var (owner, site, rid, _) = await SetUpAsync();
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/click2mail/login", new MailServiceLoginRequest("test", StagingUser, StagingPassword, "Invoice"))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("click2mail"))).StatusCode);
            // Its address area is the widest: the standard back the designer starts from clears it.
            var areas = MailServices.For("click2mail").AddressAreas;
            var design = (await owner.GetFromJsonAsync<CardDesignDto>("/api/card-designs/group"))!;
            Assert.Equal(2, design.AddressAreas.Length);
            Assert.DoesNotContain(design.StandardBack, e => MailingChecks.InTheWay(e, areas));

            var card = await Create(owner, Card(rid, "Clicked"));
            var postGridBefore = factory.Mail.Created;
            factory.Click2Mail.Calls.Clear();
            var (outcomes, raw) = await Mail(owner, card.Id);
            Assert.True(outcomes.Single() is { Ok: true, Test: true, Status: MailStatuses.Ready }, raw);
            Assert.DoesNotMatch(Names, raw);
            Assert.Equal(postGridBefore, factory.Mail.Created);

            // In order: was it made already, the artwork, the address, the job, the order. All on the staging site.
            Assert.All(factory.Click2Mail.Calls, c => Assert.Equal(("stage-rest.click2mail.com", StagingUser), (c.Host, c.User)));
            Assert.Equal(["GET jobs/appSignature", "POST documents", "POST addressLists", "POST jobs", "POST jobs/#/submit"], factory.Click2Mail.Calls.Select(c => c.What));
            var job = factory.Click2Mail.Jobs.Last();
            // One PDF, a page for each side, on Click2Mail's larger sheet, with the address side second.
            Assert.Equal([(6.5, 4.75), (6.5, 4.75)], Pages(job.Pdf));
            Assert.InRange(job.Pdf.Length, 2_000, 5_000_000);
            Assert.Equal(("Postcard 4.25 x 6", "PDF"), (job.Document["documentClass"], job.Document["documentFormat"]));
            Assert.Equal(("9 Mailer Rd", "Clicked", "60431"), (job.Address.Element("Address1")!.Value, job.Address.Element("Lastname")!.Value, job.Address.Element("Postalcode")!.Value));
            Assert.Equal(("Double Sided Postcard", "First Class", "Postcard 4.25 x 6"), (job.Form["layout"], job.Form["mailClass"], job.Form["documentClass"]));
            Assert.Equal("1 Test St", job.Form["rtnaddress1"]);
            Assert.Contains($"card{card.Id}-", job.Form["appSignature"]);
            Assert.Equal("Invoice", job.BillingType);
            Assert.Equal(("Click2Mail", "click2mail"), await Db(async db => ((await db.Comments.FindAsync(card.Id))!.MailProvider, (await db.CardSends.OrderBy(s => s.Id).LastAsync(s => s.CommentId == card.Id)).MailService)));

            // Where it is, in Click2Mail's words and then the site's.
            factory.Click2Mail.Describe(job.Id, "AWAITING_PRODUCTION");
            Assert.Equal(MailStatuses.Ready, await Status(owner, card.Id));
            factory.Click2Mail.Describe(job.Id, "IN_PRODUCTION");
            Assert.Equal("printing", await Status(owner, card.Id));
            // Too late to cancel now: the group is told so without the company's name.
            factory.Click2Mail.RefuseCancel = true;
            var late = await owner.PostAsync($"/api/comments/{card.Id}/mail/cancel", null);
            Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
            Assert.DoesNotMatch(Names, await late.Content.ReadAsStringAsync());
            factory.Click2Mail.RefuseCancel = false;
            factory.Click2Mail.Describe(job.Id, "MAILED");
            Assert.Equal("processed_for_delivery", await Status(owner, card.Id));

            // An address Click2Mail cannot use is the guest's address to correct.
            var nowhere = await Create(owner, Card(rid, "Lost", "1 Nowhere Pl"));
            var (bad, badRaw) = await Mail(owner, nowhere.Id);
            Assert.True(bad.Single() is { Ok: false, AddressProblem: true }, badRaw);
            Assert.DoesNotMatch(Names, badRaw);

            // A card before printing can be cancelled (on an account that pays by invoice), and goes back to "not sent".
            var third = await Create(owner, Card(rid, "Third"));
            Assert.True((await Mail(owner, third.Id)).Outcomes.Single().Ok);
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/comments/{third.Id}/mail/cancel", null)).StatusCode);
            Assert.Null((await owner.GetFromJsonAsync<PagedResult<CommentSummary>>($"/api/comments?ids={third.Id}"))!.Items.Single().SentAt);
        }
        finally
        {
            factory.Click2Mail.RefuseCancel = false;
            await BackToPostGridAsync();
        }
    }

    [Fact]
    public async Task A_Click2Mail_job_that_was_made_but_not_ordered_is_ordered_not_made_twice()
    {
        var house = new FakeClick2Mail { ShortOfCredit = true };
        var mailer = new Click2MailMailer(new HttpClient(house), new Click2MailOptions());
        var account = new MailAccount("a-password", "Saved in the site", null, null) { Service = MailServices.Click2Mail, Username = "real-user", Staging = false, PayWith = "User Credit" };
        var drawn = 0;
        var pdf = Pdf(MailServices.Click2Mail);
        var request = new MailPostcardRequest(
            new MailContact("Pat", "Example", null, "9 Mailer Rd", null, "Joliet", "IL", "60431"), new MailContact(null, null, "Test Culver's", "1 Test St", null, "Joliet", "IL", "60431"),
            "", "", "A card", [])
        { Files = new CardFiles(() => pdf, () => pdf, _ => { drawn++; return pdf; }) };

        // Not enough credit: the job exists at Click2Mail but was never ordered, and the site is told it was refused.
        var refused = await Assert.ThrowsAsync<MailException>(() => mailer.CreatePostcardAsync(account, request, "rf-card7-0"));
        Assert.True(refused.Answered);
        Assert.Contains("credit", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(house.Jobs);
        Assert.Null(house.Jobs.Single().BillingType);
        // Real mailing goes to the real site, never the staging one.
        Assert.All(house.Calls, c => Assert.Equal("rest.click2mail.com", c.Host));

        // The same request again, once there is credit: the same job is ordered, and nothing is uploaded a second time.
        house.ShortOfCredit = false;
        var card = await mailer.CreatePostcardAsync(account, request, "rf-card7-0");
        Assert.Equal((house.Jobs.Single().Id, MailStatuses.Ready, true), (card.Id, card.Status, card.Live));
        Assert.Equal("User Credit", house.Jobs.Single().BillingType);
        Assert.Equal(1, drawn);
        Assert.Equal(1, house.Calls.Count(c => c.What == "POST documents"));

        // And once it is ordered, the same request simply finds it.
        var again = await mailer.CreatePostcardAsync(account, request, "rf-card7-0");
        Assert.Equal(card.Id, again.Id);
        Assert.Equal(1, house.Calls.Count(c => c.What == "POST jobs/#/submit" && c.Ok));
        Assert.Single(house.Jobs);

        // Click2Mail down: nothing is known to have been charged, and the same key may be tried again.
        house.Down = true;
        Assert.False((await Assert.ThrowsAsync<MailException>(() => mailer.CreatePostcardAsync(account, request, "rf-card8-0"))).Answered);
        // It posts no letters from this site.
        await Assert.ThrowsAsync<MailException>(() => mailer.CreateLetterAsync(account, new MailLetterRequest(request.To, request.From, "<p>Bill</p>", "Bill", []), "rf-bill-1"));
    }

    [Fact]
    public void Each_mail_houses_words_for_where_a_card_is_become_the_sites_own()
    {
        var account = new MailAccount(LobTestKey, "Saved in the site", null, null) { Service = MailServices.Lob };
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        string Lob(string json) => LobMailer.Read(JsonDocument.Parse(json).RootElement, account, now).Status;
        Assert.Equal(MailStatuses.Ready, Lob("""{"id":"psc_1","status":"processed","send_date":"2026-12-05T16:00:00.000Z","tracking_events":[]}"""));
        Assert.Equal("printing", Lob("""{"id":"psc_1","status":"rendered","send_date":"2026-12-05T08:00:00.000Z","tracking_events":[]}"""));
        Assert.Equal("processed_for_delivery", Lob("""{"id":"psc_1","send_date":"2026-12-01T08:00:00.000Z","tracking_events":[{"name":"Mailed"},{"name":"In Transit"}]}"""));
        Assert.Equal("completed", Lob("""{"id":"psc_1","send_date":"2026-12-01T08:00:00.000Z","tracking_events":[{"name":"Mailed"},{"name":"Delivered"}]}"""));
        Assert.Equal(MailStatuses.Problem, Lob("""{"id":"psc_1","status":"failed","send_date":"2026-12-05T16:00:00.000Z"}"""));
        Assert.Equal(MailStatuses.Cancelled, Lob("""{"id":"psc_1","deleted":true,"send_date":"2026-12-05T16:00:00.000Z"}"""));
        var read = LobMailer.Read(JsonDocument.Parse("""{"id":"psc_9","url":"https://lob-assets.test/psc_9.pdf","send_date":"2026-12-05T16:00:00.000Z"}""").RootElement, account, now);
        Assert.Equal(("psc_9", false, "https://lob-assets.test/psc_9.pdf", "2026-12-05"), (read.Id, read.Live, read.PreviewUrl, read.SendDate));
        Assert.Throws<MailException>(() => LobMailer.Read(JsonDocument.Parse("{}").RootElement, account, now));

        Assert.Equal(MailStatuses.Ready, Click2MailMailer.StatusOf("ORDER_SUBMITTED"));
        Assert.Equal(MailStatuses.Ready, Click2MailMailer.StatusOf("Awaiting Production"));
        Assert.Equal("printing", Click2MailMailer.StatusOf("IN_PRODUCTION"));
        Assert.Equal("processed_for_delivery", Click2MailMailer.StatusOf("Mailed"));
        Assert.Equal(MailStatuses.Problem, Click2MailMailer.StatusOf("ON_HOLD"));
        Assert.Equal(MailStatuses.Problem, Click2MailMailer.StatusOf("ERROR"));
        Assert.Equal(MailStatuses.Cancelled, Click2MailMailer.StatusOf("CANCELLED"));

        // A card remembers its mail house by name; an older card that names none was PostGrid's.
        Assert.Equal(("postgrid", "postgrid", "lob", "click2mail"), (MailServices.For(null).Key, MailServices.For("PostGrid").Key, MailServices.For("Lob").Key, MailServices.For("click2mail").Key));
        Assert.False(MailServices.IsKnown("letterstream"));

        // Whatever a mail house says reaches a group without its name.
        foreach (var said in new[]
                 {
                     "Lob refused it (422: address is invalid).", "Click2Mail's staging site accepted the account.", "Look in the Lob dashboard for the reason.",
                     "Click2Mail refused the cancellation: too late. It cancels a card only before printing starts.", "PostGrid could not be reached."
                 })
        {
            var forGroup = MailStatuses.ForClients(said);
            Assert.DoesNotMatch(Names, forGroup);
            Assert.Contains("mailing service", forGroup, StringComparison.OrdinalIgnoreCase);
        }
        // A word that only contains a company's letters is left alone.
        Assert.Equal("Global lobby", MailStatuses.ForClients("Global lobby"));
    }

    [Fact]
    public void Every_standard_back_keeps_out_of_its_mail_houses_address_area_and_each_house_gets_its_own_sheet()
    {
        foreach (var house in MailServices.All.Select(MailServices.For))
        {
            // The classic back, with the longest small print and offer a card can carry.
            foreach (var layout in new[] { CardElements.StandardBack(house.Key), CardElements.StandardBack(house.Key, 420, 200) })
            {
                Assert.All(layout, e => Assert.False(MailingChecks.InTheWay(e, house.AddressAreas), $"{house.Name}: {e.Id} is in the address area"));
                Assert.All(layout, e => Assert.True(e.X >= .125 && e.Y >= .125 && e.X + e.W <= CardElements.CardWidth - .125, $"{house.Name}: {e.Id} is too near the card's edge"));
            }
            // The plain coupon box and its QR code, given on the artwork (an eighth of an inch more than on the card).
            var box = PostGridCardDesign.SimpleBox(house.NarrowBack);
            var (qx, qy) = PostGridCardDesign.SimpleQr(house.NarrowBack);
            Assert.DoesNotContain(house.AddressAreas, a => a.Touches(box.X - .125, box.Y - .125, box.W, box.H));
            Assert.DoesNotContain(house.AddressAreas, a => a.Touches(qx - .125, qy - .125, 1.1, .72));
            // Every area is on the card.
            Assert.All(house.AddressAreas, a => Assert.True(a.X >= 0 && a.Y >= 0 && a.X + a.W <= 6.001 && a.Y + a.H <= 4.001));

            if (!house.SendsFiles) continue;
            foreach (var style in new[] { CardBacks.Classic, CardBacks.Simple })
            {
                var pdf = Pdf(house.Key, style);
                Assert.Equal([(house.Sheet.Width, house.Sheet.Height), (house.Sheet.Width, house.Sheet.Height)], Pages(pdf));
            }
        }
        // A long offer or small print is printed smaller in the narrow column rather than run on.
        Assert.True(CardElements.NarrowOfferSize(30) > CardElements.NarrowOfferSize(70) && CardElements.NarrowOfferSize(70) > CardElements.NarrowOfferSize(190));
        Assert.True(CardElements.NarrowLegalSize(230) > CardElements.NarrowLegalSize(420));
        // A back a group laid out for one service's area is noticed when it reaches into another's.
        var wide = CardElements.ClassicBack();
        Assert.DoesNotContain(wide, e => MailingChecks.InTheWay(e, MailServices.For("postgrid").AddressAreas));
        Assert.Contains(wide, e => MailingChecks.InTheWay(e, MailServices.For("lob").AddressAreas));
        Assert.Contains(wide, e => MailingChecks.InTheWay(e, MailServices.For("click2mail").AddressAreas));
    }

    [Fact]
    public async Task What_the_post_office_says_about_a_card_is_read_from_each_mail_house()
    {
        // PostGrid passes on the barcode's status, its day and the zip code it was scanned in.
        var postGrid = PostGridMailer.Read(JsonDocument.Parse("""{"id":"postcard_1","status":"processed_for_delivery","live":true,"imbStatus":"out_for_delivery","imbDate":"2026-12-13T18:20:00.000Z","imbZIPCode":"53711"}""").RootElement);
        Assert.Equal(new MailTrack("Out for delivery", "ZIP 53711", new DateOnly(2026, 12, 13)), postGrid.Track);
        Assert.Equal("Returned to sender", PostGridMailer.Read(JsonDocument.Parse("""{"id":"postcard_1","status":"completed","imbStatus":"returned_to_sender"}""").RootElement).Track!.Status);
        Assert.Null(PostGridMailer.Read(JsonDocument.Parse("""{"id":"postcard_1","status":"printing","imbStatus":null}""").RootElement).Track);

        // Lob lists every scan: the latest one counts, whatever order they come in. Early in the morning in UTC is still the day before here.
        var lobAccount = new MailAccount(LobLiveKey, "Saved in the site", null, null) { Service = MailServices.Lob };
        var lob = LobMailer.Read(JsonDocument.Parse("""
            {"id":"psc_1","send_date":"2026-12-01T08:00:00.000Z","tracking_events":[
              {"name":"In Local Area","time":"2026-12-13T02:10:00.000Z","location":"53711"},
              {"name":"Mailed","time":"2026-12-09T15:00:00.000Z","location":null},
              {"name":"In Transit","time":"2026-12-10T15:00:00.000Z","location":"60290"}]}
            """).RootElement, lobAccount);
        Assert.Equal(("processed_for_delivery", new MailTrack("In Local Area", "ZIP 53711", new DateOnly(2026, 12, 12))), (lob.Status, lob.Track));
        Assert.Null(LobMailer.Read(JsonDocument.Parse("""{"id":"psc_1","send_date":"2026-12-01T08:00:00.000Z","tracking_events":[]}""").RootElement, lobAccount).Track);
        Assert.Null(LobMailer.Read(JsonDocument.Parse("""{"id":"psc_1","deleted":true,"send_date":"2026-12-01T08:00:00.000Z","tracking_events":[{"name":"Mailed"}]}""").RootElement, lobAccount).Track);

        // Click2Mail does not publish what its tracking answer looks like, so it is read by what its parts are called.
        MailTrack? C2M(string xml) => Click2MailMailer.ReadTracking(XElement.Parse(xml));
        Assert.Equal(new MailTrack("Arrived at Recipient PO", "MADISON, WI", new DateOnly(2026, 12, 14)), C2M("""
            <job><id>311</id><status>0</status><description>Success</description><tracking>
              <barCode>0040012345678901234567890123456</barCode><status>Arrived at Recipient PO</status><dateTime>12/14/2026</dateTime><statusLocation>MADISON, WI</statusLocation>
            </tracking></job>
            """));
        // Several scans of the one card: the latest. Other spellings of the same parts are understood too.
        Assert.Equal(new MailTrack("Out for Delivery", "MADISON, WI", new DateOnly(2026, 12, 15)), C2M("""
            <tracking><status>0</status><description>Success</description>
              <trackingDetail><imbBarcode>0040</imbBarcode><eventDescription>Out for Delivery</eventDescription><eventDate>2026-12-15 07:12:00</eventDate><city>MADISON</city><state>WI</state></trackingDetail>
              <trackingDetail><imbBarcode>0040</imbBarcode><eventDescription>Accepted at USPS Origin Facility</eventDescription><eventDate>2026-12-11 21:40:00</eventDate><city>CHICAGO</city><state>IL</state></trackingDetail>
            </tracking>
            """));
        // A piece with no barcode given is still read, by its status with a place or a day.
        Assert.Equal(new MailTrack("In Transit", "CHICAGO, IL", new DateOnly(2026, 12, 11)), C2M("""
            <job><status>0</status><description>Success</description><mailPiece><recipient>Pat Example</recipient><status>In Transit</status><lastUpdate>12/11/2026</lastUpdate><eventLocation>CHICAGO, IL</eventLocation></mailPiece></job>
            """));
        // Its own "0, Success" is its answer code, not a scan; and an answer with nothing in it says nothing.
        Assert.Null(C2M("<job><id>311</id><status>0</status><description>Success</description></job>"));
        Assert.Null(C2M("<job><id>311</id><status>0</status><description>Success</description><tracking><barCode>0040</barCode><status>0</status></tracking></job>"));

        // It is only asked once a real card is in the mail, and the card's status stands when it has nothing to say.
        var house = new FakeClick2Mail();
        var mailer = new Click2MailMailer(new HttpClient(house), new Click2MailOptions());
        var real = new MailAccount("a-password", "Saved in the site", null, null) { Service = MailServices.Click2Mail, Username = "real-user", Staging = false, PayWith = "User Credit" };
        var staging = real with { Staging = true };
        var pdf = Pdf(MailServices.Click2Mail);
        var request = new MailPostcardRequest(
            new MailContact("Pat", "Example", null, "9 Mailer Rd", null, "Joliet", "IL", "60431"), new MailContact(null, null, "Test Culver's", "1 Test St", null, "Joliet", "IL", "60431"),
            "", "", "A card", [])
        { Files = new CardFiles(() => pdf, () => pdf, _ => pdf) };
        var id = (await mailer.CreatePostcardAsync(real, request, "rf-card8-0")).Id;
        bool AskedForTracking() => house.Calls.Any(c => c.What == "GET jobs/#/tracking");
        Assert.True(await mailer.GetPostcardAsync(real, id) is { Status: MailStatuses.Ready, Track: null } && !AskedForTracking());
        house.Describe(id, "MAILED");
        Assert.True(await mailer.GetPostcardAsync(staging, id) is { Status: "processed_for_delivery", Track: null } && !AskedForTracking());
        Assert.True(await mailer.GetPostcardAsync(real, id) is { Status: "processed_for_delivery", Track: null } && AskedForTracking());
        house.Tracking[id] = "<job><status>0</status><description>Success</description><tracking><barCode>0040</barCode><status>Arrived at Recipient PO</status><dateTime>12/14/2026</dateTime><statusLocation>MADISON, WI</statusLocation></tracking></job>";
        Assert.Equal(new MailTrack("Arrived at Recipient PO", "MADISON, WI", new DateOnly(2026, 12, 14)), (await mailer.GetPostcardAsync(real, id)).Track);
        var asked = house.Calls.Last(c => c.What == "GET jobs/#/tracking");
        Assert.Equal(("rest.click2mail.com", $"/molpro/jobs/{id}/tracking"), (asked.Host, asked.Path));

        // A card sent back, or sent on somewhere else, is trouble; one on its way is not.
        Assert.All(new[] { "Returned to Sender", "Return to sender processed", "Re-routed", "Rerouted", "Forwarded", "Undeliverable as addressed" }, s => Assert.True(MailTracking.Trouble(s)));
        Assert.All(new[] { "Arrived at Recipient PO", "In Transit", "Out for delivery", "Delivered", null }, s => Assert.False(MailTracking.Trouble(s)));
        // "Delivered" is the post office's word: it becomes the card's status, whichever company mailed it, and never for a test order.
        Assert.All(new[] { "Delivered", "USPS Indicated Delivered", "Delivered, Front Door" }, s => Assert.True(MailTracking.Delivered(s)));
        Assert.All(new[] { "Out for delivery", "Processed for Delivery", "Undeliverable as addressed", "Not delivered", "Delivery attempted", "Delivered to sender: returned", null }, s => Assert.False(MailTracking.Delivered(s)));
        MailedPostcard Said(string status, string? scan) => new("job1", status, true, null, null) { Track = scan is null ? null : new MailTrack(scan, "POSEN, IL, 60469", new DateOnly(2026, 12, 12)) };
        var mailed = new GuestComment { MailId = "job1", MailStatus = "processed_for_delivery" };
        Assert.True(SendHistory.Note(mailed, Said("processed_for_delivery", "USPS Indicated Delivered")) && mailed.MailStatus == MailStatuses.Delivered);
        // It stays delivered when there is no scan to pass on the next time, and nothing is reported as changed.
        Assert.True(!SendHistory.Note(mailed, Said("processed_for_delivery", null)) && mailed.MailStatus == MailStatuses.Delivered);
        Assert.True(!SendHistory.Note(mailed, Said("completed", "USPS Indicated Delivered")) && mailed.MailStatus == MailStatuses.Delivered);
        Assert.True(MailStatuses.InTheMail(MailStatuses.Delivered) && MailStatusRefresher.IsFinal(MailStatuses.Delivered));
        var onItsWay = new GuestComment { MailId = "job1", MailStatus = "processed_for_delivery" };
        Assert.True(SendHistory.Note(onItsWay, Said("processed_for_delivery", "Out for delivery")) && onItsWay.MailStatus == "processed_for_delivery");
        var testOrder = new GuestComment { MailId = "job1", MailStatus = "processed_for_delivery", MailTest = true };
        Assert.True(!SendHistory.Note(testOrder, Said("processed_for_delivery", "Delivered")) && testOrder.MailStatus == "processed_for_delivery" && testOrder.TrackStatus is null);
        var calledOff = new GuestComment { MailId = "job1", MailStatus = MailStatuses.Ready };
        Assert.True(SendHistory.Note(calledOff, Said(MailStatuses.Cancelled, "Delivered")) && calledOff.MailStatus == MailStatuses.Cancelled);

        // What is kept is one tidy line, and what a group reads never names a company.
        Assert.Equal(new MailTrack("In Transit", "ZIP 60290", null), MailTracking.Of("  In\n Transit ", " ZIP 60290 ", null));
        Assert.Null(MailTracking.Of("  ", "MADISON, WI", new DateOnly(2026, 12, 14)));
        Assert.Equal("POSEN, IL, 60469", MailTracking.Of("USPS Indicated Delivered", "POSEN,IL,60469", null)!.Place);
        Assert.Equal(80, MailTracking.Of(new string('x', 500), null, null)!.Status.Length);
        Assert.Equal(new MailTrackDto("Returned to the mailing service", "The mailing service's plant", new DateOnly(2026, 12, 14), true), MailTrackDto.From("Returned to Lob", "Click2Mail's plant", new DateOnly(2026, 12, 14)));
        Assert.Null(MailTrackDto.From(null, "MADISON, WI", null));
    }

    [Fact]
    public async Task The_post_offices_scans_show_on_a_mailed_card_for_the_group_and_in_Mailing_History()
    {
        var (owner, site, rid, groupId) = await SetUpAsync();
        var cardId = 0;
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobTestKey))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobLiveKey))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            var card = await Create(owner, Card(rid, "Tracked"));
            cardId = card.Id;
            Assert.True((await Mail(owner, card.Id)).Outcomes.Single().Ok);
            var lobId = factory.Lob.Postcards.Last().Id;

            async Task<MailStatusDto> Check() => (await (await owner.PostAsJsonAsync("/api/comments/mail/status", new CardIdsRequest([card.Id]))).Content.ReadFromJsonAsync<List<MailStatusDto>>())!.Single();
            async Task<(CommentSummary Card, string Raw)> Seen()
            {
                var raw = await (await owner.GetAsync($"/api/comments?ids={card.Id}")).Content.ReadAsStringAsync();
                return (JsonSerializer.Deserialize<PagedResult<CommentSummary>>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Items.Single(), raw);
            }
            Task<MailHistoryPage> History(string query) => site.GetFromJsonAsync<MailHistoryPage>("/api/system/mailing/history?search=Tracked&" + query)!;

            // A test order is never printed or mailed, so whatever comes back about it, the post office has said nothing.
            factory.Lob.Change(lobId, events: ["Mailed|2026-12-09T15:00:00.000Z|"]);
            Assert.True(await Check() is { Status: "processed_for_delivery", Track: null });
            Assert.Null((await Seen()).Card.Track);
            Assert.Equal(0, (await History("tracking=any")).Total);

            // The same card as a real order (the tests cannot place one): now its scans are kept.
            await Db(async db =>
            {
                (await db.Comments.FindAsync(card.Id))!.MailTest = false;
                foreach (var s in await db.CardSends.Where(s => s.CommentId == card.Id).ToListAsync()) s.Test = false;
                return await db.SaveChangesAsync();
            });
            Assert.Equal(1, (await History("tracking=none")).Total);
            factory.Lob.Change(lobId, events: ["Mailed|2026-12-09T15:00:00.000Z|", "In Local Area|2026-12-12T15:00:00.000Z|53711"]);
            var local = new MailTrackDto("In Local Area", "ZIP 53711", new DateOnly(2026, 12, 12), false);
            Assert.Equal(local, (await Check()).Track);
            var (seen, raw) = await Seen();
            Assert.True(seen.Track == local && seen.InMailAt is not null && seen.MailStatus == "processed_for_delivery");
            Assert.DoesNotMatch(Names, raw);
            var sendsRaw = await (await owner.GetAsync($"/api/comments/{card.Id}/sends")).Content.ReadAsStringAsync();
            Assert.Equal(local, JsonSerializer.Deserialize<List<CardSendDto>>(sendsRaw, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Single().Track);
            Assert.DoesNotMatch(Names, sendsRaw);
            // The group's download says it too.
            var groupCsv = await (await owner.GetAsync($"/api/comments/export?restaurantId={rid}")).Content.ReadAsStringAsync();
            Assert.Contains("USPS: In Local Area (ZIP 53711) 2026-12-12", groupCsv);

            // Mailing History shows it on the row and in its download, and can be narrowed by it.
            var row = (await History("tracking=any")).Items.Single();
            Assert.True(row.Track == local && row.Platform == "Lob" && !row.Test);
            Assert.Equal(0, (await History("tracking=none")).Total);
            Assert.Equal(0, (await History("tracking=trouble")).Total);
            var csv = await (await site.GetAsync("/api/system/mailing/history/export?search=Tracked")).Content.ReadAsStringAsync();
            Assert.Contains("Mailing Platform,Status,USPS Tracking,Tracking Place,Tracking Day,", csv);
            Assert.Contains("Lob,Handed to USPS,In Local Area,ZIP 53711,2026-12-12,", csv);
            Assert.DoesNotContain("returned or re-routed", await (await site.GetAsync("/api/system/overview")).Content.ReadAsStringAsync());

            // The post office sends it back. The half-hourly round (here: "Check statuses now") picks it up, though the card's own status has not changed.
            factory.Lob.Change(lobId, events: ["Mailed|2026-12-09T15:00:00.000Z|", "In Local Area|2026-12-12T15:00:00.000Z|53711", "Returned to Sender|2026-12-14T15:00:00.000Z|60431"]);
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("/api/system/mailing/history/refresh", null)).StatusCode);
            var back = new MailTrackDto("Returned to Sender", "ZIP 60431", new DateOnly(2026, 12, 14), true);
            Assert.Equal(back, (await History("tracking=trouble")).Items.Single().Track);
            Assert.Equal(back, (await Seen()).Card.Track);
            // The System Administrator is told, with the way to the cards.
            var overview = await (await site.GetAsync("/api/system/overview")).Content.ReadAsStringAsync();
            Assert.Contains("The post office returned or re-routed 1 mailed card", overview);
            Assert.Contains("/mailing-history?tracking=trouble", overview);
            // Sending is still not replying, and the day it went into the mail is noted once.
            var after = await Db(async db => (await db.Comments.FindAsync(card.Id))!);
            Assert.False(after.Responded);
            Assert.Equal(seen.InMailAt!.Value.ToString("yyyy-MM-dd HH:mm:ss"), after.InMailAt!.Value.ToString("yyyy-MM-dd HH:mm:ss"));
            // A removed comment keeps what the post office said in its audit row.
            Assert.True((await owner.DeleteAsync($"/api/comments/{card.Id}")).IsSuccessStatusCode);
            var removed = await Db(db => db.AuditLogs.Where(a => a.Action == "CommentDeleted" && a.EntityId == card.Id.ToString()).Select(a => a.Details).SingleAsync());
            Assert.Contains("Returned to Sender (ZIP 60431) 2026-12-14", removed);
        }
        finally
        {
            // Not left as a real card in trouble for the other tests to count or bill.
            await Db(async db =>
            {
                foreach (var c in await db.Comments.IgnoreQueryFilters().Where(c => c.Id == cardId).ToListAsync())
                    (c.MailStatus, c.MailTest, c.TrackStatus, c.TrackPlace, c.TrackOn) = (MailStatuses.Cancelled, true, null, null, null);
                foreach (var s in await db.CardSends.IgnoreQueryFilters().Where(s => s.CommentId == cardId).ToListAsync())
                    (s.MailStatus, s.Test, s.TrackStatus, s.TrackPlace, s.TrackOn) = (MailStatuses.Cancelled, true, null, null, null);
                return await db.SaveChangesAsync();
            });
            await BackToPostGridAsync();
        }
    }

    [Fact]
    public async Task The_System_Administrator_sees_every_card_sent_to_a_mail_house_and_nobody_else_does()
    {
        var (owner, site, rid, groupId) = await SetUpAsync();
        try
        {
            // One card with PostGrid, then three with Lob: one that goes, one Lob refuses, one cancelled and then removed.
            var post = await Create(owner, Card(rid, "Histpost"));
            Assert.True((await Mail(owner, post.Id)).Outcomes.Single().Ok);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/lob/key", new MailServiceKeyRequest(LobTestKey))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await site.PutAsJsonAsync("/api/system/mailing/service", new MailServiceChoiceRequest("lob"))).StatusCode);
            var lob = await Create(owner, Card(rid, "Histlob"));
            Assert.True((await Mail(owner, lob.Id)).Outcomes.Single().Ok);
            var lobId = factory.Lob.Postcards.Last().Id;
            var nowhere = await Create(owner, Card(rid, "Histnowhere", "1 Nowhere Pl"));
            Assert.False((await Mail(owner, nowhere.Id)).Outcomes.Single().Ok);
            var gone = await Create(owner, Card(rid, "Histgone"));
            Assert.True((await Mail(owner, gone.Id)).Outcomes.Single().Ok);
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/comments/{gone.Id}/mail/cancel", null)).StatusCode);
            Assert.True((await owner.DeleteAsync($"/api/comments/{gone.Id}")).IsSuccessStatusCode);

            // Nobody inside a group may read it, download it or set the checking off.
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/mailing/history")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/mailing/history/export")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync("/api/system/mailing/history/refresh", null)).StatusCode);

            var (group, restaurant) = await Db(async db => ((await db.Groups.FindAsync(groupId))!.Name, (await db.Restaurants.FindAsync(rid))!.Name));
            Task<MailHistoryPage> History(string query) => site.GetFromJsonAsync<MailHistoryPage>("/api/system/mailing/history?search=Hist&" + query)!;

            // Everything asked for is on each row: the group, the restaurant, when, the guest, where it stands and who has it.
            var all = await History($"restaurantId={rid}");
            Assert.Equal(4, all.Total);
            Assert.All(all.Items, r => Assert.True(r.Group == group && r.GroupId == groupId && r.Restaurant == restaurant && r.RestaurantId == rid && r.Test && r.At > DateTime.UtcNow.AddMinutes(-10), r.ToString()));
            MailHistoryRow Row(MailHistoryPage page, string last) => page.Items.Single(r => r.Guest == "House " + last);
            Assert.All(all.Items, r => Assert.Equal("a free ButterBurger value basket", r.Offer));
            // The search finds a card by its offer as well as by its guest.
            Assert.True((await site.GetFromJsonAsync<MailHistoryPage>($"/api/system/mailing/history?search=value%20basket&restaurantId={rid}"))!.Total >= 4);
            Assert.Equal(0, (await site.GetFromJsonAsync<MailHistoryPage>($"/api/system/mailing/history?search=no%20such%20offer&restaurantId={rid}"))!.Total);
            Assert.True(Row(all, "Histpost") is { Platform: "PostGrid", Service: "postgrid", Status: MailStatuses.Ready, Removed: false, Address: "9 Mailer Rd, Joliet, IL 60431", BilledCents: 0 });
            Assert.True(Row(all, "Histlob") is { Platform: "Lob", Service: "lob", Status: MailStatuses.Ready, Removed: false, Error: null } l && l.Reference == lobId);
            Assert.True(Row(all, "Histnowhere") is { Platform: "Lob", Status: "refused", Reference: null } n && n.Error!.Contains("refused"));
            // A removed comment was still mailed for: it stays in the history, marked.
            Assert.True(Row(all, "Histgone") is { Platform: "Lob", Status: MailStatuses.Cancelled, Removed: true });
            // Newest first.
            Assert.Equal(all.Items.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Select(r => r.Id), all.Items.Select(r => r.Id));
            Assert.Equal([("Lob", 3), ("PostGrid", 1)], all.ByPlatform.Select(c => (c.Name, c.Count)));
            Assert.Equal(2, all.ByStatus.Single(c => c.Name == MailStatuses.Ready).Count);
            Assert.Equal(1, all.ByStatus.Single(c => c.Name == "refused").Count);
            Assert.Equal(1, all.ByStatus.Single(c => c.Name == MailStatuses.Cancelled).Count);

            // Each filter narrows it.
            Assert.Equal(["House Histpost"], (await History("service=postgrid")).Items.Select(r => r.Guest));
            Assert.Equal(3, (await History($"service=lob&groupId={groupId}")).Total);
            Assert.Equal(["House Histnowhere"], (await History("status=refused")).Items.Select(r => r.Guest));
            Assert.Equal(["House Histgone"], (await History("status=cancelled")).Items.Select(r => r.Guest));
            Assert.Equal(2, (await History("status=ready")).Total);
            Assert.Equal(4, (await History("kind=test")).Total);
            Assert.Equal(0, (await History("kind=real")).Total);
            Assert.Equal(0, (await History($"groupId={groupId + 9999}")).Total);
            var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
            Assert.Equal(0, (await History($"from={tomorrow:yyyy-MM-dd}")).Total);
            Assert.Equal(4, (await History($"from={tomorrow.AddDays(-2):yyyy-MM-dd}&to={tomorrow:yyyy-MM-dd}")).Total);
            var paged = await History("pageSize=1&page=2");
            Assert.True(paged is { Total: 4, Page: 2, PageSize: 1 } && paged.Items.Single().Id == all.Items[1].Id);
            Assert.Equal(1, (await site.GetFromJsonAsync<MailHistoryPage>("/api/system/mailing/history?search=Histlob"))!.Total);

            // Lob moves the card on. "Check statuses now" asks straight away and the history follows.
            factory.Lob.Change(lobId, events: ["Mailed"]);
            var checkedNow = await site.PostAsync("/api/system/mailing/history/refresh", null);
            Assert.Equal(HttpStatusCode.OK, checkedNow.StatusCode);
            Assert.True(JsonDocument.Parse(await checkedNow.Content.ReadAsStringAsync()).RootElement.GetProperty("changed").GetInt32() >= 1);
            var moved = Row(await History("service=lob"), "Histlob");
            // A test order is never noted as being in the mail.
            Assert.True(moved is { Status: "processed_for_delivery", InMailAt: null } && moved.StatusCheckedAt is not null);

            // The download has the same rows, and its audit row says what was looked for, not who the guests are.
            var export = await site.GetAsync($"/api/system/mailing/history/export?search=Hist&restaurantId={rid}");
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            Assert.Equal("text/csv", export.Content.Headers.ContentType!.MediaType);
            var csv = await export.Content.ReadAsStringAsync();
            Assert.Contains("Submitted (UTC),Investment Group,Restaurant,Guest,Offer,Mailing Platform,Status,USPS Tracking,Tracking Place,Tracking Day,", csv);
            Assert.Equal(5, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.Contains("House Histlob", csv);
            Assert.Contains("Lob,Handed to USPS,,,,Yes", csv);
            Assert.Contains("PostGrid,Waiting to print,,,,Yes", csv);
            Assert.Contains("Refused", csv);
            var audit = await Db(db => db.AuditLogs.Where(a => a.Action == "MailingHistoryExported" || a.Action == "MailingStatusesChecked").OrderBy(a => a.Id).Select(a => a.Action + " " + a.Details).ToListAsync());
            Assert.Contains(audit, a => a.StartsWith("MailingStatusesChecked"));
            var exported = audit.Last(a => a.StartsWith("MailingHistoryExported"));
            Assert.Contains("\"rows\":4", exported.Replace(" ", ""));
            Assert.DoesNotContain("House", exported);
            Assert.DoesNotContain("Histlob", exported);
            Assert.DoesNotContain("Mailer Rd", exported);
        }
        finally
        {
            // These cards are not left on their way with a mail house for the other tests to count.
            await Db(async db =>
            {
                foreach (var c in await db.Comments.IgnoreQueryFilters().Where(c => c.GuestLastName.StartsWith("Hist") && c.MailId != null).ToListAsync()) c.MailStatus = MailStatuses.Cancelled;
                return await db.SaveChangesAsync();
            });
            await BackToPostGridAsync();
        }
    }

    /// <summary>Both sides of a sample card drawn for a mail house, with no pictures uploaded.</summary>
    private static byte[] Pdf(string service, string backStyle = CardBacks.Classic)
    {
        var c = new GuestComment { GuestFirstName = "Pat", GuestLastName = "Example", CouponOffer = "a free ButterBurger value basket", DateIssued = new DateOnly(2026, 12, 5), ExpiresOn = new DateOnly(2027, 6, 5), AuthorizedBy = "M. Smith" };
        var r = new Restaurant { Name = "Test Culver's", State = "IL", StreetAddress = "1 Test St", City = "Joliet", Zip = "60431" };
        var look = CardLook.Plain("#005596") with { MailService = service, BackStyle = backStyle, BackMessage = "Thank you for telling us." };
        return CardPdf.Draw(look, c, r, 6, "#005596", "https://nextoneonus.test/v/AbCdEfGh", MailServices.For(service).Sheet, new Dictionary<string, byte[]>());
    }
}

/// <summary>
/// Stands in for Lob's API. A key containing "bad" is refused; an address on "Nowhere" is turned down, as Lob turns
/// down one it cannot deliver to. Like Lob, a repeated Idempotency-Key returns the first card.
/// </summary>
public class FakeLob : HttpMessageHandler
{
    public record Postcard(string Id, string Key, Dictionary<string, string> Fields, Dictionary<string, byte[]> Files, string IdempotencyKey);
    private readonly Dictionary<string, (DateTime Send, string[] Events, string Status, bool Deleted)> _state = [];
    private readonly Dictionary<string, string> _byIdempotencyKey = [];
    public List<Postcard> Postcards { get; } = [];
    public List<(string Method, string Path)> Calls { get; } = [];

    /// <summary>Moves a card along, as Lob does: its send date passes, tracking events arrive, or its artwork fails.</summary>
    public void Change(string id, DateTime? send = null, string[]? events = null, string? status = null)
    {
        lock (Calls)
        {
            var now = _state[id];
            _state[id] = (send ?? now.Send, events ?? now.Events, status ?? now.Status, now.Deleted);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var key = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization?.Parameter ?? "")).TrimEnd(':');
        var path = request.RequestUri!.AbsolutePath;
        var fields = new Dictionary<string, string>();
        var files = new Dictionary<string, byte[]>();
        if (request.Content is MultipartFormDataContent form)
            foreach (var part in form)
            {
                var name = part.Headers.ContentDisposition!.Name!.Trim('"');
                if (part.Headers.ContentDisposition.FileName is null) fields[name] = await part.ReadAsStringAsync(ct);
                else files[name] = await part.ReadAsByteArrayAsync(ct);
            }
        lock (Calls)
        {
            Calls.Add((request.Method.Method, path));
            if (request.RequestUri.Host != "api.lob.com") return Json(HttpStatusCode.NotFound, """{"error":{"message":"not Lob","status_code":404}}""");
            if (key.Contains("bad") || !(key.StartsWith("test_") || key.StartsWith("live_")))
                return Json(HttpStatusCode.Unauthorized, """{"error":{"message":"Your API key is not valid.","status_code":401}}""");
            if (request.Method == HttpMethod.Get && path == "/v1/postcards") return Json(HttpStatusCode.OK, """{"data":[],"object":"list","count":0}""");
            if (request.Method == HttpMethod.Post && path == "/v1/postcards")
            {
                var idem = request.Headers.GetValues("Idempotency-Key").Single();
                if (_byIdempotencyKey.TryGetValue(idem, out var seen)) return Json(HttpStatusCode.OK, Card(seen));
                if (fields.GetValueOrDefault("to[address_line1]", "").Contains("Nowhere"))
                    return Json(HttpStatusCode.UnprocessableEntity, """{"error":{"message":"address is undeliverable","status_code":422,"code":"failed_deliverability_strictness"}}""");
                if (!files.ContainsKey("front") || !files.ContainsKey("back")) return Json(HttpStatusCode.UnprocessableEntity, """{"error":{"message":"front and back are required","status_code":422}}""");
                var id = $"psc_test{Postcards.Count + 1:000}";
                Postcards.Add(new Postcard(id, key, fields, files, idem));
                _byIdempotencyKey[idem] = id;
                _state[id] = (DateTime.UtcNow.AddHours(4), [], "processed", false);
                return Json(HttpStatusCode.OK, Card(id));
            }
            if (request.Method == HttpMethod.Post && path == "/v1/letters") return Json(HttpStatusCode.OK, """{"id":"ltr_test001","send_date":"2099-01-01T00:00:00.000Z"}""");
            var one = path.StartsWith("/v1/postcards/") ? path["/v1/postcards/".Length..] : null;
            if (one is null || !_state.ContainsKey(one)) return Json(HttpStatusCode.NotFound, """{"error":{"message":"postcard not found","status_code":404}}""");
            if (request.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, Card(one));
            if (request.Method == HttpMethod.Delete)
            {
                var now = _state[one];
                if (now.Send <= DateTime.UtcNow) return Json(HttpStatusCode.UnprocessableEntity, """{"error":{"message":"postcard has already been sent to production","status_code":422}}""");
                _state[one] = now with { Deleted = true };
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { id = one, deleted = true }));
            }
            return Json(HttpStatusCode.MethodNotAllowed, "{}");
        }
    }

    private string Card(string id)
    {
        var s = _state[id];
        return JsonSerializer.Serialize(new
        {
            id, url = $"https://lob-assets.test/{id}.pdf", send_date = s.Send.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), status = s.Status, deleted = s.Deleted,
            // An event may carry its time and zip code: "In Local Area|2026-12-12T15:00:00.000Z|53711".
            tracking_events = s.Events.Select(e => e.Split('|')).Select(e => new { name = e[0], time = e.ElementAtOrDefault(1), location = e.ElementAtOrDefault(2) }), date_modified = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
        });
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>
/// Stands in for Click2Mail's REST API (XML answers). A password containing "bad" is refused; an address on "Nowhere"
/// fails its address check; with <see cref="ShortOfCredit"/> a job is made but its order is refused, as Click2Mail
/// does when prepaid credit runs out.
/// </summary>
public class FakeClick2Mail : HttpMessageHandler
{
    public class Job
    {
        public string Id { get; init; } = "";
        public byte[] Pdf { get; init; } = [];
        public Dictionary<string, string> Document { get; init; } = [];
        public XElement Address { get; init; } = new("address");
        public Dictionary<string, string> Form { get; init; } = [];
        public string? BillingType { get; set; }
        public string Description { get; set; } = "EDITING";
    }

    private readonly Dictionary<string, (byte[] Pdf, Dictionary<string, string> Fields)> _documents = [];
    private readonly Dictionary<string, XElement> _addresses = [];
    public List<Job> Jobs { get; } = [];
    /// <summary>What was asked: the host, the path, the account's user name, the call with ids taken out ("POST jobs/#/submit"), and whether it was accepted.</summary>
    public List<(string Host, string Path, string User, string What, bool Ok)> Calls { get; } = [];
    /// <summary>What Click2Mail answers when asked for a job's tracking, by job id. A job with none here has nothing to track yet.</summary>
    public Dictionary<string, string> Tracking { get; } = [];
    public bool ShortOfCredit { get; set; }
    public bool RefuseCancel { get; set; }
    public bool Down { get; set; }

    public void Describe(string jobId, string description) { lock (Calls) Jobs.Single(j => j.Id == jobId).Description = description; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("Click2Mail is down (tests)");
        var login = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization?.Parameter ?? "")).Split(':', 2);
        var path = request.RequestUri!.AbsolutePath;
        var rest = path.StartsWith("/molpro/") ? path["/molpro/".Length..] : path;
        var what = $"{request.Method.Method} {Regex.Replace(rest, @"/\d+", "/#")}";
        var body = request.Content is null or MultipartFormDataContent ? "" : await request.Content.ReadAsStringAsync(ct);
        var fields = new Dictionary<string, string>();
        byte[]? file = null;
        if (request.Content is MultipartFormDataContent form)
            foreach (var part in form)
            {
                var name = part.Headers.ContentDisposition!.Name!.Trim('"');
                if (part.Headers.ContentDisposition.FileName is null) fields[name] = await part.ReadAsStringAsync(ct);
                else file = await part.ReadAsByteArrayAsync(ct);
            }
        else if (request.Content?.Headers.ContentType?.MediaType == "application/x-www-form-urlencoded")
        {
            var parsed = HttpUtility.ParseQueryString(body);
            foreach (var k in parsed.AllKeys) fields[k!] = parsed[k] ?? "";
        }
        lock (Calls)
        {
            var answer = Answer();
            Calls.Add((request.RequestUri.Host, path, login[0], what, answer.IsSuccessStatusCode && !answer.Headers.Contains("X-Refused")));
            return answer;
        }

        HttpResponseMessage Answer()
        {
            if (login.Length < 2 || login[1].Contains("bad") || login[1].Length == 0) return Xml(HttpStatusCode.Unauthorized, "<error><status>401</status><description>Not authorized</description></error>");
            if (what == "GET credit") return Xml(HttpStatusCode.OK, "<credit><balance>25.00</balance><allowNegative>false</allowNegative></credit>");
            if (what == "GET jobs/appSignature")
            {
                var signature = HttpUtility.ParseQueryString(request.RequestUri.Query)["appid"];
                var found = Jobs.Where(j => j.Form.GetValueOrDefault("appSignature") == signature).Select(j => new XElement("job", new XElement("id", j.Id), new XElement("description", j.Description)));
                return Xml(HttpStatusCode.OK, new XElement("jobs", found).ToString());
            }
            if (what == "POST documents")
            {
                if (file is null || fields.GetValueOrDefault("documentClass") != "Postcard 4.25 x 6") return Xml(HttpStatusCode.BadRequest, "<error><status>400</status><description>Document Dimensions outside of range</description></error>");
                var id = (100 + _documents.Count + 1).ToString();
                _documents[id] = (file, fields);
                return Xml(HttpStatusCode.Created, $"<document><id>{id}</id><status>0</status><description>Success</description><pages>2</pages></document>");
            }
            if (what == "POST addressLists")
            {
                var address = XDocument.Parse(body).Root!.Element("addresses")!.Element("address")!;
                var id = (200 + _addresses.Count + 1).ToString();
                _addresses[id] = address;
                return address.Element("Address1")!.Value.Contains("Nowhere")
                    ? Xml(HttpStatusCode.OK, $"<addressList><id>{id}</id><status>9</status><description>No deliverable addresses</description></addressList>")
                    : Xml(HttpStatusCode.OK, $"<addressList><id>{id}</id><status>3</status></addressList>");
            }
            if (what == "POST jobs")
            {
                if (!_documents.TryGetValue(fields.GetValueOrDefault("documentId", ""), out var doc) || !_addresses.TryGetValue(fields.GetValueOrDefault("addressId", ""), out var address))
                    return Xml(HttpStatusCode.BadRequest, "<error><status>400</status><description>Unknown document or address list</description></error>");
                var job = new Job { Id = (300 + Jobs.Count + 1).ToString(), Pdf = doc.Pdf, Document = doc.Fields, Address = address, Form = fields };
                Jobs.Add(job);
                return Xml(HttpStatusCode.Created, $"<job><id>{job.Id}</id><status>0</status><description>Success</description></job>");
            }
            var one = Regex.Match(rest, @"^jobs/(\d+)").Groups[1].Value is { Length: > 0 } jobId ? Jobs.FirstOrDefault(j => j.Id == jobId) : null;
            if (one is null) return Xml(HttpStatusCode.NotFound, "<error><status>404</status><description>Not found</description></error>");
            if (what == "GET jobs/#/tracking")
                return Tracking.TryGetValue(one.Id, out var scans) ? Xml(HttpStatusCode.OK, scans)
                    : Xml(HttpStatusCode.BadRequest, "<error><status>400</status><description>Could not find mailingId for job</description></error>");
            if (what == "GET jobs/#") return Xml(HttpStatusCode.Created, $"<job><id>{one.Id}</id><status>0</status><description>{one.Description}</description></job>");
            if (what == "POST jobs/#/submit")
            {
                if (ShortOfCredit) return Refused($"<job><id>{one.Id}</id><status>1</status><description>Insufficient credit on the account</description></job>");
                one.BillingType = fields.GetValueOrDefault("billingType");
                one.Description = "ORDER_SUBMITTED";
                return Xml(HttpStatusCode.OK, $"<job><id>{one.Id}</id><status>0</status><description>Success</description></job>");
            }
            if (what == "POST jobs/#/cancel")
            {
                if (RefuseCancel || one.Description is "IN_PRODUCTION" or "MAILED") return Refused($"<job><id>{one.Id}</id><status>1</status><description>Job cannot be cancelled</description></job>");
                one.Description = "CANCELLED";
                return Xml(HttpStatusCode.OK, $"<job><id>{one.Id}</id><status>0</status><description>Success</description></job>");
            }
            return Xml(HttpStatusCode.NotFound, "<error><status>404</status><description>Not found</description></error>");
        }
    }

    /// <summary>Click2Mail answers 200 with a status that is not 0 when it will not do what was asked.</summary>
    private static HttpResponseMessage Refused(string body)
    {
        var res = Xml(HttpStatusCode.OK, body);
        res.Headers.Add("X-Refused", "1");
        return res;
    }

    private static HttpResponseMessage Xml(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };
}
