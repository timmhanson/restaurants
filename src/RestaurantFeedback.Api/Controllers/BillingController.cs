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
/// What an investment group sees of its billing for mailed cards: this month's use against its limit, each month by
/// restaurant, its bills, and the payment methods it pays them with: one for the group, and one of its own for any
/// restaurant (or set of restaurants billed together). Owners see the use of their own restaurants and, where they
/// hold PayOwnBills, save a payment method for a restaurant of their own and see and pay its bills; everything else
/// (the group's method, the other bills, credit, where bills go) is the group's administrators'.
/// </summary>
[ApiController]
[Route("api/billing")]
[Authorize(Roles = "Owner,GroupAdmin,SuperAdmin")]
public class BillingController(AppDbContext db, AuditService audit, CurrentUserProvider users, SiteMailing site, MailLedger ledger, BillingService billing,
    IPaymentProvider payments, PaymentAccountStore payAccount, PostGridOptions mailOptions, BillPayers payers) : ControllerBase
{
    private const string AdminsOnly = "Only the investment group's administrators can change billing or pay.";
    private const string NotYours = "Only the investment group's administrators, or the restaurant's owner where owners are allowed to, can change how this bill is paid.";

    /// <summary>
    /// May this person save, replace or remove the payment method of this bill, and switch its automatic payment?
    /// The group's administrators for any; an owner who holds PayOwnBills for a restaurant of their own.
    /// </summary>
    private static bool MayManage(CurrentUser me, string? unit) =>
        me.IsGroupWide || (me.Has(ManagerPermission.PayOwnBills) && RestaurantOf(unit ?? "") is int id && me.RestaurantIds.Contains(id));

    /// <summary>Where the payment service sends the person back to: Billing, or the payment step of Getting Started.</summary>
    private static string ReturnPage(string? from) => from == "welcome" ? "/welcome?step=payment&" : "/billing?";

    [HttpGet]
    public async Task<ActionResult<GroupBillingDto>> Get(CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        return await Dto(me, groupId, ct);
    }

    /// <summary>Where the group's bills are sent.</summary>
    [HttpPut("contact")]
    public async Task<ActionResult<GroupBillingDto>> SetContact(BillingContact req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();
        var emailAddress = Clean(req.Email, 200);
        if (emailAddress is not null && (!emailAddress.Contains('@') || emailAddress.Any(char.IsWhiteSpace)))
            return BadRequest(new { message = "Enter one email address for bills, or leave it empty to send them to the group's administrators." });
        var b = await Row(groupId, ct);
        b.BillingName = Clean(req.Name, 200);
        b.BillingEmail = emailAddress;
        b.Street = Clean(req.Street, 200); b.City = Clean(req.City, 100); b.State = Clean(req.State, 20); b.Zip = Clean(req.Zip, 20);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "BillingContactChanged", "Group", groupId, new { b.BillingName, b.BillingEmail, b.Street, b.City, b.State, b.Zip });
        return await Dto(me, groupId, ct);
    }

    /// <summary>
    /// Starts saving a payment method: returns the payment service's own page, where the bank account or card is
    /// entered. Nothing typed there ever reaches this site.
    /// </summary>
    [HttpPost("payment-method/start")]
    public async Task<ActionResult<PaySetupStart>> StartPaymentMethod([FromQuery] string? from, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        if (payAccount.Current is not { } account) return BadRequest(new { message = "Paying on the site is not set up yet. Ask the site's administrator." });
        try
        {
            var b = await Row(groupId, ct);
            if (b.PayCustomerId is null)
            {
                var name = await db.Groups.Where(g => g.Id == groupId).Select(g => g.Name).FirstAsync(ct);
                b.PayCustomerId = await payments.CreateCustomerAsync(account.SecretKey, b.BillingName ?? name, b.BillingEmail, groupId, null, ct);
                await db.SaveChangesAsync(ct);
            }
            var origin = SiteOrigin();
            var link = await payments.StartSetupAsync(account.SecretKey, b.PayCustomerId, $"{origin}{ReturnPage(from)}saved=1", $"{origin}{ReturnPage(from)}saved=0", ct);
            await audit.LogAsync(me, "PaymentMethodSetupStarted", "Group", groupId);
            return new PaySetupStart(link.Url);
        }
        catch (PaymentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Back from the payment service's page: reads what was saved there and keeps its reference and label.</summary>
    [HttpPost("payment-method/finish")]
    public async Task<ActionResult<BillingActionResult>> FinishPaymentMethod(PaySetupFinish req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        if (payAccount.Current is not { } account) return BadRequest(new { message = "Paying on the site is not set up yet." });
        var b = await Row(groupId, ct);
        if (b.PayCustomerId is null || string.IsNullOrWhiteSpace(req.SessionId)) return BadRequest(new { message = "Start again from Add a payment method." });
        try
        {
            var saved = await payments.FinishSetupAsync(account.SecretKey, req.SessionId.Trim(), b.PayCustomerId, ct);
            if (saved is null) return new BillingActionResult(false, "No payment method was saved. Nothing has changed.", await Dto(me, groupId, ct));
            var old = b.PayMethodId;
            b.PayMethodId = saved.MethodId; b.PayKind = saved.Kind; b.PayFunding = saved.Funding; b.PayLabel = saved.Label; b.PayMandateId = saved.MandateId;
            b.PaySetAt = DateTime.UtcNow; b.PaySetBy = me.DisplayName;
            await db.SaveChangesAsync(ct);
            if (old is not null && old != saved.MethodId)
                try { await payments.RemoveMethodAsync(account.SecretKey, old, ct); } catch (PaymentException) { }
            await audit.LogAsync(me, "PaymentMethodSaved", "Group", groupId, new { saved.Label, saved.Kind, saved.Funding, Test = account.Test });
            var percent = ledger.PayFeePercent(b);
            var fee = percent > 0 ? $" Bills paid with it carry a {percent:0.##}% {(saved.Kind == PayKinds.Bank ? "bank account" : "credit card")} fee." : "";
            return new BillingActionResult(true, $"Saved: {saved.Label}.{fee}", await Dto(me, groupId, ct));
        }
        catch (PaymentException ex)
        {
            return new BillingActionResult(false, ex.Message, await Dto(me, groupId, ct));
        }
    }

    [HttpDelete("payment-method")]
    public async Task<ActionResult<GroupBillingDto>> RemovePaymentMethod(CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        var b = await Row(groupId, ct);
        if (b.PayMethodId is not null)
        {
            var own = await db.BillPayers.AsNoTracking().Where(p => p.GroupId == groupId && p.PayMethodId != null).Select(p => p.Unit).ToListAsync(ct);
            if (await db.MailInvoices.AnyAsync(i => i.GroupId == groupId && i.Status == InvoiceStatuses.Processing && !own.Contains(i.Unit), ct))
                return BadRequest(new { message = "A payment from this method is still on its way. Remove it once that bill shows as paid." });
            var label = b.PayLabel;
            if (payAccount.Current is { } account)
                try { await payments.RemoveMethodAsync(account.SecretKey, b.PayMethodId, ct); } catch (PaymentException) { }
            b.PayMethodId = null; b.PayKind = null; b.PayFunding = null; b.PayLabel = null; b.PayMandateId = null; b.PaySetAt = null; b.PaySetBy = null; b.AutoPay = false;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(me, "PaymentMethodRemoved", "Group", groupId, new { Label = label });
        }
        return await Dto(me, groupId, ct);
    }

    /// <summary>Whether each new bill is charged to the saved payment method without anyone pressing Pay.</summary>
    [HttpPut("auto-pay")]
    public async Task<ActionResult<GroupBillingDto>> SetAutoPay(AutoPayRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        var b = await Row(groupId, ct);
        if (req.On && b.PayMethodId is null) return BadRequest(new { message = "Add a payment method first." });
        b.AutoPay = req.On;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "AutoPayChanged", "Group", groupId, new { req.On, With = b.PayLabel });
        return await Dto(me, groupId, ct);
    }

    // ---- A payment method of its own for one restaurant's bill, or one set's ---------------------------------------

    /// <summary>
    /// Starts saving a payment method for one restaurant, or for a set of restaurants the group bills together. As
    /// for the group's own, the account or card is entered on the payment service's page. Each has its own record
    /// there, so what is saved for one can never be claimed for another. A restaurant with a method of its own is
    /// billed by itself from the next bills made.
    /// </summary>
    [HttpPost("payers/start")]
    public async Task<ActionResult<PaySetupStart>> StartPayer(BillPayerStart req, [FromQuery] string? from, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!MayManage(me, req.Unit)) return StatusCode(403, new { message = NotYours });
        if (payAccount.Current is not { } account) return BadRequest(new { message = "Paying on the site is not set up yet. Ask the site's administrator." });
        var unit = (await payers.UnitsAsync(groupId, ct)).FirstOrDefault(u => u.Unit == req.Unit);
        if (unit is null)
            return BadRequest(new { message = "That is not one of your restaurants, or one of the sets of restaurants you are billed for together." });
        try
        {
            var b = await Row(groupId, ct);
            var row = await db.BillPayers.FirstOrDefaultAsync(p => p.GroupId == groupId && p.Unit == unit.Unit, ct);
            if (row is null) db.BillPayers.Add(row = new BillPayer { GroupId = groupId, Unit = unit.Unit });
            row.Name = unit.Name;
            if (row.PayCustomerId is null)
            {
                var group = b.BillingName ?? await db.Groups.Where(g => g.Id == groupId).Select(g => g.Name).FirstAsync(ct);
                row.PayCustomerId = await payments.CreateCustomerAsync(account.SecretKey, $"{unit.Name} ({group})", b.BillingEmail, groupId, unit.Unit, ct);
            }
            await db.SaveChangesAsync(ct);
            var origin = SiteOrigin();
            var link = await payments.StartSetupAsync(account.SecretKey, row.PayCustomerId, $"{origin}{ReturnPage(from)}saved=1&payer={row.Id}", $"{origin}{ReturnPage(from)}saved=0", ct);
            await audit.LogAsync(me, "PaymentMethodSetupStarted", "Group", groupId, new { For = unit.Name }, unit.RestaurantId);
            return new PaySetupStart(link.Url);
        }
        catch (PaymentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Back from the payment service's page for one bill's own method: reads what was saved there and keeps its reference and label.</summary>
    [HttpPost("payers/{id:int}/finish")]
    public async Task<ActionResult<BillingActionResult>> FinishPayer(int id, PaySetupFinish req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (payAccount.Current is not { } account) return BadRequest(new { message = "Paying on the site is not set up yet." });
        var row = await db.BillPayers.FirstOrDefaultAsync(p => p.Id == id && p.GroupId == groupId, ct);
        if (row is not null && !MayManage(me, row.Unit)) return StatusCode(403, new { message = NotYours });
        if (row?.PayCustomerId is null || string.IsNullOrWhiteSpace(req.SessionId)) return BadRequest(new { message = "Start again from Add a bank account or card." });
        try
        {
            var saved = await payments.FinishSetupAsync(account.SecretKey, req.SessionId.Trim(), row.PayCustomerId, ct);
            if (saved is null) return new BillingActionResult(false, "No payment method was saved. Nothing has changed.", await Dto(me, groupId, ct));
            var old = row.PayMethodId;
            row.PayMethodId = saved.MethodId; row.PayKind = saved.Kind; row.PayFunding = saved.Funding; row.PayLabel = saved.Label; row.PayMandateId = saved.MandateId;
            row.PaySetAt = DateTime.UtcNow; row.PaySetBy = me.DisplayName;
            await db.SaveChangesAsync(ct);
            if (old is not null && old != saved.MethodId)
                try { await payments.RemoveMethodAsync(account.SecretKey, old, ct); } catch (PaymentException) { }
            await audit.LogAsync(me, "PaymentMethodSaved", "Group", groupId, new { For = row.Name, saved.Label, saved.Kind, saved.Funding, Test = account.Test }, RestaurantOf(row.Unit));
            var percent = payers.FeePercent(saved.Kind, saved.Funding);
            var fee = percent > 0 ? $" Bills paid with it carry a {percent:0.##}% {(saved.Kind == PayKinds.Bank ? "bank account" : "credit card")} fee." : "";
            return new BillingActionResult(true, $"Saved for {row.Name}: {saved.Label}.{fee}", await Dto(me, groupId, ct));
        }
        catch (PaymentException ex)
        {
            return new BillingActionResult(false, ex.Message, await Dto(me, groupId, ct));
        }
    }

    /// <summary>Takes one bill's own method away: from then on its charges are paid with the group's method (a restaurant's go back onto the group's bills).</summary>
    [HttpDelete("payers/{id:int}")]
    public async Task<ActionResult<GroupBillingDto>> RemovePayer(int id, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        var row = await db.BillPayers.FirstOrDefaultAsync(p => p.Id == id && p.GroupId == groupId, ct);
        if (row is null) return NotFound();
        if (!MayManage(me, row.Unit)) return StatusCode(403, new { message = NotYours });
        if (row.PayMethodId is not null)
        {
            if (await db.MailInvoices.AnyAsync(i => i.GroupId == groupId && i.Unit == row.Unit && i.Status == InvoiceStatuses.Processing, ct))
                return BadRequest(new { message = "A payment from this method is still on its way. Remove it once that bill shows as paid." });
            var label = row.PayLabel;
            if (payAccount.Current is { } account)
                try { await payments.RemoveMethodAsync(account.SecretKey, row.PayMethodId, ct); } catch (PaymentException) { }
            row.PayMethodId = null; row.PayKind = null; row.PayFunding = null; row.PayLabel = null; row.PayMandateId = null; row.PaySetAt = null; row.PaySetBy = null; row.AutoPay = false;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(me, "PaymentMethodRemoved", "Group", groupId, new { For = row.Name, Label = label }, RestaurantOf(row.Unit));
        }
        return await Dto(me, groupId, ct);
    }

    /// <summary>Whether each new bill for that restaurant or set is charged to its own method without anyone pressing Pay.</summary>
    [HttpPut("payers/{id:int}/auto-pay")]
    public async Task<ActionResult<GroupBillingDto>> SetPayerAutoPay(int id, AutoPayRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        var row = await db.BillPayers.FirstOrDefaultAsync(p => p.Id == id && p.GroupId == groupId, ct);
        if (row is null) return NotFound();
        if (!MayManage(me, row.Unit)) return StatusCode(403, new { message = NotYours });
        if (req.On && row.PayMethodId is null) return BadRequest(new { message = "Add a payment method for it first." });
        row.AutoPay = req.On;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "AutoPayChanged", "Group", groupId, new { For = row.Name, req.On, With = row.PayLabel }, RestaurantOf(row.Unit));
        return await Dto(me, groupId, ct);
    }

    /// <summary>The restaurant a bill's unit is, when it is one restaurant's ("r12"), so the audit row is tagged with it.</summary>
    private static int? RestaurantOf(string unit) => unit.StartsWith('r') && int.TryParse(unit.AsSpan(1), out var id) ? id : null;

    /// <summary>
    /// Pays one bill with its saved payment method (its own, or the group's). The person confirms the exact amount
    /// (the bill, plus the fee for a credit card); a different amount is refused, and a bill can only be charged once.
    /// </summary>
    [HttpPost("invoices/{id:int}/pay")]
    public async Task<ActionResult<BillingActionResult>> Pay(int id, PayInvoiceRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        var invoice = await db.MailInvoices.FirstOrDefaultAsync(i => i.Id == id && i.GroupId == groupId, ct);
        if (invoice is null || (!me.IsGroupWide && !MayManage(me, invoice.Unit))) return me.IsGroupWide ? NotFound() : StatusCode(403, new { message = AdminsOnly });
        var payer = await payers.ForAsync(invoice, ct);
        // An owner pays their own restaurant's bill with that restaurant's own method, never with the group's.
        if (!me.IsGroupWide && payer is not { Own: true })
            return StatusCode(403, new { message = "This bill is paid by your investment group. To pay it yourself, add a payment method for the restaurant first." });
        var due = BillingService.Due(invoice);
        var amount = due + payers.Fee(due, payer);
        if (req.ConfirmCents != amount)
            return BadRequest(new { message = $"The amount to pay is now {BillingService.Dollars(amount)}. Nothing was charged; review it and confirm again." });
        var (ok, message) = await billing.ChargeAsync(invoice, me.DisplayName, me.Id, me.Role, ct);
        return new BillingActionResult(ok, message, await Dto(me, groupId, ct));
    }

    /// <summary>
    /// Real or test mailing for the group: "live" or "test" for all its restaurants, or "each" so that each
    /// restaurant decides. The group's administrators choose, unless the System Administrator has fixed it for the
    /// whole site.
    /// </summary>
    [HttpPut("mail-mode")]
    public async Task<ActionResult<GroupBillingDto>> SetMailMode(MailModeRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        if (req.Mode is not (MailChoices.Live or MailChoices.Test or MailChoices.Each)) return BadRequest(new { message = "Choose real mailing, test mailing, or let each restaurant decide." });
        if (GroupPolicy.SiteMode(site.Billing) != MailChoices.Each)
            return BadRequest(new { message = "Real or test mailing is set for the whole site by its administrator, so it cannot be changed here." });
        var b = await Row(groupId, ct);
        if (!GroupPolicy.Decides(b, GroupChoice.Mode))
            return BadRequest(new { message = "Real or test mailing is decided for your investment group by the people who run the site, so it cannot be changed here." });
        var before = GroupPolicy.Mode(b);
        b.MailMode = req.Mode;
        await db.SaveChangesAsync(ct);
        if (before != req.Mode) await audit.LogAsync(me, "GroupMailModeChanged", "Group", groupId, new { before, after = req.Mode });
        return await Dto(me, groupId, ct);
    }

    /// <summary>
    /// How the group's month is billed: one bill for everything, a bill for each restaurant, or bills for sets of
    /// restaurants the group puts together. The group's administrators choose; it applies from the next bills made,
    /// and bills already made stay as they are.
    /// </summary>
    [HttpPut("split")]
    public async Task<ActionResult<GroupBillingDto>> SetSplit(BillSplitRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return BadRequest(new { message = "Select an investment group first." });
        if (!me.IsGroupWide) return StatusCode(403, new { message = AdminsOnly });
        if (req.Split is not (null or BillSplits.One or BillSplits.Restaurant or BillSplits.Sets))
            return BadRequest(new { message = "Choose one bill for everything, a bill for each restaurant, or bills for sets of restaurants." });
        var b = await Row(groupId, ct);
        var before = BillSplits.Of(b);
        if (req.Split is not null) b.BillSplit = req.Split;
        var changed = new List<object>();
        if (req.Sets is { Count: > 0 } wanted)
        {
            var ids = wanted.Select(w => w.RestaurantId).ToList();
            var restaurants = await db.Restaurants.Where(r => r.GroupId == groupId && ids.Contains(r.Id)).ToListAsync(ct);
            if (restaurants.Count != ids.Distinct().Count()) return BadRequest(new { message = "One of the restaurants is not in this investment group." });
            foreach (var r in restaurants)
            {
                var set = wanted.First(w => w.RestaurantId == r.Id).Set?.Trim();
                set = string.IsNullOrEmpty(set) ? null : set;
                if (set == r.BillSet) continue;
                changed.Add(new { r.Id, r.Name, before = r.BillSet, after = set });
                r.BillSet = set;
            }
        }
        await db.SaveChangesAsync(ct);
        if (before != BillSplits.Of(b) || changed.Count > 0)
            await audit.LogAsync(me, "BillSplitChanged", "Group", groupId, new { before, after = BillSplits.Of(b), restaurants = changed });
        return await Dto(me, groupId, ct);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private async Task<GroupBilling> Row(int groupId, CancellationToken ct)
    {
        var b = await db.GroupBilling.FirstOrDefaultAsync(x => x.GroupId == groupId, ct);
        if (b is null) db.GroupBilling.Add(b = new GroupBilling { GroupId = groupId });
        return b;
    }

    /// <summary>The address people use for this site, for the way back from the payment service's page.</summary>
    private string SiteOrigin()
    {
        if (!string.IsNullOrWhiteSpace(site.Billing.SiteUrl)) return site.Billing.SiteUrl;
        var local = Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]";
        // Locally the page may be served by the dev server on another port, which the browser names in Origin.
        if (local && Uri.TryCreate(Request.Headers.Origin.ToString(), UriKind.Absolute, out var o) && o.Host is "localhost" or "127.0.0.1") return o.GetLeftPart(UriPartial.Authority);
        if (!string.IsNullOrWhiteSpace(mailOptions.PublicBaseUrl)) return mailOptions.PublicBaseUrl.TrimEnd('/');
        return $"{(local ? Request.Scheme : "https")}://{Request.Host}";
    }

    private async Task<GroupBillingDto> Dto(CurrentUser me, int groupId, CancellationToken ct)
    {
        var s = site.Billing;
        var terms = await ledger.TermsAsync(groupId, ct);
        var b = await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(x => x.GroupId == groupId, ct);
        var manage = me.IsGroupWide;
        // An owner who may pay for their own restaurants sees those restaurants' methods and bills, and nothing else of the group's.
        var own = !manage && me.Has(ManagerPermission.PayOwnBills);
        var mine = me.RestaurantIds.ToList();
        var myUnits = mine.Select(BillPayers.RestaurantUnit).ToList();
        var since = MailLedger.MonthStart(DateTime.UtcNow).AddMonths(-11);
        // Cards mailed for the group, and cards its restaurants printed themselves where that is charged for.
        var charges = (await ledger.ChargesAsync(groupId, ct)).Where(c => mine.Contains(c.RestaurantId) && c.At >= since).ToList();
        var cards = charges.Select(c => new { c.At, c.RestaurantId, c.Restaurant, c.Cents }).ToList();
        var months = cards.GroupBy(c => MailLedger.MonthKey(c.At)).OrderByDescending(g => g.Key)
            .Select(g => new MailMonth(g.Key, MailLedger.MonthName(g.Key), g.Count(), g.Sum(c => c.Cents),
                g.GroupBy(c => new { c.RestaurantId, c.Restaurant }).OrderBy(r => r.Key.Restaurant)
                    .Select(r => new MailMonthRow(r.Key.RestaurantId, r.Key.Restaurant, r.Count(), r.Sum(c => c.Cents))).ToList())).ToList();
        var thisMonth = MailLedger.MonthKey(DateTime.UtcNow);
        var current = months.FirstOrDefault(m => m.Month == thisMonth);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var payer = await payers.ForGroupAsync(groupId, ct);
        // What Pay would charge, as this person may know it: an owner is never shown the group's own method.
        Payer? Shown(MailInvoice i) => payer(i) is { } p && (manage || p.Own) ? p : null;
        var invoices = manage || own
            ? (await db.MailInvoices.AsNoTracking().Where(i => i.GroupId == groupId && i.Status != InvoiceStatuses.Void && (manage || myUnits.Contains(i.Unit))).OrderByDescending(i => i.Month).ThenBy(i => i.Number).Take(120).ToListAsync(ct))
                .Select(i => new InvoiceDto(i.Id, i.Number, i.Month, MailLedger.MonthName(i.Month), i.Cards, i.TotalCents, DateTime.SpecifyKind(i.IssuedAt, DateTimeKind.Utc), i.DueOn, i.Status,
                    i.Status == InvoiceStatuses.Open && i.DueOn < today, i.PaidAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null, i.PaidHow, i.SurchargeCents,
                    payers.Fee(BillingService.Due(i), Shown(i)), i.PaymentError, BillingService.Lines(i))
                {
                    CreditCents = i.CreditCents, DueCents = BillingService.Due(i), For = i.UnitName, PaidWith = i.PaidWith,
                    PayWith = Shown(i)?.Label, PayKind = Shown(i)?.Kind, PayOwn = Shown(i)?.Own ?? false, PayFeePercent = payers.FeePercent(Shown(i))
                }).ToList()
            : [];
        // Everything that can have a payment method of its own (the sets billed together, then each restaurant),
        // with its method if it has one; and methods saved for what is no longer billed (a set that was renamed, a
        // restaurant that closed), so they can still be seen and removed. An owner gets their own restaurants only.
        var allUnits = manage || own ? await payers.UnitsAsync(groupId, ct) : [];
        var units = allUnits.Where(u => MayManage(me, u.Unit)).ToList();
        var rows = manage || own ? (await db.BillPayers.AsNoTracking().Where(p => p.GroupId == groupId).ToListAsync(ct)).Where(r => MayManage(me, r.Unit)).ToList() : [];
        BillPayerDto PayerDto(string unit, string name, BillUnit? now)
        {
            var row = rows.FirstOrDefault(r => r.Unit == unit);
            var has = row?.PayMethodId is not null;
            return new BillPayerDto(unit, name, row?.Id, has ? new PayMethodDto(row!.PayKind ?? PayKinds.Card, row.PayFunding, row.PayLabel ?? "Saved payment method",
                row.PaySetAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null, row.PaySetBy) : null, has && row!.AutoPay, now is not null, has ? payers.FeePercent(row!.PayKind, row.PayFunding) : 0)
            {
                RestaurantId = now?.RestaurantId, Alone = now?.Alone ?? false, PaidBy = now?.PaidBy ?? (has ? PaidBys.Own : PaidBys.None)
            };
        }
        var payerRows = units.Select(u => PayerDto(u.Unit, u.Name, u))
            .Concat(rows.Where(r => r.PayMethodId is not null && units.All(u => u.Unit != r.Unit)).OrderBy(r => r.Name).Select(r => PayerDto(r.Unit, r.Name, null))).ToList();
        // Where a payment method is needed, the restaurants (of this person's) that have nothing to be charged to.
        var uncovered = allUnits.Where(u => u.RestaurantId is int id && mine.Contains(id) && u.PaidBy == PaidBys.None).Select(u => u.Name).ToList();
        // The group's credit account, without the System Administrator's notes.
        var creditRows = manage ? await db.GroupCredits.AsNoTracking().Where(c => c.GroupId == groupId).OrderByDescending(c => c.Id).Take(100).ToListAsync(ct) : [];
        // After the group's billing was archived, the lines from before it are shown as one: what was carried over.
        GroupCreditLine? carried = null;
        if (manage && await ledger.BillingFromAsync(groupId, ct) is { } archivedAt)
        {
            var before = await db.GroupCredits.AsNoTracking().Where(c => c.GroupId == groupId && c.CreatedAt < archivedAt).SumAsync(c => (int?)c.AmountCents, ct) ?? 0;
            creditRows = creditRows.Where(c => c.CreatedAt >= archivedAt).ToList();
            if (before != 0) carried = new GroupCreditLine(DateTime.SpecifyKind(archivedAt, DateTimeKind.Utc), "carried", "Carried over", before, null);
        }
        var billNumbers = manage ? await db.MailInvoices.AsNoTracking().Where(i => i.GroupId == groupId).ToDictionaryAsync(i => i.Id, i => i.Number, ct) : [];
        var creditBalance = manage ? await billing.CreditBalanceAsync(groupId, ct) : 0;
        var method = manage && b?.PayMethodId is not null
            ? new PayMethodDto(b.PayKind ?? PayKinds.Card, b.PayFunding, b.PayLabel ?? "Saved payment method", b.PaySetAt is { } set ? DateTime.SpecifyKind(set, DateTimeKind.Utc) : null, b.PaySetBy)
            : null;
        return new GroupBillingDto(manage, site.Any is not null && terms.Enabled && terms.LimitCents > 0, terms.AllTest || site.Live is null, terms.PriceCents, terms.LimitCents,
            // The monthly limit is about cards mailed for the group, so what counts against it leaves out the cards it printed itself.
            charges.Where(c => !c.Printed && MailLedger.MonthKey(c.At) == thisMonth).Sum(c => c.Cents), current?.Cards ?? 0, payAccount.Current is not null, terms.PayRequired, payAccount.Current?.Test ?? false, s.CardFeePercent, s.BankFeePercent, method, b?.AutoPay ?? false,
            manage ? new BillingContact(b?.BillingName, b?.BillingEmail, b?.Street, b?.City, b?.State, b?.Zip) : new BillingContact(null, null, null, null, null, null),
            s.BusinessName, s.BusinessEmail, s.PayInstructions, s.BillDay, s.DueDays, months, invoices,
            invoices.Where(i => i.Status == InvoiceStatuses.Open).Sum(i => i.DueCents))
        {
            CreditCents = creditBalance,
            Bills = manage ? new BillSplitDto(BillSplits.Of(b), (await db.Restaurants.AsNoTracking().Where(r => r.GroupId == groupId && r.IsActive).OrderBy(r => r.Name).ToListAsync(ct))
                .Select(r => new BillSetRow(r.Id, r.Name, string.IsNullOrWhiteSpace(r.BillSet) ? null : r.BillSet.Trim())).ToList()) : null,
            Payers = payerRows,
            CanManageOwn = own,
            PayCovered = manage ? terms.HasPayMethod : uncovered.Count == 0,
            Uncovered = uncovered,
            PrintFeeCents = terms.PrintFeeCents,
            MailMode = GroupPolicy.SiteMode(s) is var siteMode && siteMode != MailChoices.Each ? siteMode : GroupPolicy.Mode(b),
            MailModeSetBySite = GroupPolicy.SiteMode(s) != MailChoices.Each || !GroupPolicy.Decides(b, GroupChoice.Mode),
            Credits = creditRows.Select(c => new GroupCreditLine(DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc), c.Kind, CreditKinds.Label(c.Kind), c.AmountCents,
                c.InvoiceId is int id ? billNumbers.GetValueOrDefault(id) : null)).Concat(carried is null ? [] : new[] { carried }).ToList()
        };
    }
}
