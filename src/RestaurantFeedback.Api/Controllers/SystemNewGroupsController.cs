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
/// System Administrators only: what a new investment group starts with (New Group Defaults), and each group's free
/// uses of the assistant and of having cards mailed, which the System Administrator can add to or take from with a
/// reason. Free uses are an account of lines, like credit: nothing is ever changed or removed.
/// </summary>
[ApiController]
[Route("api/system")]
[Authorize(Roles = "SuperAdmin")]
public class SystemNewGroupsController(AppDbContext db, NewGroups newGroups, FreeUses free, MailLedger ledger, SiteMailing site, AuditService audit, CurrentUserProvider users) : ControllerBase
{
    [HttpGet("new-groups")]
    public async Task<NewGroupDefaultsDto> Get(CancellationToken ct) => Dto(await newGroups.GetAsync(ct));

    [HttpPut("new-groups")]
    public async Task<NewGroupDefaultsDto> Put(NewGroupDefaults req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var before = await newGroups.GetAsync(ct);
        var after = await newGroups.SaveAsync(req, me.DisplayName, ct);
        static object Said(NewGroupDefaults d) => new
        {
            d.AssistantFreeUses, d.MailFreeCards, d.Mail, d.MailMode, d.Assistant, d.CouponValidityMonths, d.FollowUpDays,
            Offers = d.CouponOffers.Count, Reasons = d.ReasonCategories.Count, Ways = d.CommentSources.Count
        };
        await audit.LogAsync(me, "NewGroupDefaultsChanged", details: new { before = Said(before), after = Said(after) });
        return Dto(after);
    }

    private NewGroupDefaultsDto Dto(NewGroupDefaults d) => new(d, site.Billing.CostCents + site.Billing.FeeCents, site.Billing.RequirePaymentMethod);

    [HttpGet("groups/{id:int}/free-uses")]
    public async Task<ActionResult<GroupFreeUsesDto>> FreeUses(int id, CancellationToken ct) =>
        await db.Groups.AnyAsync(g => g.Id == id, ct) ? await Now(id, ct) : NotFound();

    /// <summary>
    /// Gives a group more free uses, or takes some back, with the reason. Never below none left. The key makes a
    /// repeated request record nothing twice.
    /// </summary>
    [HttpPost("groups/{id:int}/free-uses")]
    public async Task<ActionResult<GroupFreeUsesDto>> Change(int id, FreeUseChange req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (group is null) return NotFound();
        if (!FreeKinds.Is(req.Kind)) return BadRequest(new { message = "Choose the assistant or mailed cards." });
        if (req.Change == 0 || Math.Abs(req.Change) > 10_000) return BadRequest(new { message = "Enter how many to give (or, with a minus, to take back), up to 10,000." });
        var reason = req.Reason.Trim();
        if (reason.Length < 5) return BadRequest(new { message = "Say why, in a few words. It is kept with the change." });
        var key = $"adjust:{req.Key.Trim()}";
        if (await db.FreeUses.AsNoTracking().AnyAsync(f => f.Key == key, ct)) return await Now(id, ct);
        var left = await free.LeftAsync(id, req.Kind, ct);
        if (left + req.Change < 0)
            return BadRequest(new { message = $"{group.Name} has {left} {FreeKinds.Label(req.Kind, left)} left, so {-req.Change} cannot be taken back." });
        await free.AddAsync(id, req.Kind, req.Change, req.Change > 0 ? FreeWhys.Given : FreeWhys.TakenBack, reason, me.DisplayName, me.Id, key, ct: ct);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "FreeUsesAdjusted", "Group", id, new { req.Kind, req.Change, Before = left, After = left + req.Change, Reason = reason }, groupId: id);
        return await Now(id, ct);
    }

    private async Task<GroupFreeUsesDto> Now(int id, CancellationToken ct)
    {
        var lines = await db.FreeUses.AsNoTracking().Where(f => f.GroupId == id).OrderByDescending(f => f.Id).Take(200).ToListAsync(ct);
        var terms = await ledger.TermsAsync(id, ct);
        return new GroupFreeUsesDto(id, await free.LeftAsync(id, FreeKinds.Assistant, ct), await free.LeftAsync(id, FreeKinds.Mail, ct), terms.PriceCents,
            lines.Select(f => new FreeUseDto(f.Id, DateTime.SpecifyKind(f.CreatedAt, DateTimeKind.Utc), f.Kind, f.Amount, f.Why, f.Reason, f.About, f.CreatedBy)).ToList());
    }
}
