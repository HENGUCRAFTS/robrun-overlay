using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RobRunOverlay.Core;

/// <summary>A count on an item that is not handed in yet. Null numbers: there is one, but it was not readable.</summary>
public sealed record TableCount(int Cell, int? Have, int? Need);

/// <summary>The game's Collection Table as seen in one picture. Cells are numbered 0 to 17, row by row.</summary>
/// <param name="Tab">0 to 3: Basic, Uncommon, Special, Unique.</param>
/// <param name="Ticks">Per finished item, the cells its picture covers.</param>
public sealed record TableView(int Tab, Rectangle Grid, List<int[]> Ticks, List<TableCount> Counts, bool PackReady, byte[] Pixels)
{
    public string Tier => CollectionTable.Tiers[Tab];
    public int Total => Ticks.Count + Counts.Count;
    public bool Ticked(int cell) => Ticks.Any(t => t.Contains(cell));
    /// <summary>Nothing in the cells changed.</summary>
    public bool SameAs(TableView o) => Tab == o.Tab && PackReady == o.PackReady && Ticks.Count == o.Ticks.Count && Ticks.Zip(o.Ticks).All(t => t.First.SequenceEqual(t.Second))
        && Enumerable.Range(0, CollectionTable.Columns * CollectionTable.Rows).All(c => CollectionTable.Difference(Pixels, o.Pixels, c) < CollectionTable.SameItem);

    public TableLook Look() => new() { Tab = Tab, Total = Total, Ticked = Ticks.SelectMany(t => t).Order().ToList(), Counted = Counts.Select(c => c.Cell).Order().ToList(), Pixels = Pixels };
}

/// <summary>A set's looks in the table: which cells were in use, and a coarse picture of each cell.</summary>
public sealed class TableLook
{
    public int Tab { get; set; }
    public int Total { get; set; }
    public List<int> Ticked { get; set; } = new();
    public List<int> Counted { get; set; } = new();
    public byte[] Pixels { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// The same items in the same places. An item that was ticked off in between looks different, so it is left out;
    /// all the others have to agree, <paramref name="atLeast"/> of them.
    /// </summary>
    public bool Same(TableLook o, int atLeast = 2)
    {
        if (Tab != o.Tab || Total != o.Total || Pixels.Length != o.Pixels.Length || Pixels.Length == 0) return false;
        var cells = Counted.Intersect(o.Counted).Concat(Ticked.Intersect(o.Ticked)).ToList();
        // A cell in use in only one of the two, and not because of a tick, is another item.
        if (Counted.Except(o.Counted).Except(o.Ticked).Any() || o.Counted.Except(Counted).Except(Ticked).Any()) return false;
        return cells.Count >= atLeast && cells.All(c => CollectionTable.Difference(Pixels, o.Pixels, c) < CollectionTable.SameItem);
    }
}

/// <summary>
/// Reads the game's Collection Table screen. It shows no item names, only pictures: a lime tick on what is handed in, a
/// count like 0/1 on the rest, and four tabs, one per tier. Everything is measured from the words "Refresh Collection".
/// </summary>
public static class CollectionTable
{
    public static readonly string[] Tiers = { "Basic", "Uncommon", "Special", "Unique" };
    public const int Columns = 6, Rows = 3;
    /// <summary>At 1080p: size of a cell, and from the grid's corner to the start and middle of "Refresh Collection".</summary>
    private const double Pitch = 76, TextX = 13, TextY = 255, TabY = -54;
    /// <summary>Blocks per side in a cell's coarse picture, and how different (0 to 255 per colour) the same item may look.</summary>
    private const int Blocks = 6;
    internal const double SameItem = 15;

    /// <summary>The words that give the screen away, or null.</summary>
    public static OcrLine? Anchor(IEnumerable<OcrLine> lines) => lines.FirstOrDefault(l =>
    {
        var w = l.Upper.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return w.Length >= 2 && Store.Levenshtein(w[0], "REFRESH") <= 2 && Store.Levenshtein(w[1], "COLLECTION") <= 2;
    });

