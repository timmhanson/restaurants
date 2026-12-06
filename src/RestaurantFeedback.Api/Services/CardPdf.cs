using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using RestaurantFeedback.Api.Models;

namespace RestaurantFeedback.Api.Services;

/// <summary>A card that cannot be drawn for the mail house, in words fit to show the person mailing.</summary>
public class CardArtException(string message) : MailException(message, answered: false);

/// <summary>
/// The two sides of a coupon card drawn as a finished PDF, for the mail houses that print files rather than web
/// pages. It draws the same card as <see cref="PostGridCardDesign"/> and <see cref="CardElements.Render"/> describe
/// in HTML, item for item and measure for measure (the same typefaces, sizes, line heights and positions), so what a
/// group sees in the preview is what is printed whichever company prints it. A change to one must be made to the other.
///
/// Everything is placed in inches on the site's own 6.25 x 4.25 inch artwork (the card plus its bleed) and the page
/// is cut from that to the size the mail house wants (<see cref="CardSheet"/>).
/// </summary>
public static class CardPdf
{
    private const double Bleed = CardElements.Bleed, SheetW = 6.25, SheetH = 4.25;
    private const string BodyInk = "#1d1d1f";

    static CardPdf()
    {
        // PDFsharp asks one resolver for every typeface. Ours hands it the card typefaces built into the site.
        lock (typeof(CardPdf))
            if (GlobalFontSettings.FontResolver is not CardFontResolver) GlobalFontSettings.FontResolver = new CardFontResolver();
    }

    /// <param name="qr">What the card's QR code holds (the address of its verify page). Without it the code is left off.</param>
    /// <param name="art">The data of each uploaded picture, by kind (logo, picture, photo, backlogo, footer, el-…).</param>
    /// <param name="front">Draw the picture side.</param>
    /// <param name="back">Draw the coupon side. With both, the document has two pages, the picture side first unless <paramref name="backFirst"/>.</param>
    public static byte[] Draw(CardLook look, GuestComment c, Restaurant r, int validityMonths, string? accent, string? qr, CardSheet sheet,
        IReadOnlyDictionary<string, byte[]> art, bool front = true, bool back = true, bool backFirst = false)
    {
        using var doc = new PdfDocument();
        doc.Info.Title = "Coupon card";
        doc.Info.Creator = "Next One On Us";
        var pictures = new Dictionary<string, XImage?>();
        try
        {
            void Side(bool isFront)
            {
                var page = doc.AddPage();
                page.Width = XUnit.FromInch(sheet.Width);
                page.Height = XUnit.FromInch(sheet.Height);
                using var g = XGraphics.FromPdfPage(page);
                // Our artwork's corner is an eighth of an inch up and left of the trimmed card's.
                g.TranslateTransform((sheet.CardX - Bleed) * 72, (sheet.CardY - Bleed) * 72);
                var pen = new Pen(g, art, pictures, sheet);
                if (isFront) Front(pen, look, c, r, validityMonths);
                else Back(pen, look, c, r, validityMonths, accent, qr);
            }
            foreach (var isFront in backFirst ? new[] { false, true } : [true, false])
                if (isFront ? front : back) Side(isFront);
            using var m = new MemoryStream();
            doc.Save(m, false);
            return m.ToArray();
        }
        finally
        {
            foreach (var p in pictures.Values) p?.Dispose();
        }
    }

    // ---- The picture side ---------------------------------------------------------------------------------

