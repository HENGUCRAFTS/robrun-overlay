using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

/// <summary>The hover card on a real purple key (Pharmacy, Sunny Beach), when it looks, and the price vote.</summary>
internal static class HoverTests
{
    public static void Run(Store s, Action<string, bool, string> check)
    {
        // Looks again while nothing is found, once more after a find, and starts over on a click or mouse move.
        var t = new DateTime(2026, 12, 29, 16, 0, 0); var plan = new HoverSchedule();
        plan.Restart(t);
        check("hover: waits for the mouse to settle", !plan.Due(t.AddMilliseconds(200)) && plan.Due(t.AddMilliseconds(260)), "");
        plan.Looked(t.AddMilliseconds(260), false);
        check("hover: looks again soon after finding nothing", plan.Due(t.AddMilliseconds(620)), "");
        var at = t;
        for (int i = 0; i < 20; i++) { at = at.AddMilliseconds(2500); plan.Looked(at, false); }
        check("hover: keeps looking under a still mouse", !plan.Due(at.AddMilliseconds(2000)) && plan.Due(at.AddMilliseconds(2600)), "");
        plan.Looked(at, true);
        check("hover: one more look after a find", plan.Due(at.AddMilliseconds(400)), "");
        plan.Looked(at, true);
        check("hover: then rests", !plan.Due(at.AddHours(1)), "");
        plan.Restart(at);
        check("hover: a click starts over", plan.Due(at.AddMilliseconds(260)), "");

        void Vote(string name, long want, long first, params string[] r) { var g = ScreenReader.VotePrice(r, first).Price; check("price vote: " + name, g == want, g.ToString()); }
        Vote("$2 read as one digit", 2570, 570, "RICE-S2.510", "PRICE -S2.570", "- SZ.510", "PRICE-S2.570", "PRICE - 9.570", "PRICE - 9.570", "PRICE -", "PRICE-S2.510", "PRICE - 0.570");
        Vote("7 and 1 close", 2570, 570, "PRICE-S2.570", "PRICE - S2.510", "- 9.510", "PRICE - 0.570", "PRICE-S2.510", "PRICE - 9.570", "PRICE - 9.570");
        Vote("a real 1 stays", 1100, 1100, "PRICE - $1.100", "PRICE - $1.100", "PRICE - S1.100", "PRICE - $1.700");
        Vote("short price", 500, 0, "PRICE-SOO", "PRICE - $500", "PRICE -", "PRICE - $500");
        Vote("no $ seen", 0, 570, "PRICE - 9.570", "PRICE -");

        if (EditorTests.TestData() is not { } td || !File.Exists(Path.Combine(td, "key_pharmacy_sb.png"))) return;   // the screenshots are not part of the public source
        using var shot = Load(td, "key_pharmacy_sb");
        var ocr = new Ocr(); double ui = shot.Height / 1080.0;
        // Every corner of the key's tile: the area read depends on where the mouse is.
        foreach (var c in new[] { new Point(1245, 204), new Point(1245, 272), new Point(1280, 238), new Point(1315, 204), new Point(1315, 272) })
        {
            var region = Rectangle.Intersect(new Rectangle(0, 0, shot.Width, shot.Height), Rectangle.FromLTRB(c.X - (int)(560 * ui), c.Y - (int)(460 * ui), c.X + (int)(640 * ui), c.Y + (int)(460 * ui)));
            using var crop = shot.Clone(region, shot.PixelFormat);
            var tip = Engine.ReadTip(ocr, crop, region.Location, c, ui).GetAwaiter().GetResult();
            string id = tip?.OpensLine != null ? s.FindOrAddLock(tip.OpensLine, tip.Title, tip.Rarity).Lock.Id : "";
            check($"hover: Pharmacy key at {c.X},{c.Y}", tip is { Title: "Room Key", Rarity: Rarity.Epic, Price: 2570 } && id == "room_pharmacy_sb", $"{tip?.Title} {tip?.Rarity} {tip?.Price} {id}");
        }

        Live(s, ocr, td, shot, check);
    }

