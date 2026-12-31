using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

/// <summary>Reading the game's Collection Table, and following which set the player is on.</summary>
internal static class TableTests
{
    /// <summary>An item in the drawn table: where, how wide, which picture, and its count (null = ticked).</summary>
    private sealed record Put(int Cell, int Wide, int Art, string? Count);

    public static void Run(Action<string, bool, string> check)
    {
        foreach (var (t, want) in new (string, (int, int)?)[] { ("0/1", (0, 1)), ("4/10", (4, 10)), ("O / 1", (0, 1)), ("0/I", (0, 1)), ("10/10", (10, 10)), ("3/1", null), ("15", null), ("011", null), ("", null) })
            check($"table: count '{t}'", CollectionTable.ParseCount(t) == want, CollectionTable.ParseCount(t).ToString() ?? "");
        OcrLine Words(string t) => new(t, new Rectangle(627, 515, 115, 13), 12);
        check("table: known by its words", CollectionTable.Anchor(new[] { Words("Refresh Collection") }) != null && CollectionTable.Anchor(new[] { Words("Relresh Collecfion 09:41") }) != null, "");
        check("table: other words are not it", CollectionTable.Anchor(new[] { Words("SPECIAL COLLECTION"), Words("Refresh"), Words("Collection Table") }) == null, "");

        Reading(check);
        Naming(check);
        Following(check);
        Pictures(check);
        Fast(check);
    }

    private static void Reading(Action<string, bool, string> check)
    {
        var ocr = new Ocr();
        foreach (double ui in new[] { 1.0, 1.333, 0.8 })
        {
            string at = $"table at {1080 * ui:0}p";
            TableView? Look(int tab, bool pack, params Put[] items)
            {
                using var shot = Draw(ui, tab, pack, items);
                var lines = ocr.ReadAsync(shot, new Point(100, 50), ui < 0.9 ? 1.3 : 1).GetAwaiter().GetResult();
                return CollectionTable.Read(ocr, shot, new Point(100, 50), lines, ui).GetAwaiter().GetResult();
            }
            string Say(TableView? v) => v == null ? "not seen" : $"tab {v.Tab} ticks {string.Join(" ", v.Ticks.Select(t => string.Join("+", t)))} counts {string.Join(" ", v.Counts.Select(c => $"{c.Cell}:{c.Have}/{c.Need}"))} pack {v.PackReady} {v.Grid}";
            var a = Look(0, false, new Put(0, 1, 0, null), new Put(1, 2, 1, null), new Put(3, 1, 2, "0/1"), new Put(4, 1, 3, "0/10"));
            check(at + ": tab, ticks and counts", Say(a).StartsWith("tab 0 ticks 0 1+2 counts 3:0/1 4:0/10 pack False"), Say(a));
            var b = Look(2, false, new Put(0, 2, 1, "0/1"), new Put(2, 1, 2, "0/1"), new Put(3, 1, 4, "0/1"));
            check(at + ": a wide item has one count, in its last cell", Say(b).StartsWith("tab 2 ticks  counts 1:0/1 2:0/1 3:0/1"), Say(b));
            var full = Look(3, true, new Put(0, 1, 0, null), new Put(1, 1, 2, null), new Put(2, 1, 4, null));
            check(at + ": everything in", Say(full).StartsWith("tab 3 ticks 0 1 2 counts  pack True"), Say(full));
            if (a == null || b == null) continue;
            var a2 = Look(0, false, new Put(0, 1, 0, null), new Put(1, 2, 1, null), new Put(3, 1, 2, null), new Put(4, 1, 3, "4/10"))!;
            check(at + ": the same set with more handed in", a2.Counts is [{ Have: 4, Need: 10 }] && a2.Look().Same(a.Look()), Say(a2));
            var other = Look(0, false, new Put(0, 1, 5, null), new Put(1, 2, 1, null), new Put(3, 1, 4, "0/1"), new Put(4, 1, 3, "0/10"))!;
            check(at + ": another set in the same places", !other.Look().Same(a.Look(), 1), Say(other));
            check(at + ": another tab", !Look(1, false, new Put(0, 1, 0, null), new Put(1, 2, 1, null), new Put(3, 1, 2, "0/1"), new Put(4, 1, 3, "0/10"))!.Look().Same(a.Look(), 1), "");
            check(at + ": the mouse finds the cell", CollectionTable.CellAt(a.Grid, new Point(100 + (int)((614 + 76 * 3.5) * ui), 50 + (int)(300 * ui))) == 3 && CollectionTable.CellAt(a.Grid, new Point(5, 5)) == null, "");
        }
    }

