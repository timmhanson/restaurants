using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>Development aid: writes each kind of card as HTML and as PDF into CARD_PDF_OUT, to compare by eye. Does nothing in a normal test run.</summary>
public class CardPdfDump
{
    [Fact]
    public void Dump()
    {
        var dir = Environment.GetEnvironmentVariable("CARD_PDF_OUT");
        var artDir = Environment.GetEnvironmentVariable("CARD_PDF_ART");
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(artDir)) return;
        var art = Directory.GetFiles(artDir).ToDictionary(f => Path.GetFileNameWithoutExtension(f), File.ReadAllBytes);
        art["photo"] = art["picture"];
        var urls = art.Keys.ToDictionary(k => k, k => "file://" + Path.Combine(artDir, (k == "photo" ? "picture" : k) + ".png"));
        var c = new GuestComment { GuestFirstName = "Pat", GuestLastName = "Example", CouponOffer = "a free ButterBurger value basket", DateIssued = new DateOnly(2026, 12, 5), ExpiresOn = new DateOnly(2027, 6, 5), AuthorizedBy = "Katie Hanson" };
        var r = new Restaurant { Name = "Culver's of Joliet", State = "IL", StreetAddress = "1520 Route 59", City = "Joliet", Zip = "60431" };
        const string qr = "https://nextoneonus.com/v/AbCdEfGhIjKlMnOpQrStUvWxYz012345678";
        var baseLook = new CardLook(CardFronts.Picture, CardLayouts.Centered, "Thank you!", "We appreciate you letting us know about your visit, and we would love to see you again.", "We are sorry your visit was not what it should have been.", "#005596", "#ffffff", urls["picture"], urls["logo"], urls["photo"])
        { Ink = "#2b4a8b", Website = "culvers.com", Pictures = urls };
        var looks = new Dictionary<string, CardLook>
        {
            ["picture-classic"] = baseLook,
            ["picture-classic-lob"] = baseLook with { MailService = MailServices.Lob },
            ["plain-simple"] = baseLook with { Front = CardFronts.Plain, BackStyle = CardBacks.Simple },
            ["plain-simple-lob"] = baseLook with { Front = CardFronts.Plain, BackStyle = CardBacks.Simple, MailService = MailServices.Lob },
            ["designed-centered"] = baseLook with { Front = CardFronts.Designed },
            ["designed-split"] = baseLook with { Front = CardFronts.Designed, Layout = CardLayouts.Split },
            ["designed-photo"] = baseLook with { Front = CardFronts.Designed, Layout = CardLayouts.Photo },
            ["custom"] = baseLook with { Front = CardFronts.Custom, FrontLayout = CardElements.StarterFront(), BackStyle = CardBacks.Custom, BackLayout = [.. CardElements.ClassicBack(), new CardElement { Id = "bx", Type = CardElements.Box, X = .2, Y = 3.5, W = 1, H = .3, Thickness = 1.5 }, new CardElement { Id = "ln", Type = CardElements.Line, X = .2, Y = 3.45, W = 3, Thickness = 1 }, new CardElement { Id = "rt", Type = CardElements.Text, X = .3, Y = 3.55, W = .8, Font = "narrow", Italic = true, Align = "right", Text = "right  aligned" }] }
        };
        Directory.CreateDirectory(dir);
        foreach (var (name, look) in looks)
        {
            File.WriteAllText(Path.Combine(dir, name + "-front.html"), PostGridCardDesign.Front(look, c, r, 6));
            File.WriteAllText(Path.Combine(dir, name + "-back.html"), PostGridCardDesign.Back(c, r, 6, "#005596", look, CardCodes.QrDataUri(qr)));
            var sheet = MailServices.For(MailServices.Lob).Sheet;
            File.WriteAllBytes(Path.Combine(dir, name + "-front.pdf"), CardPdf.Draw(look, c, r, 6, "#005596", qr, sheet, art, back: false));
            File.WriteAllBytes(Path.Combine(dir, name + "-back.pdf"), CardPdf.Draw(look, c, r, 6, "#005596", qr, sheet, art, front: false));
        }
        // Each narrow back on its own service's sheet, with a long note, offer and name, to check against the address areas.
        var busy = new GuestComment { GuestFirstName = "Pat", GuestLastName = "Example", CouponOffer = "a free double ButterBurger value basket with a medium concrete mixer", DateIssued = new DateOnly(2026, 12, 5), ExpiresOn = new DateOnly(2027, 6, 5), AuthorizedBy = "Katherine Hanson-Montgomery" };
        var longNote = baseLook with { LegalText = string.Concat(Enumerable.Repeat("Please present this card prior to ordering. One order per card. ", 7))[..420], BackMessage = "We are so sorry your visit was not what it should have been, and we would love the chance to make it right for you." };
        foreach (var svc in new[] { MailServices.Lob, MailServices.Click2Mail })
            foreach (var (style, name) in new[] { (CardBacks.Classic, "classic"), (CardBacks.Simple, "simple") })
            {
                var look = longNote with { MailService = svc, BackStyle = style };
                File.WriteAllText(Path.Combine(dir, $"zone-{svc}-{name}.html"), PostGridCardDesign.Back(busy, r, 6, "#005596", look, CardCodes.QrDataUri(qr)));
                File.WriteAllBytes(Path.Combine(dir, $"zone-{svc}-{name}.pdf"), CardPdf.Draw(look, busy, r, 6, "#005596", qr, MailServices.For(svc).Sheet, art, front: false));
            }
        File.WriteAllBytes(Path.Combine(dir, "click2mail-both.pdf"), CardPdf.Draw(baseLook with { MailService = MailServices.Click2Mail }, c, r, 6, "#005596", qr, MailServices.For(MailServices.Click2Mail).Sheet, art));
    }
}
