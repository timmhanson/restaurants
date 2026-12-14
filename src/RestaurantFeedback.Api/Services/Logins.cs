using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

/// <summary>
/// What a person signs in with. People sign in with their email address: no screen asks for a username or offers
/// one. Only a shared team login, which has no email address, is given a login name; a username someone was given
/// before keeps working. Either way it is kept in <see cref="AppUser.Username"/>, lower case and unique, so a person's
/// email address is simply what is there.
/// </summary>
public static class Logins
{
    /// <summary>The login for a new or edited account: the username when one was typed, otherwise the email address.</summary>
    /// <param name="error">Why there is none, to show the person filling in the form.</param>
    public static string? For(string? username, string? email, UserRole role, out string? error)
    {
        error = null;
        var name = (username ?? "").Trim().ToLowerInvariant();
        if (name.Length > 0)
        {
            if (name.Length is < 3 or > 100) error = "A login name is 3 to 100 characters.";
            return error is null ? name : null;
        }
        if (role == UserRole.TeamMember)
        {
            error = "A team login needs a login name (for example team-joliet): it is shared, so it has no email address to sign in with.";
            return null;
        }
        var address = (email ?? "").Trim().ToLowerInvariant();
        if (address.Length == 0) error = "Enter their email address. It is what they sign in with.";
        else if (!PublicGuard.LooksLikeEmail(address)) error = "Check the email address. It is what they sign in with.";
        else if (address.Length > 100) error = "That email address is too long to sign in with (100 characters at most).";
        return error is null ? address : null;
    }

    /// <summary>Whether another account already signs in with this.</summary>
    public static Task<bool> TakenAsync(AppDbContext db, string login, int exceptUserId = 0, CancellationToken ct = default) =>
        db.Users.AnyAsync(u => u.Username == login && u.Id != exceptUserId, ct);

    public static string TakenMessage(string login) =>
        login.Contains('@') ? $"Someone already signs in with {login}." : "That login name is already taken.";
}
