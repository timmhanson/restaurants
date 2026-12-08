using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Controllers;

/// <summary>
/// The public side of the site, for people who are not signed in: what it costs, Contact Us, and creating an account
/// (an investment group of their own, with themselves as its administrator) once the emailed code proves their address.
/// Everything here is limited per visitor, and nothing that is typed goes into the audit or interaction logs.
/// </summary>
[ApiController]
[Route("api/public")]
[AllowAnonymous]
public class PublicController(AppDbContext db, SiteOptions site, SiteMailing mailing, AiOptions ai, IEmailSender mail, IMemoryCache cache,
    IPasswordHasher<AppUser> hasher, TokenService tokens, AuditService audit, NewGroups newGroups, IWebHostEnvironment env, ILogger<PublicController> log) : ControllerBase
{
    private const string Visitor = "Website visitor";

    /// <summary>The site's name and what a group is charged, as the System Administrator has it set now.</summary>
    [HttpGet("site")]
    public async Task<PublicSiteDto> Site(CancellationToken ct)
    {
        var b = mailing.Billing;
        var start = await newGroups.GetAsync(ct);
        return new PublicSiteDto(site.Name, site.Company, site.CompanyUrl, site.SalesEmail, await SelfSignUp.OpenAsync(db, mail, env, ct),
            new PublicPrices(b.CostCents + b.FeeCents, b.ChargeHandPrintFee ? b.HandPrintCents : 0,
                AiLevels.All.Select(l => new PublicAiLevel(l.Label, l.Says, l.PriceMills, AiLevels.Price(l.PriceMills))).ToList(),
                ai.DefaultMonthlyLimitCents, ai.DefaultDesignTries, b.CardFeePercent, b.BankFeePercent))
        {
            // What a new account gets free, when it can use it from the start.
            FreeMailedCards = start.Mail == MailChoices.On ? start.MailFreeCards : 0,
            FreeAssistantUses = start.Assistant != MailChoices.Off ? start.AssistantFreeUses : 0
        };
    }

    /// <summary>Contact Us: kept for the System Administrator and emailed to the sales address.</summary>
    [HttpPost("contact")]
    public async Task<IActionResult> Contact(ContactRequestIn req, CancellationToken ct)
    {
        var thanks = new { message = "Thank you. Your message is with us, and we will write back to the email address you gave." };
        if (!string.IsNullOrEmpty(req.Website)) return Ok(thanks);
        var email = req.Email.Trim();
        if (!PublicGuard.LooksLikeEmail(email)) return BadRequest(new { message = "Check the email address: it is how we write back to you." });
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Message)) return BadRequest(new { message = "Tell us your name and what you would like to ask." });

        var ip = PublicGuard.ClientIp(HttpContext);
        var tooMany = new { message = $"That is a lot of messages in a short time. Please wait a while, or write to {site.SalesEmail}." };
        if (!PublicGuard.Allow(cache, $"contact:{ip}", site.ContactPerHour, TimeSpan.FromHours(1))) return StatusCode(StatusCodes.Status429TooManyRequests, tooMany);
        var dayAgo = DateTime.UtcNow.AddDays(-1);
        if (await db.ContactRequests.CountAsync(c => c.At >= dayAgo, ct) >= site.ContactPerDay) return StatusCode(StatusCodes.Status429TooManyRequests, tooMany);

        var row = new ContactRequest
        {
            Name = req.Name.Trim(), Email = email, Company = Clean(req.Company), Phone = Clean(req.Phone),
            Restaurants = req.Restaurants is "1" or "2-5" or "6-20" or "21+" ? req.Restaurants : null,
            Topic = req.Topic is "demo" or "pricing" or "question" or "support" ? req.Topic : null,
            Message = req.Message.Trim(), IpAddress = ip
        };
        db.ContactRequests.Add(row);
        await db.SaveChangesAsync(ct);

        // The request is already safe in the database; the email is the nudge to look at it.
        if (mail is LoggingEmailSender) row.EmailError = "Email is not set up on this site, so it was not emailed.";
        else
            try
            {
                var (html, text) = ContactEmail(row);
                await mail.SendAsync(site.SalesEmail, $"{site.Name}: a request from {Short(row.Name, 60)}", html, text, ct);
                row.EmailedAt = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                row.EmailError = Short(ex.Message, 300);
                log.LogWarning("A contact request ({Id}) was kept but could not be emailed: {Error}", row.Id, ex.GetType().Name);
            }
        await db.SaveChangesAsync(ct);
        await audit.LogRawAsync(null, Visitor, null, null, "ContactRequestReceived", "ContactRequest", row.Id, new { emailed = row.EmailedAt is not null });
        return Ok(thanks);
    }

    /// <summary>Step 1 of creating an account: what they typed is held, and a 6-digit code is emailed to prove the address.</summary>
    [HttpPost("signup")]
    public async Task<ActionResult<SignUpStarted>> Start(SignUpStart req, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(req.Website)) return new SignUpStarted(EmailCodes.NewToken(), "", DateTime.UtcNow + EmailCodes.Lifetime, (int)EmailCodes.ResendCooldown.TotalSeconds);
        if (!await SelfSignUp.OpenAsync(db, mail, env, ct))
            return BadRequest(new { message = "New accounts are set up with us for now. Send us a note on the Contact page and we will get you going." });
        var email = req.Email.Trim().ToLowerInvariant();
        if (!PublicGuard.LooksLikeEmail(email) || email.Length > 100) return BadRequest(new { message = "Check the email address: a code is sent to it." });
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Company)) return BadRequest(new { message = "Your name and your company's name are both needed." });

        var ip = PublicGuard.ClientIp(HttpContext);
        var tooMany = new { message = "Too many tries in a short time. Please wait a while and try again." };
        if (!PublicGuard.Allow(cache, $"signup:{ip}", site.SignUpsPerHour, TimeSpan.FromHours(1)) || !PublicGuard.Allow(cache, $"signup:{email}", site.SignUpsPerHour, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests, tooMany);
        var dayAgo = DateTime.UtcNow.AddDays(-1);
        if (await db.SignUps.CountAsync(s => s.At >= dayAgo, ct) >= site.SignUpsPerDay) return StatusCode(StatusCodes.Status429TooManyRequests, tooMany);
        if (await Taken(email, ct))
            return Conflict(new { message = "There is already an account for that email address. Sign in, or use Forgot password if you do not remember it." });

        // Sign-ups nobody finished keep who it was (a lead), never their password.
        foreach (var old in await db.SignUps.Where(s => s.CompletedAt == null && s.At < dayAgo && s.PasswordHash != "").ToListAsync(ct))
            (old.PasswordHash, old.CodeHash, old.CodeExpiresAt) = ("", null, null);

        var row = await db.SignUps.Where(s => s.Email == email && s.CompletedAt == null && s.At >= dayAgo).OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        if (row?.CodeSentAt is { } sent && sent + EmailCodes.ResendCooldown > DateTime.UtcNow)
            return BadRequest(new { message = "A code was sent to that address a moment ago. Check your inbox, or try again in a minute." });
        if (row is null) db.SignUps.Add(row = new SignUp { Email = email });
        row.Token = EmailCodes.NewToken();
        row.DisplayName = req.Name.Trim();
        row.GroupName = req.Company.Trim();
        row.PasswordHash = hasher.HashPassword(new AppUser(), req.Password);
        row.IpAddress = ip;
        if (await SendCode(row, ct) is { } failed) return failed;
        await db.SaveChangesAsync(ct);
        await audit.LogRawAsync(null, Visitor, null, null, "SignUpStarted", "SignUp", row.Id, new { email = AcsEmailSender.Mask(email) });
        return new SignUpStarted(row.Token, AcsEmailSender.Mask(email), row.CodeExpiresAt!.Value, (int)EmailCodes.ResendCooldown.TotalSeconds);
    }

    /// <summary>Sends a new code for a sign-up that is waiting for one.</summary>
    [HttpPost("signup/resend")]
    public async Task<ActionResult<SignUpStarted>> Resend(SignUpResend req, CancellationToken ct)
    {
        var row = await Waiting(req.Token, ct);
        if (row is null) return BadRequest(new { message = StartAgain });
        if (row.CodeSentAt is { } sent && sent + EmailCodes.ResendCooldown > DateTime.UtcNow)
            return BadRequest(new { message = $"A code was sent recently. You can ask for another in {(int)Math.Ceiling((sent + EmailCodes.ResendCooldown - DateTime.UtcNow).TotalSeconds)} seconds." });
        if (!PublicGuard.Allow(cache, $"signup:{row.Email}", site.SignUpsPerHour, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Too many codes in a short time. Please wait a while and try again." });
        if (await SendCode(row, ct) is { } failed) return failed;
        await db.SaveChangesAsync(ct);
        return new SignUpStarted(row.Token, AcsEmailSender.Mask(row.Email), row.CodeExpiresAt!.Value, (int)EmailCodes.ResendCooldown.TotalSeconds);
    }

    /// <summary>
    /// Step 2: the right code creates the investment group and its administrator, and signs them in. Having cards
    /// mailed and the assistant stay off for the new group until the System Administrator switches them on.
    /// </summary>
    [HttpPost("signup/verify")]
    public async Task<ActionResult<LoginResponse>> Verify(SignUpVerify req, CancellationToken ct)
    {
        if (!PublicGuard.Allow(cache, $"code:{PublicGuard.ClientIp(HttpContext)}", site.CodeTriesPerHour, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Too many tries in a short time. Please wait a while and try again." });
        var row = await Waiting(req.Token, ct);
        if (row is null) return BadRequest(new { message = StartAgain });
        if (row.CodeHash is null || row.CodeExpiresAt is null || row.CodeExpiresAt < DateTime.UtcNow) return BadRequest(new { message = "That code has expired. Ask for a new one." });
        if (row.CodeAttempts >= EmailCodes.MaxAttempts) return BadRequest(new { message = "Too many wrong tries. Ask for a new code." });
        row.CodeAttempts++;
        if (!EmailCodes.Matches(row.CodeHash, Scope(row), req.Code))
        {
            await db.SaveChangesAsync(ct);
            return BadRequest(new { message = "That code is not correct." });
        }
        if (await Taken(row.Email, ct))
        {
            await db.SaveChangesAsync(ct);
            return Conflict(new { message = "There is already an account for that email address. Sign in, or use Forgot password if you do not remember it." });
        }

        // Two companies may share a name; each still gets a group of its own.
        var name = row.GroupName;
        for (var n = 2; await db.Groups.AnyAsync(g => g.Name == name, ct); n++) name = $"{row.GroupName} ({n})";
        var group = new OwnerGroup { Name = name, IsActive = true };
        var user = new AppUser
        {
            Group = group, Username = row.Email, DisplayName = row.DisplayName, Email = row.Email, Role = UserRole.GroupAdmin,
            PasswordHash = row.PasswordHash, IsActive = true, MustChangePassword = false, LastLoginAt = DateTime.UtcNow
        };
        db.Groups.Add(group);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        (row.CompletedAt, row.GroupId, row.UserId) = (DateTime.UtcNow, group.Id, user.Id);
        (row.PasswordHash, row.CodeHash, row.CodeExpiresAt) = ("", null, null);
        await db.SaveChangesAsync(ct);
        var start = await newGroups.StartAsync(group, user.Id, user.Username, user.Role, ct);
        await audit.LogRawAsync(user.Id, user.Username, user.Role, group.Id, "GroupSignedUp", "Group", group.Id, new { group.Name, administrator = user.Username });
        await audit.LogRawAsync(user.Id, user.Username, user.Role, group.Id, "Login");

        var started = $"They start with what New Group Defaults says: having cards mailed {(start.Mail == MailChoices.On ? "on" : "off")}, "
                      + $"the assistant {(start.Assistant == MailChoices.Each ? "theirs to switch on" : start.Assistant)}, {start.MailFreeCards} free mailed cards and {start.AssistantFreeUses} free uses of the assistant.";
        if (mail is not LoggingEmailSender)
            try
            {
                var who = WebUtility.HtmlEncode($"{user.DisplayName} ({user.Email})");
                await mail.SendAsync(site.SalesEmail, $"{site.Name}: {Short(group.Name, 60)} signed up",
                    $"<p><strong>{WebUtility.HtmlEncode(group.Name)}</strong> created an account.</p><p>Administrator: {who}</p><p>{WebUtility.HtmlEncode(started)}</p>",
                    $"{group.Name} created an account.\nAdministrator: {user.DisplayName} ({user.Email})\n\n{started}", ct);
            }
            catch (Exception ex)
            {
                log.LogWarning("The note about a new sign-up (group {GroupId}) could not be emailed: {Error}", group.Id, ex.GetType().Name);
            }

        var (token, expires) = tokens.Create(user, []);
        return new LoginResponse(token, expires, UserDto.From(user), false);
    }

    private const string StartAgain = "That sign-up is no longer waiting for a code. Please start again.";
    private static string Scope(SignUp row) => $"signup:{row.Token}";

    private Task<SignUp?> Waiting(string token, CancellationToken ct)
    {
        var dayAgo = DateTime.UtcNow.AddDays(-1);
        return db.SignUps.FirstOrDefaultAsync(s => s.Token == token && s.CompletedAt == null && s.At >= dayAgo && s.PasswordHash != "", ct);
    }

    private Task<bool> Taken(string email, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Username == email || (u.Email != null && u.Email.ToLower() == email), ct);

    /// <summary>Makes a new code, keeps its hash on the row and emails it. Returns what to answer if the email could not go.</summary>
    private async Task<ActionResult?> SendCode(SignUp row, CancellationToken ct)
    {
        var code = EmailCodes.New();
        var now = DateTime.UtcNow;
        (row.CodeHash, row.CodeExpiresAt, row.CodeSentAt, row.CodeAttempts) = (EmailCodes.Hash(Scope(row), code), now + EmailCodes.Lifetime, now, 0);
        var minutes = EmailCodes.Lifetime.TotalMinutes.ToString("0");
        try
        {
            await mail.SendAsync(row.Email, $"{site.Name}: your verification code",
                $"<p>Welcome to <strong>{WebUtility.HtmlEncode(site.Name)}</strong>. Your verification code is:</p>" +
                $"<p style=\"font-size:28px;letter-spacing:6px;font-family:monospace\"><strong>{code}</strong></p>" +
                $"<p>Enter it on the sign-up page within {minutes} minutes to finish creating your account. If you did not ask for this, you can ignore this email.</p>",
                $"Welcome to {site.Name}. Your verification code is {code}.\n\nEnter it on the sign-up page within {minutes} minutes to finish creating your account. If you did not ask for this, you can ignore this email.", ct);
            return null;
        }
        catch (Exception ex)
        {
            log.LogWarning("A sign-up code could not be emailed: {Error}", ex.GetType().Name);
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "We could not send the verification email right now. Please try again in a minute." });
        }
    }

    private (string html, string text) ContactEmail(ContactRequest r)
    {
        static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var topic = r.Topic switch { "demo" => "A walk-through", "pricing" => "Prices", "support" => "Help with an account", "question" => "A question", _ => "Not said" };
        var rows = new (string, string?)[] { ("Name", r.Name), ("Email", r.Email), ("Company", r.Company), ("Phone", r.Phone), ("Restaurants", r.Restaurants), ("About", topic) };
        var html = $"<p>Sent from the Contact Us page of {H(site.Name)}.</p><table cellpadding=\"4\">" +
                   string.Concat(rows.Where(x => !string.IsNullOrWhiteSpace(x.Item2)).Select(x => $"<tr><td><strong>{x.Item1}</strong></td><td>{H(x.Item2)}</td></tr>")) +
                   $"</table><p style=\"white-space:pre-wrap\">{H(r.Message)}</p><p>Reply to <a href=\"mailto:{H(r.Email)}\">{H(r.Email)}</a>. It is also on the Requests page, to mark as handled.</p>";
        var text = $"Sent from the Contact Us page of {site.Name}.\n\n" + string.Join("\n", rows.Where(x => !string.IsNullOrWhiteSpace(x.Item2)).Select(x => $"{x.Item1}: {x.Item2}")) +
                   $"\n\n{r.Message}\n\nReply to {r.Email}. It is also on the Requests page, to mark as handled.";
        return (html, text);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Short(string s, int max) => s.Length <= max ? s : s[..max];
}
