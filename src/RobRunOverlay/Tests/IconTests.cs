using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

/// <summary>The pictures that ship with the app, and the ones taken from the slot under the mouse.</summary>
internal static class IconTests
{
    public static void Run(Store s, Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-icons-" + Guid.NewGuid().ToString("N")[..6]), prev = Icons.Dir, pictures = Icons.ShippedPictures;
        ShippedPictures(s, check);
        try
        {
            Icons.ShippedPictures = "";   // from here on: how it goes without them
            Icons.Init(dir); Icons.SaveInline = true;
            Shipped(s, check);
            NamedPictures(check);
            Names(s, check);
            if (EditorTests.TestData() is { } td)   // the screenshots are not part of the public source
            {
                Farm(td, check);
                Slots(td, check);
                Items(s, td, check);
            }
        }
        catch (Exception ex) { check("icons: no exception", false, ex.ToString()); }
        finally
        {
            Icons.SaveInline = false; Mask.Rects = Array.Empty<Rectangle>();
            Icons.ShippedPictures = pictures; Icons.Init(prev);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>A new player has the right picture for every collection item and farm thing, and every set can be told by them.</summary>
    private static void ShippedPictures(Store s, Action<string, bool, string> check)
    {
        string prev = Icons.Dir;
        try
        {
            Icons.Init(Path.Combine(Path.GetTempPath(), "rro-none", "icons"));   // nothing of the player's own
            var names = s.Sets.Where(x => CollectionSet.Tiers.Contains(x.Tier)).SelectMany(x => x.Items).Select(i => i.Name).Distinct().ToList();
            var none = names.Where(n => Icons.Art(n) == null || Icons.Item(n) is not System.Windows.Media.Imaging.BitmapSource { IsFrozen: true }).ToList();
            check("pictures in the download: every collection item", names.Count >= 108 && none.Count == 0, $"{names.Count} items, missing {string.Join(", ", none)}");
            var farm = new[] { "plant-Uncommon", "plant-Epic", "plant-Legendary", Icons.Ripe, "boost-0", "boost-1", "boost-2" };
            check("pictures in the download: the farm", farm.All(k => Icons.Get(k) is System.Windows.Media.Imaging.BitmapSource b && b.PixelHeight > 120), "");
            long size = Directory.GetFiles(Icons.ShippedPictures, "*.png").Sum(f => new FileInfo(f).Length);
            check("pictures in the download: small", size < 3_000_000, $"{size / 1e6:0.0} MB");
        }
        finally { Icons.Init(prev); }
    }

    /// <summary>A folder with pictures named as in the game goes before everything else.</summary>
    private static void NamedPictures(Action<string, bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "rro-named-" + Guid.NewGuid().ToString("N")[..6]), prev = Icons.Dir;
        try
        {
            Icons.Init(Path.Combine(root, "icons")); Directory.CreateDirectory(Path.Combine(root, "pictures", "Farm"));
            foreach (var (name, w) in new[] { ("Eclipse Bottle", 31), ("CollectiToy #3 Figure", 32), ("Farm\\Growing Bush", 33), ("Farm\\Mature Bush", 34), ("Farm\\UV Lamp", 35), ("Farm\\Water Pump", 36), ("Farm\\Fan", 37) })
                using (var b = new Bitmap(w, 40, PixelFormat.Format32bppArgb)) b.Save(Path.Combine(root, "pictures", name + ".png"), ImageFormat.Png);
            int W(string key) => (Icons.Get(key) as System.Windows.Media.Imaging.BitmapSource)?.PixelWidth ?? 0;
            string got = string.Join(" ", new[] { Icons.ItemKey("Eclipse Bottle"), Icons.ItemKey("CollectiToy #3 Figure"), "plant-Uncommon", "plant-Epic", "plant-Legendary", Icons.Ripe, "boost-0", "boost-1", "boost-2" }.Select(W));
            check("named pictures: found by the name in the game", got == "31 32 33 33 33 34 35 36 37", got);
            check("named pictures: used to know items on screen", Icons.Art("Eclipse Bottle") != null && Icons.Art("Fine Wine Bottle") == null, "");
        }
        finally { Icons.Init(prev); try { Directory.Delete(root, true); } catch { } }
    }

    private static void Shipped(Store s, Action<string, bool, string> check)
    {
        string folder = Path.GetDirectoryName(Icons.SeedOf("x"))!;
        var items = Directory.Exists(folder) ? Directory.GetFiles(folder, "item-*.png").Select(f => Path.GetFileNameWithoutExtension(f)).ToList() : new();
        foreach (var key in Icons.Keys.Concat(items))
        {
            string path = Icons.SeedOf(key), got = "missing"; bool ok = false;
            if (File.Exists(path)) { using var b = new Bitmap(path); ok = Clean(b, 60, out got); }
            check($"shipped picture: {key}", ok && Icons.Get(key) is System.Windows.Media.Imaging.BitmapSource { IsFrozen: true }, got);
        }
        check("shipped pictures: gold plant is the purple one", File.ReadAllBytes(Icons.SeedOf("plant-Legendary")).SequenceEqual(File.ReadAllBytes(Icons.SeedOf("plant-Epic"))), "");
        var known = s.Sets.SelectMany(x => x.Items).Select(i => Icons.ItemKey(i.Name)).ToHashSet();
        check("shipped pictures: every item is in a collection", items.Count >= 3 && items.All(known.Contains), string.Join(" ", items.Where(i => !known.Contains(i))));
        check("shipped pictures: found by item name", Icons.Item("DIGITAL SOUL Comic Book") != null && Icons.Item("Ballistic Chronograph") != null && Icons.Item("Refined Gunpowder Kit") != null, "");
        check("pictures: none for an item not seen yet", Icons.Item("Spark Plugs") == null, "");

        // The player's own picture wins for items and the lamp, not for the plants, pump and fan.
        Directory.CreateDirectory(Icons.Dir);
        string item = Icons.ItemKey("Ballistic Chronograph");
        foreach (var key in new[] { "plant-Epic", "boost-2", "boost-0", item })
        {
            using (var b = new Bitmap(33, 33, PixelFormat.Format32bppArgb)) b.Save(Icons.PathOf(key), ImageFormat.Png);
            Icons.Invalidate(key);
            bool own = (Icons.Get(key) as System.Windows.Media.Imaging.BitmapSource)?.PixelWidth == 33, want = key is "boost-0" || key == item;
            check($"pictures: {(want ? "own" : "shipped")} {key} is used", own == want, "");
            File.Delete(Icons.PathOf(key)); Icons.Invalidate(key);
        }
        Icons.Init(Icons.Dir);
    }

    private static void Names(Store s, Action<string, bool, string> check)
    {
        foreach (var (name, key) in new[] { ("DIGITAL SOUL Comic Book", "item-digital-soul-comic-book"), ("Joker's Choice Deck", "item-joker-s-choice-deck"), ("CollectiToy #3 Figure", "item-collectitoy-3-figure"), ("AIR-P Laptop", "item-air-p-laptop") })
            check($"item key: {name}", Icons.ItemKey(name) == key, Icons.ItemKey(name));
        foreach (var (title, want) in new[] { ("DIGITAL SOUL COMIC BOOK", "DIGITAL SOUL Comic Book"), ("Digital Sou1 Comic Book", null), ("Ballistic Chronogroph", "Ballistic Chronograph"), ("CollectiToy #1 Figure", null), ("Room Key", null), ("Monolith Magazine", null) })
            check($"item picture name: {title}", Icons.CollectionName(s, title) == want, Icons.CollectionName(s, title) ?? "none");
    }

    private static void Farm(string td, Action<string, bool, string> check)
    {
        var (plants, tiles) = EditorTests.CaptureFromTestData(td);
        check("icons: grow table read", plants.Count == 6 && plants.Count(p => p.Rarity == Rarity.Epic) == 1, string.Join(" ", plants.Select(p => p.Rarity)));
        check("icons: modify read", tiles.Count == 3 && !tiles[0].Installed && tiles[1].Installed && tiles[2].Installed, string.Join(" ", tiles.Select(t => $"{t.Installed}:{t.Rarity}")));
        check("icons: nothing saved while the lamp slot is empty", Icons.Keys.All(k => !File.Exists(Icons.PathOf(k))), "");
        // No screenshot with a lamp in it: the pump's tile stands in for one.
        using var mod = Load(td, "modify");
        Icons.OnModifyScreen(mod, Point.Empty, new[] { tiles[1] }, mod.Height / 1080.0);
        string got = "missing"; bool ok = false;
        if (File.Exists(Icons.PathOf("boost-0"))) { using var b = new Bitmap(Icons.PathOf("boost-0")); ok = Clean(b, 80, out got); }
        check("icons: a lamp in its slot is cut out", ok, got);
        using var tiny = new Bitmap(40, 40);
        Icons.Init(Icons.Dir + "2");
        Icons.OnModifyScreen(tiny, Point.Empty, new[] { tiles[1] }, 1.0);
        check("icons: a tile off the picture is skipped", !File.Exists(Icons.PathOf("boost-0")), "");
        Icons.Init(Icons.Dir[..^1]);
    }

    /// <summary>A made-up item box beside a slot, where the game would put it.</summary>
    private static Rectangle Tip(int slotEdge, int y, double s, bool left)
    {
        int w = (int)Math.Round(TipFinder.Width * s), gap = (int)Math.Round(8 * s);
        return new Rectangle(left ? slotEdge - gap - w : slotEdge + gap, y - (int)(90 * s), w, (int)(180 * s));
    }

    private static Bitmap? Take(Bitmap b, Rectangle tip, Point c, double s, Rectangle[] covered, out Rectangle? cell, out string why)
    {
        var area = ItemPicture.Area(tip, c, new Rectangle(0, 0, b.Width, b.Height), s);
        cell = null; why = "not beside the box";
        if (area.IsEmpty) return null;
        using var g = b.Clone(area, PixelFormat.Format32bppArgb);
        cell = ItemPicture.FindCell(new PixelGrid(g, area.Location), tip, c, s);
        return ItemPicture.Take(g, area.Location, tip, c, covered, out why);
    }

    private static void Slots(string td, Action<string, bool, string> check)
    {
        double k = 1125 / 1080.0, q = 390 / 352.0; var none = Array.Empty<Rectangle>();
        using var ph = Load(td, "key_pharmacy_sb"); using var dt = Load(td, "key_downtown"); using var s2 = Load(td, "shot2"); using var s1 = Load(td, "shot1");
        // Item, mouse, the slot's edge beside the item box, box on the left?, slot.
        foreach (var (what, b, s, c, edge, left, slot) in new (string, Bitmap, double, Point, int, bool, Rectangle)[]
        {
            ("comic book, 2 wide", ph, k, new(700, 320), 634, true, new(634, 279, 157, 77)),
            ("comic book, box on the right", ph, k, new(750, 300), 791, false, new(634, 279, 157, 77)),
            ("chronograph", ph, k, new(830, 560), 793, true, new(793, 517, 77, 77)),
            ("gunpowder on gold", ph, k, new(1070, 480), 1030, true, new(1030, 437, 77, 77)),
            ("laptop", ph, k, new(850, 400), 713, true, new(713, 358, 157, 77)),
            ("headphones", ph, k, new(650, 240), 634, true, new(634, 200, 157, 77)),
            ("gold ring", ph, k, new(990, 400), 951, true, new(951, 358, 77, 77)),
            ("item on grey", ph, k, new(755, 480), 713, true, new(713, 437, 77, 77)),
            ("item with a count", s2, q, new(1405, 340), 1364, true, new(1364, 297, 82, 82)),
            ("bottle, 2 high", s2, q, new(1488, 420), 1529, false, new(1447, 297, 82, 166)),
        })
        {
            using var pic = Take(b, Tip(edge, c.Y, s, left), c, s, none, out var cell, out var why);
            string got = "";
            bool ok = cell is { } r && Math.Abs(r.X - slot.X) <= 2 && Math.Abs(r.Y - slot.Y) <= 2 && Math.Abs(r.Right - slot.Right) <= 3 && Math.Abs(r.Bottom - slot.Bottom) <= 3
                && pic != null && Clean(pic, 30, out got) && pic.Width <= slot.Width && pic.Height <= slot.Height;
            check($"slot: {what}", ok, $"{cell} {why} {got}");
        }
        // The game's own box beside its key, as on screen.
        foreach (var (b, tip, c) in new[] { (ph, new Rectangle(868, 146, 366, 187), new Point(1245, 204)), (ph, new Rectangle(868, 146, 366, 187), new Point(1315, 272)), (dt, new Rectangle(1027, 630, 367, 168), new Point(1438, 712)) })
        {
            using var pic = Take(b, tip, c, k, none, out var cell, out var why);
            check($"slot: key at {c.X},{c.Y}", pic != null, $"{cell} {why}");
        }
        foreach (var (what, b, s, c, edge, left) in new (string, Bitmap, double, Point, int, bool)[]
        {
            ("an empty slot", ph, k, new(1360, 320), 1321, true),
            ("the mouse off the slot", ph, k, new(1290, 172), 1242, true),
            ("no slot there", ph, k, new(300, 600), 260, true),
            ("a slot half under the box", ph, k, new(1070, 345), 1030, true),
            ("a count over the item", ph, k, new(1070, 400), 1030, true),
            ("a progress bar", s2, q, new(1010, 925), 970, true),
            ("prices over the items", s1, 1.0, new(680, 530), 608, true),
            ("the shop", s1, 1.0, new(870, 460), 836, true),
        })
        {
            using var pic = Take(b, Tip(edge, c.Y, s, left), c, s, none, out _, out _);
            check($"slot: nothing from {what}", pic == null, pic == null ? "" : $"{pic.Width}x{pic.Height}");
        }
        using (var pic = Take(ph, new Rectangle(868, 146, 366, 187), new Point(1000, 240), k, none, out _, out _)) check("slot: nothing with the mouse on the item box", pic == null, "");
        using (var pic = Take(ph, Tip(793, 560, k, true), new Point(830, 560), k, new[] { new Rectangle(850, 500, 300, 100) }, out _, out var why)) check("slot: nothing under the overlay's own card", pic == null && why == "slot covered", why);

        foreach (int h in new[] { 1080, 1440, 2160 })
        {
            using var big = new Bitmap(h * 16 / 9, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(ph, 0, 0, big.Width, big.Height); }
            double z = h / 1125.0; var c = new Point((int)(700 * z), (int)(320 * z));
            using var pic = Take(big, Tip((int)Math.Round(634 * z), c.Y, h / 1080.0, true), c, h / 1080.0, none, out var cell, out var why);
            check($"slot: comic book at {h}p", pic != null && Math.Max(pic.Width, pic.Height) <= ItemPicture.MaxSide && Math.Abs(cell!.Value.Width - 157 * z) < 4 * z, $"{cell} {why} {pic?.Width}x{pic?.Height}");
        }
    }

    private static void Items(Store s, string td, Action<string, bool, string> check)
    {
        using var ph = Load(td, "key_pharmacy_sb"); double k = ph.Height / 1080.0;
        var c = new Point(830, 560); var box = Tip(793, c.Y, k, true); var saved = new List<string>();
        void Note(string key) => saved.Add(key);
        Icons.Captured += Note;
        void See(string title) => Icons.OnItem(s, new Tooltip(title, "", 0, Rarity.Epic, box, null, Rectangle.Empty), ph, Point.Empty, c, Array.Empty<Rectangle>());
        See("Monolith Magazine");
        check("item picture: not for an item outside the collections", saved.Count == 0 && !File.Exists(Icons.PathOf(Icons.ItemKey("Monolith Magazine"))), "");
        See("BALLISTIC CHRONOGRAPH");
        string key = Icons.ItemKey("Ballistic Chronograph");
        check("item picture: saved for a collection item", saved.SequenceEqual(new[] { key }) && File.Exists(Icons.PathOf(key)), string.Join(" ", saved));
        See("BALLISTIC CHRONOGRAPH");
        check("item picture: not taken again while fresh", saved.Count == 1, "");
        Icons.Init(Icons.Dir); File.SetLastWriteTime(Icons.PathOf(key), DateTime.Now - Icons.MaxAge - TimeSpan.FromHours(1));
        See("BALLISTIC CHRONOGRAPH");
        check("item picture: taken again when old", saved.Count == 2, "");

        // The hover loop itself: the key on the screenshot, once as an ordinary item and once as part of a set.
        saved.Clear();
        void Hover()
        {
            var e = new Engine(s, new Ocr()) { GrabScreen = r => ph.Clone(r, ph.PixelFormat) };
            e.HoverTick(new Rectangle(0, 0, ph.Width, ph.Height), new Point(1280, 238), k, DateTime.Now).GetAwaiter().GetResult();
        }
        Hover();
        check("item picture: hovering a key saves nothing", saved.Count == 0, string.Join(" ", saved));
        var set = new CollectionSet { Name = "Test set", Items = { new SetItem { Name = "Room Key" } } };
        s.Sets.Add(set);
        try { Hover(); } finally { s.Sets.Remove(set); Icons.Captured -= Note; }
        check("item picture: hovering a set item saves it", saved.SequenceEqual(new[] { "item-room-key" }), string.Join(" ", saved));
    }

    /// <summary>A real cutout: see-through corners, a solid item, tightly trimmed, not too big or small.</summary>
    private static bool Clean(Bitmap b, int least, out string got)
    {
        int solid = 0; bool l = false, t = false, r = false, m = false; int near = Math.Max(b.Width, b.Height) / 12 + 2;
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                if (b.GetPixel(x, y).A > 128) { solid++; l |= x < near; t |= y < near; r |= x >= b.Width - near; m |= y >= b.Height - near; }
        bool corners = new[] { (0, 0), (b.Width - 1, 0), (0, b.Height - 1), (b.Width - 1, b.Height - 1) }.All(p => b.GetPixel(p.Item1, p.Item2).A == 0);
        double share = (double)solid / (b.Width * b.Height); int side = Math.Max(b.Width, b.Height);
        got = $"{b.Width}x{b.Height}, solid {share:0.00}, corners {corners}, trimmed {l && t && r && m}";
        return corners && l && t && r && m && share is > 0.15 and < 0.97 && side >= least && side <= ItemPicture.MaxSide;
    }

    private static Bitmap Load(string td, string name)
    {
        using var f = new Bitmap(Path.Combine(td, name + ".png"));
        var b = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b); g.DrawImage(f, new Rectangle(0, 0, f.Width, f.Height));
        return b;
    }
}