    private static void Front(Pen p, CardLook look, GuestComment c, Restaurant r, int validityMonths)
    {
        if (look.Front == CardFronts.Custom && look.FrontLayout is { Count: > 0 } layout)
        {
            Elements(p, layout, CardMerge.For(c, r, validityMonths, look), PostGridCardDesign.SafeColor(look.Text, "#ffffff"), PostGridCardDesign.SafeColor(look.Background), null);
            return;
        }
        if (look.Front == CardFronts.Picture && p.Has(CardImageKinds.Picture))
        {
            p.Background("#ffffff");
            p.Picture(CardImageKinds.Picture, 0, 0, SheetW, SheetH, cover: true);
            return;
        }
        var bg = PostGridCardDesign.SafeColor(look.Background);
        var fg = PostGridCardDesign.SafeColor(look.Text, "#ffffff");
        p.Background(bg);
        if (look.Front != CardFronts.Designed)
        {
            var blocks = new List<Block>
            {
                p.Words(r.Name, "Arimo", 26, bold: true, color: "#ffffff", marginBottom: .12),
                p.Words("Thank you for letting us know about your visit.", "Arimo", 15, color: "#ffffff", marginBottom: .25)
            };
            if (!string.IsNullOrWhiteSpace(c.CouponOffer))
                blocks.Add(new Block([p.Span("Please enjoy ", "Arimo", 13, "#ffffff"), p.Span(c.CouponOffer, "Arimo", 13, "#ffffff", bold: true), p.Span(" on your next visit.", "Arimo", 13, "#ffffff")]));
            p.Column(blocks, .45, .45, SheetW - .9, SheetH - .9, centre: false);
            return;
        }

        var headline = string.IsNullOrWhiteSpace(look.Headline) ? PostGridCardDesign.DefaultHeadline : look.Headline.Trim();
        var hasLogo = p.Has(CardImageKinds.Logo);
        var hasPhoto = p.Has(CardImageKinds.Photo);
        Block Head(double size) => p.Words(headline, "Arimo", size, bold: true, color: fg, lineHeight: 1.1);
        Block? Message(double size, double top) => string.IsNullOrWhiteSpace(look.Message) ? null : p.Words(look.Message.Trim(), "Arimo", size, color: fg, lineHeight: 1.3, marginTop: top);
        // The restaurant's name in small spaced capitals, a little fainter than the rest.
        Block Name(double size, double top) => new([p.Span(r.Name.ToUpperInvariant(), "Arimo", size, fg, opacity: .85, spacingEm: .04)]) { MarginTop = top };
        static List<Block> Some(params Block?[] blocks) => blocks.Where(b => b is not null).Select(b => b!).ToList();

        if (look.Layout == CardLayouts.Photo && hasPhoto)
        {
            p.Picture(CardImageKinds.Photo, 0, 0, SheetW, SheetH, cover: true);
            p.Fill(0, SheetH - 1.75, SheetW, 1.75, bg, .92);
            // A row 1.2 inches high: the logo, a quarter of an inch, then the words, each centred on the row.
            double x = .4, top = SheetH - .38 - 1.2, width = SheetW - .8;
            if (hasLogo)
            {
                var (w, h) = p.Within(CardImageKinds.Logo, 1.4, 1);
                p.Picture(CardImageKinds.Logo, x, top + (1.2 - h) / 2, w, h);
                x += w + .25;
                width -= w + .25;
            }
            p.Column(Some(Head(22), Message(11, .06), Name(8.5, .06)), x, top, width, 1.2, centre: false);
            return;
        }
        if (look.Layout == CardLayouts.Split && hasPhoto)
        {
            p.Picture(CardImageKinds.Photo, 0, 0, 2.9, SheetH, cover: true);
            var blocks = Some(Head(22), Message(11.5, .12), Name(10, .16));
            if (hasLogo)
            {
                var (w, h) = p.Within(CardImageKinds.Logo, 1.8, .9);
                blocks.Insert(0, new Block(CardImageKinds.Logo, w, h) { MarginBottom = .18 });
            }
            p.Column(blocks, 3.15, .4, SheetW - 3.15 - .4, SheetH - .8, centre: false);
            return;
        }
        var mid = Some(Head(27), Message(12.5, .12), Name(10, .16));
        if (hasLogo)
        {
            var (w, h) = p.Within(CardImageKinds.Logo, 2.8, 1.15);
            mid.Insert(0, new Block(CardImageKinds.Logo, w, h) { MarginBottom = .2 });
        }
        p.Column(mid, .5, .4, SheetW - 1, SheetH - .8, centre: true);
    }

    // ---- The coupon side ----------------------------------------------------------------------------------

