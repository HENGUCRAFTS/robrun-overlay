using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using RobRunOverlay.Core;
using RobRunOverlay.Ui;

namespace RobRunOverlay.Tests;

internal static class EditorTests
{
    /// <summary>The repo's testdata folder, found by walking up from the exe, then from the current folder.</summary>
    internal static string? TestData()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "testdata"))) return Path.Combine(d.FullName, "testdata");
        return null;
    }

    /// <summary>The grow table screenshot's plants, read the way the engine does from its six TAKE buttons (OCR boxes as measured).</summary>
    internal static List<GrowPlant> GrowPlants(Bitmap shot, out double ui)
    {
        ui = shot.Height / 1080.0;
        var takes = new List<Rectangle>
        {
            new(696, 324, 39, 22), new(854, 324, 40, 22), new(1012, 324, 40, 22),
            new(696, 483, 39, 21), new(854, 483, 40, 21), new(1012, 483, 40, 21),
        };
        return FarmLogic.ReadPlants(takes, shot, Point.Empty, ui);
    }

    /// <summary>The Modify screenshot's boost tiles, from the "Process speed boost" caption as OCR finds it.</summary>
    internal static List<BoostTile> ModifyTiles(Bitmap shot, out double ui)
    {
        ui = shot.Height / 1080.0;
        return FarmLogic.ReadBoosts(new OcrLine("Process speed boost", new Rectangle(638, 203, 139, 16), 14), shot, Point.Empty, ui);
    }

    /// <summary>Crops icons from the two test screenshots into the current Icons.Dir. Returns what it read.</summary>
    internal static (List<GrowPlant> Plants, List<BoostTile> Tiles) CaptureFromTestData(string testdata)
    {
        Icons.SaveInline = true;
        using var grow = new Bitmap(Path.Combine(testdata, "growtable.png"));
        var plants = GrowPlants(grow, out var ui);
        Icons.OnGrowScreen(grow, Point.Empty, plants, ui);
        using var mod = new Bitmap(Path.Combine(testdata, "modify.png"));
        var tiles = ModifyTiles(mod, out var ui2);
        Icons.OnModifyScreen(mod, Point.Empty, tiles, ui2);
        return (plants, tiles);
    }

    private static (double R, double G, double B) Avg(Bitmap b, Rectangle r)
    {
        double R = 0, G = 0, B = 0; int n = 0;
        for (int y = r.Top; y < r.Bottom; y += 2)
            for (int x = r.Left; x < r.Right; x += 2) { var c = b.GetPixel(x, y); R += c.R; G += c.G; B += c.B; n++; }
        return (R / n, G / n, B / n);
    }

    private static double AvgA(Bitmap b, Rectangle r)
    {
        double a = 0; int n = 0;
        for (int y = r.Top; y < r.Bottom; y++) for (int x = r.Left; x < r.Right; x++) { a += b.GetPixel(x, y).A; n++; }
        return a / n;
    }

    /// <summary>Self-test checks for this area. check(name, ok, got).</summary>
    public static void Run(Store s, Action<string, bool, string> check)
    {
        IconChecks(check);
        ModelChecks(check);
    }

    private static void IconChecks(Action<string, bool, string> check)
    {
        var td = TestData();
        if (td == null) return;   // the screenshots are not part of the public source
        string dir = Path.Combine(Path.GetTempPath(), "rro-icons-" + Guid.NewGuid().ToString("N")[..6]);
        string prev = Icons.Dir;
        try
        {
            Icons.Init(dir);
            check("icons: none before capture", Icons.Keys.All(k => Icons.Get(k) == null), string.Join(",", Icons.Keys.Where(k => Icons.Get(k) != null)));
            var (plants, tiles) = CaptureFromTestData(td);
            check("icons: grow table read", plants.Count == 6 && plants.Count(p => p.Rarity == Rarity.Epic) == 1, string.Join(" ", plants.Select(p => p.Rarity)));
            check("icons: modify read", tiles.Count == 3 && !tiles[0].Installed && tiles[1].Installed && tiles[2].Installed, string.Join(" ", tiles.Select(t => $"{t.Installed}:{t.Rarity}")));

            double ui = 1125 / 1080.0;
            (int W, int H) plantSize = ((int)Math.Round(88 * ui), (int)Math.Round(96 * ui));
            foreach (var key in new[] { "plant-Uncommon", "plant-Epic" })
            {
                var path = Icons.PathOf(key);
                bool ok = File.Exists(path);
                string got = "missing";
                if (ok)
                {
                    using var b = new Bitmap(path);
                    got = $"{b.Width}x{b.Height}";
                    ok = b.Width == plantSize.W && b.Height == plantSize.H;
                    // The slot fades to its rarity colour at the bottom corners; the plant (green leaves, brown pot) is in the middle.
                    var corner = Avg(b, new Rectangle(1, b.Height - 14, 12, 12));
                    var mid = Avg(b, new Rectangle(b.Width / 2 - 10, b.Height / 2 - 30, 20, 20));
                    bool colour = key == "plant-Uncommon" ? corner.G > corner.R + 8 && corner.G > corner.B + 8 : corner.B > corner.G + 8 && corner.R > corner.G;
                    // Background cut out: corners see-through, the plant itself solid.
                    double cornerA = AvgA(b, new Rectangle(1, b.Height - 14, 12, 12)), midA = AvgA(b, new Rectangle(b.Width / 2 - 8, b.Height / 2 - 30, 16, 16)), potA = AvgA(b, new Rectangle(b.Width / 2 - 8, b.Height - 30, 16, 12));
                    ok &= colour && mid.G > 60 && cornerA < 60 && midA > 180 && potA > 180;
                    got += $" corner {corner.R:0},{corner.G:0},{corner.B:0} a{cornerA:0} mid {mid.R:0},{mid.G:0},{mid.B:0} a{midA:0} pot a{potA:0}";
                }
                check($"icons: {key} cropped", ok, got);
            }
            check("icons: no gold plant seen, none saved", !File.Exists(Icons.PathOf("plant-Legendary")), "");
            int tile = 151 - 4;   // 145 * ui, less the 2 px edge
            foreach (var k in new[] { 1, 2 })
            {
                var path = Icons.PathOf("boost-" + k);
                string got = "missing"; bool ok = File.Exists(path);
                if (ok) { using var b = new Bitmap(path); got = $"{b.Width}x{b.Height}"; ok = Math.Abs(b.Width - tile) <= 1 && Math.Abs(b.Height - tile) <= 1; }
                check($"icons: boost-{k} cropped", ok, got);
            }
            check("icons: empty UV lamp slot not saved", !File.Exists(Icons.PathOf("boost-0")), "");
            var img = Icons.Get("plant-Epic") as System.Windows.Media.Imaging.BitmapSource;
            check("icons: Get returns the capture", img != null && img.PixelWidth == plantSize.W && img.IsFrozen, img?.PixelWidth.ToString() ?? "null");
            check("icons: Get null for missing", Icons.Get("boost-0") == null && Icons.Get("plant-Legendary") == null, "");
            var stamp = File.GetLastWriteTimeUtc(Icons.PathOf("plant-Uncommon"));
            System.Threading.Thread.Sleep(30);
            CaptureFromTestData(td);
            check("icons: fresh icon not re-saved", File.GetLastWriteTimeUtc(Icons.PathOf("plant-Uncommon")) == stamp, "");
            using (var tiny = new Bitmap(40, 40)) Icons.OnGrowScreen(tiny, Point.Empty, new[] { new GrowPlant(Rarity.Legendary, 0.5, new Rectangle(10, 10, 20, 10)) }, 1.0);
            check("icons: off-screen crop is skipped, no throw", !File.Exists(Icons.PathOf("plant-Legendary")), "");
        }
        catch (Exception ex) { check("icons: no exception", false, ex.Message); }
        finally
        {
            Icons.SaveInline = false;
            Icons.Init(prev);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void ModelChecks(Action<string, bool, string> check)
    {
        var now = new DateTime(2026, 12, 28, 12, 0, 0);
        var f = new FarmState();
        for (int i = 0; i < 7; i++) FarmEdit.AddTable(f);
        check("editor: add stops at 6 tables", f.Tables.Count == 6 && f.Tables.Select(t => t.Name).Distinct().Count() == 6 && f.Tables.All(t => t.Manual), f.Tables.Count.ToString());
        var a = f.Tables[0]; var b = f.Tables[1];
        a.Manual = false;
        FarmEdit.Plant(a, 0, Rarity.Epic, now);
        check("editor: plant", a.Slots[0] == Rarity.Epic && a.PlantedAt[0] == now && a.Planted == 1 && a.Manual, a.Slots[0].ToString());
        int n = FarmEdit.Fill(a, Rarity.Uncommon, now.AddMinutes(1));
        check("editor: fill table", n == 5 && a.Planted == 6 && a.Slots[0] == Rarity.Epic && a.Slots.Skip(1).All(x => x == Rarity.Uncommon) && a.PlantedAt[0] == now && a.PlantedAt[5] == now.AddMinutes(1), $"{n} {string.Join(",", a.Slots)}");
        FarmEdit.Move(a, 0, b, 4);
        check("editor: move to an empty hole keeps the timer", a.Slots[0] == Rarity.Unknown && a.PlantedAt[0] == null && b.Slots[4] == Rarity.Epic && b.PlantedAt[4] == now && a.Planted == 5 && b.Planted == 1, $"{a.Slots[0]} {b.Slots[4]}");
        FarmEdit.Move(a, 1, b, 4);
        check("editor: move onto a plant swaps", a.Slots[1] == Rarity.Epic && b.Slots[4] == Rarity.Uncommon && a.PlantedAt[1] == now && b.PlantedAt[4] == now.AddMinutes(1), $"{a.Slots[1]} {b.Slots[4]}");
        FarmEdit.Clear(a, 1, now);
        check("editor: clear", a.Slots[1] == Rarity.Unknown && a.PlantedAt[1] == null && a.Planted == 4, a.Planted.ToString());

        var seq = new List<Rarity>();
        for (int i = 0; i < 4; i++) { FarmEdit.CycleBoost(a, 0); seq.Add(a.BoostRarity[0]); }
        check("editor: boost cycle green, purple, gold, green", seq.SequenceEqual(new[] { Rarity.Uncommon, Rarity.Epic, Rarity.Legendary, Rarity.Uncommon }) && a.UvLamp, string.Join(",", seq));
        FarmEdit.SetBoost(a, 1, Rarity.Epic);
        FarmEdit.SetPercent(a, 1, 20);
        check("editor: boost % and speed", a.Pump && a.BoostPercent[1] == 20 && Math.Abs(a.SpeedBonus - 0.44) < 1e-9, a.SpeedBonus.ToString("0.00"));
        FarmEdit.SetPercent(a, 1, 14);
        check("editor: default % stored as null", a.BoostPercent[1] == null, a.BoostPercent[1]?.ToString() ?? "null");
        FarmEdit.SetPercent(a, 1, 20);
        FarmEdit.MoveBoost(a, b, 1);
        check("editor: move boost", !a.Pump && a.BoostRarity[1] == Rarity.Unknown && b.Pump && b.BoostRarity[1] == Rarity.Epic && b.BoostPercent[1] == 20 && a.BoostPercent[1] == null, $"{a.BoostRarity[1]} {b.BoostRarity[1]}");
        FarmEdit.SetBoost(b, 1, Rarity.Unknown);
        check("editor: remove boost", !b.Pump && !FarmEdit.Installed(b, 1), "");
        var legacy = new FarmTable { Fan = true };
        // FarmTimer.Normalize turns an old on/off boost into an installed Uncommon one.
        check("editor: old fan with no rarity shows as installed", FarmEdit.BoostShown(legacy, 2) is Rarity.Uncommon or Rarity.Common && FarmEdit.Installed(legacy, 2), FarmEdit.BoostShown(legacy, 2).ToString());

        FarmTimer.HarvestAll(f, now);
        var (text, ready, timed) = FarmEdit.TimerText(f, a, now.AddMinutes(10));
        check("editor: timer line", timed && !ready && text.StartsWith("ready in "), text);
        check("editor: timer ready", FarmEdit.TimerText(f, a, now.AddHours(2)).Ready && FarmEdit.TimerText(f, f.Tables[3], now).Text == "no plants", "");

        var needs = FarmEdit.NeedsText(f);
        // a: 2 empty holes, lamp only; b: 5 empty; four empty tables: 24 holes.
        check("editor: needs line", needs.StartsWith("To finish: 31 empty holes · 5 UV lamps · 6 pumps · 6 fans"), needs);
        check("editor: counts", FarmEdit.CountsText(f) == "5 plants · 5 green · 0 purple · 0 gold", FarmEdit.CountsText(f));

        bool removed = FarmEdit.RemoveTable(f, b);
        check("editor: remove table", removed && f.Tables.Count == 5 && !f.Tables.Contains(b), f.Tables.Count.ToString());
        var c = FarmEdit.AddTable(f);
        check("editor: re-add reuses the free name", c?.Name == "Table 2" && f.Tables.Count == 6, c?.Name ?? "null");
        check("editor: tables stay normalised", f.Tables.All(t => t.Slots.Count == 6 && t.PlantedAt.Count == 6 && t.BoostRarity.Count == 3 && t.BoostPercent.Count == 3), "");
        var full = new FarmState();
        var t1 = FarmEdit.AddTable(full)!;
        FarmEdit.Fill(t1, Rarity.Legendary, now);
        for (int k = 0; k < 3; k++) FarmEdit.SetBoost(t1, k, Rarity.Epic);
        check("editor: needs when complete", FarmEdit.NeedsText(full).StartsWith("All tables are full"), FarmEdit.NeedsText(full));
        check("editor: short times", FarmEdit.Short(TimeSpan.FromMinutes(33.2)) == "34m" && FarmEdit.Short(TimeSpan.FromMinutes(65)) == "1h 05m" && FarmEdit.Short(TimeSpan.FromSeconds(20)) == "<1m", FarmEdit.Short(TimeSpan.FromMinutes(33.2)));
    }
}
