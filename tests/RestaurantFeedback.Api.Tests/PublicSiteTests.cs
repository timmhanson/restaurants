using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Tests;

/// <summary>The public side: prices, Contact Us, creating an account with an emailed code, and a forgotten password.</summary>
[Collection(ApiCollection.Name)]
public class PublicSiteTests(ApiFactory factory)
{
    /// <summary>A visitor who is not signed in, coming from an address of their own (the limits are per address).</summary>
    private HttpClient Visitor(string ip)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", ip);
        return client;
    }

    [Fact]
    public async Task Anyone_can_see_the_prices_and_only_one_price_per_card()
    {
        var site = (await Visitor("198.51.100.1").GetFromJsonAsync<PublicSiteDto>("/api/public/site"))!;
        Assert.Equal("Next One On Us", site.Name);
        Assert.Equal("Granary Software, LLC", site.Company);
        Assert.True(site.SignUpOpen);
        Assert.True(site.Prices.MailedCents > site.Prices.PrintCents);
        Assert.Equal(["0.1¢", "1.8¢", "3¢"], site.Prices.Assistant.Select(l => l.Price));
        // The names of the companies behind the site are never part of what a visitor is told.
        var raw = await Visitor("198.51.100.1").GetStringAsync("/api/public/site");
        Assert.DoesNotContain("PostGrid", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_sites_other_domain_names_send_people_to_its_own_address()
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var name in new[] { "nextoneisonus.com", "www.nextoneisonus.com", "nextvisitonus.com", "WWW.NextVisitOnUs.com" })
        {
            var res = await client.GetAsync($"http://{name}/prices?from=card");
            Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
            Assert.Equal("https://nextoneonus.com/prices?from=card", res.Headers.Location!.ToString());
        }
        // A scanned card's address goes across whole; the site's own names are served as they are.
        Assert.Equal("https://nextoneonus.com/v/abc-123", (await client.GetAsync("http://nextvisitonus.com/v/abc-123")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("http://nextoneonus.com/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("http://restaurant-feedback-45200.azurewebsites.net/api/health")).StatusCode);
    }

    [Fact]
    public async Task A_contact_request_is_kept_emailed_and_handled_by_the_system_administrator_only()
    {
        var visitor = Visitor("198.51.100.2");
        var admin = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var owner = await factory.LoginAsync(ApiFactory.OwnerUser, ApiFactory.OwnerPassword);
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/contact", new ContactRequestIn("Pat", "not-an-email", null, null, null, null, "Hello"))).StatusCode);
            // A robot fills in the field nobody sees: it is told all is well, and nothing is kept or sent.
            var before = factory.Emails.Sent.Count;
            Assert.True((await visitor.PostAsJsonAsync("/api/public/contact", new ContactRequestIn("Bot", "bot@test.local", null, null, null, null, "Buy now", "http://spam.test"))).IsSuccessStatusCode);
            Assert.Equal(before, factory.Emails.Sent.Count);

            var sent = await visitor.PostAsJsonAsync("/api/public/contact", new ContactRequestIn(" Pat Diner ", "pat@diner.test", "Pat's Diners", "555-0100", "2-5", "demo", "Could you show me how mailing works?"));
            Assert.True(sent.IsSuccessStatusCode);
            var email = factory.Emails.Sent[^1];
            Assert.Equal("sales@granarysoftware.com", email.to);
            Assert.Contains("Pat Diner", email.subject);
            Assert.Contains("Could you show me how mailing works?", email.text);

            Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/requests")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/system/requests")).StatusCode);
            var list = (await admin.GetFromJsonAsync<RequestsDto>("/api/system/requests"))!;
            var mine = Assert.Single(list.Contact, c => c.Email == "pat@diner.test");
            Assert.Equal(("Pat Diner", "new", "2-5", "demo", true), (mine.Name, mine.Status, mine.Restaurants, mine.Topic, mine.Emailed));
            Assert.DoesNotContain(list.Contact, c => c.Name == "Bot");
            Assert.True(list.Waiting >= 1);
            var overview = (await admin.GetFromJsonAsync<SystemOverview>("/api/system/overview"))!;
            Assert.Contains(overview.Attention, a => a.Title.Contains("contact request") && a.Link == "/requests");

            var handled = await admin.PutAsJsonAsync($"/api/system/requests/{mine.Id}", new ContactRequestUpdate(true, "Called back, sending a welcome note."));
            var after = (await handled.Content.ReadFromJsonAsync<ContactRequestDto>())!;
            Assert.Equal(("handled", "Called back, sending a welcome note."), (after.Status, after.Note));
            Assert.NotNull(after.HandledBy);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync($"/api/system/requests/{mine.Id}", new ContactRequestUpdate(false, null))).StatusCode);

            // What was typed is on the request only: the audit says what happened, not what was said.
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var audits = await db.AuditLogs.Where(a => a.EntityType == "ContactRequest" && a.EntityId == mine.Id.ToString()).ToListAsync();
            Assert.Contains(audits, a => a.Action == "ContactRequestReceived");
            Assert.Contains(audits, a => a.Action == "ContactRequestHandled");
            Assert.All(audits, a => Assert.DoesNotContain("mailing works", a.Details ?? ""));
            Assert.All(audits, a => Assert.DoesNotContain("pat@diner.test", a.Details ?? ""));

            // One visitor cannot flood the mailbox.
            var flood = Visitor("198.51.100.3");
            var codes = new List<HttpStatusCode>();
            for (var i = 0; i < 7; i++) codes.Add((await flood.PostAsJsonAsync("/api/public/contact", new ContactRequestIn("Flo", "flo@test.local", null, null, null, null, $"Again {i}"))).StatusCode);
            Assert.Equal(5, codes.Count(c => c == HttpStatusCode.OK));
            Assert.Equal(2, codes.Count(c => c == HttpStatusCode.TooManyRequests));
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ContactRequests.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Somebody_can_create_an_account_once_the_emailed_code_proves_their_address()
    {
        var visitor = Visitor("198.51.100.4");
        var admin = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        const string email = "dana@newdiner.test", password = "Diner!Pass123";
        try
        {
            // Not for an address that already has a login.
            Assert.Equal(HttpStatusCode.Conflict, (await visitor.PostAsJsonAsync("/api/public/signup", new SignUpStart("Someone", ApiFactory.SuperAdminUser, "Co", password))).StatusCode);

            var started = await visitor.PostAsJsonAsync("/api/public/signup", new SignUpStart("Dana Diner", " Dana@NewDiner.test ", "Test Group", password));
            Assert.True(started.IsSuccessStatusCode);
            var step = (await started.Content.ReadFromJsonAsync<SignUpStarted>())!;
            var mail = factory.Emails.Sent[^1];
            Assert.Equal(email, mail.to);
            var code = factory.Emails.LastCode!;
            Assert.Matches(@"^\d{6}$", code);
            // Nothing exists yet, and the code cannot be asked for again straight away.
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/signup/resend", new SignUpResend(step.Token))).StatusCode);

            var wrong = code == "000000" ? "111111" : "000000";
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/signup/verify", new SignUpVerify(step.Token, wrong))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/signup/verify", new SignUpVerify("no-such-sign-up", code))).StatusCode);

            var done = await visitor.PostAsJsonAsync("/api/public/signup/verify", new SignUpVerify(step.Token, code));
            Assert.True(done.IsSuccessStatusCode);
            var login = (await done.Content.ReadFromJsonAsync<LoginResponse>())!;
            Assert.Equal((email, "GroupAdmin", false), (login.User.Username, login.User.Role, login.MustChangePassword));
            // "Test Group" was taken, so theirs is told apart; and the sales address hears about it.
            Assert.Equal("Test Group (2)", login.User.GroupName);
            Assert.Contains(factory.Emails.Sent, m => m.to == "sales@granarysoftware.com" && m.subject.Contains("signed up"));
            // The code works once.
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/signup/verify", new SignUpVerify(step.Token, code))).StatusCode);

            // They are signed in as the administrator of a group that is welcomed, with mailing and the assistant off.
            var me = await factory.LoginAsync(email, password);
            var setUp = (await me.GetFromJsonAsync<OnboardingDto>("/api/onboarding"))!;
            Assert.Equal(("new", true), (setUp.Status, setUp.CanRun));
            var config = (await me.GetFromJsonAsync<PrintConfig>("/api/comments/print-config"))!;
            Assert.False(config.CanMail);
            var settings = (await me.GetFromJsonAsync<GroupSettings>("/api/settings"))!;
            Assert.Contains("A free dessert", settings.CouponOffers);
            Assert.DoesNotContain(settings.CouponOffers, o => o.Contains("ButterBurger"));

            var requests = (await admin.GetFromJsonAsync<RequestsDto>("/api/system/requests"))!;
            Assert.Contains(requests.SignUps, s => s.Email == email && s.Status == "finished" && s.GroupId == login.User.GroupId);
            var overview = (await admin.GetFromJsonAsync<SystemOverview>("/api/system/overview"))!;
            Assert.Contains(overview.Attention, a => a.Title.Contains("signed up by") && a.Detail.Contains("Test Group"));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var row = await db.SignUps.SingleAsync(s => s.Email == email);
                Assert.Equal(("", null), (row.PasswordHash, row.CodeHash));
                Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "GroupSignedUp" && a.GroupId == login.User.GroupId));
            }

            // The System Administrator can stop people creating accounts by themselves.
            Assert.True((await admin.PutAsJsonAsync("/api/system/requests/sign-up", new SignUpSwitch(false))).IsSuccessStatusCode);
            Assert.False((await visitor.GetFromJsonAsync<PublicSiteDto>("/api/public/site"))!.SignUpOpen);
            Assert.Equal(HttpStatusCode.BadRequest, (await Visitor("198.51.100.5").PostAsJsonAsync("/api/public/signup", new SignUpStart("Eve", "eve@test.local", "Eve's", password))).StatusCode);
            Assert.True((await admin.PutAsJsonAsync("/api/system/requests/sign-up", new SignUpSwitch(true))).IsSuccessStatusCode);
            Assert.True((await visitor.GetFromJsonAsync<PublicSiteDto>("/api/public/site"))!.SignUpOpen);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var groupIds = await db.SignUps.Where(s => s.GroupId != null).Select(s => s.GroupId!.Value).ToListAsync();
            await db.Users.Where(u => u.GroupId != null && groupIds.Contains(u.GroupId.Value)).ExecuteDeleteAsync();
            await db.GroupOnboardings.Where(o => groupIds.Contains(o.GroupId)).ExecuteDeleteAsync();
            await db.Groups.Where(g => groupIds.Contains(g.Id)).ExecuteDeleteAsync();
            await db.SignUps.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task A_forgotten_password_is_reset_with_a_code_emailed_to_the_address_on_file()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        const string name = "forgetful", email = "forgetful@test.local", first = "Forget!Me123", second = "Remember!Me456";
        int userId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<AppUser>>();
            var group = await db.Groups.FirstAsync();
            var user = new AppUser { GroupId = group.Id, Username = name, DisplayName = "Fay Forgetful", Email = email, Role = UserRole.Manager, MustChangePassword = true };
            user.PasswordHash = hasher.HashPassword(user, first);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            userId = user.Id;
        }
        try
        {
            var visitor = Visitor("198.51.100.6");
            // The answer never says whether a login exists, and nothing is sent for one that does not.
            var before = factory.Emails.Sent.Count;
            var unknown = await visitor.PostAsJsonAsync("/api/auth/forgot", new ForgotPasswordRequest("nobody-here"));
            var known = await visitor.PostAsJsonAsync("/api/auth/forgot", new ForgotPasswordRequest(" Forgetful@Test.Local "));
            Assert.True(unknown.IsSuccessStatusCode && known.IsSuccessStatusCode);
            Assert.Equal(await unknown.Content.ReadAsStringAsync(), await known.Content.ReadAsStringAsync());
            Assert.Equal(before + 1, factory.Emails.Sent.Count);
            Assert.Equal(email, factory.Emails.Sent[^1].to);
            Assert.Contains("Forgot password screen", factory.Emails.Sent[^1].text);
            var code = factory.Emails.LastCode!;

            var wrong = code == "000000" ? "111111" : "000000";
            var bad = await visitor.PostAsJsonAsync("/api/auth/reset", new ResetPasswordRequest(name, wrong, second));
            var nobody = await visitor.PostAsJsonAsync("/api/auth/reset", new ResetPasswordRequest("nobody-here", code, second));
            Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (bad.StatusCode, nobody.StatusCode));
            Assert.Equal(await bad.Content.ReadAsStringAsync(), await nobody.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/auth/reset", new ResetPasswordRequest(name, code, "short"))).StatusCode);

            var reset = await visitor.PostAsJsonAsync("/api/auth/reset", new ResetPasswordRequest(email, code, second));
            Assert.True(reset.IsSuccessStatusCode);
            var login = (await reset.Content.ReadFromJsonAsync<LoginResponse>())!;
            // Signed in, and no longer made to change a password they have just chosen.
            Assert.Equal((name, false), (login.User.Username, login.MustChangePassword));
            var me = factory.CreateClient();
            me.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
            Assert.True((await me.GetAsync("/api/auth/me")).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsJsonAsync("/api/auth/login", new LoginRequest(name, first))).StatusCode);
            Assert.True((await visitor.PostAsJsonAsync("/api/auth/login", new LoginRequest(name, second))).IsSuccessStatusCode);
            // The code worked once.
            Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/auth/reset", new ResetPasswordRequest(name, code, first))).StatusCode);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "PasswordResetByEmail" && a.UserId == userId));

            // The shared team login is reset by a manager, never by email.
            var team = await db.Users.FirstAsync(u => u.Id == userId);
            (team.Role, team.PasswordCodeSentAt) = (UserRole.TeamMember, null);
            await db.SaveChangesAsync();
            var sentSoFar = factory.Emails.Sent.Count;
            Assert.True((await visitor.PostAsJsonAsync("/api/auth/forgot", new ForgotPasswordRequest(name))).IsSuccessStatusCode);
            Assert.Equal(sentSoFar, factory.Emails.Sent.Count);
            Assert.NotNull(site);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        }
    }
}
