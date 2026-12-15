using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

/// <summary>
/// The saved payment method a bill is charged to: the references the payment service gave for it, and a label.
/// </summary>
/// <param name="Unit">The bill it belongs to ("r12", "s:north"), or null for the group's own method.</param>
/// <param name="For">The restaurant or set it pays for, or null for the group's own method.</param>
public record Payer(string? Unit, string? For, string CustomerId, string MethodId, string Kind, string? Funding, string? MandateId, string Label, bool AutoPay)
{
    /// <summary>The bill's own method, not the group's.</summary>
    public bool Own => Unit is not null;
}

/// <summary>One of the bills a group's month is split into, which can have a payment method of its own.</summary>
/// <param name="RestaurantId">The restaurant, when the bill is one restaurant's.</param>
public record BillUnit(string Unit, string Name, int? RestaurantId);

/// <summary>
/// Who pays each bill. A group that has its month split into a bill for each restaurant (or for each set of
/// restaurants) can save a payment method for any of those bills; a bill without one of its own is paid with the
/// group's. Everything that charges, shows what a bill would be charged to, or asks whether a group can pay goes
/// through here, so the answer is the same everywhere.
/// </summary>
public class BillPayers(AppDbContext db, SiteMailing site)
{
    public static string RestaurantUnit(int restaurantId) => $"r{restaurantId}";
    public static string SetUnit(string set) => $"s:{set.Trim().ToLowerInvariant()}";

    /// <summary>
    /// The bills the group's month is split into now, each of which can have its own method: its restaurants, or
    /// the sets it has named. Restaurants in no set share a bill that is paid with the group's method, so that bill
    /// is not listed; a group with one bill for everything has none.
    /// </summary>
    public async Task<List<BillUnit>> UnitsAsync(int groupId, CancellationToken ct = default)
    {
        var split = BillSplits.Of(await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == groupId, ct));
        if (split == BillSplits.One) return [];
        var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == groupId && r.IsActive).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, r.BillSet }).ToListAsync(ct);
        if (split == BillSplits.Restaurant) return restaurants.Select(r => new BillUnit(RestaurantUnit(r.Id), r.Name, r.Id)).ToList();
        return restaurants.Where(r => !string.IsNullOrWhiteSpace(r.BillSet)).GroupBy(r => SetUnit(r.BillSet!)).OrderBy(g => g.Key)
            .Select(g => new BillUnit(g.Key, g.First().BillSet!.Trim(), null)).ToList();
    }

    /// <summary>The unit a restaurant's charges are billed with now, or null when they go on a bill paid with the group's method.</summary>
    private static string? UnitOf(string split, int restaurantId, string? set) =>
        split == BillSplits.Restaurant ? RestaurantUnit(restaurantId)
        : split == BillSplits.Sets && !string.IsNullOrWhiteSpace(set) ? SetUnit(set)
        : null;

    public static Payer? Of(GroupBilling? b) =>
        b is { PayMethodId: not null, PayCustomerId: not null, PayKind: not null }
            ? new Payer(null, null, b.PayCustomerId, b.PayMethodId, b.PayKind, b.PayFunding, b.PayMandateId, b.PayLabel ?? "the saved payment method", b.AutoPay) : null;

    public static Payer? Of(BillPayer? p) =>
        p is { PayMethodId: not null, PayCustomerId: not null, PayKind: not null }
            ? new Payer(p.Unit, p.Name, p.PayCustomerId, p.PayMethodId, p.PayKind, p.PayFunding, p.PayMandateId, p.PayLabel ?? "the saved payment method", p.AutoPay) : null;

    /// <summary>What a bill is charged to: its own method when its unit has one, else the group's, else nothing.</summary>
    public async Task<Payer?> ForAsync(MailInvoice invoice, CancellationToken ct = default)
    {
        if (invoice.Unit.Length > 0 && Of(await db.BillPayers.AsNoTracking().FirstOrDefaultAsync(p => p.GroupId == invoice.GroupId && p.Unit == invoice.Unit, ct)) is { } own) return own;
        return Of(await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == invoice.GroupId, ct));
    }

    /// <summary>The same for many bills of one group at once, without asking the database for each.</summary>
    public async Task<Func<MailInvoice, Payer?>> ForGroupAsync(int groupId, CancellationToken ct = default)
    {
        var group = Of(await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == groupId, ct));
        var own = (await db.BillPayers.AsNoTracking().Where(p => p.GroupId == groupId && p.PayMethodId != null).ToListAsync(ct)).ToDictionary(p => p.Unit, Of);
        return invoice => invoice.Unit.Length > 0 && own.GetValueOrDefault(invoice.Unit) is { } mine ? mine : group;
    }

    /// <summary>
    /// Whether every bill the group would get has something to be charged to: the group has a method of its own, or
    /// every one of its restaurants is billed with a unit that has one.
    /// </summary>
    public async Task<bool> CoveredAsync(int groupId, CancellationToken ct = default)
    {
        var b = await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(x => x.GroupId == groupId, ct);
        if (b?.PayMethodId is not null) return true;
        var split = BillSplits.Of(b);
        if (split == BillSplits.One) return false;
        var paid = (await db.BillPayers.AsNoTracking().Where(p => p.GroupId == groupId && p.PayMethodId != null).Select(p => p.Unit).ToListAsync(ct)).ToHashSet();
        if (paid.Count == 0) return false;
        var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == groupId && r.IsActive).Select(r => new { r.Id, r.BillSet }).ToListAsync(ct);
        return restaurants.Count > 0 && restaurants.All(r => UnitOf(split, r.Id, r.BillSet) is { } unit && paid.Contains(unit));
    }

    /// <summary>
    /// The percentage a kind of payment method adds to a bill: the card fee for a credit card, the bank fee for a
    /// bank account, nothing for a debit or prepaid card.
    /// </summary>
    public decimal FeePercent(string? kind, string? funding) => (kind, funding) switch
    {
        (PayKinds.Card, "credit") => site.Billing.CardFeePercent,
        (PayKinds.Bank, _) => site.Billing.BankFeePercent,
        _ => 0m
    };

    public decimal FeePercent(Payer? p) => FeePercent(p?.Kind, p?.Funding);

    /// <summary>That fee on an amount, to the nearest cent.</summary>
    public int Fee(int cents, Payer? p) => (int)Math.Round(cents * FeePercent(p) / 100m, MidpointRounding.AwayFromZero);
}
