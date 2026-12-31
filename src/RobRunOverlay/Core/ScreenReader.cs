using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;

namespace RobRunOverlay.Core;

public sealed record Tooltip(string Title, string Description, long Price, Rarity Rarity, Rectangle Box, string? OpensLine, Rectangle TitleBox, Rectangle PriceBox = default);

public sealed record ScreenFacts(
    long? DealTotal, Rectangle? DealButton, int? FenceBonus, long? BagValue,
    bool FencePanel, List<(string Header, Rectangle Box)> Headers);

/// <summary>Turns OCR lines and pixels into game facts. Pure logic, testable on screenshots.</summary>
public static class ScreenReader
{
    // "PRICE ~ $500", "PRICE - $1.417", "PRICE: 500"
    private static readonly Regex PriceRx = new(@"PRICE\s*[~\-–—:=]?\s*[\$S]?\s*(\d[\d.,\s]*)", RegexOptions.IgnoreCase);
    private static readonly Regex MoneyRx = new(@"\$\s?(\d{1,3}(?:[.,\s]\d{3})+|\d+)");

    public static long ParseMoney(string digits) { var d = Regex.Replace(digits, @"\D", ""); return d.Length is > 0 and < 13 ? long.Parse(d) : 0; }

    public static long? FindMoney(string text) { var m = MoneyRx.Match(text); return m.Success ? ParseMoney(m.Groups[1].Value) : null; }

    /// <summary>Finds the game's item tooltip among lines read around the cursor.</summary>
    public static Tooltip? FindTooltip(List<OcrLine> lines, Bitmap shot, Point shotOrigin, Point cursor, double ui)
    {
        // The amount is in the bold display font and OCR sometimes drops it ("PRICE -"), so the word alone is enough;
        // the engine re-reads the amount afterwards.
        var priceLines = lines.Where(l => Regex.IsMatch(l.Text, @"^\s*PRICE\b", RegexOptions.IgnoreCase) || PriceRx.IsMatch(l.Text)).ToList();
        if (priceLines.Count == 0) return null;
        // Nearest price line to the cursor wins.
        var pl = priceLines.OrderBy(l => Dist(l.Box, cursor)).First();
        var pm = PriceRx.Match(pl.Text);
        long price = pm.Success ? ParseMoney(pm.Groups[1].Value) : 0;

        // Measure the tooltip panel itself from pixels, so text from panels behind it (BAG, $ totals) never leaks in.
        var panel = MeasurePanel(shot, shotOrigin, pl.Box, ui);
        List<OcrLine> candidates;
        OcrLine title;
        Rarity rarity = Rarity.Unknown;
        Rectangle box;
        if (panel is { } pm2)
        {
            box = pm2.Panel;
            rarity = ClassifyRarity(pm2.Header, allowExotic: true);
            candidates = lines.Where(l => l != pl && box.Contains(Center(l.Box)) && l.Box.Top < pl.Box.Top).OrderBy(l => l.Box.Top).ToList();
            if (candidates.Count == 0) return null;
            var inHeader = candidates.Where(l => Center(l.Box).Y < pm2.HeaderBottom).ToList();
            // No title read? The header strip itself becomes the title box, re-read by the engine in the heading font.
            title = inHeader.Count > 0 ? inHeader.OrderByDescending(l => l.WordHeight).First()
                  : new OcrLine("", Rectangle.FromLTRB(box.Left + (int)(30 * ui), box.Top + (int)(14 * ui), box.Left + (int)(200 * ui), pm2.HeaderBottom - (int)(14 * ui)), pm2.HeaderBottom - box.Top);
            candidates = candidates.Where(l => Center(l.Box).Y >= pm2.HeaderBottom || l == title).ToList();
        }
        else
        {
            // Fallback: a column above the price line.
            int width = (int)(420 * ui), height = (int)(300 * ui);
            candidates = lines
                .Where(l => l != pl && l.Box.Bottom <= pl.Box.Top + 4 && l.Box.Top >= pl.Box.Top - height
                            && l.Box.Left >= pl.Box.Right - width && l.Box.Right <= pl.Box.Right + (int)(40 * ui))
                .OrderBy(l => l.Box.Top).ToList();
            if (candidates.Count == 0) return null;
            double maxH = candidates.Max(l => l.WordHeight);
            title = candidates.Where(l => l.WordHeight >= maxH * 0.85).OrderByDescending(l => l.Box.Top).First();   // nearest the price
            var probe = new Point(title.Box.Left - (int)(10 * ui) - shotOrigin.X, title.Box.Top + title.Box.Height / 2 - shotOrigin.Y);
            if (probe.X >= 0 && probe.Y >= 0 && probe.X < shot.Width && probe.Y < shot.Height)
                rarity = ClassifyRarity(Average(shot, probe, 3), allowExotic: true);
            box = Rectangle.FromLTRB(title.Box.Left - (int)(26 * ui), title.Box.Top - (int)(24 * ui), pl.Box.Right + (int)(26 * ui), pl.Box.Bottom + (int)(26 * ui));
        }
        var desc = candidates.Where(l => l != title && l.Box.Top > title.Box.Top + 2).ToList();
        string description = string.Join(" ", desc.Select(d => d.Text)).Trim();
        string titleText = CleanTitle(title.Text);

        return new Tooltip(titleText, description, price, rarity, box, OpensLine(description, titleText), title.Box, pl.Box);
    }