    /// <summary>The item box at the table has no price line: the name alone, from a real item box.</summary>
    private static void Naming(Action<string, bool, string> check)
    {
        if (EditorTests.TestData() is not { } data) return;
        string dir = Path.Combine(Path.GetTempPath(), "rro-name-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            using var shot = new Bitmap(Path.Combine(data, "key_pharmacy_sb.png"));
            var game = new Rectangle(0, 0, shot.Width, shot.Height); double ui = shot.Height / 1080.0;
            Bitmap Grab(Rectangle r) => shot.Clone(r, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Rectangle? box = null; var mouse = Point.Empty;
            for (int x = 300; x < 1500 && box == null; x += 40) for (int y = 150; y < 700 && box == null; y += 25) box = TipFinder.Find(Grab, game, mouse = new Point(x, y), ui);
            var s = new Store(dir); var ocr = new Ocr(); var e = new Engine(s, ocr);
            check("table: item box found on the test picture", box != null, "none");
            if (box is not { } b) return;
            check("table: a name that is no collection item is left alone", e.ReadNameOnly(ocr, shot, Point.Empty, b, ui).GetAwaiter().GetResult() == null, "");
            s.Sets.Add(new CollectionSet { Name = "Test", Tier = "Special", Items = { new SetItem { Name = "Room Key" } } });
            var tip = e.ReadNameOnly(ocr, shot, Point.Empty, b, ui).GetAwaiter().GetResult();
            check("table: name and colour read from the header alone", tip is { Title: "Room Key", Rarity: Rarity.Epic }, tip?.ToString() ?? "null");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>A made-up item picture: a few coloured shapes on a clear ground, other ones for every seed.</summary>
    private static Bitmap Art(int seed, int w, int h)
    {
        var rnd = new Random(seed); var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b); g.SmoothingMode = SmoothingMode.AntiAlias;
        Color C() => Color.FromArgb(rnd.Next(30, 230), rnd.Next(30, 230), rnd.Next(30, 230));
        using (var body = new SolidBrush(C())) g.FillEllipse(body, 2, 2, w - 4, h - 4);
        for (int i = 0; i < 7; i++) using (var br = new SolidBrush(C())) g.FillRectangle(br, w * (0.15f + 0.5f * rnd.NextSingle()), h * (0.15f + 0.5f * rnd.NextSingle()), w * 0.22f, h * 0.2f);
        return b;
    }

    /// <summary>Sets told apart by the items' pictures, without pointing: big items, ticks and counts in the way, and three screen sizes.</summary>
    private static void Pictures(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-art-" + Guid.NewGuid().ToString("N")[..6]);
        var pics = new Dictionary<string, Bitmap>();
        try
        {
            var s = new Store(dir); s.Sets.Clear();
            var sizes = new[] { (124, 124), (207, 124), (90, 113), (124, 211), (60, 120), (157, 128) };
            for (int k = 0; k < 6; k++)
            {
                var set = new CollectionSet { Name = "Set " + k, Tier = "Special" };
                for (int i = 0; i < 3; i++)
                {
                    string name = $"Thing {k}{i}"; var (w, h) = sizes[(k + i) % sizes.Length];
                    pics[name] = Art(k * 10 + i + 1, w, h); set.Items.Add(new SetItem { Name = name, Qty = i == 2 ? 10 : 1 });
                }
                s.Sets.Add(set);
            }
            var arts = pics.ToDictionary(p => p.Key, p => new ItemArt(p.Value));
            foreach (double ui in new[] { 1.0, 1.333, 0.8 })
            {
                double cell = 76 * ui; var grid = new Rectangle(40, 30, (int)Math.Round(cell * 6), (int)Math.Round(cell * 3));
                (TableView View, PixelGrid Shot) Lay(CollectionSet set, int handedIn, bool box = false)
                {
                    using var bmp = new Bitmap(grid.Width + 80, grid.Height + 60, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var ticks = new List<int[]>(); var counts = new List<TableCount>(); int at = 0;
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(52, 50, 47)); g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        for (int i = 0; i < set.Items.Count; i++)
                        {
                            var pic = pics[set.Items[i].Name]; int w = pic.Width > 135 ? 2 : 1, h = pic.Height > 135 ? 2 : 1;
                            float x = (float)(grid.Left + at * cell), y = grid.Top, pw = (float)(pic.Width / 152.0 * cell), ph = (float)(pic.Height / 152.0 * cell);
                            using (var bg = new LinearGradientBrush(new RectangleF(x, y - 1, (float)(w * cell), (float)(h * cell) + 2), Color.FromArgb(34, 34, 38), Color.FromArgb(80, 40, 90), 90f)) g.FillRectangle(bg, x + 1, y + 1, (float)(w * cell) - 2, (float)(h * cell) - 2);
                            g.DrawImage(pic, x + (float)(w * cell - pw) / 2, y + (float)(h * cell - ph) / 2, pw, ph);
                            var on = Enumerable.Range(0, h).SelectMany(r => Enumerable.Range(0, w).Select(q => at + r * 6 + q)).ToArray();
                            if (i < handedIn)
                            {
                                using (var dark = new SolidBrush(Color.FromArgb(120, 30, 30, 30))) g.FillRectangle(dark, x, y, (float)(w * cell), (float)(h * cell));
                                using var tick = new Pen(Color.FromArgb(196, 251, 51), (float)(7 * ui)); float mx = x + (float)(w * cell / 2), my = y + (float)(h * cell / 2), u = (float)ui;
                                g.DrawLines(tick, new[] { new PointF(mx - 12 * u, my - 2 * u), new(mx - 2 * u, my + 8 * u), new(mx + 12 * u, my - 8 * u) });
                                ticks.Add(on);
                            }
                            else counts.Add(new TableCount(on[^1], 0, set.Items[i].Need()));
                            at += w;
                        }
                    }
                    if (box) using (var g = Graphics.FromImage(bmp)) g.FillRectangle(Brushes.DimGray, (float)(grid.Left + 2.3 * cell), grid.Top, (float)(4 * cell), (float)(2.5 * cell));   // an item box over the third item
                    var px = new byte[18 * 36 * 3]; for (int i = 0; i < px.Length; i++) px[i] = (byte)(set.Items[0].Name[6] * 31 + handedIn * 40 + i / 108 * 3);
                    return (new TableView(2, grid, ticks, counts, false, px), new PixelGrid(bmp, Point.Empty));
                }
                var bad = new List<string>(); double low = 1, near = 0;
                foreach (var set in s.Sets)
                    foreach (int done in new[] { 0, 2 })
                    {
                        var r = ItemMatch.Rank(Lay(set, done).Shot, grid, s.Sets, n => arts.GetValueOrDefault(n));
                        if (r[0].Set != set || r[0].Cells.Any(c => c.Length == 0)) bad.Add($"{set.Name}/{done}: {r[0].Set.Name} {r[0].Fit:0.00} [{string.Join(" ", r[0].Cells.Select(c => string.Join("+", c)))}]");
                        low = Math.Min(low, r[0].Fit); near = Math.Max(near, r[1].Fit);
                    }
                check($"table pictures at {1080 * ui:0}p: every set told by its items", bad.Count == 0 && low > ItemMatch.Enough + 0.1 && low - near > ItemMatch.Ahead, $"lowest {low:0.00}, next {near:0.00} {string.Join("; ", bad)}");
                if (ui != 1.0) continue;

                var w1 = new CollectionWatch(s, n => arts.GetValueOrDefault(n)); var t = DateTime.Now;
                string? Show((TableView View, PixelGrid Shot) v, int looks = 1) { string? say = null; for (int i = 0; i < looks; i++) { t = t.AddSeconds(0.07); say = w1.Glance(v.View, v.Shot, c => v.View.Counts.FirstOrDefault(n => n.Cell == c), t) ?? say; } return say; }
                string Have(CollectionSet x) => string.Join(" ", x.Items.Select(i => $"{i.Have}/{i.Need()}"));
                string? told = Show(Lay(s.Sets[3], 2));
                check("table pictures: on the list at the first look, handed in ones ticked", told?.StartsWith("Special collection: Thing 30") == true && s.Sets[3].Active && Have(s.Sets[3]) == "1/1 1/1 0/10", $"{told} {Have(s.Sets[3])}");
                Show(Lay(s.Sets[4], 0));
                check("table pictures: the next set takes its place", !s.Sets[3].Active && s.Sets[4].Active && Have(s.Sets[4]) == "0/1 0/1 0/10", Have(s.Sets[4]));
                check("table pictures: a set that is not there is not guessed", ItemMatch.Find(Lay(s.Sets[5], 0).Shot, grid, s.Sets.Where(x => x != s.Sets[5]), n => arts.GetValueOrDefault(n)) == null, "");
                check("table pictures: none, then pointing it is", ItemMatch.Find(Lay(s.Sets[5], 0).Shot, grid, s.Sets, _ => null) == null, "");
                foreach (var i in s.Sets[4].Items) i.Count(i.Need());
                var fresh = Lay(s.Sets[4], 0);
                Show(fresh, 2); bool kept = s.Sets[4].Complete(); Show(fresh, 3);
                check("table pictures: packed and the same set again starts at zero, once all is still", kept && s.Sets[4].Have() == 0, Have(s.Sets[4]));
                var part = Lay(s.Sets[2], 1, box: true); var f = ItemMatch.Find(part.Shot, grid, s.Sets, n => arts.GetValueOrDefault(n));
                check("table pictures: known with an item box over the rest", f?.Set == s.Sets[2], $"{f?.Set.Name} {f?.Fit:0.00}");
                Show(part);
                check("table pictures: what still shows is ticked off", s.Sets[2].Active && s.Sets[2].Items[0].Done() && !s.Sets[2].Items[1].Done(), Have(s.Sets[2]));
                w1.Gone(t.AddSeconds(0.1)); bool still = w1.Open(t.AddSeconds(0.1)); w1.Gone(t.AddSeconds(0.4));
                check("table pictures: closed is seen right away", still && !w1.Open(t.AddSeconds(0.4)), "");
            }
        }
        finally { foreach (var b in pics.Values) b.Dispose(); try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>The whole fast way on a drawn screen: the table opens, the set is known at the first look, items go in, it closes.</summary>
    private static void Fast(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-fast-" + Guid.NewGuid().ToString("N")[..6]), prev = Icons.Dir;
        var pics = Enumerable.Range(0, 6).Select(i => Art(40 + i, i == 1 ? 207 : 124, 120)).ToArray();
        Bitmap? screen = null;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "pictures"));
            for (int i = 0; i < 6; i++) pics[i].Save(Path.Combine(dir, "pictures", $"Gadget {i}.png"));
            var s = new Store(dir); s.Sets.Clear();
            for (int k = 0; k < 2; k++) s.Sets.Add(new CollectionSet { Name = "Set " + k, Tier = "Special", Items = Enumerable.Range(k * 3, 3).Select(i => new SetItem { Name = $"Gadget {i}", Qty = i % 3 == 2 ? 10 : 1 }).ToList() });
            foreach (double ui in new[] { 1.0, 1.333 })
            {
                foreach (var x in s.Sets) { x.Active = false; foreach (var i in x.Items) i.Count(0); }
                var e = new Engine(s, new Ocr()) { GrabScreen = r => screen!.Clone(r, screen.PixelFormat) };
                var now = DateTime.Now; string? told = null; e.Toast += t => told = t;
                void Show(params Put[] items) { screen?.Dispose(); screen = Draw(ui, items.Length == 0 ? -1 : 2, false, items, pics); }
                void Look(int times) { for (int i = 0; i < times; i++) { if (i > 0) System.Threading.Thread.Sleep(40); e.PeekTable(new Rectangle(Point.Empty, screen!.Size), ui, now = now.AddMilliseconds(100)); } }
                string Have() => string.Join(" ", s.Sets.Where(x => x.Active).SelectMany(x => x.Items).Select(i => $"{i.Name[^1]}:{i.Have}"));
                Show(); Look(2); bool quiet = told == null;
                Show(new Put(0, 1, 0, "0/1"), new Put(1, 2, 1, "0/1"), new Put(3, 1, 2, "0/10")); Look(1);
                check($"fast table at {1080 * ui:0}p: known at the first look", quiet && told?.StartsWith("Special collection: Gadget 0") == true && Have() == "0:0 1:0 2:0", $"{told} {Have()}");
                Show(new Put(0, 1, 0, null), new Put(1, 2, 1, "0/1"), new Put(3, 1, 2, "4/10")); Look(12);
                check($"fast table at {1080 * ui:0}p: a tick and a count taken over", Have() == "0:1 1:0 2:4", Have());
                Show(new Put(0, 1, 3, "0/1"), new Put(1, 1, 4, "0/1"), new Put(2, 1, 5, "0/10")); Look(1);
                check($"fast table at {1080 * ui:0}p: refreshed to another set", Have() == "3:0 4:0 5:0", Have());
            }
        }
        finally { screen?.Dispose(); foreach (var b in pics) b.Dispose(); Icons.Init(prev); try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>The table's parts at the places they have in the game. The item pictures are made-up shapes.</summary>
    private static Bitmap Draw(double ui, int tab, bool pack, Put[] items, Bitmap[]? pictures = null)
    {
        var bmp = new Bitmap((int)(1920 * ui), (int)(1080 * ui), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(92, 84, 70));
        g.ScaleTransform((float)ui, (float)ui);
        var lime = Color.FromArgb(196, 251, 51);
        void Box(Color c, float x, float y, float w, float h) { using var b = new SolidBrush(c); g.FillRectangle(b, x, y, w, h); }
        void Text(string t, string font, float px, FontStyle st, Color c, float x, float y) { using var f = new Font(font, px, st, GraphicsUnit.Pixel); using var b = new SolidBrush(c); g.DrawString(t, f, b, x, y, StringFormat.GenericTypographic); }
        Box(Color.FromArgb(60, 57, 52), 600, 138, 490, 652);
        Text("COLLECTIONS", "Impact", 22, FontStyle.Italic, Color.FromArgb(240, 238, 236), 614, 150);
        for (int i = 0; i < 4; i++) Box(i == tab ? lime : Color.FromArgb(18, 18, 18), 614 + i * 115.5f, 191, 110, 45);
        for (int i = 0; i < 4; i++) Box(i == tab ? Color.Black : Color.White, 660 + i * 115.5f, 204, 20, 20);
        for (int c = 0; c < 18; c++) { Box(Color.FromArgb(78, 76, 72), 614 + c % 6 * 76, 269 + c / 6 * 76, 76, 76); Box(Color.FromArgb(50, 48, 45), 615 + c % 6 * 76, 270 + c / 6 * 76, 74, 74); }
        foreach (var it in items)
        {
            float x = 615 + it.Cell % 6 * 76, y = 270 + it.Cell / 6 * 76, w = it.Wide * 76 - 2;
            using (var bg = new LinearGradientBrush(new RectangleF(x, y - 1, w, 76), Color.FromArgb(34, 38, 32), tab == 2 ? Color.FromArgb(80, 40, 90) : Color.FromArgb(30, 84, 40), 90f)) g.FillRectangle(bg, x, y, w, 74);
            var art = new[] { Color.Silver, Color.SlateGray, Color.IndianRed, Color.SaddleBrown, Color.SteelBlue, Color.Goldenrod }[it.Art];
            if (it.Count == null) art = Color.FromArgb(art.R / 2, art.G / 2, art.B / 2);
            if (pictures != null)
            {
                var pic = pictures[it.Art]; float pw = pic.Width / 2f, ph = pic.Height / 2f;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(pic, x + (w - pw) / 2, y + 37 - ph / 2, pw, ph);
            }
            else using (var b = new SolidBrush(art)) if (it.Art % 2 == 0) g.FillEllipse(b, x + w / 2 - 24, y + 10, 48, 50); else g.FillRectangle(b, x + w / 2 - 27, y + 18, 54, 34);
            if (it.Count == null)
            {
                float mx = x + w / 2, my = y + 37;
                g.FillPolygon(new SolidBrush(lime), new[] { new PointF(mx - 13, my - 6), new(mx - 3, my + 2), new(mx + 13, my - 12), new(mx + 13, my - 1), new(mx - 3, my + 14), new(mx - 13, my + 5) });
            }
            else
            {
                using var f = new Font("Arial Narrow", 17, FontStyle.Bold, GraphicsUnit.Pixel);
                float tw = g.MeasureString(it.Count, f, 200, StringFormat.GenericTypographic).Width;
                Text(it.Count, "Arial Narrow", 17, FontStyle.Bold, Color.FromArgb(237, 245, 229), x + w - 5 - tw, y + 53);
            }
        }
        Text("Refresh Collection", "Arial", 14, FontStyle.Bold, Color.White, 627, 516);
        Text("When you pack a collection, you receive cargo that can", "Arial", 13, FontStyle.Bold, Color.Gray, 666, 617);
        Text("be sold to the Smuggler.", "Arial", 13, FontStyle.Bold, Color.Gray, 760, 636);
        Box(pack ? lime : Color.Black, 614, 681, 462, 42);
        Text("PACK", "Impact", 20, FontStyle.Regular, pack ? Color.Black : Color.Gray, 825, 690);
        return bmp;
    }

    // ------------------------------------------------------------ following the player's sets

    private static readonly Rectangle Grid = new(614, 269, 456, 228);
    private static Point Mid(int cell) => new(614 + 76 * (cell % 6) + 38, 269 + 76 * (cell / 6) + 38);

    /// <summary>A view with one plain colour per cell: <paramref name="art"/> says what lies where.</summary>
    private static TableView View(int tab, string art, int[] ticked, params (int Cell, int Have, int Need)[] counts)
    {
        var px = new byte[18 * 36 * 3];
        for (int c = 0; c < 18; c++) for (int i = 0; i < 108; i++) px[c * 108 + i] = (byte)(c < art.Length ? art[c] * 7 % 256 : 40);
        return new TableView(tab, Grid, ticked.Select(t => new[] { t }).ToList(), counts.Select(c => new TableCount(c.Cell, c.Have, c.Need)).ToList(), false, px);
    }

    private static void Following(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-table-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var s = new Store(dir); var w = new CollectionWatch(s); var t = DateTime.Now;
            string? Show(TableView v, bool clear = true) { string? say = null; for (int i = 0; i < 2; i++) { t = t.AddSeconds(0.4); say = w.Seen(v, clear, t) ?? say; } return say; }
            string? Point(string name, int cell) { t = t.AddSeconds(0.1); return w.Pointed(name, Mid(cell), t); }
            void Leave() => t = t.AddMinutes(5);
            CollectionSet Set(string part) => s.Sets.First(x => x.Name.Contains(part));
            string On(string tier) => string.Join("|", s.Sets.Where(x => x.Active && x.Tier == tier).Select(x => x.Name));
            string Have(CollectionSet x) => string.Join(" ", x.Items.Select(i => $"{i.Have}/{i.Need()}"));
            var ztx = Set("ZTX Console"); var knife = Set("Cyber Collectible");

            check("follow: not at the table, nothing happens", w.Pointed("ZTX Console", Mid(0), t) == null && !ztx.Active && !w.Open(t), "");
            knife.Active = true; knife.Items[0].Count(1);
            var one = View(2, "abc", new[] { 2 }, (0, 0, 1), (1, 0, 1));
            check("follow: one look is not enough", w.Seen(one, true, t) == null, "");
            var ask = Show(one);
            check("follow: a new set asks to point at an item, once", ask?.Contains("point at one item") == true && Show(one) == null && knife.Active, ask ?? "nothing");
            var got = Point("Ztx Console", 0);
            check("follow: one item names the set, and it replaces the old one", On("Special") == ztx.Name && got?.Contains("MAFFI Ring") == true && !knife.Active && knife.Have() == 0, $"{On("Special")} {got}");
            check("follow: an item in the bag beside it is not taken", w.Pointed("Cyber Collectible Knife", new Point(1200, 300), t) == null && !knife.Active, "");
            Show(one, false); Point("DS MAX Headphones", 1);
            check("follow: the only item left must be the ticked one", Have(ztx) == "0/1 0/1 1/1", Have(ztx));

            s.Save(); s = new Store(dir); w = new CollectionWatch(s); ztx = Set("ZTX Console"); knife = Set("Cyber Collectible");
            check("follow: looks and places are kept after a restart", ztx.Look?.Pixels.Length == 1944 && ztx.Items[0].Cell == 0, "");
            ztx.Active = false; ztx.Items[2].Count(0);
            Leave(); var back = Show(View(2, "abc", new[] { 0, 2 }, (1, 0, 1)));
            check("follow: next time it is known without pointing", On("Special") == ztx.Name && back?.StartsWith("Special collection: ZTX") == true && Have(ztx) == "1/1 0/1 1/1", $"{On("Special")} {Have(ztx)} {back}");
            ztx.Items[1].Count(1); Leave(); Show(View(2, "abc", new[] { 0, 2 }, (1, 0, 1)));
            check("follow: what you counted yourself stays", ztx.Items[1].Have == 1, Have(ztx));
            Leave(); Show(View(2, "abc", new[] { 0, 1, 2 }));
            check("follow: all ticked is complete", ztx.Complete(), Have(ztx));
            var next = Show(View(2, "xyz", Array.Empty<int>(), (0, 0, 1), (1, 0, 1), (2, 0, 1)));
            check("follow: packed, so the old set goes and it asks for the new one", !ztx.Active && ztx.Have() == 0 && next?.Contains("point at one item") == true, next ?? "nothing");
            var two = Point("Deity Statue", 0);
            check("follow: an item two sets share is not enough", On("Special") == "" && two?.Contains("another one") == true, On("Special"));
            Point("Glucometer", 2);
            check("follow: the next item settles it", On("Special").Contains("Vial With Liquid"), On("Special"));

            // Pointing before the table had a clear view (the item box covers it).
            Leave(); var cards = Set("CollectiToy #3"); var v3 = View(2, "pqr", new[] { 0 }, (1, 0, 1), (2, 0, 1));
            Show(v3, false); Point("CollectiToy #3 Figure", 0); Show(v3);
            check("follow: pointed at first, seen clearly after", On("Special") == cards.Name && cards.Look != null && Have(cards) == "1/1 0/1 0/1", $"{On("Special")} {Have(cards)}");
            var fresh = View(2, "klm", Array.Empty<int>(), (0, 0, 1), (1, 0, 1), (2, 0, 1));
            check("follow: refreshed to another set, not taken for the last one", Show(fresh)?.Contains("point at") == true && cards.Look?.Same(fresh.Look(), 1) == false, "");

            // Items that need more than one are read from their count, no pointing needed.
            Leave(); var air = Set("AIR-P Laptop");
            Show(View(0, "edcb", Array.Empty<int>(), (0, 4, 10), (1, 0, 1), (2, 0, 1), (3, 0, 1))); Point("AIR-P Laptop", 1);
            check("follow: x/10 is counted", Have(air) == "0/1 0/1 0/1 4/10" && On("Special") != "" && On("Basic") == air.Name, Have(air));
            var hint = Show(View(0, "edcb", new[] { 0, 2 }, (1, 0, 1), (3, 0, 1)));
            check("follow: a done x/10 is known, the other tick is asked for", Have(air) == "0/1 0/1 0/1 10/10" && hint?.Contains("ticked items") == true, $"{Have(air)} {hint}");
            Point("G-FLOW Smartphone", 2);
            check("follow: and crossed off once pointed at", Have(air) == "0/1 1/1 0/1 10/10", Have(air));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