    public static Rectangle GridAt(OcrLine anchor, double ui)
    {
        double x = anchor.Box.Left - TextX * ui, y = anchor.Box.Top + anchor.Box.Height / 2.0 - TextY * ui;
        return new Rectangle((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(Columns * Pitch * ui), (int)Math.Round(Rows * Pitch * ui));
    }

    public static int? CellAt(Rectangle grid, Point p) =>
        grid.Contains(p) ? (p.Y - grid.Top) * Rows / grid.Height * Columns + (p.X - grid.Left) * Columns / grid.Width : null;

    private static (int R, int G, int B) Rgb(int p) => ((p >> 16) & 255, (p >> 8) & 255, p & 255);
    internal static bool Lime(int p) { var (r, g, b) = Rgb(p); return g > 200 && r > 140 && b < 120 && g - b > 110 && g >= r; }
    /// <summary>The tick with its soft edges.</summary>
    internal static bool Limeish(int p) { var (r, g, b) = Rgb(p); return g > 110 && g - b > 70 && r - b > 30; }
    private static bool White(int p) { var (r, g, b) = Rgb(p); int lo = Math.Min(r, Math.Min(g, b)); return lo > 170 && Math.Max(r, Math.Max(g, b)) - lo < 40; }

    /// <summary>Where the table is on a normal wide screen, in the middle of the window. What is read from the screen goes before this.</summary>
    public static Rectangle UsualGrid(Rectangle game)
    {
        double ui = game.Height / 1080.0;
        return new Rectangle((int)Math.Round(game.Left + game.Width / 2.0 - 346 * ui), (int)Math.Round(game.Top + 269 * ui), (int)Math.Round(Columns * Pitch * ui), (int)Math.Round(Rows * Pitch * ui));
    }

    /// <summary>The strip with the four tabs, and everything from there down to the PACK button.</summary>
    public static Rectangle TabStrip(Rectangle grid, double ui) => Rectangle.FromLTRB(grid.Left, grid.Top + (int)((TabY - 14) * ui), grid.Right, grid.Top + (int)((TabY + 14) * ui));
    public static Rectangle Area(Rectangle grid, double ui) => Rectangle.FromLTRB(grid.Left, grid.Top - (int)(90 * ui), grid.Right, grid.Bottom + (int)(240 * ui));

    /// <summary>
    /// A look without reading any text, so it takes a few milliseconds. Null without exactly one lime tab. Counts are only
    /// places with white writing: what they say is read later, and only where an item needs more than one.
    /// </summary>
    public static TableView? Glance(PixelGrid px, Rectangle grid, double ui)
    {
        if (ActiveTab(px, grid, ui) is not { } tab) return null;
        var ticks = Ticks(px, grid, ui);
        var counts = Enumerable.Range(0, Columns * Rows).Where(c => !ticks.Any(t => t.Contains(c)) && HasText(px, Cell(grid, c))).Select(c => new TableCount(c, null, null)).ToList();
        return new TableView(tab, grid, ticks, counts, PackReady(px, grid, ui), Coarse(px, grid));
    }

    /// <summary>What the writing in a cell's corner looks like, to know when it changes.</summary>
    internal static string CountPrint(PixelGrid px, Rectangle grid, int cell)
    {
        var a = CountArea(Cell(grid, cell)); a.Intersect(new Rectangle(px.Origin.X, px.Origin.Y, px.W, px.H));
        var sb = new System.Text.StringBuilder();
        for (int y = a.Top; y < a.Bottom; y++) { int bits = 0; for (int x = a.Left; x < a.Right; x++) { bits = bits << 1 | (White(px.P[(y - px.Origin.Y) * px.W + x - px.Origin.X]) ? 1 : 0); if ((x - a.Left) % 16 == 15) { sb.Append((char)bits); bits = 0; } } sb.Append((char)bits); }
        return sb.ToString();
    }

    internal static Task<TableCount?> ReadCount(Ocr ocr, PixelGrid px, Rectangle grid, int cell, double ui) => ReadCount(ocr, px, Cell(grid, cell), ui);

    /// <summary>Null when this is not the Collection Table.</summary>
    public static async Task<TableView?> Read(Ocr ocr, Bitmap shot, Point origin, List<OcrLine> lines, double ui)
    {
        if (Anchor(lines) is not { } anchor) return null;
        var grid = GridAt(anchor, ui);
        // The tabs above the grid down to the PACK button below it.
        var area = Area(grid, ui);
        area.Intersect(new Rectangle(origin, shot.Size));
        if (area.Width < grid.Width || area.Top > grid.Top - (int)(60 * ui) || area.Bottom < grid.Bottom) return null;
        PixelGrid px;
        using (var cut = shot.Clone(new Rectangle(area.X - origin.X, area.Y - origin.Y, area.Width, area.Height), shot.PixelFormat)) px = new PixelGrid(cut, area.Location);

        if (ActiveTab(px, grid, ui) is not { } tab) return null;
        var ticks = Ticks(px, grid, ui);
        var counts = new List<TableCount>();
        for (int c = 0; c < Columns * Rows; c++)
        {
            if (ticks.Any(t => t.Contains(c)) || !HasText(px, Cell(grid, c))) continue;
            if (await ReadCount(ocr, px, Cell(grid, c), ui) is { } n) counts.Add(n with { Cell = c });
        }
        return new TableView(tab, grid, ticks, counts, PackReady(px, grid, ui), Coarse(px, grid));
    }

    private static Rectangle Cell(Rectangle grid, int c)
    {
        int col = c % Columns, row = c / Columns;
        return Rectangle.FromLTRB(grid.Left + grid.Width * col / Columns, grid.Top + grid.Height * row / Rows, grid.Left + grid.Width * (col + 1) / Columns, grid.Top + grid.Height * (row + 1) / Rows);
    }

    private static double Share(PixelGrid px, Rectangle r, Func<int, bool> on)
    {
        r.Intersect(new Rectangle(px.Origin.X, px.Origin.Y, px.W, px.H));
        if (r.Width < 1 || r.Height < 1) return 0;
        int n = 0;
        for (int y = r.Top; y < r.Bottom; y++) for (int x = r.Left; x < r.Right; x++) if (on(px.P[(y - px.Origin.Y) * px.W + x - px.Origin.X])) n++;
        return n / (double)(r.Width * r.Height);
    }

    /// <summary>The one lime tab. None or two: not this screen, or still opening.</summary>
    private static int? ActiveTab(PixelGrid px, Rectangle grid, double ui)
    {
        var lit = Enumerable.Range(0, 4).Where(i =>
        {
            double w = grid.Width / 4.0, mid = grid.Top + TabY * ui;
            return Share(px, Rectangle.FromLTRB((int)(grid.Left + w * (i + 0.12)), (int)(mid - 12 * ui), (int)(grid.Left + w * (i + 0.88)), (int)(mid + 12 * ui)), Lime) > 0.45;
        }).ToList();
        return lit.Count == 1 ? lit[0] : null;
    }

    public static bool TabLit(PixelGrid px, Rectangle grid, double ui) => ActiveTab(px, grid, ui) != null;

    private static bool PackReady(PixelGrid px, Rectangle grid, double ui)
    {
        int mid = grid.Top + (int)(434 * ui);
        return Share(px, Rectangle.FromLTRB(grid.Left + (int)(20 * ui), mid - (int)(10 * ui), grid.Right - (int)(20 * ui), mid + (int)(10 * ui)), Lime) > 0.5;
    }

    /// <summary>The lime ticks, each with the cells of its item: it sits in the middle, so between two cells means the item is two cells big.</summary>
    private static List<int[]> Ticks(PixelGrid px, Rectangle grid, double ui)
    {
        var found = new List<int[]>();
        int w = px.W, x0 = grid.Left - px.Origin.X, y0 = grid.Top - px.Origin.Y;
        var seen = new HashSet<int>(); var todo = new Stack<int>();
        for (int y = Math.Max(0, y0); y < Math.Min(px.H, y0 + grid.Height); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + grid.Width); x++)
            {
                int start = y * w + x;
                if (!Lime(px.P[start]) || !seen.Add(start)) continue;
                int l = x, r = x, t = y, b = y, n = 0;
                todo.Push(start);
                while (todo.Count > 0)
                {
                    int i = todo.Pop(), ix = i % w, iy = i / w; n++;
                    l = Math.Min(l, ix); r = Math.Max(r, ix); t = Math.Min(t, iy); b = Math.Max(b, iy);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = ix + dx, ny = iy + dy, j = ny * w + nx;
                            if (nx < x0 || ny < y0 || nx >= x0 + grid.Width || ny >= y0 + grid.Height || nx < 0 || ny < 0 || nx >= w || ny >= px.H) continue;
                            if (Lime(px.P[j]) && seen.Add(j)) todo.Push(j);
                        }
                }
                double bw = (r - l + 1) / ui, bh = (b - t + 1) / ui;
                if (bw is < 18 or > 38 || bh is < 16 or > 38 || n < bw * bh * ui * ui * 0.25) continue;
                var cols = Span((l + r) / 2.0 - x0, grid.Width / (double)Columns, Columns);
                var rows = Span((t + b) / 2.0 - y0, grid.Height / (double)Rows, Rows);
                found.Add(rows.SelectMany(ro => cols.Select(co => ro * Columns + co)).ToArray());
            }
        return found.OrderBy(f => f[0]).ToList();
    }