    private static void Back(Pen p, CardLook look, GuestComment c, Restaurant r, int validityMonths, string? accent, string? qr)
    {
        if (look.BackStyle == CardBacks.Simple)
        {
            SimpleBack(p, c, r, validityMonths, accent, look, qr);
            return;
        }
        Elements(p, PostGridCardDesign.BackLayout(look, c), CardMerge.For(c, r, validityMonths, look), PostGridCardDesign.SafeColor(look.Ink, CardBacks.DefaultInk), "#ffffff", qr);
    }

    private static void SimpleBack(Pen p, GuestComment c, Restaurant r, int validityMonths, string? accent, CardLook look, string? qr)
    {
        p.Background("#ffffff");
        var narrow = MailServices.For(look.MailService).NarrowBack;
        var box = PostGridCardDesign.SimpleBox(narrow);
        if (!string.IsNullOrWhiteSpace(qr))
        {
            var (qx, qy) = PostGridCardDesign.SimpleQr(narrow);
            p.Qr(qr, qx, qy, .72);
            p.Column([p.Words("Staff: scan to check", "Arimo", 5, color: "#444444", lineHeight: 1.1)], qx + .72 + .05, qy, 1.1 - .72 - .05, .72, centre: false);
        }
        var color = PostGridCardDesign.SafeColor(accent);
        const double lh = 1.3;
        var months = $"{validityMonths} month{(validityMonths == 1 ? "" : "s")}";
        static string Day(DateOnly d) => d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        using var clip = p.Clip(box.X, box.Y, box.W, box.H);
        var y = box.Y;
        // Paragraphs one under another; where two margins meet, the larger one counts.
        double gap = 0;
        void Put(Block b, double top, double bottom)
        {
            y += Math.Max(gap, top);
            y += p.Draw(b, box.X, y, box.W, "left");
            gap = bottom;
        }
        Put(p.Words(r.Name, "Arimo", 13, bold: true, color: color, lineHeight: lh), 0, .06);
        if (!string.IsNullOrWhiteSpace(look.BackMessage)) Put(p.Words(look.BackMessage.Trim(), "Arimo", 9, italic: true, color: "#333333", lineHeight: lh), 0, .08);
        Put(new Block([p.Span("Please enjoy ", "Arimo", 10.5, BodyInk), p.Span(string.IsNullOrWhiteSpace(c.CouponOffer) ? "a treat on us" : c.CouponOffer, "Arimo", 10.5, BodyInk, bold: true),
            p.Span(" the next time you visit us.", "Arimo", 10.5, BodyInk)]) { LineHeight = lh }, 0, .1);
        foreach (var (label, value) in new[] { ("Date issued", Day(c.DateIssued)), ("Good until", Day(c.ExpiresOn)), ("Authorized by", CardSignature.For(c, r, look.TeamSignature)) })
        {
            y += Math.Max(gap, .03);
            var line = lh * 9.5 / 72;
            p.Draw(p.Words(label, "Arimo", 9.5, color: "#555555", lineHeight: lh), box.X, y, 1, "left");
            using (p.Clip(box.X + 1.08, y, box.W - 1.08, line + .02))
                p.Draw(new Block([p.Span(value, "Arimo", 9.5, BodyInk, bold: true)]) { LineHeight = lh, NoWrap = true }, box.X + 1.08, y, box.W - 1.08, "left");
            p.Fill(box.X + 1.08, y + line, box.W - 1.08, 1 / 96.0, "#999999");
            y += line + 1 / 96.0;
            gap = .03;
        }
        Put(p.Words($"This coupon is good for {months} from the date of issue. Please present this card prior to ordering. One order per card. "
                    + "Cannot be exchanged for gift certificates or cash in whole or part and has no cash value. Not valid with other promotion or discounts. Valid only with authorized signature.",
            "Arimo", 6.5, color: "#444444", lineHeight: 1.25), .1, 0);
    }

