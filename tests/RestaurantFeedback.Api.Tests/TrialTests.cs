using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>What a new group starts with (New Group Defaults), its free uses, and the System Administrator adding to or taking from them.</summary>
[Collection(ApiCollection.Name)]
public class TrialTests(ApiFactory factory)
{
    private static int _n;
    private const string Typed = "Jordan Avery called about last night: the fries were missing from the order and it took twenty minutes. Polite about it.";

    private static CommentRequest Card(int rid, string last) => new()
    {
        RestaurantId = rid, Source = "Phone call", GuestFirstName = "Trial", GuestLastName = last, Phone = $"815-555-{6000 + Interlocked.Increment(ref _n)}",
        StreetAddress = "7 Trial Way", City = "Joliet", State = "IL", Zip = "60431", VisitDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), Reason = "Order mistake", CouponOffer = "A free dessert", Force = true
    };

    private async Task<(int GroupId, HttpClient Admin, int Rid)> NewGroupAsync(HttpClient site, string name, string login)
    {
        var made = await site.PostAsJsonAsync("/api/groups", new GroupRequest
        {
            Name = name,
            Admins = [new UserRequest { Username = login, DisplayName = "Tara Trial", Password = "Trial!12345", Role = "GroupAdmin" }],
            Restaurants = [new RestaurantRequest { Name = $"{name} Diner", StreetAddress = "1 Trial St", City = "Joliet", State = "IL", Zip = "60431", Phone = "815-555-0001" }]
        });
        Assert.True(made.IsSuccessStatusCode);
        var id = (await made.Content.ReadFromJsonAsync<GroupDto>())!.Id;
        var admin = await factory.LoginAsync(login, "Trial!12345");
        var rid = (await admin.GetFromJsonAsync<List<RestaurantDto>>("/api/restaurants"))!.Single().Id;
        return (id, admin, rid);
    }

    [Fact]
    public async Task The_system_administrator_sets_what_a_new_group_starts_with()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var owner = await factory.LoginAsync(ApiFactory.OwnerUser, ApiFactory.OwnerPassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/new-groups")).StatusCode);
        var first = (await site.GetFromJsonAsync<NewGroupDefaultsDto>("/api/system/new-groups"))!.Defaults;
        // As they are before anybody changes them: a trial, mailing for real, and the assistant left to the group.
        Assert.Equal((20, 3, "on", "live", "each"), (first.AssistantFreeUses, first.MailFreeCards, first.Mail, first.MailMode, first.Assistant));
        try
        {
            var mine = (await site.GetFromJsonAsync<NewGroupDefaultsDto>("/api/system/new-groups"))!.Defaults;
            (mine.AssistantFreeUses, mine.MailFreeCards, mine.Assistant, mine.FollowUpDays) = (7, 2, "on", 9);
            mine.CouponOffers = [" A free coffee ", "a FREE coffee", ""];
            mine.CommentSources = [new() { Name = "Comment card", Hint = "Left on the table" }];
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync("/api/system/new-groups", mine)).StatusCode);
            var saved = (await (await site.PutAsJsonAsync("/api/system/new-groups", mine)).Content.ReadFromJsonAsync<NewGroupDefaultsDto>())!.Defaults;
            Assert.Equal(["A free coffee"], saved.CouponOffers);
            Assert.NotNull(saved.UpdatedBy);

            // A group created now starts with exactly that, and it is on record.
            var (groupId, admin, rid) = await NewGroupAsync(site, "Defaults Test Group", "defaults-admin");
            var settings = (await admin.GetFromJsonAsync<GroupSettings>("/api/settings"))!;
            Assert.Equal(["A free coffee"], settings.CouponOffers);
            Assert.Equal(["Comment card"], settings.CommentSources.Select(x => x.Name));
            Assert.Equal(9, settings.FollowUpDays);
            var uses = (await site.GetFromJsonAsync<GroupFreeUsesDto>($"/api/system/groups/{groupId}/free-uses"))!;
            Assert.Equal((7, 2), (uses.AssistantLeft, uses.MailLeft));
            Assert.All(uses.Lines, l => Assert.Equal("trial", l.Why));
            Assert.True((await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!.Enabled);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "NewGroupDefaultsChanged"));
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "NewGroupStarted" && a.GroupId == groupId));
            // The public pages say what a new account gets.
            var open = (await factory.CreateClient().GetFromJsonAsync<PublicSiteDto>("/api/public/site"))!;
            Assert.Equal((2, 7), (open.FreeMailedCards, open.FreeAssistantUses));
        }
        finally
        {
            Assert.True((await site.PutAsJsonAsync("/api/system/new-groups", new NewGroupDefaults())).IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task A_new_group_uses_its_free_cards_and_presses_then_needs_a_payment_method()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var billing = (await site.GetFromJsonAsync<SystemBillingDto>("/api/system/billing"))!.Settings;
        var required = billing.RequirePaymentMethod;
        billing.RequirePaymentMethod = true;
        Assert.True((await site.PutAsJsonAsync("/api/system/billing/settings", billing)).IsSuccessStatusCode);
        Assert.True((await site.PutAsJsonAsync("/api/system/postgrid/mail", new PostGridMailKeyRequest("live_sk_made_up_for_the_trial_tests_0001"))).IsSuccessStatusCode);
        try
        {
            var (groupId, admin, rid) = await NewGroupAsync(site, "Trial Test Group", "trial-admin");
            async Task<GroupFreeUsesDto> Uses() => (await site.GetFromJsonAsync<GroupFreeUsesDto>($"/api/system/groups/{groupId}/free-uses"))!;
            async Task<PrintConfig> Print() => (await admin.GetFromJsonAsync<PrintConfig>("/api/comments/print-config"))!;
            async Task<int> Make(string last) => (await (await admin.PostAsJsonAsync("/api/comments", Card(rid, last))).Content.ReadFromJsonAsync<CommentSummary>())!.Id;
            async Task<HttpResponseMessage> Mail(params int[] ids) => await admin.PostAsJsonAsync("/api/comments/mail", new MailRequest(ids, ids.Length, (await Print()).MailCentsPerCard));

            // ---- Mailed cards: three free, with no payment method saved.
            var config = await Print();
            Assert.Equal((true, 3, false), (config.CanMail, config.MailFreeCards, config.MailNeedsPayMethod));
            var cards = new[] { await Make("One"), await Make("Two"), await Make("Three"), await Make("Four") };
            // Four are more than the free ones cover, so nothing goes.
            Assert.Equal(HttpStatusCode.BadRequest, (await Mail(cards)).StatusCode);
            var sent = (await (await Mail(cards[..3])).Content.ReadFromJsonAsync<List<MailOutcome>>())!;
            Assert.All(sent, s => Assert.True(s.Ok));
            Assert.Equal(0, (await Uses()).MailLeft);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                // Each free card is billed like any other and paid for by a credit of the same amount: nothing is owed.
                var credits = await db.GroupCredits.Where(c => c.GroupId == groupId).ToListAsync();
                Assert.Equal((3, 3 * config.MailCentsPerCard), (credits.Count(c => c.Kind == CreditKinds.Free), credits.Sum(c => c.AmountCents)));
                Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<MailLedger>().SpendableCreditAsync(groupId));
            }
            // The free ones are gone: a payment method is needed for the next.
            Assert.True((await Print()).MailNeedsPayMethod);
            Assert.Equal(HttpStatusCode.BadRequest, (await Mail(cards[3])).StatusCode);

            // ---- The System Administrator gives one more, with a reason; it is kept, and cannot be recorded twice.
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", new FreeUseChange("mail", 1, "Trying it on myself", "k0"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", new FreeUseChange("mail", 1, "ok", "k1"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", new FreeUseChange("mail", -1, "Taking back what is not there", "k2"))).StatusCode);
            var give = new FreeUseChange("mail", 1, "A card went to the wrong address through our mistake", "k3");
            Assert.True((await site.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", give)).IsSuccessStatusCode);
            var after = (await (await site.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", give)).Content.ReadFromJsonAsync<GroupFreeUsesDto>())!;
            Assert.Equal(1, after.MailLeft);
            var line = Assert.Single(after.Lines, l => l.Why == "given");
            Assert.Equal((1, "A card went to the wrong address through our mistake"), (line.Amount, line.Reason));
            Assert.True((await (await Mail(cards[3])).Content.ReadFromJsonAsync<List<MailOutcome>>())!.Single().Ok);
            // A free card called off before it prints is free again, and the credit that paid for it goes back.
            Assert.True((await admin.PostAsync($"/api/comments/{cards[3]}/mail/cancel", null)).IsSuccessStatusCode);
            Assert.Equal(1, (await Uses()).MailLeft);

            // ---- The assistant: the group switches it on for itself, and its first presses are free.
            Assert.False((await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!.Enabled);
            Assert.True((await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(true, null, null))).IsSuccessStatusCode);
            var ai = (await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!;
            Assert.Equal((true, 20, false), (ai.Enabled, ai.FreeLeft, ai.NeedsPayMethod));
            var press = (await (await admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest("trial-press-1", rid, Typed))).Content.ReadFromJsonAsync<AiProcessResponse>())!;
            Assert.Equal((0, "free"), (press.PriceMills, press.Price));
            // The same press again is the same answer, and one free use.
            Assert.True((await admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest("trial-press-1", rid, Typed))).IsSuccessStatusCode);
            Assert.Equal(19, (await Uses()).AssistantLeft);

            // Down to none: taken back by the System Administrator, with the reason kept and audited.
            Assert.True((await site.PostAsJsonAsync($"/api/system/groups/{groupId}/free-uses", new FreeUseChange("assistant", -19, "Trial shortened after a talk with the owner", "k4"))).IsSuccessStatusCode);
            ai = (await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!;
            Assert.Equal((0, true), (ai.FreeLeft, ai.NeedsPayMethod));
            var refused = await admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest("trial-press-2", rid, Typed));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("payment method", await refused.Content.ReadAsStringAsync());
            // Credit does as well as free uses: while the group has some, a restaurant with no payment method keeps the assistant.
            Assert.True((await site.PostAsJsonAsync($"/api/system/billing/groups/{groupId}/credits", new AddCreditRequest(100, CreditKinds.Bonus, "For the trial test", 100, "trial-credit-1"))).IsSuccessStatusCode);
            Assert.False((await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!.NeedsPayMethod);
            var onCredit = (await (await admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest("trial-press-credit", rid, Typed))).Content.ReadFromJsonAsync<AiProcessResponse>())!;
            Assert.True(onCredit.PriceMills > 0);
            // Where no payment method is required, the next press simply goes on the bill.
            billing.RequirePaymentMethod = false;
            Assert.True((await site.PutAsJsonAsync("/api/system/billing/settings", billing)).IsSuccessStatusCode);
            var paid = (await (await admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest("trial-press-3", rid, Typed))).Content.ReadFromJsonAsync<AiProcessResponse>())!;
            Assert.True(paid.PriceMills > 0);

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var audits = await db.AuditLogs.Where(a => a.Action == "FreeUsesAdjusted" && a.GroupId == groupId).ToListAsync();
                Assert.Equal(2, audits.Count);
                Assert.Contains(audits, a => a.Details!.Contains("wrong address"));
                Assert.Equal((true, 0), await db.AiRequests.Where(r => r.RequestKey == "trial-press-1").Select(r => new ValueTuple<bool, int>(r.Free, r.PriceMills)).SingleAsync());
            }
        }
        finally
        {
            billing.RequirePaymentMethod = required;
            Assert.True((await site.PutAsJsonAsync("/api/system/billing/settings", billing)).IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task A_group_can_offer_several_levels_and_the_person_pressing_process_chooses()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var (groupId, admin, rid) = await NewGroupAsync(site, "Levels Test Group", "levels-admin");
        async Task<AiConfigDto> Config() => (await admin.GetFromJsonAsync<AiConfigDto>($"/api/ai/config?restaurantId={rid}"))!;
        async Task<AiSettingsDto> Offer(params string[] levels) =>
            (await (await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(null, null, null, [.. levels]))).Content.ReadFromJsonAsync<AiSettingsDto>())!;
        Task<HttpResponseMessage> Press(string key, string? level) => admin.PostAsJsonAsync("/api/ai/process", new AiProcessRequest(key, rid, Typed, true, level));
        Assert.True((await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(true, null, null))).IsSuccessStatusCode);

        // To begin with there is one level, so Enter Card has a single Process button.
        var one = await Config();
        Assert.Equal(["Balanced"], one.Levels.Select(l => l.Label));

        // The group ticks more: they are offered cheapest first, each with its description and price.
        var offered = await Offer("thorough", "quick", "balanced");
        Assert.Equal(["quick", "balanced", "thorough"], offered.Offered);
        var several = await Config();
        Assert.Equal(["Quick", "Balanced", "Most thorough"], several.Levels.Select(l => l.Label));
        Assert.Equal(["0.1¢", "1.8¢", "3¢"], several.Levels.Select(l => l.Price));
        Assert.All(several.Levels, l => Assert.False(string.IsNullOrWhiteSpace(l.Says)));
        // At least one level stays offered, and only real levels can be.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(null, null, null, []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(null, null, null, ["genius"]))).StatusCode);

        // Each press uses the level that was pressed, and the request records it; with none named, the cheapest.
        Assert.True((await Press("levels-1", "thorough")).IsSuccessStatusCode);
        Assert.Equal("claude-opus-5-5", factory.Ai.LastModel);
        Assert.True((await Press("levels-2", null)).IsSuccessStatusCode);
        Assert.Equal("claude-haiku-5-5", factory.Ai.LastModel);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(["thorough", "quick"], await db.AiRequests.Where(r => r.RequestKey.StartsWith("levels-")).OrderBy(r => r.Id).Select(r => r.Level).ToListAsync());
        }

        // A level the group does not offer is refused, whoever asks.
        await Offer("quick", "balanced");
        var refused = await Press("levels-3", "thorough");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Quick and Balanced", await refused.Content.ReadAsStringAsync());

        // The System Administrator's highest level still rules: lowering it takes the dearer levels off the group's list.
        Assert.True((await site.PutAsJsonAsync($"/api/system/groups/{groupId}/ai", new AiGroupRequest(null, null, null, null, MaxLevel: "quick"))).IsSuccessStatusCode);
        Assert.Equal(["Quick"], (await Config()).Levels.Select(l => l.Label));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync("/api/ai/settings", new AiSettingsRequest(null, null, null, ["quick", "balanced"]))).StatusCode);
    }
}