    private static int[] Span(double at, double size, int max)
    {
        double u = at / size; int edge = (int)Math.Round(u);
        if (Math.Abs(u - edge) < 0.25 && edge > 0 && edge < max) return new[] { edge - 1, edge };
        return new[] { Math.Clamp((int)u, 0, max - 1) };
    }

    private static Rectangle CountArea(Rectangle cell) => Rectangle.FromLTRB(cell.Left + cell.Width * 30 / 100, cell.Top + cell.Height * 66 / 100, cell.Right - cell.Width * 3 / 100, cell.Bottom - cell.Height * 3 / 100);

    private static bool HasText(PixelGrid px, Rectangle cell) => Share(px, CountArea(cell), White) is > 0.012 and < 0.6;

    /// <summary>
    /// The count at the bottom right of a cell, or null when what is white there is not one. Windows does not read three
    /// lone characters, so they are cut out and written several times on one line, black on white.
    /// </summary>
    private static async Task<TableCount?> ReadCount(Ocr ocr, PixelGrid px, Rectangle cell, double ui)
    {
        var area = CountArea(cell); area.Intersect(new Rectangle(px.Origin.X, px.Origin.Y, px.W, px.H));
        int Light(int x, int y) { var (r, g, b) = Rgb(px.P[(y - px.Origin.Y) * px.W + x - px.Origin.X]); return Math.Min(r, Math.Min(g, b)); }
        bool Ink(int x) { for (int y = area.Top; y < area.Bottom; y++) if (Light(x, y) > 150) return true; return false; }
        // From the right edge to the first real gap: an item's own white parts are further left.
        int right = -1, left = -1;
        for (int x = area.Right - 1; x >= area.Left; x--)
            if (Ink(x)) { if (right < 0) right = x; left = x; }
            else if (right >= 0 && left - x > 5 * ui) break;
        if (right < 0) return null;
        int top = Enumerable.Range(area.Top, area.Height).First(y => Enumerable.Range(left, right - left + 1).Any(x => Light(x, y) > 150));
        int bottom = Enumerable.Range(area.Top, area.Height).Last(y => Enumerable.Range(left, right - left + 1).Any(x => Light(x, y) > 150));
        int w = right - left + 1, h = bottom - top + 1;
        if (h < 8 * ui || h > 20 * ui || w < 12 * ui) return null;

        var votes = new Dictionary<(int, int), int>(); int digits = 0;
        // Windows sometimes sees no text at all in digits alone, so half of the tries have a plain word in front.
        foreach (int tall in new[] { 20, 32, 44 })
            foreach (string word in new[] { "Items", "" })
            {
                if (votes.Count > 0 && votes.Values.Max() >= 4) break;   // clear enough
                using var ink = new Bitmap(w + 2, h + 2);
                for (int y = 0; y < h + 2; y++)
                    for (int x = 0; x < w + 2; x++)
                    {
                        int l = x == 0 || y == 0 || x > w || y > h ? 0 : Light(left + x - 1, top + y - 1);
                        int v = 255 - Math.Clamp((l - 90) * 255 / 140, 0, 255);
                        ink.SetPixel(x, y, Color.FromArgb(v, v, v));
                    }
                float k = tall / (float)h; int step = (int)(w * k + tall * 0.9), from = word.Length > 0 ? 30 + tall * 4 : 30;
                using var sheet = new Bitmap(from + 4 * step + 30, tall + 60);
                using (var g = Graphics.FromImage(sheet))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    using var font = new Font("Arial", tall * 1.35f, FontStyle.Bold, GraphicsUnit.Pixel);
                    g.DrawString(word, font, Brushes.Black, 30, 30 - tall * 0.25f, StringFormat.GenericTypographic);
                    for (int n = 0; n < 4; n++) g.DrawImage(ink, from + n * step, 30, (w + 2) * k, (h + 2) * k);
                }
                string text = string.Join(" ", (await ocr.ReadAsync(sheet, Point.Empty)).Select(l => l.Text));
                if (text.Count(char.IsDigit) >= 4) digits++;
                foreach (var part in text.Split(' ')) if (ParseCount(part) is { } c) votes[c] = votes.GetValueOrDefault(c) + 1;
            }
        if (votes.Count > 0) { var best = votes.MaxBy(v => v.Value).Key; return new TableCount(0, best.Item1, best.Item2); }
        return digits >= 2 ? new TableCount(0, null, null) : null;
    }

    /// <summary>"0/1", "4/10". The smallest numbers first: a count never has more than it needs.</summary>
    internal static (int Have, int Need)? ParseCount(string text)
    {
        string t = Regex.Replace(text, @"\s", "").Replace("fl", "/1").Replace("ono", "0/10").Replace('O', '0').Replace('o', '0').Replace('I', '1').Replace('l', '1').Replace('|', '1');
        var m = Regex.Match(t, @"(?<!\d)(\d{1,2})/(\d{1,2})(?!\d)");
        if (!m.Success) return null;
        int have = int.Parse(m.Groups[1].Value), need = int.Parse(m.Groups[2].Value);
        return need is > 0 and <= 50 && have <= need ? (have, need) : null;
    }

    /// <summary>Average colour of small blocks in every cell.</summary>
    private static byte[] Coarse(PixelGrid px, Rectangle grid)
    {
        var res = new byte[Columns * Rows * Blocks * Blocks * 3]; int o = 0;
        for (int c = 0; c < Columns * Rows; c++)
        {
            var cell = Cell(grid, c); int inset = Math.Max(1, cell.Width / 15);
            cell.Inflate(-inset, -inset);
            for (int by = 0; by < Blocks; by++)
                for (int bx = 0; bx < Blocks; bx++)
                {
                    long r = 0, g = 0, b = 0; int n = 0;
                    for (int y = cell.Top + cell.Height * by / Blocks; y < cell.Top + cell.Height * (by + 1) / Blocks; y++)
                        for (int x = cell.Left + cell.Width * bx / Blocks; x < cell.Left + cell.Width * (bx + 1) / Blocks; x++)
                        {
                            int i = (y - px.Origin.Y) * px.W + x - px.Origin.X;
                            if (x < px.Origin.X || y < px.Origin.Y || x >= px.Origin.X + px.W || y >= px.Origin.Y + px.H) continue;
                            var (pr, pg, pb) = Rgb(px.P[i]); r += pr; g += pg; b += pb; n++;
                        }
                    n = Math.Max(1, n);
                    res[o++] = (byte)(r / n); res[o++] = (byte)(g / n); res[o++] = (byte)(b / n);
                }
        }
        return res;
    }

    /// <summary>
    /// Difference per colour between two pictures of a cell, over the blocks that differ most (a ring and a key on the same
    /// green are alike on average), without the corner the count is in.
    /// </summary>
    internal static double Difference(byte[] a, byte[] b, int cell)
    {
        var worst = new List<double>();
        for (int by = 0; by < Blocks; by++)
            for (int bx = 0; bx < Blocks; bx++)
            {
                if (by >= Blocks - 2 && bx >= 1) continue;
                int o = (cell * Blocks * Blocks + by * Blocks + bx) * 3;
                worst.Add((Math.Abs(a[o] - b[o]) + Math.Abs(a[o + 1] - b[o + 1]) + Math.Abs(a[o + 2] - b[o + 2])) / 3.0);
            }
        return worst.OrderDescending().Take(5).Average();
    }
}

