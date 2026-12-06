namespace RestaurantFeedback.Api.Services;

/// <summary>A rectangle on the card, in inches from the trimmed 6 x 4 inch card's top-left corner.</summary>
/// <param name="Kind">For an area the mail house prints in: "address" (the address and postage) or "barcode".</param>
public record CardArea(double X, double Y, double W, double H, string Kind = "address")
{
    public bool Touches(double x, double y, double w, double h) => x < X + W && x + w > X && y < Y + H && y + h > Y;
}

/// <summary>
/// The page a mail house wants for one side of the card: its size in inches, and where the trimmed card's top-left
/// corner sits on it. The site's own artwork is 6.25 x 4.25 inches (the 6 x 4 card with an eighth of an inch of bleed
/// all round); a page that is narrower or shorter simply shows less of the bleed.
/// </summary>
public record CardSheet(double Width, double Height, double CardX, double CardY);

/// <param name="Key">How the service is named in settings and on each card it mailed.</param>
/// <param name="Name">The company's name, for the System Administrator only. Investment groups never see it.</param>
/// <param name="AddressAreas">Where the mail house prints the address, postage and barcode on the back: nothing of ours may go there.</param>
/// <param name="NarrowBack">The address area is too wide for the standard coupon back, so the narrow arrangement is used.</param>
/// <param name="SendsFiles">The service is sent finished PDFs drawn by the site (CardPdf), not web pages.</param>
/// <param name="KeyLogin">Signed in to with one key (test_ or live_). Otherwise with a user name and a password.</param>
public record MailServiceInfo(string Key, string Name, CardSheet Sheet, CardArea[] AddressAreas, bool NarrowBack, bool SendsFiles, bool KeyLogin, string CardSize, string About);

/// <summary>
/// The companies that can print and mail cards for the site. The System Administrator chooses one on Connected
/// Systems; every card remembers which one mailed it, so its status is asked of, and it is cancelled with, the same one.
/// </summary>
public static class MailServices
{
    public const string PostGrid = "postgrid", Lob = "lob", Click2Mail = "click2mail";
    public static readonly string[] All = [PostGrid, Lob, Click2Mail];

    private static readonly CardSheet WithBleed = new(6.25, 4.25, 0.125, 0.125);

    private static readonly MailServiceInfo[] Known =
    [
        new(PostGrid, "PostGrid", WithBleed,
            [new(CardElements.AddressFromX, 0, CardElements.CardWidth - CardElements.AddressFromX, CardElements.CardHeight),
             new(CardElements.BarcodeFromX, CardElements.BarcodeFromY, CardElements.AddressFromX - CardElements.BarcodeFromX, CardElements.CardHeight - CardElements.BarcodeFromY, "barcode")],
            NarrowBack: false, SendsFiles: false, KeyLogin: true, "6 x 4 inches",
            "Sent each card as a web page, which PostGrid turns into print."),
        // Lob's 4x6 postcard: the ink-free zone is 3.2835 x 2.375 inches, 0.275 from the right and 0.25 from the bottom
        // of the 6.25 x 4.25 inch artwork. Here it is given from the trimmed card's corner (an eighth of an inch less).
        new(Lob, "Lob", WithBleed, [new(2.5665, 1.5, 3.2835, 2.375)],
            NarrowBack: true, SendsFiles: true, KeyLogin: true, "6 x 4 inches",
            "Sent each side as a finished PDF drawn by this site."),
        // Click2Mail's nearest card is 4.25 x 6 inches, a quarter of an inch taller than ours, and its artwork is
        // 6.5 x 4.75 inches (a quarter of an inch of bleed all round). Our card sits in the middle of theirs, so the
        // eighth of an inch above and below our trim is printed rather than cut off. From its layout template
        // ("Double Sided Postcard"), measured from its own trimmed edges: the address block is the bottom-right 3.625 x
        // 2.9375 inches (the widest of its published figures, 3.656, is used here), and a strip 0.625 inch high runs
        // along the rest of the bottom. Both are given here from our card's corner, an eighth of an inch lower.
        new(Click2Mail, "Click2Mail", new CardSheet(6.5, 4.75, 0.25, 0.375),
            [new(2.344, 1.1875, 3.656, 2.8125), new(0, 3.5, 2.344, 0.5, "barcode")],
            NarrowBack: true, SendsFiles: true, KeyLogin: false, "6 x 4.25 inches",
            "Sent both sides as one finished PDF drawn by this site. Its card is a quarter of an inch taller than the others.")
    ];

    public static bool IsKnown(string? service) => service is not null && All.Contains(service);

    /// <summary>The service by its key. An older card that names none, or names PostGrid by its proper name, was mailed by PostGrid.</summary>
    public static MailServiceInfo For(string? service) =>
        Known.FirstOrDefault(s => string.Equals(s.Key, service, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Name, service, StringComparison.OrdinalIgnoreCase)) ?? Known[0];

    public static string Name(string? service) => For(service).Name;
}