    /// <summary>A layout from the card designer (or the standard back): the same items, at the same places, as CardElements.Render writes.</summary>
    private static void Elements(Pen p, List<CardElement> elements, CardMerge merge, string ink, string background, string? qr)
    {
        p.Background(background);
        string Colour(CardElement e) => e.Color == CardElements.Ink ? ink : e.Color;
        static string Family(string? font) => CardElements.Fonts.TryGetValue(font ?? "", out var f) ? f.Family : CardElements.Fonts["sans"].Family;
        foreach (var e in elements)
        {
            double x = e.X + Bleed, y = e.Y + Bleed;
            switch (e.Type)
            {
                case CardElements.Text:
                    var words = merge.Fill(e.Text);
                    if (words.Length == 0 || (words == CardElements.QrCaption && string.IsNullOrWhiteSpace(qr))) break;
                    p.Draw(new Block([p.Span(words, Family(e.Font), e.Size, Colour(e), e.Bold, e.Italic)]) { LineHeight = e.LineHeight, KeepSpaces = true }, x, y, e.W, e.Align);
                    break;
                case CardElements.FillIn:
                    FillIn(p, e, merge, Colour(e), Family(e.Font), x, y);
                    break;
                case CardElements.Line:
                    p.Fill(x, y, e.W, e.Thickness / 72, Colour(e));
                    break;
                case CardElements.Box:
                    p.Outline(x, y, e.W, Math.Max(e.H, .05), e.Thickness / 72, Colour(e));
                    break;
                case CardElements.Image:
                    if (e.Image is not null && p.Has(e.Image)) p.Picture(e.Image, x, y, e.W, Math.Max(e.H, .05), align: e.Align);
                    break;
                case CardElements.Qr:
                    if (!string.IsNullOrWhiteSpace(qr)) p.Qr(qr, x, y, e.W);
                    break;
            }
        }
    }

    /// <summary>
    /// A label and what is filled in after it, resting on one line: "Date Issued: Dec 5, 2026". The label and the value
    /// stand on the same bottom edge; the rule runs under the value, or under both.
    /// </summary>
    private static void FillIn(Pen p, CardElement e, CardMerge merge, string colour, string family, double x, double y)
    {
        var script = e.ValueFont == CardElements.Script || (e.ValueFont is null && e.Font == CardElements.Script);
        var valueFamily = e.ValueFont is not null && CardElements.Fonts.TryGetValue(e.ValueFont, out var vf) ? vf.Family : family;
        var valueSize = e.ValueSize > 0 ? e.ValueSize : e.Size * 1.1;
        var label = p.Span(merge.Fill(e.Text), family, e.Size, colour, e.Bold);
        var value = p.Span(merge.Fill(e.Value), valueFamily, valueSize, BodyInk, bold: !(e.Italic || script), italic: e.Italic && !script);
        var rule = e.Thickness / 72;
        var labelW = p.Width(label) + .05;
        var labelH = e.LineHeight * e.Size / 72;
        var valueLine = (script ? 1 : e.LineHeight) * valueSize / 72;
        var valueBox = valueLine + (e.LineUnderLabel ? 0 : rule);
        // A signature hand sits three hundredths of an inch lower, so it rests on the line.
        var drop = script ? .03 : 0;
        var bottom = y + Math.Max(labelH, valueBox - drop);
        p.Line(label, x, bottom - labelH, labelH);
        var valueLeft = x + labelW;
        var valueWidth = Math.Max(e.W - labelW, 0);
        var valueTop = bottom + drop - valueBox;
        // Like the web page, a signature hand is not trimmed above or below; unlike it, it never runs past the end of
        // its line, where a mail house's address area may begin.
        using (p.Clip(valueLeft, valueTop - 1, valueWidth, valueBox + 2))
            p.Line(value, valueLeft + .04, valueTop, valueLine);
        if (e.LineUnderLabel) p.Fill(x, bottom + .01, e.W, rule, colour);
        else p.Fill(valueLeft, bottom + drop - rule, valueWidth, rule, colour);
    }

    // ---- Words, pictures and boxes ------------------------------------------------------------------------

    /// <summary>A run of words in one typeface, size and colour.</summary>
    private sealed record Span(string Text, XFont Font, FontMetrics Metrics, double SizePt, XBrush Brush, double SpacingIn);