/// <summary>
/// Follows the player's own Collection Table: which set each tier is on, and what is handed in. The items'
/// pictures tell which set lies there. Without those, the first time a set is seen the player points at one of its items
/// (the item box has the name); after that it is known by its looks.
/// </summary>
public sealed class CollectionWatch
{
    private readonly Store _s;
    private TableView? _now, _last, _good;
    private DateTime _seenAt = DateTime.MinValue;
    private (CollectionSet Set, int Tab)? _pointed;      // pointed at before there was a clear view of the table
    private readonly HashSet<string> _told = new();      // hints, once per visit
    private readonly Func<string, ItemArt?> _art;
    private (TableView View, ItemMatch.Found? Found)? _matched;
    private int _still;                                  // looks in a row with nothing changed
    private DateTime _glanceAt = DateTime.MinValue, _knownAt = DateTime.MinValue;

    public CollectionWatch(Store s, Func<string, ItemArt?>? art = null) { _s = s; _art = art ?? Icons.Art; }

    /// <summary>The table is on screen and its set is known by the pictures: nothing else has to be read.</summary>
    public bool Known(DateTime now) => Open(now) && now - _knownAt < TimeSpan.FromSeconds(1);

    /// <summary>
    /// A quick look at the table, several times a second: the pictures tell the set at once. Null when there is nothing to
    /// say. <paramref name="count"/> gives what the writing in a cell says, or null while that is not read yet.
    /// </summary>
    public string? Glance(TableView v, PixelGrid px, Func<int, TableCount?> count, DateTime now)
    {
        // Something not known is looked at once more: it may have been fading in.
        if (_matched is { } m && m.View.SameAs(v) && (m.Found != null || _still != 2)) _still++;
        else
        {
            var found = ItemMatch.Find(px, v.Grid, _s.Sets.Where(x => x.Tier == v.Tier), _art);
            if (found != null && _matched?.Found?.Set != found.Set) Log.Write($"table: {string.Join(", ", found.Set.Items.Select(i => i.Name))} by their pictures ({found.Fit:0.00}, next {found.Next:0.00})");
            _still = _matched is { } o && o.View.SameAs(v) ? 3 : 0; _matched = (v, found);
        }
        if (_matched?.Found is not { } f) return null;
        if (!Open(now)) { _told.Clear(); _last = _good = null; _pointed = null; }
        _seenAt = _glanceAt = _knownAt = now; _now = v;
        string? say = Use(f.Set, null);

        void Has(SetItem i, int n) { if (n > i.Have && i.Count(n)) Changed = true; }
        // Finished on the list, nothing in the table: that one was packed and the same set came back. Only when all is still:
        // the ticks may come in a moment after the items.
        if (f.Cells.All(c => c.Length > 0) && _still >= 3 && v.Ticks.Count == 0 && !v.PackReady && f.Set.Complete()) { foreach (var i in f.Set.Items) i.Count(0); Changed = true; }
        for (int k = 0; k < f.Cells.Length; k++)
        {
            var it = f.Set.Items[k]; var on = f.Cells[k];
            // The one item that was not found has the one tick or count that is left over.
            if (on.Length == 0 && f.Whole && v.Total == f.Cells.Length)
                on = v.Ticks.Concat(v.Counts.Select(c => new[] { c.Cell })).Where(c => !f.Cells.Any(o => o.Intersect(c).Any())).ToList() is { Count: 1 } left ? left[0] : on;
            if (f.Whole && v.PackReady || v.Ticks.Any(t => t.Intersect(on).Any())) Has(it, it.Need());
            else if (on.Length > 0 && it.Need() > 1 && count(on[^1]) is { Have: { } n } c && c.Need == it.Need()) Has(it, n);
        }
        return say;
    }

