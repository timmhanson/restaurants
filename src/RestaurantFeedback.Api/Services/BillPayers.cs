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
/// <param name="Alone">Billed by itself now: false for a restaurant that would only get its own bill once it has its own method.</param>
/// <param name="PaidBy">What its charges are charged to now: its own method, its set's, the group's, or nothing (PaidBys).</param>
public record BillUnit(string Unit, string Name, int? RestaurantId, bool Alone, string PaidBy);

public static class PaidBys
{
    public const string Own = "own", Set = "set", Group = "group", None = "none";
}

/// <summary>
/// Who pays each bill. Any restaurant can have a payment method of its own, and one that does is billed by itself
/// whatever way the group has its month split; a set of restaurants the group bills together can have one too. A
/// bill without one of its own is paid with the group's. Everything that divides a month into bills, charges, shows
/// what a bill would be charged to, or asks whether a group can pay goes through here, so the answer is the same
/// everywhere.
/// </summary>
public class BillPayers(AppDbContext db, SiteMailing site)
{
    public static string RestaurantUnit(int restaurantId) => $"r{restaurantId}";
    public static string SetUnit(string set) => $"s:{set.Trim().ToLowerInvariant()}";

    /// <summary>
    /// What can have a payment method of its own: the sets the group bills together (when it bills by set), then
    /// every restaurant. The bill shared by restaurants in no set, and one bill for everything, are paid with the
    /// group's method, so they are not listed.
    /// </summary>
    public async Task<List<BillUnit>> UnitsAsync(int groupId, CancellationToken ct = default)
    {
        var billing = await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == groupId, ct);
        var split = BillSplits.Of(billing);
        var group = billing?.PayMethodId is not null;
        var own = await OwnUnitsAsync(groupId, ct);
        var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == groupId && r.IsActive).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, r.BillSet }).ToListAsync(ct);
        string PaidBy(string unit, bool isSet) => own.Contains(unit) ? isSet ? PaidBys.Set : PaidBys.Own : group ? PaidBys.Group : PaidBys.None;
        var sets = split != BillSplits.Sets ? [] : restaurants.Where(r => !string.IsNullOrWhiteSpace(r.BillSet)).GroupBy(r => SetUnit(r.BillSet!)).OrderBy(g => g.Key)
            .Select(g => new BillUnit(g.Key, g.First().BillSet!.Trim(), null, true, own.Contains(g.Key) ? PaidBys.Own : group ? PaidBys.Group : PaidBys.None)).ToList();
        return sets.Concat(restaurants.Select(r =>
        {
            var unit = UnitFor(split, r.Id, r.Name, r.BillSet, own).Unit;
            return new BillUnit(RestaurantUnit(r.Id), r.Name, r.Id, unit == RestaurantUnit(r.Id), PaidBy(unit, unit.StartsWith("s:")));
        })).ToList();
    }

    /// <summary>
    /// The group's active restaurants whose charges have something to be charged to: the restaurant's own method, its
    /// set's, or the group's. Where a payment method is required, cards are mailed and the assistant is used for
    /// the others only on the group's free uses and credit.
    /// </summary>
    public async Task<HashSet<int>> CoveredRestaurantsAsync(int groupId, CancellationToken ct = default) =>
        (await UnitsAsync(groupId, ct)).Where(u => u.RestaurantId is not null && u.PaidBy != PaidBys.None).Select(u => u.RestaurantId!.Value).ToHashSet();

    /// <summary>The same for one restaurant.</summary>
    public async Task<bool> CoveredAsync(int groupId, int restaurantId, CancellationToken ct = default) => (await CoveredRestaurantsAsync(groupId, ct)).Contains(restaurantId);

    /// <summary>The units of a group that have a payment method of their own.</summary>
    public async Task<HashSet<string>> OwnUnitsAsync(int groupId, CancellationToken ct = default) =>
        (await db.BillPayers.AsNoTracking().Where(p => p.GroupId == groupId && p.PayMethodId != null).Select(p => p.Unit).ToListAsync(ct)).ToHashSet();

    /// <summary>
    /// The bill a restaurant's charges go on, and what that bill is called. A restaurant with a payment method of its
    /// own is billed by itself; otherwise as the group has its month split: by restaurant, with its set (or with the
    /// other restaurants in no set, unit "s:"), or on the one bill for everything (unit "").
    /// </summary>
    public static (string Unit, string? Name) UnitFor(string split, int restaurantId, string restaurant, string? set, IReadOnlySet<string> own) =>
        split == BillSplits.Restaurant || own.Contains(RestaurantUnit(restaurantId)) ? (RestaurantUnit(restaurantId), restaurant)
        : split == BillSplits.Sets ? string.IsNullOrWhiteSpace(set) ? ("s:", BillSplits.OtherRestaurants) : (SetUnit(set), set.Trim())
        : ("", null);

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
        if (await db.GroupBilling.AsNoTracking().AnyAsync(x => x.GroupId == groupId && x.PayMethodId != null, ct)) return true;
        var restaurants = (await UnitsAsync(groupId, ct)).Where(u => u.RestaurantId is not null).ToList();
        return restaurants.Count > 0 && restaurants.All(u => u.PaidBy != PaidBys.None);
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
