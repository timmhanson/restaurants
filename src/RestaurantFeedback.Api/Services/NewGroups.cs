using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

/// <summary>
/// What an investment group starts with, set by the System Administrator on New Group Defaults. It applies to every
/// group created from then on, whether it signs up by itself or the System Administrator creates it; groups that
/// already exist are not changed.
/// </summary>
public class NewGroupDefaults
{
    /// <summary>Presses of Process the group gets free before the assistant is charged for. 0: no trial.</summary>
    public int AssistantFreeUses { get; set; } = 20;
    /// <summary>Cards mailed for the group free before they are charged for. 0: no trial.</summary>
    public int MailFreeCards { get; set; } = 3;
    /// <summary>Whether cards can be printed and mailed for the group from the start: "on" or "off".</summary>
    public string Mail { get; set; } = MailChoices.On;
    /// <summary>"live" (cards really go in the mail) or "test" (a proof only, nothing printed or mailed).</summary>
    public string MailMode { get; set; } = MailChoices.Live;
    /// <summary>The assistant: "each" (the group decides, off until it switches it on), "on" or "off".</summary>
    public string Assistant { get; set; } = MailChoices.Each;

    public List<string> CouponOffers { get; set; } = ["A free meal", "A free sandwich", "A free dessert", "A free drink", "A free kids' meal", "$5 off your next visit", "$10 off your next visit"];
    public List<string> ReasonCategories { get; set; } = new GroupSettings().ReasonCategories;
    public List<CommentSource> CommentSources { get; set; } = Models.CommentSources.Plain();
    public int CouponValidityMonths { get; set; } = 3;
    public int FollowUpDays { get; set; } = 5;

    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    public NewGroupDefaults Normalize()
    {
        AssistantFreeUses = Math.Clamp(AssistantFreeUses, 0, 1000);
        MailFreeCards = Math.Clamp(MailFreeCards, 0, 100);
        Mail = Mail == MailChoices.Off ? MailChoices.Off : MailChoices.On;
        MailMode = MailMode == MailChoices.Test ? MailChoices.Test : MailChoices.Live;
        Assistant = Assistant is MailChoices.On or MailChoices.Off ? Assistant : MailChoices.Each;
        static List<string> Clean(List<string>? list) => (list ?? []).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Select(x => x.Length > 80 ? x[..80] : x)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        CouponOffers = Clean(CouponOffers);
        ReasonCategories = Clean(ReasonCategories);
        if (ReasonCategories.Count == 0) ReasonCategories = new GroupSettings().ReasonCategories;
        CommentSources = Models.CommentSources.Clean(CommentSources);
        CouponValidityMonths = Math.Clamp(CouponValidityMonths, 1, 24);
        FollowUpDays = Math.Clamp(FollowUpDays, 0, 90);
        return this;
    }
}

/// <summary>
/// A group's free uses: presses of the assistant and cards mailed for it that are not charged for. An account like
/// the credit one: lines are added and never changed. A trial is a line, each free use is a line, and when the System
/// Administrator gives more or takes some back that is a line with their reason. What is left is the sum.
/// </summary>
public class FreeUses(AppDbContext db)
{
    public async Task<int> LeftAsync(int groupId, string kind, CancellationToken ct = default) =>
        Math.Max(0, await db.FreeUses.Where(f => f.GroupId == groupId && f.Kind == kind).SumAsync(f => (int?)f.Amount, ct) ?? 0);

    /// <summary>Adds a line; the caller saves. Nothing is added when a line with this key is already there.</summary>
    public async Task<FreeUse?> AddAsync(int groupId, string kind, int amount, string why, string reason, string by, int? byUserId, string key, string? about = null, CancellationToken ct = default)
    {
        if (amount == 0 || await db.FreeUses.AnyAsync(f => f.Key == key, ct) || db.FreeUses.Local.Any(f => f.Key == key)) return null;
        var line = new FreeUse { GroupId = groupId, Kind = kind, Amount = amount, Why = why, Reason = reason, CreatedBy = by, CreatedByUserId = byUserId, Key = key, About = about };
        db.FreeUses.Add(line);
        return line;
    }
}

