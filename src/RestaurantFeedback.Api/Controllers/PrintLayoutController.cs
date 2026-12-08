using System.Text.Json;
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
/// The card a group prints itself, laid out in the card designer (PostcardSettings.Items). The layout is part of
/// the group's settings and is saved with them; this gives the print screens and the designer what they need to
/// draw it (the pictures, the ink colour, what each field prints for each restaurant), what a layout starts from
/// (the back of the card as it is mailed), and the assistant's help: it finds the blanks on a picture of a
/// pre-printed card. That help is free to the group and counted with its free card designs (AiRequest, kind
/// "design"); whatever the assistant answers is made safe before anyone sees it (AiLayout.Items).
/// </summary>
[ApiController]
[Route("api/print-layout")]
[Authorize]
public class PrintLayoutController(AppDbContext db, CurrentUserProvider users, IGroupSettingsStore settingsStore, CardDesigns designs, IAiDrafter drafter, AiOptions options, AuditService audit) : ControllerBase
{
    private const int MaxPictureBytes = 5 * 1024 * 1024;
    private const int MaxPlacedPictures = 12;
    private static readonly string SampleQr = CardCodes.QrDataUri("https://example.com/v/sample-card-code-shown-in-the-preview");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string OnlyAdmins = "Only the group's administrators change how its cards are printed.";

