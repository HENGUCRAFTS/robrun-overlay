using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RobRunOverlay.Core;
using RobRunOverlay.Ui;

namespace RobRunOverlay.Tests;

/// <summary>Where the overlay's parts sit on the screen, and that everything drawn over the game has square corners.</summary>
internal static class HudTests
{
    private static readonly (int W, int H)[] Screens = { (1920, 1080), (2560, 1440), (3440, 1440), (1366, 768) };

    public static void Run(Action<string, bool, string> check)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rro-hud-" + Guid.NewGuid().ToString("N")[..6]);
        string icons = Icons.Dir;
        try
        {
            Placement(check);
            var s = new Store(dir);
            Farm(s);
            Square(s, check);
            Window(s, check);
        }
        catch (Exception ex) { check("hud: no exception", false, ex.ToString()); }
        finally { Mask.Rects = Array.Empty<System.Drawing.Rectangle>(); Icons.Init(icons); try { System.IO.Directory.Delete(dir, true); } catch { } }
    }

    private static void Placement(Action<string, bool, string> check)
    {
        // The item card goes on the side of the game's item box that is away from the mouse.
        check("hud: item card right of the box, mouse on its left", HudLayout.CardLeft(800, 1100, 780, 300, 1920, 8) == 1108, "");
        check("hud: item card left of the box, mouse on its right", HudLayout.CardLeft(800, 1100, 1120, 300, 1920, 8) == 492, "");
        check("hud: item card takes the other side when there is no room", HudLayout.CardLeft(1500, 1800, 1480, 300, 1920, 8) == 1192 && HudLayout.CardLeft(100, 400, 420, 300, 1920, 8) == 408, "");
        check("hud: item card without a mouse position", HudLayout.CardLeft(800, 1100, null, 300, 1920, 8) == 1108, "");
        foreach (var (w, h) in Screens)
        {
            double ui = Math.Clamp(h / 1080.0, 0.75, 2.0), hud = h / 1080.0;
            Size Sz(double a, double b) => new(a * ui, b * ui);
            var screen = new Size(w, h);
            // Everything on, from a short to the tallest farm panel (six tables, details on) and list.
            foreach (var (fh, lh) in new[] { (178.3, 230.0), (178.3, 400.0), (330.7, 400.0) })
            {
                var at = HudLayout.Place(screen, ui, Sz(361.1, 30.2), Sz(118.9, 30.2), Sz(276, fh), Sz(280, lh));
                string name = $"hud {w}x{h}, panel {fh:0} list {lh:0}", got = at.ToString();
                check(name + ": farm panel touches the left edge, list the right", at.Farm.X == 0 && at.List.Right == w, got);
                check(name + ": bar fills the corner, no gap", at.Session.Right == w && at.Session.Top == 0 && at.Timer.Top == 0 && at.Timer.Right == at.Session.Left, got);
                check(name + ": list clear of the event message", at.List.Top >= 218 * hud && at.List.Top <= 230 * hud && at.List.Top > at.Session.Bottom && !at.List.IntersectsWith(at.Farm), got);
                check(name + ": inside the screen", new[] { at.Session, at.Timer, at.Farm, at.List }.All(r => new Rect(screen).Contains(r)), got);
                check(name + ": clear of the minimap and the team list", at.Farm.Top >= 220 * hud && at.Farm.Bottom <= HudLayout.TeamTop * hud + 1, got);
                check(name + ": list full size", at.ListScale == 1, got);
            }
            var alone = HudLayout.Place(screen, ui, null, Sz(118.9, 30.2), null, Sz(280, 400));
            check($"hud {w}x{h}: list under the countdown when that is alone", alone.Farm.IsEmpty && alone.List.Right == w && alone.List.Top > alone.Timer.Bottom, alone.ToString());
            var folded = HudLayout.Place(screen, ui, Sz(361.1, 330), Sz(118.9, 30.2), null, Sz(280, 400));
            check($"hud {w}x{h}: list under the folded out session", folded.List.Top > folded.Session.Bottom && folded.List.Bottom <= h, folded.ToString());
            double at0 = alone.List.Top;
            var bare = HudLayout.Place(screen, ui, null, null, null, Sz(280, 400));
            check($"hud {w}x{h}: list alone stays under the event message", bare.List.Top == at0 && bare.List.Right == w, bare.ToString());
            check($"hud {w}x{h}: countdown alone takes the corner", alone.Session.IsEmpty && alone.Timer.Right == w, alone.ToString());
        }
        var silly = HudLayout.Place(new Size(1366, 768), 0.75, null, null, new Size(276, 700), new Size(280, 900));
        check("hud: far too much to show still stays on screen, no overlap", silly.Farm.Bottom <= 768 && silly.List.Bottom <= 768 && !silly.List.IntersectsWith(silly.Farm), silly.ToString());
        var dpi = HudLayout.Place(new Size(2560 / 1.5, 1440 / 1.5), 1440 / 1080.0 / 1.5, new Size(321.3, 26.9), new Size(105.7, 26.9), new Size(245.3, 158.6), null, 1.5);
        bool Whole(double v) => Math.Abs(v * 1.5 - Math.Round(v * 1.5)) < 0.001;
        check("hud: whole pixels at 150% Windows scaling", new[] { dpi.Session.X, dpi.Session.Height, dpi.Timer.X, dpi.Farm.Y, dpi.Farm.Width, dpi.Farm.Height }.All(Whole), dpi.ToString());
    }

    private static void Farm(Store s)
    {
        var now = DateTime.Now;
        s.Farm.Tables.Clear();
        for (int n = 0; n < 6; n++)
        {
            var t = FarmEdit.AddTable(s.Farm)!;
            for (int i = 0; i < 6; i++) FarmEdit.Plant(t, i, n % 2 == 0 ? Rarity.Uncommon : Rarity.Epic, now.AddMinutes(-20));
        }
        FarmTimer.SetBoost(s.Farm.Tables[0], 1, Rarity.Uncommon);
    }

    private static HoverInfo Hover(Store s, string lockId)
    {
        var l = s.Locks.First(x => x.Id == lockId);
        l.Drills = 1; l.Medical = true; l.Cameras = 2; l.Notes = "mine";
        var it = new ItemInfo { Name = "Room Key", Rarity = Rarity.Legendary, Price = 9000, Seen = 1, W = 1, H = 1 };
        var tip = new Tooltip(it.Name, "", it.Price, it.Rarity, new System.Drawing.Rectangle(600, 300, 300, 160), null, System.Drawing.Rectangle.Empty);
        return new HoverInfo(tip, it, new LockMatch(l, new() { l }), s.Sets.Take(1).Select(x => (x, x.Items[0])).ToList(), 0, 0);
    }

    /// <summary>Elements with a rounded corner anywhere under this one.</summary>
    private static List<string> Rounded(DependencyObject root)
    {
        var bad = new List<string>(); var seen = new HashSet<DependencyObject>();
        void Walk(DependencyObject d)
        {
            if (!seen.Add(d)) return;
            if (d is Border b && b.CornerRadius != new CornerRadius(0)) bad.Add($"Border {b.CornerRadius}");
            if (d is Rectangle r && (r.RadiusX > 0 || r.RadiusY > 0)) bad.Add("Rectangle");
            if (d is Ellipse) bad.Add("Ellipse");
            foreach (var c in LogicalTreeHelper.GetChildren(d)) if (c is DependencyObject cd) Walk(cd);
            if (d is Visual) for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return bad;
    }

    private static void Square(Store s, Action<string, bool, string> check)
    {
        var cards = new List<(string, FrameworkElement)>
        {
            ("session bar", Cards.SessionPill(s, false)), ("open session bar", Cards.SessionPill(s, true)), ("countdown", Cards.HarvestChip(s)!),
            ("farm panel", Cards.FarmPanel(s)), ("message", Cards.ToastView("Hello")), ("hover card", Cards.HoverCard(Hover(s, "room_gas_right"), s)),
        };
        s.Settings.AdvancedMode = true; cards.Add(("detailed farm panel", Cards.FarmPanel(s))); s.Settings.AdvancedMode = false;
        var tables = s.Farm.Tables.ToList();
        FarmTimer.HarvestAll(s.Farm, DateTime.Now.AddDays(-1));
        cards.Add(("countdown, ready", Cards.HarvestChip(s)!)); cards.Add(("farm panel, ready", Cards.FarmPanel(s)));
        s.Farm.Tables.Clear(); cards.Add(("empty farm panel", Cards.FarmPanel(s)));
        s.Farm.Tables.AddRange(tables); FarmTimer.HarvestAll(s.Farm, DateTime.Now.AddMinutes(-5));
        foreach (var (name, e) in cards)
        {
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); e.Arrange(new Rect(e.DesiredSize)); e.UpdateLayout();
            var bad = Rounded(e);
            check($"square corners: {name}", bad.Count == 0, string.Join(", ", bad));
        }
        check("square corners: the check sees a rounded one", Rounded(new Border { Child = Theme.Chip("x", Colors.Red) }).Count == 1, "");

        var timed = KeyTests.Texts(Cards.FarmPanel(s));
        check("farm panel: a row per table, no hint when all are timed", Enumerable.Range(1, 6).All(n => timed.Contains($"Table {n}")) && !timed.Any(t => t.Contains("Ctrl+Shift+F")), string.Join(" | ", timed));
        s.Farm.Tables[2].PlantedAt[0] = null;
        check("farm panel: hint while a table is not timed", KeyTests.Texts(Cards.FarmPanel(s)).Any(t => t.Contains("Ctrl+Shift+F")), "");
        s.Farm.Tables[2].PlantedAt[0] = s.Farm.Tables[2].PlantedAt[1];
    }

    /// <summary>The real overlay surface, laid out for each screen size without opening a window.</summary>
    private static void Window(Store s, Action<string, bool, string> check)
    {
        var hover = Hover(s, "room_gas_right");
        foreach (var (w, h) in Screens)
        {
            var (_, shown) = new OverlayWindow(s).Preview(w, h, farm: true, expanded: false, hover: hover, toast: "Hello");
            Rect At(string n) => shown.First(x => x.Name == n).At;
            string got = string.Join("  ", shown.Select(x => $"{x.Name} {x.At}"));
            var screen = new Rect(0, 0, w, h);
            check($"overlay {w}x{h}: all parts inside the screen", shown.Count >= 5 && shown.All(x => screen.Contains(x.At)), got);
            check($"overlay {w}x{h}: farm panel flush left, bar flush in the corner", At("farm").X == 0 && At("farm").Width > 100 && At("session").Right == w && At("session").Y == 0 && At("timer").Right == At("session").Left && At("timer").Height == At("session").Height, got);
            check($"overlay {w}x{h}: the reader's mask covers every part", shown.All(x => Mask.Rects.Any(m => m.Left <= x.At.Left && m.Top <= x.At.Top && m.Right >= x.At.Right && m.Bottom >= x.At.Bottom)), string.Join(" ", Mask.Rects));
            var order = shown.Select(x => x.Name).ToList();
            check($"overlay {w}x{h}: hover card on top of the panels", order.IndexOf("card") > order.Max(n => n is "farm" or "session" or "timer" or "list" ? order.IndexOf(n) : -1), string.Join(",", order));
        }
    }
}