    /// <summary>The picture decoded into memory, like a screen grab. One left tied to its file is decoded again on every use.</summary>
    private static Bitmap Load(string td, string name)
    {
        using var f = new Bitmap(Path.Combine(td, name + ".png"));
        var b = new Bitmap(f.Width, f.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b); g.DrawImage(f, new Rectangle(0, 0, f.Width, f.Height));
        return b;
    }

    /// <summary>Plays the hover loop on pictures instead of the screen: open, jiggle, close, open again, other item, fade.</summary>
    private static void Live(Store s, Ocr ocr, string td, Bitmap key, Action<string, bool, string> check)
    {
        var e = new Engine(s, ocr); var game = new Rectangle(0, 0, key.Width, key.Height); double ui = key.Height / 1080.0;
        Bitmap frame = key; int shows = 0, hides = 0; HoverInfo? last = null;
        e.GrabScreen = r => frame.Clone(r, frame.PixelFormat);
        e.Hover += h => { if (h == null) hides++; else shows++; last = h; };
        var on = new Point(1280, 238); var now = DateTime.Now;
        double Tick(Point p, int ms = 15) { now = now.AddMilliseconds(ms); var w = System.Diagnostics.Stopwatch.StartNew(); e.HoverTick(game, p, ui, now).GetAwaiter().GetResult(); return w.Elapsed.TotalMilliseconds; }
        using var closed = new Bitmap(key); using (var g = Graphics.FromImage(closed)) g.FillRectangle(new SolidBrush(Color.FromArgb(44, 45, 42)), 855, 130, 385, 215);
        using var half = new Bitmap(key);
        for (int y = 130; y < 345; y++) for (int x = 855; x < 1240; x++) { var a = key.GetPixel(x, y); half.SetPixel(x, y, Color.FromArgb((a.R + 90) / 2, (a.G + 70) / 2, (a.B + 40) / 2)); }

        frame = closed; Tick(on);
        double idle = Enumerable.Range(0, 20).Select(_ => Tick(on, 1)).Order().ElementAt(10);
        frame = half; Tick(on, 1);
        check("live: nothing while the box fades in", shows == 0, "");
        frame = key; double first = Tick(on, 1);
        check("live: card on the first look", shows == 1 && last?.Item.Name == "Room Key" && last.Tip.Price == 2570, $"{first:0} ms, {last?.Item.Name} {last?.Tip.Price}");
        double watch = 0;
        foreach (var p in new[] { new Point(1250, 205), new Point(1310, 270), new Point(1290, 230), new Point(1262, 262), new Point(1318, 202), new Point(1400, 420), new Point(1050, 700) }) watch = Math.Max(watch, Tick(p));
        check("live: jiggling the mouse keeps the card", shows == 1 && hides == 0, $"shows {shows}, hides {hides}, look {watch:0.0} ms");
        frame = closed; Tick(on, 1);
        check("live: card goes when the box closes", hides == 1, $"hides {hides}");
        frame = key; double again = Tick(on, 1);
        check("live: same box again is instant", shows == 2 && last?.Tip.Price == 2570 && again < 40, $"{again:0} ms");
        using var other = Load(td, "key_downtown");
        frame = other; double sw = Tick(new Point(1438, 712), 1);
        check("live: straight to another key", shows == 3 && hides == 1 && last?.Lock?.Id == "safe_cafe_dt", $"{sw:0} ms, {last?.Lock?.Id}, hides {hides}");
        Console.WriteLine($"timing: first look {first:0} ms, same again {again:0} ms, other key {sw:0} ms, watching {watch:0.0} ms, idle {idle:0.0} ms");
        check("live: idle look is cheap", idle < 12, $"{idle:0.0} ms");

        // The farm panel opens in your own farm only: not by other plants, not in the rest of the base.
        bool Farm(Bitmap b) { frame = b; return e.SeesOwnFarm(new Rectangle(0, 0, b.Width, b.Height)).GetAwaiter().GetResult(); }
        foreach (var (f, mine) in new[] { ("farm", true), ("growtable", true), ("modify", true), ("stairs", false), ("desk", false), ("key_pharmacy_sb", false), ("key_downtown", false), ("shot3", false) })
        {
            using var b = Load(td, f);
            check($"farm panel: {(mine ? "opens" : "stays closed")} on {f}", Farm(b) == mine, "");
        }
        foreach (int h in new[] { 1080, 1440 })
        {
            using var b = Load(td, "farm"); using var big = new Bitmap(b, new Size(h * 16 / 9, h));
            check($"farm panel: opens at {h}p", Farm(big), "");
        }
        using (var loot = Load(td, "farm"))
        {
            using (var g = Graphics.FromImage(loot)) g.FillRectangle(Brushes.Black, 900, 1015, 220, 60);
            check("farm panel: purple room outside your base stays closed", !Farm(loot), "");
        }

        using (var dusk = Load(td, "stairs"))
        {
            // Your own base, SHIPMENTS on screen, under a purple evening sky.
            using (var g = Graphics.FromImage(dusk)) g.FillRectangle(new SolidBrush(Color.FromArgb(150, 80, 170)), 0, 0, dusk.Width, dusk.Height * 55 / 100);
            check("farm panel: purple sky over your base stays closed", !Farm(dusk), "");
        }
        using (var shop = Load(td, "shot3"))
        {
            var all = new Rectangle(0, 0, shop.Width, shop.Height); frame = shop;
            OcrLine Line(string t, int x, int y, int w) => new(t, new Rectangle(x, y, w, 24), 24);
            void Read(params OcrLine[] l) { for (int i = 0; i < 2; i++) e.ReadFarmScreens(shop, all, l.ToList(), ScreenReader.ReadScreen(l.ToList()), shop.Height / 1080.0, DateTime.Now); }
            Read(Line("Grow Table", 700, 400, 120), Line("$25.000", 700, 440, 90));
            check("farm panel: a grow table for sale stays closed", !e.FarmOpenForTest, "");
            Read(Line("Grow Table Fan", 700, 400, 150), Line("Process speed boost +20%", 700, 440, 240));
            check("farm panel: an item box about a fan stays closed", !e.FarmOpenForTest, "");
        }

        // Reads that overlap: a whole-window read runs beside the item box read in the game.
        string clash = "";
        try
        {
            var many = Enumerable.Range(0, 24).Select(i => Task.Run(async () =>
            {
                using var mine = Load(td, i % 2 == 0 ? "key_pharmacy_sb" : "key_downtown");
                if (i % 3 == 0) { await ocr.ReadAsync(mine, Point.Empty, 1.0); return true; }
                var t = await Engine.ReadTip(ocr, mine, Point.Empty, i % 2 == 0 ? new Point(1280, 238) : new Point(1285, 744), ui);
                return t != null && t.Title.Contains("KEY", StringComparison.OrdinalIgnoreCase);
            })).ToArray();
            if (Task.WhenAll(many).GetAwaiter().GetResult().Any(ok => !ok)) clash = "a read came back wrong";
        }
        catch (Exception ex) { clash = ex.Message; }
        check("live: reads side by side do not clash", clash == "", clash);

        // Sizes other than the sample's, and no false alarms on screens without a box.
        foreach (int h in new[] { 1080, 1440, 2160 })
        {
            using var big = new Bitmap(h * 16 / 9, h); using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(key, 0, 0, big.Width, big.Height); }
            double k = h / 1125.0; var c = new Point((int)(1280 * k), (int)(238 * k));
            var b = TipFinder.Find(r => big.Clone(r, big.PixelFormat), new Rectangle(0, 0, big.Width, big.Height), c, h / 1080.0);
            check($"finder: box found at {h}p", b is { } r1 && Math.Abs(r1.X - 868 * k) < 4 * k + 1 && Math.Abs(r1.Y - 146 * k) < 4 * k + 1, $"{b}");
        }
        foreach (var f in new[] { "shot1", "shot3", "desk", "modify", "growtable", "stairs", "farm" })
        {
            using var b = Load(td, f); int hits = 0;
            for (int y = 40; y < b.Height; y += 45) for (int x = 40; x < b.Width; x += 60)
                if (TipFinder.Find(r => b.Clone(r, b.PixelFormat), new Rectangle(0, 0, b.Width, b.Height), new Point(x, y), b.Height / 1080.0) != null) hits++;
            check($"finder: no box seen on {f}", hits == 0, $"{hits} hits");
        }
    }
}