    /// <summary>A paragraph, or a picture, in a column.</summary>
    private sealed class Block
    {
        public Block(List<Span> spans) => Spans = spans;
        public Block(string picture, double w, double h) => (Picture, W, H) = (picture, w, h);
        public List<Span> Spans { get; } = [];
        public string? Picture { get; }
        public double W { get; }
        public double H { get; }
        /// <summary>A multiple of the type size. 0 is the typeface's own spacing ("normal").</summary>
        public double LineHeight { get; init; }
        public double MarginTop { get; init; }
        public double MarginBottom { get; init; }
        /// <summary>Spaces and line ends are kept as typed (the designer's blocks of words). Otherwise runs of them count as one space.</summary>
        public bool KeepSpaces { get; init; }
        public bool NoWrap { get; init; }
    }

    private sealed record Piece(string Text, Span Span, double Width);
    private sealed class TextLine
    {
        public List<Piece> Pieces { get; } = [];
        public double Width { get; set; }
    }

    private sealed class Clipped(XGraphics g, XGraphicsState state) : IDisposable
    {
        public void Dispose() => g.Restore(state);
    }

    /// <summary>Draws on one side of the card. Every measure is in inches from the corner of the 6.25 x 4.25 inch artwork.</summary>
    private sealed class Pen(XGraphics g, IReadOnlyDictionary<string, byte[]> art, Dictionary<string, XImage?> pictures, CardSheet sheet)
    {
        private readonly Dictionary<string, XFont> _fonts = [];
        private static double Pt(double inches) => inches * 72;
        // The edges of the mail house's page, measured as everything else is, from the corner of our own artwork.
        private readonly double _left = Bleed - sheet.CardX, _top = Bleed - sheet.CardY, _right = Bleed - sheet.CardX + sheet.Width, _bottom = Bleed - sheet.CardY + sheet.Height;

        /// <summary>
        /// Whatever runs to an edge of our artwork is carried on to the edge of the page, where the page is larger: a
        /// colour or a photograph that should reach the cut must go past it, or a card trimmed a hair off shows white.
        /// </summary>
        private (double X, double Y, double W, double H) ToPageEdge(double x, double y, double w, double h)
        {
            const double near = .0005;
            double x2 = x + w, y2 = y + h;
            if (x <= near) x = Math.Min(x, _left);
            if (y <= near) y = Math.Min(y, _top);
            if (x2 >= SheetW - near) x2 = Math.Max(x2, _right);
            if (y2 >= SheetH - near) y2 = Math.Max(y2, _bottom);
            return (x, y, x2 - x, y2 - y);
        }

        public static XColor Colour(string hex, double opacity = 1)
        {
            var ok = Regex.IsMatch(hex ?? "", "^#[0-9a-fA-F]{6}$");
            var v = ok ? Convert.ToInt32(hex![1..], 16) : 0;
            return XColor.FromArgb((int)Math.Round(Math.Clamp(opacity, 0, 1) * 255), (v >> 16) & 255, (v >> 8) & 255, v & 255);
        }

        public Span Span(string text, string family, double sizePt, string colour, bool bold = false, bool italic = false, double opacity = 1, double spacingEm = 0)
        {
            var key = $"{family}|{sizePt.ToString(CultureInfo.InvariantCulture)}|{bold}|{italic}";
            if (!_fonts.TryGetValue(key, out var font))
                _fonts[key] = font = new XFont(family, sizePt, bold && italic ? XFontStyleEx.BoldItalic : bold ? XFontStyleEx.Bold : italic ? XFontStyleEx.Italic : XFontStyleEx.Regular);
            return new Span(text, font, CardFontResolver.Metrics(family, bold, italic), sizePt, new XSolidBrush(Colour(colour, opacity)), spacingEm * sizePt / 72);
        }

        public Block Words(string text, string family, double sizePt, bool bold = false, bool italic = false, string color = BodyInk, double lineHeight = 0, double marginTop = 0, double marginBottom = 0) =>
            new([Span(text, family, sizePt, color, bold, italic)]) { LineHeight = lineHeight, MarginTop = marginTop, MarginBottom = marginBottom };

        public double Width(Span s) => Width(s.Text, s);

