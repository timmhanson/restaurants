using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

/// <summary>
/// What the site calls itself to people who are not signed in, and how much of the public side (Contact Us, creating
/// an account, a forgotten password) one visitor may use in a short time.
/// </summary>
public class SiteOptions
{
    public string Name { get; set; } = "Next One On Us";
    public string Company { get; set; } = "Granary Software, LLC";
    public string CompanyUrl { get; set; } = "https://granarysoftware.com";
    /// <summary>Where a new Contact Us request and a new sign-up are emailed.</summary>
    public string SalesEmail { get; set; } = "sales@granarysoftware.com";
    /// <summary>The site's own address, where its other names send people.</summary>
    public string Home { get; set; } = "https://nextoneonus.com";
    /// <summary>
    /// Other domain names that point at the site. Anyone arriving by one is sent to the same page at <see cref="Home"/>.
    /// The site's first address (…azurewebsites.net) is not one of them: cards already printed carry it, so it keeps working.
    /// </summary>
    public string[] RedirectHosts { get; set; } = ["nextoneisonus.com", "www.nextoneisonus.com", "nextvisitonus.com", "www.nextvisitonus.com"];
    public int ContactPerHour { get; set; } = 5;
    /// <summary>For the whole site, so a flood cannot fill the database or the mailbox.</summary>
    public int ContactPerDay { get; set; } = 300;
    public int SignUpsPerHour { get; set; } = 5;
    public int SignUpsPerDay { get; set; } = 200;
    public int CodeTriesPerHour { get; set; } = 30;
    public int ForgotPerQuarterHour { get; set; } = 8;
}

/// <summary>Limits on what somebody who is not signed in may do, counted per visitor's address in memory.</summary>
public static class PublicGuard
{
    /// <summary>
    /// The visitor's address. Behind App Service the last entry of X-Forwarded-For is the one its own front end
    /// added, so it cannot be made up by the visitor; without the header it is the connection's address.
    /// </summary>
    public static string ClientIp(HttpContext ctx)
    {
        var forwarded = ctx.Request.Headers["X-Forwarded-For"].ToString();
        var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (!string.IsNullOrEmpty(last))
        {
            // "203.0.113.7:51234" or "[2001:db8::1]:51234": drop the port.
            if (last.StartsWith('[') && last.Contains(']')) last = last[1..last.IndexOf(']')];
            else if (last.Count(c => c == ':') == 1) last = last[..last.IndexOf(':')];
            return last.Length > 64 ? last[..64] : last;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    /// <summary>True while this key has been used fewer than <paramref name="max"/> times in the window; counts this use.</summary>
    public static bool Allow(IMemoryCache cache, string key, int max, TimeSpan window)
    {
        var counter = cache.GetOrCreate("public:" + key, e =>
        {
            e.AbsoluteExpirationRelativeToNow = window;
            return new Counter();
        })!;
        return Interlocked.Increment(ref counter.Count) <= max;
    }

    private sealed class Counter { public int Count; }

    private static readonly Regex Email = new(@"^[^@\s]{1,64}@[^@\s.]+(\.[^@\s.]+)+$", RegexOptions.Compiled);
    public static bool LooksLikeEmail(string? s) => s is { Length: <= 200 } && Email.IsMatch(s);
}

/// <summary>The 6-digit codes emailed to prove an address belongs to the person: made at random, kept only as a hash.</summary>
public static class EmailCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    public const int MaxAttempts = 5;

    public static string New() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
    public static string Hash(string scope, string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}:{code.Trim()}")));
    public static bool Matches(string? hash, string scope, string code) =>
        hash is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(Hash(scope, code)));
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
}

/// <summary>Whether people may create an account by themselves: the System Administrator's switch, on unless switched off.</summary>
public static class SelfSignUp
{
    public const string Setting = "public.signup";

    public static async Task<bool> SwitchedOnAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Setting, ct))?.Value != "off";

    /// <summary>It also needs email that really sends (the code has to arrive); locally the code goes to the log instead.</summary>
    public static async Task<bool> OpenAsync(AppDbContext db, IEmailSender mail, IWebHostEnvironment env, CancellationToken ct = default) =>
        CanEmail(mail, env) && await SwitchedOnAsync(db, ct);

    public static bool CanEmail(IEmailSender mail, IWebHostEnvironment env) => mail is not LoggingEmailSender || env.IsDevelopment();

    /// <summary>
    /// What a group that signs up by itself starts with on the "Please enjoy ___" line: plain rewards any restaurant
    /// can honour, for its administrator to change in Getting Started.
    /// </summary>
    public static List<string> StartingOffers =>
        ["A free meal", "A free sandwich", "A free dessert", "A free drink", "A free kids' meal", "$5 off your next visit", "$10 off your next visit"];

    public const string New = "new", Handled = "handled";
}
