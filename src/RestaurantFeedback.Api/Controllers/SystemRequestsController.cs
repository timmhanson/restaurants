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
/// The System Administrator's Requests page: what people sent from the public Contact Us page, who created an account
/// by themselves, and the switch that lets them. System Administrators only.
/// </summary>
[ApiController]
[Route("api/system/requests")]
[Authorize(Roles = "SuperAdmin")]
public class SystemRequestsController(AppDbContext db, AuditService audit, CurrentUserProvider users, SiteOptions site, IEmailSender mail, IWebHostEnvironment env) : ControllerBase
{
    [HttpGet]
    public async Task<RequestsDto> List(CancellationToken ct)
    {
        var contact = await db.ContactRequests.AsNoTracking().OrderByDescending(c => c.Id).Take(500).ToListAsync(ct);
        var signUps = await db.SignUps.AsNoTracking().OrderByDescending(s => s.Id).Take(500).ToListAsync(ct);
        var dayAgo = DateTime.UtcNow.AddDays(-1);
        var on = await SelfSignUp.SwitchedOnAsync(db, ct);
        return new RequestsDto(contact.Select(ToDto).ToList(),
            signUps.Select(s => new SignUpDto(s.Id, Utc(s.At), s.Email, s.DisplayName, s.GroupName,
                s.CompletedAt is not null ? "finished" : s.At >= dayAgo && s.PasswordHash != "" ? "waiting" : "left", Utc(s.CompletedAt), s.GroupId)).ToList(),
            await db.ContactRequests.CountAsync(c => c.Status == SelfSignUp.New, ct), on, on && SelfSignUp.CanEmail(mail, env), mail is not LoggingEmailSender, site.SalesEmail);
    }

    /// <summary>How many contact requests are waiting, for the count beside the menu entry.</summary>
    [HttpGet("count")]
    public async Task<IActionResult> Count(CancellationToken ct) => Ok(new { waiting = await db.ContactRequests.CountAsync(c => c.Status == SelfSignUp.New, ct) });

    /// <summary>Marks a request handled (or waiting again) and keeps the System Administrator's note about it.</summary>
    [HttpPut("{id:int}")]
    public async Task<ActionResult<ContactRequestDto>> Update(int id, ContactRequestUpdate req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var row = await db.ContactRequests.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null) return NotFound();
        var was = row.Status;
        row.Status = req.Handled ? SelfSignUp.Handled : SelfSignUp.New;
        if (req.Handled && was != SelfSignUp.Handled) (row.HandledAt, row.HandledBy) = (DateTime.UtcNow, me.DisplayName);
        if (!req.Handled) (row.HandledAt, row.HandledBy) = (null, null);
        var noteChanged = (req.Note?.Trim() ?? "") != (row.Note ?? "");
        row.Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        await db.SaveChangesAsync(ct);
        // What was typed stays on the request itself; the audit says only what was done to it.
        await audit.LogAsync(me, was == row.Status ? "ContactRequestNoted" : req.Handled ? "ContactRequestHandled" : "ContactRequestReopened", "ContactRequest", row.Id, new { noteChanged });
        return ToDto(row);
    }

    /// <summary>Lets people create an account by themselves from the public site, or stops it.</summary>
    [HttpPut("sign-up")]
    public async Task<IActionResult> Switch(SignUpSwitch req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var row = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SelfSignUp.Setting, ct);
        if (row is null) db.SiteSettings.Add(row = new SiteSetting { Key = SelfSignUp.Setting });
        (row.Value, row.UpdatedAt, row.UpdatedBy) = (req.On ? "on" : "off", DateTime.UtcNow, me.Username);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "SelfSignUpSwitched", details: new { on = req.On });
        return Ok(new { on = req.On, open = req.On && SelfSignUp.CanEmail(mail, env) });
    }

    private static ContactRequestDto ToDto(ContactRequest c) => new(c.Id, Utc(c.At), c.Name, c.Email, c.Company, c.Phone, c.Restaurants, c.Topic, c.Message,
        c.Status, Utc(c.HandledAt), c.HandledBy, c.Note, c.EmailedAt is not null, c.EmailError);

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d is null ? null : DateTime.SpecifyKind(d.Value, DateTimeKind.Utc);
}