    /// <summary>The quick look finds no table any more.</summary>
    public void Gone(DateTime now) { if (_glanceAt == _seenAt && now - _glanceAt > TimeSpan.FromMilliseconds(250)) _seenAt = DateTime.MinValue; }

    /// <summary>Something on the list changed since this was last set to false.</summary>
    public bool Changed { get; set; }

    public bool Open(DateTime now) => _now != null && now - _seenAt < TimeSpan.FromSeconds(2.5);

    public bool Over(Point cursor, DateTime now) => Open(now) && _now!.Grid.Contains(cursor);

    /// <summary>The table is on screen. <paramref name="clear"/>: no item box in front of it. Returns a message for the player, or null.</summary>
    public string? Seen(TableView v, bool clear, DateTime now)
    {
        if (!Open(now)) { _told.Clear(); _last = _good = null; _pointed = null; }
        _seenAt = now;
        if (_now?.Tab != v.Tab) { _last = _good = null; _pointed = null; }
        _now = v;
        if (!clear) return null;
        // Twice the same, so nothing is still sliding in.
        bool settled = _last is { } l && l.Total == v.Total && l.Ticks.Count == v.Ticks.Count && l.Look().Same(v.Look(), Math.Min(1, v.Total));
        _last = v;
        if (!settled && _good?.Look().Same(v.Look(), 1) == false) _good = null;   // changing: what was pointed at may be gone
        if (!settled || v.Total == 0) return null;
        _good = v;

        var look = v.Look();
        var current = Current(v.Tier);
        var set = current is { Look: { } own } && own.Same(look, 1) ? current : _s.Sets.FirstOrDefault(x => x.Look?.Same(look) == true);
        if (set == null && _pointed is { } p && p.Tab == v.Tab) set = p.Set;
        if (set != null) return Use(set, v);

        // Another set than last time. A finished one was packed: off the list.
        if (current is { Look: not null } && current.Complete()) { Drop(current); Changed = true; }
        return Tell("which" + v.Tab, $"{v.Tier} collection: point at one item and it goes on your list");
    }