    /// <summary>
    /// The "Opens the ..." sentence of a key's description, normalised to start with "Opens ", or null.
    /// Anchored on what is opened, not on the word "Opens", which OCR sometimes garbles ("OEms the safe ...").
    /// Known modifiers ("left hidden room") always count. Other words in front ("the police armory", "the main vault")
    /// only count when the text looks like a key's: it starts like "Opens" or the title names a key or card,
    /// so an ordinary item that mentions "the room" does not become a lock. OCR may drop the final full stop.
    /// </summary>
    public static string? OpensLine(string description, string title = "")
    {
        var om = Regex.Match(description, @"\b(the\s+(?:(?:left|right|hidden|locked|vip|gold|secret)\s+)*(?:safe|room|vault|armou?ry|warehouse)\b.*?(?:\.(?!\s*\d)|$))", RegexOptions.IgnoreCase);
        bool keyish = Regex.IsMatch(description, @"^\W*o\w{1,4}s\b", RegexOptions.IgnoreCase) || Regex.IsMatch(title, @"\b(KEY|KEYCARD|CARD)\b", RegexOptions.IgnoreCase);
        if (!om.Success && keyish)
            om = Regex.Match(description, @"\b((?:the|a)\s+(?:[\w'’-]+\s+){1,3}?(?:safe|room|vault|armou?ry|warehouse)\b.*?(?:\.(?!\s*\d)|$))", RegexOptions.IgnoreCase);
        if (!om.Success) return null;
        string what = om.Groups[1].Value.Trim();
        if (!what.EndsWith('.')) what += ".";
        return "Opens " + what;
    }