/// <summary>Reads and keeps the defaults for new groups, and gives a group just created what they say.</summary>
public class NewGroups(AppDbContext db, IGroupSettingsStore settings, FreeUses free, AuditService audit)
{
    public const string Setting = "groups.new";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<NewGroupDefaults> GetAsync(CancellationToken ct = default)
    {
        var row = await db.SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Setting, ct);
        if (row is null) return new NewGroupDefaults().Normalize();
        try { return (JsonSerializer.Deserialize<NewGroupDefaults>(row.Value, Json) ?? new NewGroupDefaults()).Normalize(); }
        catch (JsonException) { return new NewGroupDefaults().Normalize(); }
    }

    public async Task<NewGroupDefaults> SaveAsync(NewGroupDefaults d, string by, CancellationToken ct = default)
    {
        d.Normalize();
        (d.UpdatedAt, d.UpdatedBy) = (DateTime.UtcNow, by);
        var row = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == Setting, ct);
        if (row is null) db.SiteSettings.Add(row = new SiteSetting { Key = Setting });
        (row.Value, row.UpdatedAt, row.UpdatedBy) = (JsonSerializer.Serialize(d, Json), DateTime.UtcNow, by);
        await db.SaveChangesAsync(ct);
        return d;
    }

    /// <summary>
    /// A group that has just been created (and saved) gets its starting settings, whether cards can be mailed for it,
    /// who decides the assistant, and its free uses. Each is recorded: the free uses as lines in their account, the
    /// rest in the audit log under whoever created the group.
    /// </summary>
    public async Task<NewGroupDefaults> StartAsync(OwnerGroup group, int? byUserId, string by, UserRole? byRole, CancellationToken ct = default)
    {
        var d = await GetAsync(ct);
        var billing = await db.GroupBilling.FirstOrDefaultAsync(b => b.GroupId == group.Id, ct);
        if (billing is null) db.GroupBilling.Add(billing = new GroupBilling { GroupId = group.Id });
        billing.MailEnabled = d.Mail == MailChoices.On;
        billing.MailMode = d.MailMode;
        billing.AiEnabled = d.Assistant == MailChoices.On;
        billing.GroupDecides = d.Assistant == MailChoices.Each ? billing.GroupDecides | GroupChoice.Ai : billing.GroupDecides & ~GroupChoice.Ai;
        const string trial = "Trial for a new investment group";
        await free.AddAsync(group.Id, FreeKinds.Assistant, d.AssistantFreeUses, FreeWhys.Trial, trial, by, byUserId, $"trial:{group.Id}:{FreeKinds.Assistant}", ct: ct);
        await free.AddAsync(group.Id, FreeKinds.Mail, d.MailFreeCards, FreeWhys.Trial, trial, by, byUserId, $"trial:{group.Id}:{FreeKinds.Mail}", ct: ct);
        await db.SaveChangesAsync(ct);
        await settings.SaveAsync(group.Id, new GroupSettings
        {
            GroupDisplayName = group.Name, CouponOffers = [.. d.CouponOffers], ReasonCategories = [.. d.ReasonCategories], CommentSources = Models.CommentSources.Clean(d.CommentSources),
            CouponValidityMonths = d.CouponValidityMonths, FollowUpDays = d.FollowUpDays, UpdatedAt = DateTime.UtcNow, UpdatedBy = by
        }, ct);
        await audit.LogRawAsync(byUserId, by, byRole, group.Id, "NewGroupStarted", "Group", group.Id,
            new { mail = d.Mail, mailMode = d.MailMode, assistant = d.Assistant, assistantFreeUses = d.AssistantFreeUses, mailFreeCards = d.MailFreeCards });
        return d;
    }
}