    /// <summary>The player has the mouse on an item in the table and its name was read.</summary>
    public string? Pointed(string title, Point cursor, DateTime now)
    {
        if (!Open(now) || Known(now) || CollectionTable.CellAt(_now!.Grid, cursor) is not { } cell) return null;
        if (Icons.CollectionName(_s, title) is not { } name) return null;
        var with = _s.Sets.Where(x => CollectionSet.Tiers.Contains(x.Tier) && x.Items.Any(i => i.Name == name)).ToList();
        if (with.Any(x => x.Tier == _now.Tier)) with.RemoveAll(x => x.Tier != _now.Tier);
        var look = _good?.Look();
        // Two sets can share an item: then only the one already known from its looks will do.
        var set = with.Count == 1 ? with[0] : with.FirstOrDefault(x => look != null && x.Look?.Same(look, 1) == true) ?? (_pointed is { } p && with.Contains(p.Set) ? p.Set : null);
        if (set == null) return with.Count > 1 ? Tell("two" + name, "Two collections use this item. Point at another one") : null;

        // Places noted for an older layout of this set are no use any more.
        if (look == null ? _pointed?.Set != set : set.Look?.Same(look, 1) != true) foreach (var i in set.Items) i.Cell = -1;
        var item = set.Items.First(i => i.Name == name);
        foreach (var i in set.Items) if (i != item && i.Cell == cell) i.Cell = -1;
        if (item.Cell != cell) { item.Cell = cell; Changed = true; }
        _pointed = _good == null ? (set, _now.Tab) : null;
        return Use(set, _good);
    }