        private double Width(string text, Span s) => text.Length == 0 ? 0 : g.MeasureString(text, s.Font).Width / 72 + s.SpacingIn * text.Length;

        public void Background(string colour) => g.DrawRectangle(new XSolidBrush(Colour(colour)), Pt(_left - 1), Pt(_top - 1), Pt(_right - _left + 2), Pt(_bottom - _top + 2));

        public void Fill(double x, double y, double w, double h, string colour, double opacity = 1)
        {
            (x, y, w, h) = ToPageEdge(x, y, w, h);
            if (w > 0 && h > 0) g.DrawRectangle(new XSolidBrush(Colour(colour, opacity)), Pt(x), Pt(y), Pt(w), Pt(h));
        }

        /// <summary>A box's edge, drawn inside its outline as a web page draws a border.</summary>
        public void Outline(double x, double y, double w, double h, double t, string colour)
        {
            t = Math.Min(t, Math.Min(w, h) / 2);
            Fill(x, y, w, t, colour);
            Fill(x, y + h - t, w, t, colour);
            Fill(x, y + t, t, h - 2 * t, colour);
            Fill(x + w - t, y + t, t, h - 2 * t, colour);
        }

        public IDisposable Clip(double x, double y, double w, double h)
        {
            var state = g.Save();
            g.IntersectClip(new XRect(Pt(x), Pt(y), Pt(Math.Max(w, 0)), Pt(Math.Max(h, 0))));
            return new Clipped(g, state);
        }

        public bool Has(string kind) => Image(kind) is not null;

        private XImage? Image(string kind)
        {
            if (pictures.TryGetValue(kind, out var known)) return known;
            XImage? image = null;
            if (art.TryGetValue(kind, out var data) && data.Length > 0)
            {
                try { image = XImage.FromStream(new MemoryStream(data)); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new CardArtException("One of this card's pictures cannot be prepared for printing. Upload it again in the card designer as an ordinary PNG or JPEG, then send the card again.");
                }
            }
            return pictures[kind] = image;
        }

        /// <summary>
        /// The size a picture takes when it may be no wider and no taller than this: its own size (at 96 dots to the
        /// inch, as a web page counts) made smaller until it fits, keeping its shape.
        /// </summary>
        public (double W, double H) Within(string kind, double maxW, double maxH)
        {
            var image = Image(kind)!;
            double w = image.PixelWidth / 96.0, h = image.PixelHeight / 96.0;
            var scale = Math.Min(1, Math.Min(maxW / w, maxH / h));
            return (w * scale, h * scale);
        }

        /// <param name="cover">Fill the whole outline, cutting off what does not fit. Otherwise the whole picture is shown inside it.</param>
        /// <param name="align">Where a picture that is narrower than its outline sits: left, center or right.</param>
        public void Picture(string kind, double x, double y, double w, double h, bool cover = false, string align = "center")
        {
            if (Image(kind) is not { } image || w <= 0 || h <= 0) return;
            // A photograph that fills to the edge is first laid, enlarged, right out to the page's edge, then drawn at
            // its true size on top: what shows on the card is unchanged, and only more of the same lies beyond the cut.
            if (cover && ToPageEdge(x, y, w, h) is var (ex, ey, ew, eh) && (ew > w + .0005 || eh > h + .0005))
            {
                var grow = Math.Max(ew / image.PixelWidth, eh / image.PixelHeight);
                using (Clip(ex, ey, ew, eh))
                    g.DrawImage(image, Pt(ex + (ew - image.PixelWidth * grow) / 2), Pt(ey + (eh - image.PixelHeight * grow) / 2), Pt(image.PixelWidth * grow), Pt(image.PixelHeight * grow));
            }
            double pw = image.PixelWidth, ph = image.PixelHeight;
            var scale = cover ? Math.Max(w / pw, h / ph) : Math.Min(w / pw, h / ph);
            double dw = pw * scale, dh = ph * scale;
            var dx = cover || align == "center" ? x + (w - dw) / 2 : align == "right" ? x + w - dw : x;
            var dy = y + (h - dh) / 2;
            using (cover ? Clip(x, y, w, h) : null)
                g.DrawImage(image, Pt(dx), Pt(dy), Pt(dw), Pt(dh));
        }

