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

    /// <summary>Reads the two farm screenshots and does what the engine does with their pictures. Returns what it read.</summary>
    internal static (List<GrowPlant> Plants, List<BoostTile> Tiles) CaptureFromTestData(string testdata)
    {
        Icons.SaveInline = true;
        using var grow = new Bitmap(Path.Combine(testdata, "growtable.png"));
        var plants = GrowPlants(grow, out _);
        using var mod = new Bitmap(Path.Combine(testdata, "modify.png"));
        var tiles = ModifyTiles(mod, out var ui2);
        Icons.OnModifyScreen(mod, Point.Empty, tiles, ui2);
        return (plants, tiles);
    }

    /// <summary>Self-test checks for this area. check(name, ok, got).</summary>
    public static void Run(Store s, Action<string, bool, string> check)
    {
        ModelChecks(check);
        LayoutChecks(check);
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

    private static void LayoutChecks(Action<string, bool, string> check)
    {
        // 550 is the page's room in the smallest window, 950 in the default one, 1060 the most it uses.
        foreach (var (width, cols) in new[] { (550.0, 2), (700.0, 2), (950.0, 3), (1060.0, 3) })
        {
            var z = FarmLayout.For(width);
            check($"editor layout: {cols} tables a row at {width}", z.Columns == cols, z.ToString());
            check($"editor layout: big tiles at {width}", z.Hole >= 42 * 1.6 && z.Socket >= 36 * 1.5 && z.Palette >= 46 * 1.35, z.ToString());
        }
        string bad = "";
        for (double w = 300; w <= 2600; w += 7)
        {
            var z = FarmLayout.For(w);
            if (z.Columns * (3 * z.Hole + FarmLayout.CardExtra) > w + 2 * FarmLayout.CardMargin || 7 * z.Palette + FarmLayout.PaletteExtra > w) bad += $" {w}:{z}";
        }
        check("editor layout: tables and palette fit at any width", bad == "", bad);
        check("editor layout: no width given still works", FarmLayout.For(double.PositiveInfinity).Columns == 3, "");

        // The real controls, measured the way the page does.
        string dir = Path.Combine(Path.GetTempPath(), "rro-layout-" + Guid.NewGuid().ToString("N")[..6]);
        string prev = Icons.Dir;
        try
        {
            var s = new Store(dir);
            foreach (int tables in new[] { 1, 3, 6 })
            {
                s.Farm.Tables.Clear();
                for (int i = 0; i < tables; i++) FarmEdit.Fill(FarmEdit.AddTable(s.Farm)!, Rarity.Legendary, DateTime.Now);
                s.Farm.Tables[0].Name = "A very long table name 24";
                foreach (bool adv in new[] { false, true })
                {
                    var ed = new FarmEditor(s);
                    ed.SetAdvanced(adv);
                    foreach (double w in new[] { 950.0, 550, 1060 })   // one editor through all sizes, like resizing the window
                    {
                        ed.Measure(new System.Windows.Size(w, double.PositiveInfinity));
                        ed.Arrange(new System.Windows.Rect(0, 0, w, ed.DesiredSize.Height));
                        ed.UpdateLayout();
                        string over = ed.Overflow(w);
                        check($"editor layout: {tables} tables{(adv ? ", advanced" : "")}, nothing cut off at {w}", over == "", over);
                        int hit = ed.TilesHit();
                        check($"editor layout: {tables} tables{(adv ? ", advanced" : "")}, every tile can be clicked at {w}", hit == tables * 9, $"{hit} of {tables * 9}");
                    }
                }
            }
            // Scrolled down, the palette stays at the top and still takes the mouse.
            var page = new FarmEditor(s) { Margin = new System.Windows.Thickness(0, 100, 0, 0) };
            var sv = new System.Windows.Controls.ScrollViewer { Content = page };
            page.StickTo(sv);
            void Layout() { sv.Measure(new System.Windows.Size(950, 500)); sv.Arrange(new System.Windows.Rect(0, 0, 950, 500)); sv.UpdateLayout(); }
            Layout();
            var atRest = page.PaletteIn(sv);
            sv.ScrollToVerticalOffset(450); Layout();
            var stuck = page.PaletteIn(sv);
            check("editor layout: palette stays in reach when scrolled", atRest.Y > 100 && atRest.Hit && sv.VerticalOffset == 450 && Math.Abs(stuck.Y) < 1 && stuck.Hit, $"{atRest} {stuck} at {sv.VerticalOffset}");
            sv.ScrollToVerticalOffset(0); Layout();
            check("editor layout: palette goes back when scrolled up", page.PaletteIn(sv) == atRest, page.PaletteIn(sv).ToString());
        }
        catch (Exception ex) { check("editor layout: no exception", false, ex.Message); }
        finally { Icons.Init(prev); try { Directory.Delete(dir, true); } catch { } }
    }
}
