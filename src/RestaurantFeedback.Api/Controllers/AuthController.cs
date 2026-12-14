using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Auth;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AppDbContext db, TokenService tokens, IPasswordHasher<AppUser> hasher, AuditService audit, PasswordCodeService codes,
    Microsoft.Extensions.Caching.Memory.IMemoryCache cache, SiteOptions site, IEmailSender mail, EmailOptions emailOptions, IWebHostEnvironment env) : ControllerBase
{
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest req)
    {
        var username = req.Username.Trim().ToLowerInvariant();
        var user = await db.Users.Include(u => u.UserRestaurants).Include(u => u.Group)
            .FirstOrDefaultAsync(u => u.Username == username);
        // People sign in with their email address. Where it is not itself a login, it may be the address on an
        // account that has a username from before; where it is on several of those, the password says which.
        if (user is null && username.Contains('@'))
        {
            var withAddress = await db.Users.Include(u => u.UserRestaurants).Include(u => u.Group)
                .Where(u => u.Role != UserRole.TeamMember && u.Email != null && u.Email.ToLower() == username).OrderBy(u => u.Id).Take(10).ToListAsync();
            var fits = withAddress.Where(u => u.IsActive && u.Group is not { IsActive: false }
                                              && hasher.VerifyHashedPassword(u, u.PasswordHash, req.Password) != PasswordVerificationResult.Failed).ToList();
            user = fits.Count == 1 ? fits[0] : withAddress.Count == 1 ? withAddress[0] : null;
        }
        if (user is null || !user.IsActive || user.Group is { IsActive: false } ||
            hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
        {
            await audit.LogRawAsync(user?.Id, username, user?.Role, user?.GroupId, "LoginFailed");
            return Unauthorized(new { message = "That email address (or team login) and password do not match." });
        }

        user.LastLoginAt = DateTime.UtcNow;
        // A forced password change needs an emailed code. With no email on file it can never be completed, so
        // release the account rather than trap the person on the password page.
        if (user.MustChangePassword && string.IsNullOrWhiteSpace(user.Email)) user.MustChangePassword = false;
        await db.SaveChangesAsync();
        var (token, expires) = tokens.Create(user, user.UserRestaurants.Select(x => x.RestaurantId));
        await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "Login");
        return new LoginResponse(token, expires, UserDto.From(user), user.MustChangePassword);
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<ActionResult<UserDto>> Me()
    {
        var cu = new CurrentUser(User);
        var user = await db.Users.Include(u => u.UserRestaurants).Include(u => u.Group).FirstOrDefaultAsync(u => u.Id == cu.Id);
        return user is null || !user.IsActive ? Unauthorized() : UserDto.From(user);
    }

    /// <summary>Step 1 of a self-service password change: email a 6-digit code to the address on file.</summary>
    [HttpPost("change-password/request")]
    [Authorize]
    public async Task<ActionResult<CodeSentResponse>> RequestPasswordCode(CancellationToken ct)
    {
        var cu = new CurrentUser(User);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == cu.Id, ct);
        if (user is null || !user.IsActive) return Unauthorized();
        if (string.IsNullOrWhiteSpace(user.Email))
            return BadRequest(new { message = "There is no email address on file for your account. Ask an owner to add one before changing your password." });
        var wait = codes.SecondsUntilResend(user);
        if (wait > 0) return BadRequest(new { message = $"A code was sent recently. You can request another in {wait} seconds." });

        DateTime expires;
        try { expires = await codes.IssueAsync(user, ct); }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            await audit.LogAsync(cu, "PasswordCodeEmailFailed", "User", user.Id, new { error = ex.Message });
            return StatusCode(502, new { message = "We could not send the verification email right now. Please try again in a minute." });
        }
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(cu, "PasswordCodeSent", "User", user.Id, new { email = AcsEmailSender.Mask(user.Email) });
        return new CodeSentResponse(AcsEmailSender.Mask(user.Email), expires, (int)PasswordCodeService.ResendCooldown.TotalSeconds);
    }

    /// <summary>
    /// Step 2: any signed-in user may change their own password with the current password plus the emailed code.
    /// Returns a fresh token (clears the must-change flag).
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<ActionResult<LoginResponse>> ChangePassword(ChangePasswordRequest req)
    {
        var cu = new CurrentUser(User);
        var user = await db.Users.Include(u => u.UserRestaurants).Include(u => u.Group).FirstOrDefaultAsync(u => u.Id == cu.Id);
        if (user is null || !user.IsActive) return Unauthorized();
        var (codeOk, codeError) = codes.Verify(user, req.Code);
        if (!codeOk)
        {
            await db.SaveChangesAsync(); // persist the attempt counter
            await audit.LogAsync(cu, "PasswordCodeRejected", "User", user.Id, new { reason = codeError });
            return BadRequest(new { message = codeError });
        }
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
            return BadRequest(new { message = "Current password is incorrect. Request a new code and try again." });
        if (req.NewPassword == req.CurrentPassword)
            return BadRequest(new { message = "The new password must be different from the current one. Request a new code and try again." });
        user.PasswordHash = hasher.HashPassword(user, req.NewPassword);
        user.MustChangePassword = false;
        await db.SaveChangesAsync();
        await audit.LogAsync(cu, "ChangePassword", "User", user.Id);
        var (token, expires) = tokens.Create(user, user.UserRestaurants.Select(x => x.RestaurantId));
        return new LoginResponse(token, expires, UserDto.From(user), false);
    }

    /// <summary>
    /// A forgotten password, step 1: emails a 6-digit code to the address on the account. The answer is the same
    /// whether or not the account exists or has an email, so nobody can find out who has a login here.
    /// </summary>
    [HttpPost("forgot")]
    [AllowAnonymous]
    public async Task<IActionResult> Forgot(ForgotPasswordRequest req, CancellationToken ct)
    {
        if (!PublicGuard.Allow(cache, $"forgot:{PublicGuard.ClientIp(HttpContext)}", site.ForgotPerQuarterHour, TimeSpan.FromMinutes(15)))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Too many tries in a short time. Please wait a while and try again." });
        var same = Ok(new { message = "If that login has an email address on file, a 6-digit code is on its way to it.", resendAfterSeconds = (int)PasswordCodeService.ResendCooldown.TotalSeconds });
        if (!SelfSignUp.CanEmail(mail, env)) return same;
        var login = req.Login.Trim().ToLowerInvariant();
        var (user, shared) = await ForReset(login, false, ct);
        if (user is null)
        {
            // One address on several logins: say which, to the address itself, so the person can name the one they mean.
            if (shared.Count > 1 && PublicGuard.Allow(cache, $"forgot-shared:{login}", 1, PasswordCodeService.ResendCooldown))
                try
                {
                    var names = string.Join(", ", shared.Select(u => u.Username));
                    await mail.SendAsync(login, $"{emailOptions.AppName}: which login?",
                        $"<p>Somebody asked to reset a password for this email address, which is on more than one {System.Net.WebUtility.HtmlEncode(emailOptions.AppName)} login:</p><p><strong>{System.Net.WebUtility.HtmlEncode(names)}</strong></p><p>On the Forgot password screen, enter the login name you mean in place of the email address. If this was not you, you can ignore this email.</p>",
                        $"Somebody asked to reset a password for this email address, which is on more than one {emailOptions.AppName} login: {names}.\n\nOn the Forgot password screen, enter the login name you mean in place of the email address. If this was not you, you can ignore this email.", ct);
                }
                catch (Exception) { /* Nothing to tell the visitor either way. */ }
            return same;
        }
        if (string.IsNullOrWhiteSpace(user.Email) || codes.SecondsUntilResend(user) > 0) return same;
        try { await codes.IssueAsync(user, ct, forgotten: true); }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "PasswordCodeEmailFailed", "User", user.Id, new { error = ex.GetType().Name });
            return same;
        }
        await db.SaveChangesAsync(ct);
        await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "PasswordResetCodeSent", "User", user.Id, new { email = AcsEmailSender.Mask(user.Email) });
        return same;
    }

    /// <summary>A forgotten password, step 2: the emailed code and a new password. Signs the person in.</summary>
    [HttpPost("reset")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponse>> Reset(ResetPasswordRequest req, CancellationToken ct)
    {
        if (!PublicGuard.Allow(cache, $"code:{PublicGuard.ClientIp(HttpContext)}", site.CodeTriesPerHour, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Too many tries in a short time. Please wait a while and try again." });
        // One answer for every way it can fail, so it does not say whether the login exists.
        var wrong = BadRequest(new { message = "That code is not correct, or it has expired. Check it, or ask for a new one." });
        var (user, _) = await ForReset(req.Login.Trim().ToLowerInvariant(), true, ct);
        if (user is null) return wrong;
        var (ok, reason) = codes.Verify(user, req.Code);
        if (!ok)
        {
            await db.SaveChangesAsync(ct); // the count of tries
            await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "PasswordCodeRejected", "User", user.Id, new { reason });
            return wrong;
        }
        user.PasswordHash = hasher.HashPassword(user, req.NewPassword);
        user.MustChangePassword = false;
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "PasswordResetByEmail", "User", user.Id);
        await audit.LogRawAsync(user.Id, user.Username, user.Role, user.GroupId, "Login");
        var (token, expires) = tokens.Create(user, user.UserRestaurants.Select(x => x.RestaurantId));
        return new LoginResponse(token, expires, UserDto.From(user), false);
    }

    /// <summary>
    /// The account a forgotten password is for: the username, or else the one login with that email address. Shared
    /// team logins are reset by a manager, never by email. Also returns the logins when an address is on several.
    /// </summary>
    private async Task<(AppUser? user, List<AppUser> shared)> ForReset(string login, bool forSignIn, CancellationToken ct)
    {
        var q = db.Users.Include(u => u.Group).Where(u => u.IsActive && u.Role != UserRole.TeamMember && (u.Group == null || u.Group.IsActive));
        if (forSignIn) q = q.Include(u => u.UserRestaurants);
        var byName = await q.FirstOrDefaultAsync(u => u.Username == login, ct);
        if (byName is not null) return (byName, []);
        var byEmail = await q.Where(u => u.Email != null && u.Email.ToLower() == login).Take(10).ToListAsync(ct);
        return (byEmail.Count == 1 ? byEmail[0] : null, byEmail);
    }
}