    private CollectionSet? Current(string tier) => _s.Sets.Where(x => x.Active && x.Tier == tier).OrderByDescending(x => x.Look != null).FirstOrDefault();

    private static void Drop(CollectionSet set) { set.Active = false; foreach (var i in set.Items) i.Count(0); }

    private string? Tell(string key, string text) => _told.Add(key) ? text : null;

    /// <summary>Puts the set on the list in place of the tier's old one, and takes over what the table shows.</summary>
    private string? Use(CollectionSet set, TableView? v)
    {
        string? say = null;
        foreach (var old in _s.Sets.Where(x => x != set && x.Active && x.Tier == set.Tier).ToList()) { Drop(old); Changed = true; }
        if (!set.Active)
        {
            set.Active = true; Changed = true;
            say = $"{set.Tier} collection: {string.Join(", ", set.Items.Select(i => i.Name))}";
        }
        if (v == null) return say;
        _pointed = null;

        var look = v.Look();
        foreach (var x in _s.Sets) if (x != set && x.Look?.Same(look) == true) x.Look = null;   // it was taken for another set once
        if (set.Look == null || !set.Look.Ticked.SequenceEqual(look.Ticked) || !set.Look.Same(look, 1)) Changed = true;
        set.Look = look;
        return Progress(set, v) ? say ?? Tell("ticks" + v.Tab, "Point at the ticked items too, and they come off your list") : say;
    }