    private static Point Center(Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    /// <summary>
    /// The tooltip is a flat dark-grey body under a coloured header bar. Start in the empty padding right of the
    /// right-aligned price line, walk up through the body to the header, through the header to its top, and out
    /// sideways and down along the bottom padding. Returns screen coordinates.
    /// </summary>
    public static (Rectangle Panel, int HeaderBottom, Color Header)? MeasurePanel(Bitmap shot, Point origin, Rectangle price, double ui)
    {
        int ly = price.Top + price.Height / 2 - origin.Y;
        if (ly < 0 || ly >= shot.Height) return null;
        // Start in the panel's right padding, past the price text (the amount may not have been in the OCR line).
        int end = TextEnd(shot, origin, price, ui);
        if (end < 0) return null;
        int lx = end - origin.X + (int)(5 * ui);
        if (lx < 0 || lx >= shot.Width) return null;
        var body = Average(shot, new Point(lx, ly), 2);
        if (Math.Max(body.R, Math.Max(body.G, body.B)) > 120) return null;
        Color Px(int x, int y) => shot.GetPixel(Math.Clamp(x, 0, shot.Width - 1), Math.Clamp(y, 0, shot.Height - 1));
        bool IsBody(Color c) => Dist(c, body) < 22;
        int slack = Math.Max(3, (int)(4 * ui));

        // Up through the body.
        int y = ly, miss = 0, lastBody = ly;
        for (; y > 0 && ly - y < 700 * ui; y--)
        {
            if (IsBody(Px(lx, y))) { miss = 0; lastBody = y; } else if (++miss > slack) break;
        }
        int headerBottom = lastBody;
        // Up through the header bar: it stays smooth and ends in a hard edge. The bar is a gradient that is darkest at
        // the bottom, and a purple one passes right through the body's grey on its way up, so a short body-like stretch
        // is still header. A long one means there is no header here.
        var header = Px(lx, headerBottom - slack - 1);
        int top = headerBottom, run = 0, grey = 0;
        var prev = header;
        for (y = headerBottom - 1; y > 0 && headerBottom - y < 140 * ui; y--)
        {
            var c = Px(lx, y);
            grey = IsBody(c) ? grey + 1 : 0;
            if (grey > 18 * ui) { run -= grey - 1; top += grey - 1; break; }
            if (Dist(c, prev) < 30) { top = y; run++; prev = c; } else break;
        }
        if (run < 14 * ui) return null;
        header = Average(shot, new Point(lx, (top + headerBottom) / 2), 2);

        // Sideways along the bottom padding, then down.
        int py = Math.Min(shot.Height - 1, price.Bottom - origin.Y + (int)(8 * ui));
        int Walk(int dx)
        {
            int x = lx, m = 0, last = lx;
            for (; x > 0 && x < shot.Width - 1 && Math.Abs(x - lx) < 900 * ui; x += dx)
                if (IsBody(Px(x, py))) { m = 0; last = x; } else if (++m > slack) break;
            return last;
        }
        int left = Walk(-1), right = Walk(1);
        int bottom = py; miss = 0;
        for (y = py; y < shot.Height - 1 && y - py < 200 * ui; y++)
            if (IsBody(Px(lx, y))) { miss = 0; bottom = y; } else if (++miss > slack) break;
        if (right - left < 150 * ui) return null;
        return (new Rectangle(left + origin.X, top + origin.Y, right - left, bottom - top), headerBottom + origin.Y, header);
    }

    /// <summary>
    /// Screen x where the text on this row really ends: walks right from the OCR box past word gaps to the first
    /// stretch of columns with no bright pixels. -1 if none is found.
    /// </summary>
    public static int TextEnd(Bitmap shot, Point origin, Rectangle row, double ui)
    {
        int quiet = 0, need = Math.Max(10, (int)(14 * ui)), lastBright = row.Right - origin.X;
        for (int x = row.Right - origin.X; x < shot.Width && x < row.Right - origin.X + 220 * ui; x++)
        {
            if (x < 0) continue;
            bool bright = false;
            for (int y = row.Top - origin.Y; y <= row.Bottom - origin.Y && !bright; y++)
                if (y >= 0 && y < shot.Height) { var c = shot.GetPixel(x, y); bright = c.R + c.G + c.B > 3 * 140; }
            if (bright) { quiet = 0; lastBright = x; }
            else if (++quiet == need) return lastBright + 1 + origin.X;
        }
        return -1;
    }

    private static int Dist(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    public static string CleanTitle(string t)
    {
        t = t.Trim().Trim('.', ',', '-', '_', '|');
        // Titles are upper case in game; present them in Title Case for the card.
        var ti = System.Globalization.CultureInfo.InvariantCulture.TextInfo;
        return ti.ToTitleCase(t.ToLowerInvariant());
    }

    private static double Dist(Rectangle r, Point p)
    {
        double dx = Math.Max(Math.Max(r.Left - p.X, 0), p.X - r.Right);
        double dy = Math.Max(Math.Max(r.Top - p.Y, 0), p.Y - r.Bottom);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static Color Average(Bitmap b, Point p, int rad)
    {
        int r = 0, g = 0, bl = 0, n = 0;
        for (int y = p.Y - rad; y <= p.Y + rad; y++)
            for (int x = p.X - rad; x <= p.X + rad; x++)
            {
                if (x < 0 || y < 0 || x >= b.Width || y >= b.Height) continue;
                var c = b.GetPixel(x, y); r += c.R; g += c.G; bl += c.B; n++;
            }
        return n == 0 ? Color.Black : Color.FromArgb(r / n, g / n, bl / n);
    }

    /// <summary>
    /// Game rarity colours: grey common, green uncommon, blue rare, purple epic, gold legendary, red exotic.
    /// Red only counts when asked for (tooltip headers: the ID cards); the farm screens never show it.
    /// </summary>
    public static Rarity ClassifyRarity(Color c, bool allowExotic = false)
    {
        float h = c.GetHue(), max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        float sat = max == 0 ? 0 : (max - min) / max;
        if (max < 25) return Rarity.Unknown;
        if (sat < 0.18) return Rarity.Common;
        if (allowExotic && sat >= 0.35 && (h >= 340 || h < 16)) return Rarity.Exotic;
        if (h >= 75 && h < 170) return Rarity.Uncommon;
        if (h >= 170 && h < 250) return Rarity.Rare;
        if (h >= 250 && h < 335) return Rarity.Epic;
        if (h >= 20 && h < 75) return Rarity.Legendary;
        return Rarity.Unknown;
    }

    // A whole balance with proper digit grouping only: "$297.150", "$1,417,838", "$850". A dropped or
    // misread digit almost always breaks the grouping, so a bad read is refused instead of logged.
    private static readonly Regex CashRx = new(@"^\s*\$\s?(\d{1,3}(?:[.,]\d{3})*)\s*$");

    /// <summary>The strip under the "EARLY ACCESS" line where shop screens show your cash.</summary>
    public static Rectangle CashStrip(Rectangle game) =>
        new(game.Left + (int)(game.Width * 0.70), game.Top + (int)(game.Height * 0.033), (int)(game.Width * 0.30), (int)(game.Height * 0.07));

    /// <summary>Your cash balance, if one is on screen: a lone, well-formed $ figure against the right edge.</summary>
    public static long? FindCash(List<OcrLine> stripLines, Rectangle game)
    {
        var hit = stripLines.Select(l => (l, m: CashRx.Match(l.Text.Replace(" ", ""))))
                            .Where(x => x.m.Success && x.l.Box.Right > game.Left + game.Width * 0.90)
                            .OrderByDescending(x => x.l.Box.Right).FirstOrDefault();
        if (hit.l == null) return null;
        // Overlay drawn next to it? Then part of the number may be blacked out: do not trust it.
        var near = hit.l.Box; near.Inflate(hit.l.Box.Height * 3, 2);
        if (Mask.Hits(near)) return null;
        long v = ParseMoney(hit.m.Groups[1].Value);
        return v > 0 || hit.m.Groups[1].Value == "0" ? v : null;
    }

    /// <summary>
    /// The laundering desk's Storage tab: the big green figure above "Take Cash". Returns the line to re-read
    /// (the display font defeats plain OCR: "$11.462" comes out as "51.462" or "SII.462").
    /// </summary>
    public static OcrLine? DeskAmountLine(List<OcrLine> lines)
    {
        var anchor = lines.FirstOrDefault(l => Regex.IsMatch(l.Upper, @"^\s*TAKE\s+CASH\b")) ?? lines.FirstOrDefault(l => l.Upper.Contains("INVENTORY LIMIT"));
        if (anchor == null) return null;
        return lines.Where(l => l != anchor && l.Box.Bottom < anchor.Box.Top && anchor.Box.Top - l.Box.Bottom < anchor.Box.Height * 14
                                && Math.Abs(l.Box.Left + l.Box.Width / 2 - (anchor.Box.Left + anchor.Box.Height * 14)) < anchor.Box.Height * 16
                                && l.Text.Any(char.IsDigit))
                    .OrderByDescending(l => l.WordHeight).FirstOrDefault();
    }

    public static bool IsStashTitle(string? text) => Regex.Replace((text ?? "").ToUpperInvariant(), "[^A-Z0-9]", "") is { Length: >= 7 and <= 11 } t && Store.Levenshtein("CASHSTASH", t) <= 2;

    /// <summary>Where that title would be, measured from the figures in the top row: the slanted title itself is not always found.</summary>
    public static IEnumerable<Rectangle> StashTitleSpots(List<OcrLine> lines, double ui, int top)
    {
        foreach (var l in lines.Where(l => l.Box.Top - top < 70 * ui && l.Box.Height < 40 * ui && Regex.IsMatch(l.Text, @"^\W*\w?\d{1,3}([.,]\d{3})+")))
            yield return new Rectangle(l.Box.Left - (int)(527 * ui), l.Box.Top + l.Box.Height / 2 - (int)(15 * ui), (int)(126 * ui), (int)(30 * ui));
    }

    public static (Rectangle Stash, Rectangle Bag) StashStrips(Rectangle title, double ui)
    {
        int mid = title.Top + title.Height / 2, half = (int)(20 * ui);
        Rectangle Strip(int from, int to) => Rectangle.FromLTRB(title.Left + (int)(from * ui), mid - half, title.Left + (int)(to * ui), mid + half);
        return (Strip(440, 640), Strip(1080, 1256));
    }

    /// <summary>Lenny's CASH STASH screen: the strip right of that title, where its total stands, and the bag's beside it. Empty when it is not open.</summary>
    public static (Rectangle Stash, Rectangle Bag) StashTotalBox(List<OcrLine> lines, double ui)
    {
        var title = lines.FirstOrDefault(l => l.Box.Height > 18 * ui && IsStashTitle(l.Text));
        return title == null ? default : StashStrips(title.Box, ui);
    }

    /// <summary>The TAKE button under it. Its own word is in the display font, so its place is measured from the plain words above.</summary>
    public static Rectangle DeskTakeButton(List<OcrLine> lines, double ui)
    {
        if (lines.FirstOrDefault(l => Regex.IsMatch(l.Upper, @"^\s*TAKE\s+CASH\b")) is { } a) return new Rectangle(a.Box.Left, a.Box.Top + (int)(150 * ui), (int)(388 * ui), (int)(60 * ui));
        if (lines.FirstOrDefault(l => l.Upper.Contains("INVENTORY LIMIT")) is { } b) return new Rectangle(b.Box.Left - (int)(108 * ui), b.Box.Top + (int)(114 * ui), (int)(388 * ui), (int)(60 * ui));
        return Rectangle.Empty;
    }

    /// <summary>
    /// Reads a dollar figure in the game's display font after OCR. Letters that look like digits are mapped back,
    /// and the result must keep proper digit grouping. Only readings where the $ itself was seen (as $ or S) count:
    /// a "5" in front could be either the sign or a real five.
    /// </summary>
    public static long? ParseDisplayAmount(string text)
    {
        string t = Regex.Replace(text, @"\s", "");
        if (t.Length < 2) return null;
        char c0 = t[0];
        if (c0 != '$' && c0 != 'S' && c0 != 's' && c0 != '§') return null;
        var sb = new System.Text.StringBuilder();
        foreach (char c in t[1..])
            sb.Append(c switch { 'I' or 'l' or '|' or '!' or 'i' or 'L' => '1', 'O' or 'o' or 'D' or 'Q' => '0', 'Z' or 'z' => '2', 'B' => '8', 'G' => '6', 'S' or 's' => '5', _ => c });
        var m = Regex.Match(sb.ToString(), @"^(\d{1,3}(?:[.,]\d{3})*)$");
        return m.Success ? ParseMoney(m.Groups[1].Value) : null;
    }

    /// <summary>A figure known to be digits only: letters that look like one are mapped back, dots and spaces dropped. Null when anything else is in it.</summary>
    public static string? PlainDigits(string text)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in text)
        {
            if (c is ' ' or '.' or ',' or '\'') continue;
            char d = c switch { 'I' or 'l' or '|' or '!' or 'i' or 'L' => '1', 'O' or 'o' or 'D' or 'Q' or 'U' => '0', 'Z' or 'z' => '2', 'B' => '8', 'G' => '6', 'S' or 's' => '5', 'A' => '4', 'T' => '7', _ => c };
            if (d is < '0' or > '9') return null;
            sb.Append(d);
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>
    /// The price most readings of a "PRICE ~ $2.570" row agree on, and how many saw it with its $ sign. Only those can
    /// name a price: without the sign, "$2" was read as one wrong digit ("9.570"). Such readings still vote on the last
    /// three digits. In this font a 7 is often read as a 1 and hardly ever the other way, so when it is close, 7 wins.
    /// </summary>
    public static (long Price, int Votes) VotePrice(IReadOnlyList<string> readings, long firstRead)
    {
        var signed = new Dictionary<long, int>();
        var tails = new Dictionary<long, int>();
        void Tail(long v) { if (v >= 100) tails[v % 1000] = tails.GetValueOrDefault(v % 1000) + 1; }
        Tail(firstRead);
        foreach (var text in readings)
        {
            var m = Regex.Match(text, @"[\$S§]\s?[\dIlOoSsBZz.,|!]+\s*$");
            if (m.Success && ParseDisplayAmount(m.Value) is > 0 and long v) { signed[v] = signed.GetValueOrDefault(v) + 1; Tail(v); }
            else if (PriceRx.Match(text) is { Success: true } pm) Tail(ParseMoney(pm.Groups[1].Value));
        }
        if (signed.Count == 0) return (0, 0);
        int Score(long v) => signed[v] + tails.GetValueOrDefault(v % 1000);
        long best = signed.Keys.OrderByDescending(Score).ThenByDescending(v => v).First();
        foreach (long v in signed.Keys)
            if (v > best && Score(best) - Score(v) <= 1 && v.ToString().Replace('7', '1') == best.ToString().Replace('7', '1')) best = v;
        return (best, signed[best]);
    }

    /// <summary>Facts from a full-window read: fence deal total, fence bonus, bag value, panel headers.</summary>
    public static ScreenFacts ReadScreen(List<OcrLine> lines)
    {
        long? deal = null; Rectangle? dealBtn = null; int? bonus = null; long? bag = null; bool fence = false;
        var headers = new List<(string, Rectangle)>();

        foreach (var l in lines)
        {
            string u = l.Upper;
            bool button = Regex.IsMatch(u, @"\b(COMPLETE|FINISH|CONFIRM|CLOSE|MAKE|ACCEPT)\s+(THE\s+)?DEAL\b|^\s*SELL( ALL)?\s*$");
            if (button) { dealBtn = l.Box; fence = true; }
            else if (u.Contains("DEAL") && (u.Contains("TOTAL") || u.Contains("SUM") || u.Contains("AMOUNT") || u.Contains("VALUE")))
            {
                // Russian UI "СУММА СДЕЛКИ"; English wording unconfirmed, so any "... DEAL ..." total line counts.
                fence = true;
                deal = FindMoney(l.Text) ?? FindMoney(SameRowText(lines, l)) ?? deal;
            }
            if (u.Contains("FENCE") || u.Contains("STOLEN GOODS") || Regex.IsMatch(u, @"\bSALES? BONUS")) fence = true;
            var bm = Regex.Match(u, @"BONUS\s*\+?\s*(\d{1,2})\s*%");
            if (bm.Success) bonus = int.Parse(bm.Groups[1].Value);
            if (Regex.IsMatch(u, @"^\s*BA[GC6]\b") || u.Trim() == "8AG")
                bag = FindMoney(l.Text) ?? FindMoney(SameRowText(lines, l));
            // Panel headers: big upper-case words such as SMALL STORAGE, BAG, EQUIPMENT.
            // (raw text; the engine re-reads them in the heading font, see Engine.ScanFull)
            if (l.WordHeight >= MedianHeight(lines) * 1.45 && l.Text.Trim().Length >= 3 && !l.Text.Contains('$'))
                headers.Add((l.Text.Trim(), l.Box));
        }
        if (DealRows(lines) is { } rows) { fence = true; deal = rows.Deal ?? deal; bonus ??= rows.Bonus; }
        return new ScreenFacts(deal, dealBtn, bonus, bag, fence, headers);
    }

    /// <summary>
    /// The fence's "Item Cost $10.056 / Sale bonus +35% $3.520". They are in the plain font, unlike the DEAL AMOUNT under them.
    /// The bonus has to fit its percentage, so a misread digit shows; Deal is null then. Null when the rows are not there.
    /// </summary>
    public static (long? Deal, int? Bonus)? DealRows(List<OcrLine> lines)
    {
        long? Money(OcrLine l) => FindMoney(l.Text) ?? FindMoney(SameRowText(lines, l));
        var cost = lines.FirstOrDefault(l => Regex.IsMatch(l.Upper, @"^\s*ITEM\s+COST\b"));
        var sale = lines.FirstOrDefault(l => Regex.IsMatch(l.Upper, @"^\s*SALES?\s+BONUS\b"));
        if (cost == null) return null;
        var m = sale == null ? Match.Empty : Regex.Match(sale.Text + " " + SameRowText(lines, sale), @"\+\s*(\d{1,2})\s*%");
        int? pct = m.Success ? int.Parse(m.Groups[1].Value) : null;
        if (Money(cost) is not long c) return (null, pct);
        if (c == 0) return (0, pct);
        if (sale == null || pct == null || Money(sale) is not long extra || Math.Abs(extra - c * pct.Value / 100.0) > 2) return (null, pct);
        return (c + extra, pct);
    }

    /// <summary>
    /// The same two rows from larger readings of that box (<paramref name="box"/>), by their place: labels are misread more often than
    /// figures. All readings are tried until a cost, a bonus and its percentage fit together. The percentage may come from elsewhere on the screen.
    /// </summary>
    public static (long? Deal, int? Bonus) DealFromBox(IEnumerable<List<OcrLine>> readings, Rectangle box, int? knownBonus)
    {
        var costs = new List<long>(); var extras = new List<long>(); var pcts = new List<int>();
        foreach (var l in readings.SelectMany(r => r))
        {
            double y = (l.Box.Top + l.Box.Height / 2.0 - box.Top) / box.Height;
            int row = y is > 0.12 and < 0.35 ? 0 : y is > 0.36 and < 0.58 ? 1 : -1;
            if (row < 0) continue;
            if (FindMoney(l.Text) is long v && l.Box.Right > box.Left + box.Width * 0.8) (row == 0 ? costs : extras).Add(v);
            if (row == 1 && Regex.Match(l.Text, @"(\d{1,2})\s*%") is { Success: true } m) pcts.Add(int.Parse(m.Groups[1].Value));
        }
        if (knownBonus is int k) pcts.Add(k);
        foreach (int p in pcts.Distinct())
            foreach (long c in costs.Distinct())
                foreach (long e in extras.Distinct())
                    if (c > 0 && Math.Abs(e - c * p / 100.0) < 1) return (c + e, p);
        return (costs.Count > 0 && costs.All(c => c == 0) ? 0 : null, null);
    }

    /// <summary>The COMPLETE DEAL button under those rows. Its lettering is often misread, its place is always the same.</summary>
    public static Rectangle DealButtonAt(Rectangle box, double ui) => new(box.X, box.Y + (int)(128 * ui), box.Width, (int)(50 * ui));

    /// <summary>Where the fence's three rows are, when this looks like its screen: from its FENCE title or any of the rows. Empty when not.</summary>
    public static Rectangle DealBox(List<OcrLine> lines, Rectangle game, double ui)
    {
        var at = new Rectangle((int)(game.Left + game.Width / 2.0 - 352 * ui), game.Top + (int)(745 * ui), (int)(462 * ui), (int)(105 * ui));
        bool seen = lines.Any(l => l.Box.IntersectsWith(at) && l.Box.Width < at.Width && Regex.IsMatch(l.Upper, @"^\s*(ITEM\b|SALES?\b|DEAL\b)|\bAMOUNT\b|\bCOST\b"));
        return seen ? Rectangle.Intersect(at, game) : Rectangle.Empty;
    }

    private static string SameRowText(List<OcrLine> lines, OcrLine anchor)
    {
        int cy = anchor.Box.Top + anchor.Box.Height / 2;
        var row = lines.Where(o => o != anchor && Math.Abs(o.Box.Top + o.Box.Height / 2 - cy) < Math.Max(10, anchor.Box.Height) && o.Box.Left > anchor.Box.Left)
                       .OrderBy(o => o.Box.Left - anchor.Box.Right).FirstOrDefault();
        return row?.Text ?? "";
    }

    private static double MedianHeight(List<OcrLine> lines)
    {
        if (lines.Count == 0) return 10;
        var hs = lines.Select(l => l.WordHeight).OrderBy(h => h).ToList();
        return hs[hs.Count / 2];
    }

    /// <summary>The container panel the cursor is in: nearest header above it, overlapping it horizontally.</summary>
    public static string? ContainerAt(ScreenFacts f, Point cursor, double ui)
    {
        var hit = f.Headers
            .Where(h => h.Box.Bottom < cursor.Y && cursor.X >= h.Box.Left - 30 * ui && cursor.X <= h.Box.Left + 560 * ui)
            .OrderBy(h => cursor.Y - h.Box.Bottom).FirstOrDefault();
        if (hit.Header == null) return null;
        string n = hit.Header.ToUpperInvariant();
        // Your own stuff is not a loot source. Fuzzy, because the heading font misreads (BAG -> BAC).
        if (new[] { "BAG", "EQUIPMENT", "POUCH", "SHIPMENTS" }.Any(o => Store.Levenshtein(o, n) <= (o.Length <= 4 ? 1 : 2))) return null;
        return hit.Header;
    }

    /// <summary>The SHIPMENTS sign at the bottom of the screen: only there in your own base. The slanted font misreads a letter or two.</summary>
    public static bool AtHome(List<OcrLine> lines) =>
        lines.SelectMany(l => l.Upper.Split(' ')).Any(w => w.Length >= 7 && Store.Levenshtein("SHIPMENTS", w) <= 3);
}