    /// <summary>Everything needed to draw the group's own printed card: for anyone in the group who can print.</summary>
    [HttpGet]
    public async Task<PrintKit> Get(CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId) return new PrintKit(false, CardBacks.DefaultInk, [], [], SampleQr, [], new CardDesignHelp(false, 0, 0));
        var settings = await settingsStore.GetAsync(groupId, ct);
        var all = await designs.ForGroupAsync(groupId, ct);
        var group = all.FirstOrDefault(l => l.Design.RestaurantId == null);
        var billing = await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == groupId, ct);
        var restaurants = await db.Restaurants.AsNoTracking().Where(r => r.GroupId == groupId && r.IsActive).OrderBy(r => r.Name).ToListAsync(ct);
        if (!me.IsGroupWide) restaurants = restaurants.Where(r => me.CanAccessRestaurant(r.Id)).ToList();
        CardLook Look(Restaurant? r) => designs.Look(r is null ? group : CardDesigns.For(all, r.Id), groupId, settings.AccentColor) with { TeamSignature = GroupPolicy.SignatureForAll(billing) };

        // What does not change from card to card, for each restaurant: its name and address, the small print and the
        // rest. "authorizedBy" here is the name a card with none of its own is signed with.
        var blank = new GuestComment();
        var values = restaurants.ToDictionary(r => r.Id, r => CardMerge.For(blank, r, settings.CouponValidityMonths, Look(r)).Values
            .Where(v => v.Key == "authorizedBy" || !CardMerge.PerCard.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value));

        var sampleAt = restaurants.FirstOrDefault() ?? new Restaurant { Name = "Your restaurant" };
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var sample = CardMerge.For(new GuestComment
        {
            GuestFirstName = "Pat", GuestLastName = "Sample", StreetAddress = "123 Main Street", City = "Joliet", State = "IL", Zip = "60431",
            CouponOffer = settings.CouponOffers.FirstOrDefault() ?? "Free Value Basket", DateIssued = today, ExpiresOn = today.AddMonths(settings.CouponValidityMonths),
            AuthorizedBy = GroupPolicy.Signature(billing, sampleAt) ?? "A. Manager"
        }, sampleAt, settings.CouponValidityMonths, Look(sampleAt));
        var fields = CardMerge.Fields.Select(f => new PrintField(f.Key, f.Label, sample.Values.GetValueOrDefault(f.Key, ""), CardMerge.PerCard.Contains(f.Key))).ToList();
        var pictures = (group?.Images ?? []).Select(i => new CardImageDto(i.Kind, designs.ImageUrl(groupId, i.Hash, i.ContentType, absolute: false), i.WidthPx, i.HeightPx, i.Bytes,
            DateTime.SpecifyKind(i.UploadedAt, DateTimeKind.Utc), i.UploadedBy, false)).ToList();
        return new PrintKit(me.IsGroupWide, Look(null).Ink, pictures, fields, SampleQr, values, me.IsGroupWide ? await Tries(groupId, ct) : new CardDesignHelp(false, 0, 0));
    }

    /// <summary>What a layout starts from: the back of the group's card as it is mailed, with the guest's address and a place for the stamp.</summary>
    [HttpGet("start")]
    public async Task<ActionResult<List<CardElement>>> Start(CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId || !me.IsGroupWide) return StatusCode(403, new { message = OnlyAdmins });
        var settings = await settingsStore.GetAsync(groupId, ct);
        var group = (await designs.ForGroupAsync(groupId, ct)).FirstOrDefault(l => l.Design.RestaurantId == null);
        var items = CardElements.PrintStart(PostGridCardDesign.BackLayout(designs.Look(group, groupId, settings.AccentColor)));
        return CardElements.Clean(items) is null ? items : CardElements.PrintStart(CardElements.ClassicBack());
    }

    private async Task<CardDesignHelp> Tries(int groupId, CancellationToken ct)
    {
        var allowed = (await db.GroupBilling.AsNoTracking().FirstOrDefaultAsync(b => b.GroupId == groupId, ct))?.AiDesignTries ?? options.DefaultDesignTries;
        var used = await db.AiRequests.CountAsync(r => r.GroupId == groupId && r.Kind == AiKinds.Design && r.Outcome == AiOutcomes.Ok, ct);
        return new CardDesignHelp(drafter.Configured && allowed > 0, used, allowed);
    }

    /// <summary>
    /// The assistant looks at a picture of the group's pre-printed card and says where each blank is. The picture is
    /// kept with the card's other pictures and laid under the items, so the person sees their own card while they
    /// adjust; on pre-printed stock a picture is never printed. Nothing is saved by this: the person saves the layout.
    /// </summary>
    [HttpPost("suggest")]
    [RequestSizeLimit(MaxPictureBytes + 200_000)]
    public async Task<ActionResult<PrintLayoutSuggestion>> Suggest([FromForm] string? requestKey, [FromForm] string? notes, IFormFile? picture, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (me.GroupId is not int groupId || !me.IsGroupWide) return StatusCode(403, new { message = OnlyAdmins });
        var key = (requestKey ?? "").Trim();
        if (key.Length is < 8 or > 64) return BadRequest(new { message = "That request could not be read. Reload the page and try again." });
        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if ((notes?.Length ?? 0) > 300) return BadRequest(new { message = "Keep what you say about the card to a sentence or two (300 characters)." });

        // The same press arriving again: the first answer, and no second try used.
        var earlier = await db.AiRequests.AsNoTracking().FirstOrDefaultAsync(r => r.RequestKey == key, ct);
        if (earlier is not null)
        {
            if (earlier.GroupId != groupId || earlier.Outcome != AiOutcomes.Ok || earlier.ResultJson is null) return BadRequest(new { message = "That try did not finish. Press the button again." });
            var again = await Tries(groupId, ct);
            return new PrintLayoutSuggestion(JsonSerializer.Deserialize<List<CardElement>>(earlier.ResultJson, Json) ?? [], again.Used, again.Allowed);
        }

        if (picture is null || picture.Length == 0) return BadRequest(new { message = "Choose a picture of your pre-printed card: a scan, or a photo taken straight on." });
        if (picture.Length > MaxPictureBytes) return BadRequest(new { message = "The picture is larger than 5 MB. Save it as a JPEG, or at a smaller size, and try again." });
        using var buffer = new MemoryStream();
        await picture.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (ImageInfo.Read(bytes) is not { } info) return BadRequest(new { message = "Upload a PNG or JPEG picture of the card." });

        var tries = await Tries(groupId, ct);
        if (!tries.Available) return StatusCode(403, new { message = "Having the blanks found for you is not available just now." });
        if (tries.Used >= tries.Allowed)
            return BadRequest(new { message = $"Your investment group has used its {tries.Allowed} free tries. You can still place the items yourself below, or ask the site's administrator for more." });

        var entry = new AiRequest
        {
            Kind = AiKinds.Design, RequestKey = key, GroupId = groupId, RestaurantId = 0, UserId = me.Id, UserName = me.DisplayName, Level = AiKinds.Design, Model = AiDesign.Model, Effort = AiDesign.Effort,
            Input = $"Find the blanks on a picture of the pre-printed card ({info.ContentType}, {info.Width} x {info.Height}).\nWhat they said about it: {notes ?? "nothing"}"
        };
        AiLayoutAnswer answer;
        try
        {
            answer = await drafter.LayoutAsync(new AiLayoutAsk(new AiPicture("The restaurant's pre-printed coupon card", info.ContentType, bytes), notes), ct);
        }
        catch (AiException ex)
        {
            (entry.Outcome, entry.Error) = (AiOutcomes.Failed, ex.ForAdmin);
            db.AiRequests.Add(entry);
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(me, "PrintLayoutHelpFailed", "AiRequest", entry.Id, new { Counted = false });
            return StatusCode(502, new { message = ex.Message });
        }

        var items = AiLayout.Items(answer.Blanks);
        if (items.Count == 0)
        {
            (entry.Outcome, entry.Error) = (AiOutcomes.Failed, "None of the blanks in the model's answer could be used.");
            db.AiRequests.Add(entry);
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(me, "PrintLayoutHelpFailed", "AiRequest", entry.Id, new { Counted = false });
            return StatusCode(502, new { message = "The assistant found nothing to fill in on that picture. Try a clearer, straight-on picture of the side with the coupon, or place the items yourself. This try is not counted." });
        }

        // The picture goes under the items as a guide, with the group card's other pictures, while there is room for one more.
        var design = await db.CardDesigns.FirstOrDefaultAsync(d => d.GroupId == groupId && d.RestaurantId == null, ct);
        if (design is null)
        {
            db.CardDesigns.Add(design = new CardDesign { GroupId = groupId, UpdatedBy = me.DisplayName });
            await db.SaveChangesAsync(ct);
        }
        var guide = false;
        if (await db.CardImages.CountAsync(i => i.DesignId == design.Id && i.Kind.StartsWith("el-"), ct) < MaxPlacedPictures)
        {
            var kind = "el-" + Guid.NewGuid().ToString("N")[..8];
            db.CardImages.Add(new CardImage
            {
                DesignId = design.Id, GroupId = groupId, Kind = kind, ContentType = info.ContentType, Data = bytes,
                Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16].ToLowerInvariant(),
                WidthPx = info.Width > 0 ? info.Width : null, HeightPx = info.Height > 0 ? info.Height : null, UploadedAt = DateTime.UtcNow, UploadedBy = me.DisplayName
            });
            items.Insert(0, new CardElement { Id = "card", Type = CardElements.Image, X = 0, Y = 0, W = CardElements.CardWidth, H = CardElements.CardHeight, Align = "center", Image = kind });
            guide = true;
        }

        entry.Outcome = AiOutcomes.Ok;
        (entry.InputTokens, entry.OutputTokens) = (answer.InputTokens, answer.OutputTokens);
        entry.CostMicros = (int)Math.Round(answer.InputTokens * AiDesign.InMicrosPerToken + answer.OutputTokens * AiDesign.OutMicrosPerToken);
        entry.ResultJson = JsonSerializer.Serialize(items, Json);
        db.AiRequests.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(me, "PrintLayoutHelpUsed", "AiRequest", entry.Id, new { Found = items.Where(i => i.Type != CardElements.Image).Select(i => i.Id), PictureKept = guide, Charged = "nothing" });
        return new PrintLayoutSuggestion(items, tries.Used + 1, tries.Allowed);
    }
}