    /// <summary>What is handed in. Only ever counts up: the player may have counted items they still carry. True when a tick could be any of several items.</summary>
    private bool Progress(CollectionSet set, TableView v)
    {
        void Has(SetItem i, int n) { if (n > i.Have && i.Count(n)) Changed = true; }
        bool whole = v.Total == set.Items.Count;
        // Finished on the list, nothing in the table: that one was packed and the same set came back.
        if (whole && v.Ticks.Count == 0 && set.Complete()) { foreach (var i in set.Items) i.Count(0); Changed = true; }
        if (v.PackReady || (whole && v.Counts.Count == 0)) { foreach (var i in set.Items) Has(i, i.Need()); return false; }

        var ticked = new HashSet<SetItem>(); var open = new HashSet<SetItem>();
        foreach (var i in set.Items.Where(i => i.Cell >= 0)) if (v.Ticked(i.Cell)) ticked.Add(i); else open.Add(i);
        // An item that needs more than one is told apart by its count: x/10 is on screen, or it is done.
        bool allRead = whole && v.Counts.All(c => c.Need != null);
        foreach (var i in set.Items.Where(i => i.Need() > 1 && set.Items.Count(o => o.Need() == i.Need()) == 1))
        {
            if (v.Counts.FirstOrDefault(c => c.Need == i.Need()) is { Have: { } n }) { open.Add(i); ticked.Remove(i); Has(i, n); }
            else if (allRead && !open.Contains(i)) ticked.Add(i);
        }
        var unknown = set.Items.Where(i => !ticked.Contains(i) && !open.Contains(i)).ToList();
        int left = v.Ticks.Count - ticked.Count;
        if (whole && left > 0 && left == unknown.Count) { foreach (var i in unknown) ticked.Add(i); left = 0; }
        foreach (var i in ticked) Has(i, i.Need());
        return whole && left > 0;
    }
}