        public void Qr(string text, double x, double y, double size)
        {
            var (n, runs) = CardCodes.QrRuns(text);
            Fill(x, y, size, size, "#ffffff");
            var cell = size / n;
            var black = new XSolidBrush(XColors.Black);
            // Each run is drawn a hair wider than it is, so no white seam shows between neighbours.
            foreach (var (cx, cy, length) in runs)
                g.DrawRectangle(black, Pt(x + cx * cell), Pt(y + cy * cell), Pt(length * cell + .0005), Pt(cell + .0005));
        }

        /// <summary>One line of words in a line box this high, starting at its left edge: the words sit in the middle of the box, as on a web page.</summary>
        public void Line(Span s, double x, double top, double lineHeight)
        {
            if (s.Text.Length == 0) return;
            Text(s.Text, s, x, Baseline(s, top, lineHeight));
        }

        private static double Baseline(Span s, double top, double lineHeight)
        {
            var em = s.SizePt / 72;
            return top + (lineHeight - (s.Metrics.Ascent + s.Metrics.Descent) * em) / 2 + s.Metrics.Ascent * em;
        }

        private static double LineHeight(Block b, Span s) =>
            (b.LineHeight > 0 ? b.LineHeight : s.Metrics.Ascent + s.Metrics.Descent + s.Metrics.LineGap) * s.SizePt / 72;

        private void Text(string text, Span s, double x, double baseline)
        {
            if (s.SpacingIn == 0)
            {
                g.DrawString(text, s.Font, s.Brush, Pt(x), Pt(baseline));
                return;
            }
            foreach (var ch in text)
            {
                var one = ch.ToString();
                g.DrawString(one, s.Font, s.Brush, Pt(x), Pt(baseline));
                x += Width(one, s);
            }
        }

        /// <summary>Breaks a paragraph into lines no wider than this: at spaces and after hyphens, and inside a word only when the word alone is too long.</summary>
        private List<TextLine> Lines(Block b, double width)
        {
            var lines = new List<TextLine>();
            var line = new TextLine();
            var held = new List<Piece>();
            void End()
            {
                lines.Add(line);
                line = new TextLine();
                held.Clear();
            }
            void Add(Piece piece)
            {
                line.Pieces.Add(piece);
                line.Width += piece.Width;
            }
            foreach (var span in b.Spans)
            {
                foreach (Match m in Regex.Matches(span.Text.Replace("\r", ""), @"\n|[ \t ]+|[^\s -]*-+|[^\s -]+"))
                {
                    var t = m.Value;
                    if (t == "\n")
                    {
                        if (b.KeepSpaces) End();
                        else if (line.Pieces.Count > 0 && held.Count == 0) held.Add(new Piece(" ", span, Width(" ", span)));
                        continue;
                    }
                    if (t[0] is ' ' or '\t' or ' ')
                    {
                        if (b.KeepSpaces) held.Add(new Piece(t, span, Width(t, span)));
                        else if (line.Pieces.Count > 0 && held.Count == 0) held.Add(new Piece(" ", span, Width(" ", span)));
                        continue;
                    }
                    var w = Width(t, span);
                    var before = held.Sum(h => h.Width);
                    if (!b.NoWrap && line.Pieces.Count > 0 && line.Width + before + w > width + .0005) End();
                    else
                    {
                        foreach (var h in held) Add(h);
                        held.Clear();
                    }
                    // A word too long for a whole line is broken where it runs out of room.
                    while (!b.NoWrap && w > width + .0005 && t.Length > 1)
                    {
                        var n = t.Length - 1;
                        while (n > 1 && line.Width + Width(t[..n], span) > width) n--;
                        Add(new Piece(t[..n], span, Width(t[..n], span)));
                        End();
                        t = t[n..];
                        w = Width(t, span);
                    }
                    Add(new Piece(t, span, w));
                }
            }
            if (line.Pieces.Count > 0 || lines.Count == 0) lines.Add(line);
            return lines;
        }

