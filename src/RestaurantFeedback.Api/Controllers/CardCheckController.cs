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
/// Checking a scanned coupon card. The QR code on a card leads here. Only someone signed in can ask, the code's
/// signature must match (so it cannot be made up or altered), and the card's details are shown only to people who
/// work at its restaurant, and to System Administrators, who can check any card from any investment group (to look,
/// not to redeem: that is done at the restaurant, or by opening the group with Impersonate). What comes back is the
/// card as the site has it, so a card whose printed offer or dates
/// were changed by hand is caught by comparing it with the screen. Every check is written to the audit log.
/// </summary>
[ApiController]
[Route("api/cards")]
[Authorize]
public class CardCheckController(AppDbContext db, AuditService audit, CurrentUserProvider users, CardCodes codes) : ControllerBase
{
    [HttpGet("check/{code}")]
    public async Task<ActionResult<CardCheck>> Check(string code, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (codes.Read(code) is not { } cardId)
        {
            await audit.LogAsync(me, "CardCodeRejected", details: new { Reason = "The code is not one this site issued, or it was altered." });
            return new CardCheck(false, "This is not a genuine card code. It was not issued by this site, or it has been altered. Do not accept the coupon on the strength of it.", null, false);
        }
        // An archived card is still a card in a guest's hand: it is looked up too, to be read only.
        var c = await db.Comments.AsNoTracking().IgnoreQueryFilters().Where(x => !x.IsDeleted).Include(x => x.Restaurant).ThenInclude(r => r.Group).FirstOrDefaultAsync(x => x.PublicId == cardId, ct);
        if (c is null)
        {
            await audit.LogAsync(me, "CardCodeRejected", details: new { Reason = "The card's record no longer exists.", CardId = cardId });
            return new CardCheck(false, "This code was issued by this site, but the card's record has since been removed. Do not accept the coupon.", null, false);
        }
        // A System Administrator who is not inside this card's group still sees it, whichever group it is from.
        var forSystem = me.IsSuperAdmin && !me.CanAccessRestaurant(c.RestaurantId);
        if (!forSystem && !me.CanAccessRestaurant(c.RestaurantId))
        {
            // Genuine, but not this person's restaurant: say so without showing the guest or the offer.
            await audit.LogAsync(me, "CardCodeChecked", "Comment", c.Id, new { CardId = cardId, Shown = false }, c.RestaurantId, c.Restaurant.GroupId);
            return new CardCheck(true, "This is a genuine card from this site, but it belongs to a restaurant you do not work at, so its details are not shown.", null, false);
        }
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var expired = c.RedeemedOn is null && today > c.ExpiresOn;
        var archived = c.ArchiveId != 0;
        var message = archived && !forSystem
            ? (c.RedeemedOn is not null ? $"Genuine, but already redeemed on {c.RedeemedOn:MMM d, yyyy}. Do not accept it again."
                : expired ? $"Genuine, but it expired on {c.ExpiresOn:MMM d, yyyy}."
                : "Genuine. This card is from before your records were started afresh, so it cannot be opened or marked redeemed here. Check that the card in your hand says the same as below.")
            : c.RedeemedOn is not null
            ? $"Genuine, but already redeemed on {c.RedeemedOn:MMM d, yyyy}{(string.IsNullOrWhiteSpace(c.RedeemedByName) ? "" : $" by {c.RedeemedByName}")}. Do not accept it again."
            : expired ? $"Genuine, but it expired on {c.ExpiresOn:MMM d, yyyy}."
            : "Genuine, and not redeemed yet. Check that the card in your hand says the same as below.";
        await audit.LogAsync(me, "CardCodeChecked", "Comment", c.Id, new { CardId = cardId, Shown = true, Redeemed = c.RedeemedOn is not null, Expired = expired, AsSystemAdministrator = forSystem, Archived = archived },
            c.RestaurantId, c.Restaurant.GroupId);
        return new CardCheck(true, message,
            new CardCheckDetails(c.Id, c.PublicId, c.Restaurant.Name, $"{c.GuestFirstName} {c.GuestLastName}".Trim(), c.CouponOffer, c.DateIssued, c.ExpiresOn, expired,
                c.RedeemedOn, c.RedeemedByName, c.SentAt is not null, !forSystem && !archived && me.Has(ManagerPermission.ViewComments))
            {
                Group = me.IsSuperAdmin ? c.Restaurant.Group.Name : null,
                Reason = forSystem ? c.Reason : null,
                VisitDate = forSystem ? c.VisitDate : null,
                SentOn = forSystem && c.SentAt is { } sent ? DateOnly.FromDateTime(sent) : null,
                MailedForThem = forSystem && c.MailId is not null && c.MailStatus != MailStatuses.Cancelled
            },
            !forSystem && !archived && c.RedeemedOn is null && me.Has(ManagerPermission.MarkResponded))
        {
            SystemView = forSystem, Archived = archived && forSystem
        };
    }
}