        public double Height(Block b, double width) =>
            b.Picture is not null ? b.H : b.Spans.Count == 0 ? 0 : Lines(b, width).Count * LineHeight(b, b.Spans[0]);

        /// <summary>Draws a paragraph or a picture with its top-left corner here, and says how tall it came out.</summary>
        public double Draw(Block b, double x, double y, double width, string align)
        {
            if (b.Picture is not null)
            {
                Picture(b.Picture, align == "center" ? x + (width - b.W) / 2 : x, y, b.W, b.H);
                return b.H;
            }
            if (b.Spans.Count == 0) return 0;
            var lineHeight = LineHeight(b, b.Spans[0]);
            var top = y;
            foreach (var line in Lines(b, width))
            {
                var at = align == "center" ? x + (width - line.Width) / 2 : align == "right" ? x + width - line.Width : x;
                foreach (var piece in line.Pieces)
                {
                    Text(piece.Text, piece.Span, at, Baseline(piece.Span, top, lineHeight));
                    at += piece.Width;
                }
                top += lineHeight;
            }
            return top - y;
        }

        /// <summary>Paragraphs and pictures one under another, the whole stack centred between the top and bottom of its box.</summary>
        /// <param name="centre">Each one is centred across the box as well; otherwise they start at its left edge.</param>
        public void Column(List<Block> blocks, double x, double y, double w, double h, bool centre)
        {
            var total = blocks.Sum(b => b.MarginTop + Height(b, w) + b.MarginBottom);
            var at = y + (h - total) / 2;
            foreach (var b in blocks)
            {
                at += b.MarginTop;
                at += Draw(b, x, at, w, centre ? "center" : "left");
                at += b.MarginBottom;
            }
        }
    }
}

/// <summary>How high a typeface stands above its line and hangs below it, as parts of its size.</summary>
public record FontMetrics(double Ascent, double Descent, double LineGap);

/// <summary>
/// Hands PDFsharp the card typefaces built into the site (the same designs the preview shows, as TrueType files).
/// Where a family has no bold or italic of its own, the nearest file stands in and is thickened or slanted, as a
/// browser does.
/// </summary>
public sealed class CardFontResolver : IFontResolver
{
    private static readonly ConcurrentDictionary<string, FontMetrics> Read = new();

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        var (file, weight, italic) = CardElements.NearestFont(familyName, isBold, isItalic);
        return new FontResolverInfo(file, isBold && weight < 700, isItalic && !italic);
    }

    public byte[]? GetFont(string faceName) => CardElements.FontFile(faceName + ".ttf");

    public static FontMetrics Metrics(string family, bool bold, bool italic) =>
        Read.GetOrAdd(CardElements.NearestFont(family, bold, italic).File, file => Measure(CardElements.FontFile(file + ".ttf") ?? throw new InvalidOperationException($"The card typeface {file} is missing from the site.")));

    /// <summary>Reads the heights from a TrueType file's own tables (hhea, or OS/2 where the typeface says to use those), as browsers do.</summary>
    public static FontMetrics Measure(byte[] ttf)
    {
        ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(ttf.AsSpan(at));
        short I16(int at) => BinaryPrimitives.ReadInt16BigEndian(ttf.AsSpan(at));
        int? Table(string tag)
        {
            var tables = U16(4);
            for (var i = 0; i < tables; i++)
            {
                var at = 12 + i * 16;
                if (System.Text.Encoding.ASCII.GetString(ttf, at, 4) == tag) return (int)BinaryPrimitives.ReadUInt32BigEndian(ttf.AsSpan(at + 8));
            }
            return null;
        }
        double em = Table("head") is { } head ? U16(head + 18) : 1000;
        var hhea = Table("hhea") ?? throw new InvalidOperationException("A card typeface has no hhea table.");
        double ascent = I16(hhea + 4), descent = -I16(hhea + 6), gap = I16(hhea + 8);
        if (Table("OS/2") is { } os2 && (U16(os2 + 62) & 0x80) != 0)
            (ascent, descent, gap) = (I16(os2 + 68), -I16(os2 + 70), I16(os2 + 72));
        return new FontMetrics(ascent / em, descent / em, gap / em);
    }
}
