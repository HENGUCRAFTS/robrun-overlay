using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>The editor's model operations, kept apart from the UI so the self-test can run them.</summary>
internal static class FarmEdit
{
    public static readonly Rarity[] PlantRarities = { Rarity.Uncommon, Rarity.Epic, Rarity.Legendary };
    public static readonly string[] BoostNames = { "UV lamp", "Water pump", "Fan" };
    public static readonly string[] BoostShort = { "UV lamp", "Pump", "Fan" };
    public static readonly int[] DefaultPercent = { 24, 14, 12 };

    public static string Colour(Rarity r) => r switch
    {
        Rarity.Uncommon => "green", Rarity.Epic => "purple", Rarity.Legendary => "gold", Rarity.Unknown => "empty", _ => "grey",
    };

    public static void Plant(FarmTable t, int i, Rarity r, DateTime now) { FarmTimer.SetSlot(t, i, r, now); t.Manual = true; }

    public static void Clear(FarmTable t, int i, DateTime now) => Plant(t, i, Rarity.Unknown, now);

    /// <summary>Plant <paramref name="r"/> in every empty hole of the table. Returns how many were planted.</summary>
    public static int Fill(FarmTable t, Rarity r, DateTime now)
    {
        FarmTimer.Normalize(t);
        int n = 0;
        for (int i = 0; i < t.Slots.Count; i++)
            if (t.Slots[i] == Rarity.Unknown) { FarmTimer.SetSlot(t, i, r, now); n++; }
        t.Manual = true;
        return n;
    }

    /// <summary>Move a plant to another hole (any table); swaps when the target is planted. Plants keep their timers.</summary>
    public static void Move(FarmTable a, int i, FarmTable b, int j)
    {
        FarmTimer.Normalize(a); FarmTimer.Normalize(b);
        if (ReferenceEquals(a, b) && i == j) return;
        (a.Slots[i], b.Slots[j]) = (b.Slots[j], a.Slots[i]);
        (a.PlantedAt[i], b.PlantedAt[j]) = (b.PlantedAt[j], a.PlantedAt[i]);
        a.Manual = true; b.Manual = true;
    }

    public static bool Installed(FarmTable t, int k)
    {
        FarmTimer.Normalize(t);
        return t.BoostRarity[k] != Rarity.Unknown || (k == 0 ? t.UvLamp : k == 1 ? t.Pump : t.Fan);
    }

    /// <summary>Rarity to show for a boost: Common (grey) when installed but its rarity was never seen.</summary>
    public static Rarity BoostShown(FarmTable t, int k) => !Installed(t, k) ? Rarity.Unknown : t.BoostRarity[k] == Rarity.Unknown ? Rarity.Common : t.BoostRarity[k];

    public static void SetBoost(FarmTable t, int k, Rarity r) { FarmTimer.SetBoost(t, k, r); t.Manual = true; }

    public static Rarity Next(Rarity r) => r switch { Rarity.Uncommon => Rarity.Epic, Rarity.Epic => Rarity.Legendary, _ => Rarity.Uncommon };

    /// <summary>Click on a boost socket: empty installs green, then green, purple, gold, green...</summary>
    public static void CycleBoost(FarmTable t, int k) => SetBoost(t, k, Installed(t, k) ? Next(BoostShown(t, k)) : Rarity.Uncommon);

    public static void MoveBoost(FarmTable a, FarmTable b, int k)
    {
        if (ReferenceEquals(a, b)) return;
        FarmTimer.Normalize(a); FarmTimer.Normalize(b);
        var (ra, pa) = (BoostShown(a, k), a.BoostPercent[k]);
        var (rb, pb) = (BoostShown(b, k), b.BoostPercent[k]);
        SetBoost(a, k, rb); a.BoostPercent[k] = pb;
        SetBoost(b, k, ra); b.BoostPercent[k] = pa;
    }

    /// <summary>Set a boost's speed %; null, nonsense or the default value means "use the default".</summary>
    public static void SetPercent(FarmTable t, int k, int? pct)
    {
        FarmTimer.Normalize(t);
        t.BoostPercent[k] = pct is int p && p > 0 && p <= 500 && p != DefaultPercent[k] ? p : null;
        t.Manual = true;
    }

    public static int Percent(FarmTable t, int k) { FarmTimer.Normalize(t); return t.BoostPercent[k] ?? DefaultPercent[k]; }

    public static FarmTable? AddTable(FarmState f)
    {
        if (f.Tables.Count >= f.MaxTables) return null;
        int no = 1;
        while (f.Tables.Any(x => x.Name == $"Table {no}")) no++;
        var t = new FarmTable { Name = $"Table {no}", Manual = true };
        FarmTimer.Normalize(t);
        f.Tables.Add(t);
        return t;
    }

    public static bool RemoveTable(FarmState f, FarmTable t) => f.Tables.Remove(t);

    public static (int Holes, int[] Boosts, int Tables) Needs(FarmState f)
    {
        int holes = 0; var boosts = new int[3];
        foreach (var t in f.Tables)
        {
            FarmTimer.Normalize(t);
            holes += t.Slots.Take(6).Count(s => s == Rarity.Unknown);
            for (int k = 0; k < 3; k++) if (!Installed(t, k)) boosts[k]++;
        }
        return (holes, boosts, Math.Max(0, f.MaxTables - f.Tables.Count));
    }

    private static string N(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    public static string NeedsText(FarmState f)
    {
        if (f.Tables.Count == 0) return "No tables yet. Press \"+ Add table\" and drag your plants in.";
        var (h, b, tb) = Needs(f);
        var parts = new List<string>();
        if (h > 0) parts.Add(N(h, "empty hole", "empty holes"));
        if (b[0] > 0) parts.Add(N(b[0], "UV lamp", "UV lamps"));
        if (b[1] > 0) parts.Add(N(b[1], "pump", "pumps"));
        if (b[2] > 0) parts.Add(N(b[2], "fan", "fans"));
        if (parts.Count == 0) return "All tables are full and fully boosted." + (tb > 0 ? $" {N(tb, "more table", "more tables")} can be added." : "");
        return "To finish: " + string.Join(" · ", parts) + (tb > 0 ? $"   ({N(tb, "table", "tables")} not added)" : "");
    }

    public static (int Plants, int Green, int Purple, int Gold) Counts(FarmState f)
    {
        var all = f.Tables.SelectMany(t => t.Slots.Take(6)).Where(s => s != Rarity.Unknown).ToList();
        return (all.Count, all.Count(s => s == Rarity.Uncommon), all.Count(s => s == Rarity.Epic), all.Count(s => s == Rarity.Legendary));
    }

    public static string CountsText(FarmState f)
    {
        var c = Counts(f);
        return $"{N(c.Plants, "plant", "plants")} · {c.Green} green · {c.Purple} purple · {c.Gold} gold";
    }

    public static string MoneyText(FarmState f, double fenceMult)
    {
        var (ph, pc) = FarmTimer.Income(f, fenceMult);
        return $"≈ {Fmt.Money((long)ph)}/hr · ≈ {Fmt.Money((long)pc)} per harvest";
    }

    /// <summary>"34m", "1h 05m", "&lt;1m".</summary>
    public static string Short(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)Math.Ceiling(t.TotalMinutes - 1e-9)}m" : "<1m";

    /// <summary>The table's timer line and whether it is ready.</summary>
    public static (string Text, bool Ready, bool Timed) TimerText(FarmState f, FarmTable t, DateTime now)
    {
        if (t.Planted == 0) return ("no plants", false, false);
        if (FarmTimer.ReadyAt(f, t) is not DateTime at) return ("not timed: press Harvested", false, false);
        return at <= now ? ("READY", true, true) : ("ready in " + Short(at - now), false, true);
    }
}

/// <summary>
/// Every size in the editor for a given width: how many tables sit side by side and how big their tiles get.
/// Tiles grow with the window, so the tables always fill the row and never run off the side.
/// </summary>
internal readonly record struct FarmLayout(int Columns, double Hole, double Socket, double Palette, bool HelpBeside)
{
    public const double MinHole = 68, MaxHole = 96, MaxPalette = 80;
    /// <summary>Everything in a table's column that is not a hole: margins, border, padding, the frame and the gaps between holes.</summary>
    public const double CardExtra = 2 * CardMargin + 2 * CardBorder + 2 * CardPad + 2 * FramePad + 6 * HoleGap;
    public const double CardMargin = 5, CardBorder = 2, CardPad = 11, FramePad = 2, HoleGap = 2;
    /// <summary>Everything in the palette that is not a tile: padding, dividers, gaps and the eraser's extra width.</summary>
    public const double PaletteExtra = 2 * PalettePad + 2 + 6 * PaletteGap + 2 * DividerWidth + EraserExtra;
    public const double PalettePad = 9, PaletteGap = 6, DividerWidth = 13, EraserExtra = 8;

    public static FarmLayout For(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) width = 960;
        double Fit(int cols) => Math.Floor(((width + 2 * CardMargin) / cols - CardExtra) / 3);
        int c = 3;
        while (c > 1 && Fit(c) < MinHole) c--;
        double hole = Math.Clamp(Fit(c), 24, MaxHole);
        double pal = Math.Clamp(Math.Floor((width - PaletteExtra) / 7), 24, MaxPalette);
        return new FarmLayout(c, hole, Math.Round(hole * 0.78), pal, width - PaletteExtra - 7 * pal >= 190);
    }
}

/// <summary>Vector stand-ins for the plant and boost icons, used until the real ones are captured from the screen.</summary>
internal static class DrawnIcons
{
    private static readonly Dictionary<string, DrawingImage> Cache = new();

    public static ImageSource Plant(Rarity r) => Get("plant-" + r, () => BuildPlant(r));
    public static ImageSource Boost(int k) => Get("boost-" + k, () => k == 0 ? BuildLamp() : k == 1 ? BuildPump() : BuildFan());
    public static ImageSource Trash() => Get("trash", BuildTrash);

    /// <summary>The captured icon if there is one, else the drawn one.</summary>
    public static ImageSource PlantOrCaptured(Rarity r, out bool captured, bool ripe = false)
    {
        var img = (ripe ? Icons.Get(Icons.Ripe) : null) ?? Icons.Get("plant-" + (r is Rarity.Uncommon or Rarity.Epic or Rarity.Legendary ? r : Rarity.Uncommon));
        if (r == Rarity.Legendary) img ??= Icons.Get("plant-Epic");   // the same plant; the gold tile behind it tells them apart
        captured = img != null;
        return img ?? Plant(r);
    }

    public static ImageSource BoostOrCaptured(int k, out bool captured)
    {
        var img = Icons.Get("boost-" + k);
        captured = img != null;
        return img ?? Boost(k);
    }

    private static ImageSource Get(string key, Func<Drawing> build)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var d)) return d;
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
            g.Children.Add(build());
            var img = new DrawingImage(g);
            img.Freeze();
            Cache[key] = img;
            return img;
        }
    }

    private static Brush B(byte r, byte g, byte b, byte a = 255) => Theme.Frozen(Color.FromArgb(a, r, g, b));
    private static Brush B(Color c) => Theme.Frozen(c);
    private static Pen P(Brush b, double w) { var p = new Pen(b, w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Drawing BuildPlant(Rarity r)
    {
        var g = new DrawingGroup();
        var rc = Theme.RarityColor(r);
        var leaf = Mix(rc, Color.FromRgb(0x3E, 0x9A, 0x3A), r == Rarity.Uncommon ? 0.45 : 0.25);
        var leafDark = Mix(leaf, Colors.Black, 0.35);
        // Leaves fan out from the top of the pot.
        foreach (var (ang, len) in new[] { (-62.0, 22.0), (62.0, 22.0), (-36.0, 27.0), (36.0, 27.0), (-14.0, 30.0), (14.0, 30.0), (0.0, 33.0) })
        {
            var e = new EllipseGeometry(new Point(50, 56 - len), 5.2, len);
            e.Transform = new RotateTransform(ang, 50, 56);
            g.Children.Add(new GeometryDrawing(B(Math.Abs(ang) > 30 ? leafDark : leaf), P(B(Mix(leaf, Colors.Black, 0.5)), 1.2), e));
        }
        // Pot.
        var pot = Geometry.Parse("M 33,60 L 67,60 L 62,92 Q 61,95 58,95 L 42,95 Q 39,95 38,92 Z");
        g.Children.Add(new GeometryDrawing(B(0x9B, 0x76, 0x52), P(B(0x4A, 0x36, 0x24), 1.5), pot));
        g.Children.Add(new GeometryDrawing(B(0xB8, 0x92, 0x6A), P(B(0x4A, 0x36, 0x24), 1.5), new RectangleGeometry(new Rect(30, 55, 40, 9), 2, 2)));
        return g;
    }

    private static Drawing BuildLamp()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(B(0x6B, 0x71, 0x79), null, new RectangleGeometry(new Rect(46, 14, 8, 14))));
        g.Children.Add(new GeometryDrawing(B(0x3A, 0x3F, 0x47), P(B(0x9A, 0xA0, 0xA8), 2.5), new RectangleGeometry(new Rect(12, 28, 76, 44), 5, 5)));
        var dot = B(0xD7, 0xB8, 0xFF);
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 7; col++)
                g.Children.Add(new GeometryDrawing(dot, null, new EllipseGeometry(new Point(22 + col * 9.4, 39 + row * 11), 3.1, 3.1)));
        // A soft glow under the panel.
        g.Children.Add(new GeometryDrawing(B(0xB9, 0x6B, 0xFF, 0x55), null, Geometry.Parse("M 18,74 L 82,74 L 92,92 L 8,92 Z")));
        return g;
    }

    private static Drawing BuildPump()
    {
        var g = new DrawingGroup();
        var body = B(0x4C, 0x9A, 0xB4); var edge = P(B(0x1E, 0x4A, 0x5A), 2.5);
        g.Children.Add(new GeometryDrawing(B(0x5A, 0x46, 0x36), null, new RectangleGeometry(new Rect(20, 80, 52, 9), 2, 2)));
        g.Children.Add(new GeometryDrawing(body, edge, new RectangleGeometry(new Rect(66, 40, 22, 14), 2, 2)));
        g.Children.Add(new GeometryDrawing(body, edge, new EllipseGeometry(new Point(46, 53), 28, 28)));
        g.Children.Add(new GeometryDrawing(B(0x2E, 0x62, 0x74), edge, new EllipseGeometry(new Point(46, 53), 11, 11)));
        g.Children.Add(new GeometryDrawing(B(0xD9, 0x53, 0x4F), P(B(0x6A, 0x20, 0x1E), 2), new RectangleGeometry(new Rect(38, 14, 16, 12), 2, 2)));
        return g;
    }

    private static Drawing BuildFan()
    {
        var g = new DrawingGroup();
        var metal = P(B(0xB8, 0xC0, 0xC8), 3.5);
        g.Children.Add(new GeometryDrawing(null, P(B(0x9A, 0xA0, 0xA8), 4), new LineGeometry(new Point(50, 68), new Point(50, 86))));
        g.Children.Add(new GeometryDrawing(B(0x6B, 0x71, 0x79), null, new EllipseGeometry(new Point(50, 89), 20, 5)));
        g.Children.Add(new GeometryDrawing(B(0x22, 0x27, 0x2E, 0xCC), metal, new EllipseGeometry(new Point(50, 40), 29, 29)));
        var blade = B(0x6F, 0xA8, 0xDC);
        foreach (var a in new[] { 0.0, 120.0, 240.0 })
        {
            var e = new EllipseGeometry(new Point(50, 26), 8.5, 13) { Transform = new RotateTransform(a + 18, 50, 40) };
            g.Children.Add(new GeometryDrawing(blade, P(B(0x2F, 0x5E, 0x8A), 1.2), e));
        }
        g.Children.Add(new GeometryDrawing(B(0xEE, 0xEF, 0xF1), null, new EllipseGeometry(new Point(50, 40), 5, 5)));
        return g;
    }

    private static Drawing BuildTrash()
    {
        var g = new DrawingGroup();
        var c = B(0xFF, 0x8A, 0x80); var pen = P(c, 5);
        g.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(22, 28), new Point(78, 28))));
        g.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M 40,27 L 42,18 L 58,18 L 60,27")));
        g.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M 28,34 L 33,86 L 67,86 L 72,34")));
        g.Children.Add(new GeometryDrawing(null, P(c, 4), new LineGeometry(new Point(43, 44), new Point(44, 76))));
        g.Children.Add(new GeometryDrawing(null, P(c, 4), new LineGeometry(new Point(57, 44), new Point(56, 76))));
        return g;
    }
}

/// <summary>
/// The weed farm, laid out like the room: up to six grow tables with six holes and three boost sockets each.
/// Drag plants and boosts from the palette onto them; right-click to clear; "Harvested" restarts the timers.
/// </summary>
public sealed class FarmEditor : StackPanel
{
    private FarmLayout _size = FarmLayout.For(0);

    private readonly Store _s;
    private FarmState F => _s.Farm;
    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    private readonly UniformGrid _map = new() { Columns = 3, Margin = new Thickness(-FarmLayout.CardMargin, 0, -FarmLayout.CardMargin, 0) };
    private readonly List<TableCard> _cards = new();
    private readonly TextBlock _next = Theme.T("", 26, display: true);
    private readonly TextBlock _counts = Theme.T("", 14.5, Theme.Text, w: FontWeights.SemiBold);
    private readonly TextBlock _money = Theme.T("", 14, Theme.Dim);
    private readonly TextBlock _needs = Theme.T("", 14.5, Theme.Text);
    private readonly DispatcherTimer _tick;
    private readonly Popup _ghost = new() { AllowsTransparency = true, IsHitTestVisible = false, Placement = PlacementMode.Absolute, Focusable = false };
    private readonly Image _ghostImg = new() { Stretch = Stretch.Uniform, Margin = new Thickness(4) };
    private readonly Border _ghostBox = new() { Width = 64, Height = 64, BorderThickness = new Thickness(2), Opacity = 0.9 };
    private DragItem? _dragging;
    private const string DragFormat = "RobRunOverlay.FarmDrag";

    private TextBox _grow = new(), _bags = new(), _pu = new(), _pe = new(), _pl = new();
    private readonly TextBlock _learned = Theme.T("", 12.5, Theme.Good);

    private readonly StackPanel _advPanel = new(), _simpleNote = new();
    private bool _advanced;

    /// <summary>Advanced mode shows grow time, bag prices and lets you type each boost's percent.</summary>
    public void SetAdvanced(bool on)
    {
        _advanced = on;
        _advPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _simpleNote.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        foreach (var c in _cards) c.SetAdvanced(on);
    }

    private sealed record DragItem(bool Plant, Rarity Rarity, int Boost, FarmTable? From, int Index);

    public FarmEditor(Store s)
    {
        _s = s;
        _ghostBox.Child = _ghostImg;
        _ghost.Child = _ghostBox;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(_ghostImg, BitmapScalingMode.HighQuality);
        Children.Add(TopBar());
        _palette = Palette();
        _palette.RenderTransform = _stick;
        SetZIndex(_palette, 1);   // over the tables when it sticks to the top
        Children.Add(_palette);
        _helpBelow = Help(new Thickness(2, 8, 0, 0));
        Children.Add(_helpBelow);
        _needs.Margin = new Thickness(2, 12, 0, 8);
        Children.Add(_needs);
        Children.Add(_map);
        Children.Add(_addBar);
        _simpleNote.Children.Add(new TextBlock
        {
            Text = "Or just open your grow tables in game: the overlay fills them in for you.",
            Foreground = Theme.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });
        Children.Add(_simpleNote);
        _advPanel.Children.Add(Theme.Rule());
        _advPanel.Children.Add(MoneyRow());
        _advPanel.Children.Add(new TextBlock
        {
            Text = "Tables you change here are yours: screen reads keep their timers right but never change their plants or boosts. "
                 + "Untouched tables are filled in when you open a grow table (plants) and its Modify screen (boosts). "
                 + "Click a boost's % to type its exact speed.",
            Foreground = Theme.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
        Children.Add(_advPanel);
        SetAdvanced(false);
        RebuildMap();
        ApplySize();
        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => { if (IsVisible) { RefreshAll(); _tick.Start(); } else _tick.Stop(); };
        _s.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) { RefreshAll(); RefreshMoney(); } });
        Icons.Captured += _ => Dispatcher.BeginInvoke(() => { if (IsVisible) RefreshAll(); });
    }

    // ---------------------------------------------------------------- sizes and scrolling

    /// <summary>Fits the tiles to the width on offer before anything inside is measured.</summary>
    protected override Size MeasureOverride(Size constraint)
    {
        var want = FarmLayout.For(constraint.Width);
        if (want != _size) { _size = want; ApplySize(); }
        return base.MeasureOverride(constraint);
    }

    private void ApplySize()
    {
        _map.Columns = _size.Columns;
        PlaceAdd();
        foreach (var c in _cards) c.Resize(_size);
        foreach (var (box, cell) in _paletteBoxes) { box.Width = box.Height = _size.Palette; cell.Width = _size.Palette + FarmLayout.PaletteGap; }
        _eraser.Width = _size.Palette + FarmLayout.EraserExtra;
        _helpBeside.Visibility = _size.HelpBeside ? Visibility.Visible : Visibility.Collapsed;
        _helpBelow.Visibility = _size.HelpBeside ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>For the self-test: the palette's top edge as seen in the scroll view, and whether the mouse would hit it there.</summary>
    internal (double Y, bool Hit) PaletteIn(ScrollViewer sv)
    {
        var p = _palette.TransformToAncestor(sv).Transform(new Point(0, 0));
        var hit = VisualTreeHelper.HitTest(sv, new Point(p.X + 40, p.Y + 40))?.VisualHit;
        return (p.Y, hit != null && _palette.IsAncestorOf(hit));
    }

    /// <summary>For the self-test: how many holes and sockets the mouse finds at their middle.</summary>
    internal int TilesHit() => _cards.Sum(c => c.Tiles.Count(t =>
        VisualTreeHelper.HitTest(this, t.TransformToAncestor(this).Transform(new Point(t.ActualWidth / 2, t.ActualHeight / 2)))?.VisualHit is { } v && (v == t || t.IsAncestorOf(v))));

    /// <summary>For the self-test: what sticks out of the given width or is squeezed smaller than it needs, or "" when all fits.</summary>
    internal string Overflow(double width)
    {
        var bad = new List<string>();
        void Look(FrameworkElement e, string name, double side)
        {
            var b = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize));
            if (b.Left < -side - 0.5 || b.Right > width + side + 0.5) bad.Add($"{name} {b.Left:0}..{b.Right:0}");
            if (LayoutInformation.GetLayoutClip(e) is { } clip && clip.Bounds.Width < e.RenderSize.Width - 0.5) bad.Add($"{name} clipped to {clip.Bounds.Width:0}");
        }
        Look(_palette, "palette", 0);
        Look(_eraser, "eraser", 0);
        foreach (var c in _cards) c.Look(Look);
        return string.Join(", ", bad);
    }

    private readonly Border _palette;
    private readonly TextBlock _helpBelow;
    private readonly TranslateTransform _stick = new();

    /// <summary>Keeps the palette at the top of the page while the tables scroll under it, and scrolls when a drag reaches the edge.</summary>
    public void StickTo(ScrollViewer sv)
    {
        // Where the palette belongs on the page, counted from the very top.
        double Top() => IsDescendantOf(sv) ? TransformToAncestor(sv).Transform(new Point(0, VisualTreeHelper.GetOffset(_palette).Y)).Y + sv.VerticalOffset : double.MaxValue;
        sv.ScrollChanged += (_, _) => _stick.Y = Math.Max(0, sv.VerticalOffset - Top());
        sv.PreviewDragOver += (_, e) =>
        {
            if (_dragging == null) return;
            double y = e.GetPosition(sv).Y, top = Math.Max(0, Top() - sv.VerticalOffset) + _palette.ActualHeight;
            if (y > sv.ViewportHeight - 44) sv.ScrollToVerticalOffset(sv.VerticalOffset + 14);
            else if (y > top && y < top + 32) sv.ScrollToVerticalOffset(sv.VerticalOffset - 14);
        };
    }

    // ---------------------------------------------------------------- shared look

    private static readonly Dictionary<Rarity, Brush> TileBg = new();
    private static readonly Dictionary<Rarity, Brush> TileEdge = new();
    private static readonly Brush Socket = Theme.Frozen(Color.FromRgb(0x0D, 0x0F, 0x12));
    private static readonly Brush SocketEdge = Theme.Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Track = Theme.Frozen(Color.FromArgb(0xC0, 0x0D, 0x0F, 0x12));
    private static readonly Brush BarFill = Theme.Frozen(Color.FromRgb(0xEE, 0xEF, 0xF1));
    private static readonly Brush Card = Theme.Frozen(Color.FromRgb(0x17, 0x19, 0x1D));
    private static readonly Brush CardReady = Theme.Frozen(Color.FromArgb(0xAA, 0xD4, 0xF5, 0x3C));
    private static readonly Brush Hl = Theme.Frozen(Color.FromArgb(0x30, 0xD4, 0xF5, 0x3C));
    private static readonly Brush PaletteEdge = Theme.Frozen(Color.FromRgb(0x4A, 0x4D, 0x52));   // solid: tables scroll under it
    private static readonly Brush Dark = Theme.Frozen(Color.FromRgb(0x10, 0x12, 0x14));

    /// <summary>A tile's background: plainly green, purple or gold, a little darker at the top like the game's slots.</summary>
    private static Brush Bg(Rarity r)
    {
        if (TileBg.TryGetValue(r, out var b)) return b;
        var (top, bottom) = r switch
        {
            Rarity.Uncommon => (Color.FromRgb(0x1E, 0x4A, 0x18), Color.FromRgb(0x46, 0xA4, 0x2C)),
            Rarity.Epic => (Color.FromRgb(0x3C, 0x20, 0x60), Color.FromRgb(0x92, 0x4C, 0xD6)),
            Rarity.Legendary => (Color.FromRgb(0x9A, 0x66, 0x0C), Color.FromRgb(0xFF, 0xC8, 0x3D)),
            _ => (Color.FromRgb(0x2A, 0x2E, 0x34), Color.FromRgb(0x4A, 0x50, 0x59)),
        };
        var g = new LinearGradientBrush(top, bottom, 90);
        g.Freeze();
        return TileBg[r] = g;
    }

    private static Brush Edge(Rarity r)
    {
        if (TileEdge.TryGetValue(r, out var b)) return b;
        var c = Theme.RarityColor(r);
        return TileEdge[r] = Theme.Frozen(c);
    }

    private static Border Highlight() => new()
    {
        BorderBrush = Theme.Lime, BorderThickness = new Thickness(3),
        Background = Hl, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
    };

    /// <summary>A flat button that looks the same in the app and in renders.</summary>
    private static Border Button(string text, Brush bg, Brush fg, Action click, double size = 13, Thickness? pad = null, string? tip = null, bool display = false)
    {
        var tb = new TextBlock { Text = text, FontSize = size, Foreground = fg, FontFamily = display ? Theme.Display : Theme.Body, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var b = new Border { Background = bg, Padding = pad ?? new Thickness(10, 4, 10, 5), Child = tb, Cursor = Cursors.Hand, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static readonly Brush ButtonSoft = Theme.Frozen(Color.FromRgb(0x2A, 0x2E, 0x34));

    // ---------------------------------------------------------------- top bar

    private UIElement TopBar()
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var harvest = Button("HARVESTED EVERYTHING", Theme.Lime, Brushes.Black, () => { FarmTimer.HarvestAll(F, Clock()); Edited(); },
            17, new Thickness(18, 9, 18, 10), "Press after you take every plant: all tables start growing again now.", display: true);
        g.Children.Add(harvest);

        var next = new StackPanel { Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        next.Children.Add(Theme.T("NEXT HARVEST", 12, Theme.Dim, true));
        _next.Margin = new Thickness(0, -3, 0, 0);
        next.Children.Add(_next);
        Grid.SetColumn(next, 1); g.Children.Add(next);

        var sum = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _counts.TextAlignment = TextAlignment.Right; _money.TextAlignment = TextAlignment.Right;
        sum.Children.Add(_counts); sum.Children.Add(_money);
        Grid.SetColumn(sum, 2); g.Children.Add(sum);
        return g;
    }

    // ---------------------------------------------------------------- palette

    private readonly List<(Border Box, Border Cell)> _paletteBoxes = new();
    private Border _eraser = new();
    private TextBlock _helpBeside = new();

    private static TextBlock Help(Thickness margin) => new()
    {
        Text = "Drag onto a hole, or onto a table's name to fill it all. Click a boost to change its colour. Right-click to clear.",
        FontSize = 13, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = margin,
    };

    private static Border Divider() => new() { Width = 1, Background = Theme.Line, Margin = new Thickness(6, 2, 6, 2) };

    private Border Palette()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in FarmEdit.PlantRarities)
        {
            var rr = r;
            row.Children.Add(PaletteTile(() => DrawnIcons.PlantOrCaptured(rr, out _), Bg(r), Edge(r), FarmEdit.Colour(r) switch { "gold" => "Gold", var c => char.ToUpper(c[0]) + c[1..] },
                () => new DragItem(true, rr, 0, null, 0), $"{FarmEdit.Colour(r)} plant: drag onto a hole, or onto a table's name to fill its empty holes"));
        }
        row.Children.Add(Divider());
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            row.Children.Add(PaletteTile(() => DrawnIcons.BoostOrCaptured(kk, out _), Bg(Rarity.Common), SocketEdge, FarmEdit.BoostShort[k],
                () => new DragItem(false, Rarity.Uncommon, kk, null, 0), $"{FarmEdit.BoostNames[k]}: drag onto a table's {FarmEdit.BoostShort[k].ToLowerInvariant()} socket. Click a socket to change its rarity."));
        }
        row.Children.Add(Divider());

        // The eraser: drop a plant or boost from a table here to take it out.
        var eraserHl = Highlight();
        var eraserInner = new Grid();
        var eraserStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        eraserStack.Children.Add(new Image { Source = DrawnIcons.Trash(), Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center });
        eraserStack.Children.Add(new TextBlock { Text = "Drop to clear", FontSize = 13, Foreground = Theme.Bad, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
        eraserInner.Children.Add(eraserStack); eraserInner.Children.Add(eraserHl);
        var eraser = _eraser = new Border
        {
            Width = _size.Palette + FarmLayout.EraserExtra, BorderThickness = new Thickness(1),
            BorderBrush = Theme.Frozen(Color.FromArgb(0x70, 0xFF, 0x6B, 0x5E)), Background = Theme.Frozen(Color.FromArgb(0x18, 0xFF, 0x6B, 0x5E)),
            Child = eraserInner, ToolTip = "Drag a plant or boost from a table here to take it out (or right-click it)",
        };
        MakeTarget(eraser, eraserHl, it => it.From != null, it =>
        {
            if (it.Plant) FarmEdit.Clear(it.From!, it.Index, Clock());
            else FarmEdit.SetBoost(it.From!, it.Boost, Rarity.Unknown);
        });
        row.Children.Add(eraser);

        var help = _helpBeside = Help(new Thickness(14, 0, 4, 0));
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(row);
        Grid.SetColumn(help, 1); g.Children.Add(help);
        return new Border { Background = Kit.CardBg, BorderBrush = PaletteEdge, BorderThickness = new Thickness(1), Padding = new Thickness(FarmLayout.PalettePad), Child = g };
    }

    private readonly List<(Image Img, Func<ImageSource> Src)> _paletteIcons = new();

    private static Image TileImage(double pad)
    {
        var img = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false, Margin = new Thickness(pad) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private Border PaletteTile(Func<ImageSource> icon, Brush bg, Brush edge, string label, Func<DragItem> make, string tip)
    {
        var img = TileImage(4);
        img.Source = icon();
        _paletteIcons.Add((img, icon));
        var box = new Border { Width = _size.Palette, Height = _size.Palette, Background = bg, BorderBrush = edge, BorderThickness = new Thickness(2), Child = img, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center };
        var sp = new StackPanel();
        sp.Children.Add(box);
        sp.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = Theme.Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        var tile = new Border { Width = _size.Palette + FarmLayout.PaletteGap, Background = Brushes.Transparent, Child = sp, Cursor = Cursors.SizeAll, ToolTip = tip };
        _paletteBoxes.Add((box, tile));
        MakeSource(tile, () => make(), () => icon(), null);
        return tile;
    }

    // ---------------------------------------------------------------- money settings

    private UIElement MoneyRow()
    {
        var p = new StackPanel();
        TextBox Box(double w) => new() { Width = w, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        TextBlock L(string s) => new() { Text = s, Foreground = Theme.Dim, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        _grow = Box(64); _bags = Box(52); _pu = Box(76); _pe = Box(76); _pl = Box(76);
        var r1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        r1.Children.Add(L("Grow time without boosts")); r1.Children.Add(_grow); r1.Children.Add(L("min")); _learned.VerticalAlignment = VerticalAlignment.Center; _learned.Margin = new Thickness(6, 0, 22, 0); r1.Children.Add(_learned);
        r1.Children.Add(Kit.Line(L("Bags per plant"), _bags));   // wraps together
        var r2 = new WrapPanel();
        r2.Children.Add(L("Bag price   green $")); r2.Children.Add(_pu);
        r2.Children.Add(L("  purple $")); r2.Children.Add(_pe);
        r2.Children.Add(L("  gold $")); r2.Children.Add(_pl);
        p.Children.Add(r1); p.Children.Add(r2);
        p.Children.Add(new TextBlock { Text = "Bag prices start at the wiki's base fence prices. Your fence bonus from Settings is added on top.", Foreground = Theme.Faint, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        foreach (var tb in new[] { _grow, _bags, _pu, _pe, _pl })
        {
            tb.LostKeyboardFocus += (_, _) => CommitMoney();
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitMoney(); e.Handled = true; } };
        }
        RefreshMoney();
        return p;
    }

    private static double? ParseNum(string s)
    {
        s = s.Trim().Replace("$", "").Replace(" ", "");
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
        return null;
    }

    private static long? ParseMoney(string s)
    {
        var d = new string(s.Where(char.IsDigit).ToArray());
        return d.Length is > 0 and < 12 ? long.Parse(d) : null;
    }

    private void CommitMoney()
    {
        bool changed = false;
        if (ParseNum(_grow.Text) is double g && g >= 1 && g <= 1000 && Math.Abs(g - ShownGrow()) > 0.01)
        {
            // The old "base cycle" box's value overrides GrowMinutes while it is set: a typed grow time replaces it.
            F.GrowMinutes = g; F.GrowMinutesLearned = false; F.BaseCycleMinutes.Remove(Rarity.Unknown); changed = true;
        }
        if (ParseNum(_bags.Text) is double b && b > 0 && b <= 50 && Math.Abs(b - F.BagsPerHarvest) > 0.001) { F.BagsPerHarvest = b; changed = true; }
        foreach (var (box, r) in new[] { (_pu, Rarity.Uncommon), (_pe, Rarity.Epic), (_pl, Rarity.Legendary) })
            if (ParseMoney(box.Text) is long v && v != F.BagPrice.GetValueOrDefault(r)) { F.BagPrice[r] = v; changed = true; }
        if (changed) Edited();
        RefreshMoney(force: true);
    }

    /// <summary>The base grow time the timer really uses: the legacy "base cycle" value while it is still set.</summary>
    private double ShownGrow() => F.BaseCycleMinutes.TryGetValue(Rarity.Unknown, out var b) && b > 0 ? b : F.GrowMinutes;

    private void RefreshMoney(bool force = false)
    {
        void Set(TextBox b, string v) { if (force || !b.IsKeyboardFocusWithin) b.Text = v; }
        Set(_grow, ShownGrow().ToString("0.#", CultureInfo.CurrentCulture));
        Set(_bags, F.BagsPerHarvest.ToString("0.#", CultureInfo.CurrentCulture));
        Set(_pu, F.BagPrice.GetValueOrDefault(Rarity.Uncommon).ToString());
        Set(_pe, F.BagPrice.GetValueOrDefault(Rarity.Epic).ToString());
        Set(_pl, F.BagPrice.GetValueOrDefault(Rarity.Legendary).ToString());
        _learned.Text = F.GrowMinutesLearned && !F.BaseCycleMinutes.ContainsKey(Rarity.Unknown) ? "(learned from your screen)" : "";
    }

    // ---------------------------------------------------------------- refresh

    private void Edited()
    {
        RefreshAll();
        _s.NotifyChanged();
    }

    /// <summary>Re-reads the whole farm into the existing controls; rebuilds the map only when tables were added or removed.</summary>
    internal void RefreshAll()
    {
        if (!_cards.Select(c => c.T).SequenceEqual(F.Tables.Take(6))) { RebuildMap(); return; }
        var now = Clock();
        foreach (var c in _cards) c.Update(now);
        foreach (var (img, src) in _paletteIcons) img.Source = src();
        _needs.Text = FarmEdit.NeedsText(F);
        TickTop(now);
    }

    private void RebuildMap()
    {
        _map.Children.Clear(); _addBar.Child = null; _add = null; _cards.Clear();
        foreach (var t in F.Tables.Take(6))
        {
            FarmTimer.Normalize(t);
            var c = new TableCard(this, t);
            _cards.Add(c); c.Resize(_size); c.SetAdvanced(_advanced); _map.Children.Add(c.Root);
        }
        if (F.Tables.Count < Math.Min(6, F.MaxTables))
        {
            var add = _add = new Border
            {
                Margin = new Thickness(FarmLayout.CardMargin), MinHeight = 64, BorderThickness = new Thickness(FarmLayout.CardBorder),
                BorderBrush = Theme.Frozen(Color.FromArgb(0x55, 0xD4, 0xF5, 0x3C)), Background = Theme.Frozen(Color.FromArgb(0x0C, 0xD4, 0xF5, 0x3C)), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "+ Add table", FontSize = 21, FontFamily = Theme.Display, Foreground = Theme.Lime, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                ToolTip = $"{F.Tables.Count} of {F.MaxTables} tables",
            };
            add.MouseLeftButtonUp += (_, _) => { if (FarmEdit.AddTable(F) != null) Edited(); };
            PlaceAdd();
        }
        RefreshAll();
    }

    private Border? _add;
    private readonly Border _addBar = new() { Margin = new Thickness(-FarmLayout.CardMargin, 0, -FarmLayout.CardMargin, 0) };

    /// <summary>"+ Add table" fills the free spot beside the last table, or is a slim bar under them when every row is full.</summary>
    private void PlaceAdd()
    {
        if (_add == null) return;
        bool bar = _cards.Count > 0 && _cards.Count % _size.Columns == 0;
        if (bar == ReferenceEquals(_addBar.Child, _add) && (bar || _map.Children.Contains(_add))) return;
        _map.Children.Remove(_add); _addBar.Child = null;
        if (bar) _addBar.Child = _add; else _map.Children.Add(_add);
    }

    private void Tick()
    {
        var now = Clock();
        foreach (var c in _cards) c.Tick(now);
        TickTop(now);
    }

    private void TickTop(DateTime now)
    {
        var left = FarmTimer.NextReady(F, now);
        _next.Text = left is not TimeSpan l ? "not timed" : l <= TimeSpan.Zero ? "READY" : Fmt.Span(l);
        _next.Foreground = left is TimeSpan l2 && l2 <= TimeSpan.Zero ? Theme.Lime : left == null ? Theme.Faint : Theme.Text;
        _counts.Text = FarmEdit.CountsText(F);
        _money.Text = FarmEdit.MoneyText(F, 1 + _s.Settings.FenceBonusPercent / 100.0);
    }

    // ---------------------------------------------------------------- drag and drop

    private void MakeSource(FrameworkElement e, Func<DragItem?> make, Func<ImageSource?> icon, Action? click)
    {
        Point? down = null;
        e.MouseLeftButtonDown += (_, a) => { down = a.GetPosition(this); e.CaptureMouse(); a.Handled = true; };
        e.MouseMove += (_, a) =>
        {
            if (down is not Point d || a.LeftButton != MouseButtonState.Pressed) return;
            var p = a.GetPosition(this);
            if (Math.Abs(p.X - d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            down = null;
            e.ReleaseMouseCapture();
            if (make() is DragItem item) StartDrag(e, item, icon());
        };
        e.MouseLeftButtonUp += (_, a) =>
        {
            if (down == null) return;
            down = null; e.ReleaseMouseCapture(); a.Handled = true;
            click?.Invoke();
        };
        e.LostMouseCapture += (_, _) => down = null;
    }

    private void StartDrag(FrameworkElement source, DragItem item, ImageSource? icon)
    {
        _dragging = item;
        var r = item.Plant ? item.Rarity : item.From != null ? FarmEdit.BoostShown(item.From, item.Boost) : Rarity.Common;
        _ghostImg.Source = icon; _ghostBox.Background = Bg(r); _ghostBox.BorderBrush = item.Plant ? Edge(r) : SocketEdge;
        GiveFeedbackEventHandler fb = (_, _) => MoveGhost();
        source.GiveFeedback += fb;
        try
        {
            MoveGhost();
            _ghost.IsOpen = true;
            DragDrop.DoDragDrop(source, new DataObject(DragFormat, "1"), DragDropEffects.Move | DragDropEffects.Copy);
        }
        catch (Exception ex) { Log.Write("farm drag: " + ex.Message); }
        finally
        {
            source.GiveFeedback -= fb;
            _ghost.IsOpen = false; _ghostImg.Source = null;
            _dragging = null;
        }
    }

    private void MoveGhost()
    {
        if (!Native.CursorVisible(out var pos)) return;
        var src = PresentationSource.FromVisual(this);
        var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var p = m.Transform(new Point(pos.X, pos.Y));
        _ghost.HorizontalOffset = p.X + 14; _ghost.VerticalOffset = p.Y + 12;
    }

    private void MakeTarget(FrameworkElement target, Border hl, Func<DragItem, bool> accepts, Action<DragItem> drop)
    {
        target.AllowDrop = true;
        void Over(object _, DragEventArgs e)
        {
            bool ok = _dragging is DragItem it && e.Data.GetDataPresent(DragFormat) && accepts(it);
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            hl.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            e.Handled = true;
        }
        target.DragEnter += Over;
        target.DragOver += Over;
        target.DragLeave += (_, e) => { hl.Visibility = Visibility.Collapsed; e.Handled = true; };
        target.Drop += (_, e) =>
        {
            hl.Visibility = Visibility.Collapsed;
            e.Handled = true;
            if (_dragging is not DragItem it || !accepts(it)) return;
            try { drop(it); } catch (Exception ex) { Log.Write("farm drop: " + ex.Message); }
            Edited();
        };
    }

    // ---------------------------------------------------------------- one grow table

    private sealed class TableCard
    {
        public readonly FarmTable T;
        public readonly Border Root;
        private readonly FarmEditor _e;
        private readonly Border[] _holes = new Border[6];
        private readonly Image[] _plantImg = new Image[6];
        private readonly Border[] _track = new Border[6];
        private readonly Border[] _fill = new Border[6];
        private readonly Border[] _sockets = new Border[3];
        private readonly Image[] _boostImg = new Image[3];
        private readonly TextBlock[] _pct = new TextBlock[3];
        private readonly TextBox[] _pctBox = new TextBox[3];
        private readonly TextBlock _name, _count, _timer, _cycle, _speed;
        private readonly TextBox _nameBox;
        private readonly Border _remove, _harvested;
        private readonly DispatcherTimer _removeArm = new() { Interval = TimeSpan.FromSeconds(3) };
        private bool _armed;

        public TableCard(FarmEditor e, FarmTable t)
        {
            _e = e; T = t;
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header: name (drop a plant here to fill the table), plant count, remove.
            var header = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 8), ToolTip = "Drop a plant here to fill every empty hole. Double-click the name to rename." };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _name = new TextBlock { FontSize = 21, FontFamily = Theme.Display, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 2, 0, 3) };
            _nameBox = new TextBox { Visibility = Visibility.Collapsed, FontSize = 15 };
            var nameHost = new Grid(); nameHost.Children.Add(_name); nameHost.Children.Add(_nameBox);
            _count = new TextBlock { FontSize = 15, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 4, 0) };
            Grid.SetColumn(_count, 1);
            _remove = Button("✕", Brushes.Transparent, Theme.Faint, Remove, 14, new Thickness(7, 2, 7, 3), "Remove this table");
            Grid.SetColumn(_remove, 2);
            var headerHl = Highlight(); Grid.SetColumnSpan(headerHl, 3);
            header.Children.Add(nameHost); header.Children.Add(_count); header.Children.Add(_remove); header.Children.Add(headerHl);
            e.MakeTarget(header, headerHl, it => it.Plant, it => FarmEdit.Fill(T, it.Rarity, e.Clock()));
            _name.MouseLeftButtonDown += (_, a) => { if (a.ClickCount == 2) { StartRename(); a.Handled = true; } };
            _nameBox.KeyDown += (_, a) => { if (a.Key == Key.Enter) { EndRename(true); a.Handled = true; } else if (a.Key == Key.Escape) { EndRename(false); a.Handled = true; } };
            _nameBox.LostKeyboardFocus += (_, _) => EndRename(true);
            _removeArm.Tick += (_, _) => Disarm();
            grid.Children.Add(header);

            // Body: the 3 x 2 holes, with a boost socket under each column.
            var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var holes = new UniformGrid { Columns = 3, Rows = 2 };
            for (int i = 0; i < 6; i++) holes.Children.Add(Hole(i));
            body.Children.Add(new Border { Background = Dark, Padding = new Thickness(FarmLayout.FramePad), Child = holes });
            _speed = new TextBlock { FontSize = 14, Foreground = Theme.Dim, FontFamily = Theme.Display, Margin = new Thickness(4, 9, 0, 5) };
            body.Children.Add(_speed);
            var srow = new UniformGrid { Columns = 3, Rows = 1, Margin = new Thickness(FarmLayout.FramePad, 0, FarmLayout.FramePad, 0) };
            for (int k = 0; k < 3; k++) srow.Children.Add(SocketColumn(k));
            body.Children.Add(srow);
            Grid.SetRow(body, 1); grid.Children.Add(body);

            // Footer: timer and the per-table harvest button.
            var foot = new Grid { Margin = new Thickness(4, 8, 3, 0), MinHeight = 40 };
            foot.ColumnDefinitions.Add(new ColumnDefinition());
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _timer = new TextBlock { FontSize = 20, FontFamily = Theme.Display };
            _cycle = new TextBlock { FontSize = 13, Foreground = Theme.Dim };
            var times = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            times.Children.Add(_timer); times.Children.Add(_cycle);
            foot.Children.Add(times);
            var harvested = _harvested = Button("Harvested", ButtonSoft, Theme.Text, () => { FarmTimer.HarvestTable(e.F, T, e.Clock()); e.Edited(); }, 14.5,
                new Thickness(12, 7, 12, 8), "Press after you take this table's plants: it starts growing again now.");
            Grid.SetColumn(harvested, 1); foot.Children.Add(harvested);
            Grid.SetRow(foot, 2); grid.Children.Add(foot);

            Root = new Border
            {
                Margin = new Thickness(FarmLayout.CardMargin), Padding = new Thickness(FarmLayout.CardPad, 8, FarmLayout.CardPad, 10),
                Background = Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(FarmLayout.CardBorder), Child = grid,
            };
        }

        /// <summary>Sets every tile to the editor's current tile size.</summary>
        public void Resize(FarmLayout z)
        {
            foreach (var h in _holes) h.Width = h.Height = z.Hole;
            foreach (var x in _sockets) x.Width = x.Height = z.Socket;
        }

        public IEnumerable<Border> Tiles => _holes.Concat(_sockets);

        public void Look(Action<FrameworkElement, string, double> look)
        {
            look(Root, T.Name, 0);
            foreach (var h in _holes) look(h, T.Name + " hole", 0);
            foreach (var x in _sockets) look(x, T.Name + " socket", 0);
            look(_remove, T.Name + " remove", 0); look(_timer, T.Name + " timer", 0); look(_harvested, T.Name + " button", 0);
        }

        private Border Hole(int i)
        {
            var img = TileImage(4);
            // The fill stretches over the whole track and is scaled down to the progress, so it fits any tile size.
            var fill = new Border { Background = BarFill, RenderTransform = new ScaleTransform(0, 1) };
            var track = new Border { Height = 6, VerticalAlignment = VerticalAlignment.Bottom, Background = Track, Child = fill, IsHitTestVisible = false };
            var hl = Highlight();
            var g = new Grid { ClipToBounds = true };
            g.Children.Add(img); g.Children.Add(track); g.Children.Add(hl);
            var hole = new Border { Margin = new Thickness(FarmLayout.HoleGap), BorderThickness = new Thickness(2), Child = g, Cursor = Cursors.Hand };
            _holes[i] = hole; _plantImg[i] = img; _track[i] = track; _fill[i] = fill;
            _e.MakeSource(hole, () => T.Slots[i] == Rarity.Unknown ? null : new DragItem(true, T.Slots[i], 0, T, i), () => _plantImg[i].Source, null);
            _e.MakeTarget(hole, hl, it => it.Plant && !(ReferenceEquals(it.From, T) && it.Index == i), it =>
            {
                if (it.From == null) FarmEdit.Plant(T, i, it.Rarity, _e.Clock());
                else FarmEdit.Move(it.From, it.Index, T, i);
            });
            hole.MouseRightButtonUp += (_, a) => { if (T.Slots[i] != Rarity.Unknown) { FarmEdit.Clear(T, i, _e.Clock()); _e.Edited(); } a.Handled = true; };
            return hole;
        }

        private StackPanel SocketColumn(int k)
        {
            var img = TileImage(3);
            var hl = Highlight();
            var g = new Grid { ClipToBounds = true };
            g.Children.Add(img); g.Children.Add(hl);
            var sock = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(2), Child = g, Cursor = Cursors.Hand,
                ToolTip = $"{FarmEdit.BoostNames[k]}: drag one here. Click to change its rarity, right-click to remove.",
            };
            _sockets[k] = sock; _boostImg[k] = img;
            _e.MakeSource(sock, () => FarmEdit.Installed(T, k) ? new DragItem(false, FarmEdit.BoostShown(T, k), k, T, 0) : null, () => _boostImg[k].Source,
                () => { FarmEdit.CycleBoost(T, k); _e.Edited(); });
            _e.MakeTarget(sock, hl, it => !it.Plant && it.Boost == k && !ReferenceEquals(it.From, T), it =>
            {
                if (it.From == null) { if (!FarmEdit.Installed(T, k)) FarmEdit.SetBoost(T, k, Rarity.Uncommon); }
                else FarmEdit.MoveBoost(it.From, T, k);
            });
            sock.MouseRightButtonUp += (_, a) => { if (FarmEdit.Installed(T, k)) { FarmEdit.SetBoost(T, k, Rarity.Unknown); _e.Edited(); } a.Handled = true; };

            var pct = new TextBlock { FontSize = 14.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.IBeam, Background = Brushes.Transparent, ToolTip = "Click to type this boost's speed %" };
            var box = new TextBox { Visibility = Visibility.Collapsed, FontSize = 14, Width = 54, Height = 25, Padding = new Thickness(1, 0, 1, 0), MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            _pct[k] = pct; _pctBox[k] = box;
            pct.MouseLeftButtonUp += (_, a) =>
            {
                if (!_e._advanced) return;
                box.Text = FarmEdit.Percent(T, k).ToString();
                pct.Visibility = Visibility.Collapsed; box.Visibility = Visibility.Visible;
                box.Focus(); box.SelectAll(); a.Handled = true;
            };
            void Commit(bool save)
            {
                if (box.Visibility != Visibility.Visible) return;
                box.Visibility = Visibility.Collapsed; pct.Visibility = Visibility.Visible;
                if (!save) return;
                var d = new string(box.Text.Where(char.IsDigit).ToArray());
                int? v = d.Length is > 0 and < 4 ? int.Parse(d) : null;
                if (v != FarmEdit.Percent(T, k) || d.Length == 0) { FarmEdit.SetPercent(T, k, v); _e.Edited(); }
            }
            box.KeyDown += (_, a) => { if (a.Key == Key.Enter) { Commit(true); a.Handled = true; } else if (a.Key == Key.Escape) { Commit(false); a.Handled = true; } };
            box.LostKeyboardFocus += (_, _) => Commit(true);
            var pg = new Grid { Height = 25 };
            pg.Children.Add(pct); pg.Children.Add(box);

            var col = new StackPanel();
            col.Children.Add(sock); col.Children.Add(pg);
            return col;
        }

        public void Update(DateTime now)
        {
            FarmTimer.Normalize(T);
            _name.Text = T.Name;
            _count.Text = $"{T.Planted}/6";
            for (int i = 0; i < 6; i++)
            {
                var r = T.Slots[i];
                var h = _holes[i];
                if (r == Rarity.Unknown)
                {
                    h.Background = Socket; h.BorderBrush = SocketEdge;
                    _plantImg[i].Source = null;
                    h.ToolTip = "Empty hole: drag a plant here";
                }
                else
                {
                    _plantImg[i].Source = DrawnIcons.PlantOrCaptured(r, out _);
                    h.Background = Bg(r); h.BorderBrush = Edge(r);
                    h.ToolTip = $"{char.ToUpper(FarmEdit.Colour(r)[0])}{FarmEdit.Colour(r)[1..]} plant. Drag to move, right-click to clear.";
                }
            }
            for (int k = 0; k < 3; k++)
            {
                var r = FarmEdit.BoostShown(T, k);
                bool on = r != Rarity.Unknown;
                _boostImg[k].Source = DrawnIcons.BoostOrCaptured(k, out _);
                _boostImg[k].Opacity = on ? 1 : 0.22;
                _sockets[k].Background = on ? Bg(r) : Socket;
                _sockets[k].BorderBrush = on ? Edge(r) : SocketEdge;
                int p = FarmEdit.Percent(T, k);
                _pct[k].Text = $"+{p}%";
                _pct[k].Foreground = !on ? Theme.Faint : T.BoostPercent[k] != null ? Theme.Lime : Theme.Dim;
            }
            _speed.Text = $"BOOSTS  +{T.SpeedBonus * 100:0}%";
            Tick(now);
        }

        public void SetAdvanced(bool on)
        {
            foreach (var pct in _pct) { if (pct == null) continue; pct.Cursor = on ? Cursors.IBeam : null; pct.ToolTip = on ? "Click to type this boost's speed %" : null; }
        }

        public void Tick(DateTime now)
        {
            for (int i = 0; i < 6; i++)
            {
                var p = FarmTimer.SlotProgress(_e.F, T, i, now);
                _track[i].Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
                ((ScaleTransform)_fill[i].RenderTransform).ScaleX = Math.Clamp(p ?? 0, 0, 1);
                _fill[i].Background = p >= 1 ? Theme.Lime : BarFill;
                if (T.Slots[i] != Rarity.Unknown) _plantImg[i].Source = DrawnIcons.PlantOrCaptured(T.Slots[i], out _, p >= 1);
            }
            var (text, ready, timed) = FarmEdit.TimerText(_e.F, T, now);
            // "not timed: press Harvested" goes on two lines, like the time and its cycle.
            var parts = text.Split(": ", 2);
            _timer.Text = parts[0];
            _cycle.Text = parts.Length > 1 ? parts[1] : timed ? $"{FarmEdit.Short(FarmTimer.Cycle(_e.F, T))} cycle" : "";
            _cycle.Visibility = _cycle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _timer.Foreground = ready ? Theme.Lime : timed ? Theme.Text : Theme.Faint;
            Root.BorderBrush = ready ? CardReady : Theme.Line;
        }

        private void StartRename()
        {
            _nameBox.Text = T.Name;
            _name.Visibility = Visibility.Collapsed; _nameBox.Visibility = Visibility.Visible;
            _nameBox.Focus(); _nameBox.SelectAll();
        }

        private void EndRename(bool save)
        {
            if (_nameBox.Visibility != Visibility.Visible) return;
            _nameBox.Visibility = Visibility.Collapsed; _name.Visibility = Visibility.Visible;
            var n = _nameBox.Text.Trim();
            if (save && n.Length > 0 && n != T.Name) { T.Name = n.Length > 24 ? n[..24] : n; T.Manual = true; _e.Edited(); }
        }

        /// <summary>First click arms (shows "Remove?"), a second click within 3 s removes the table.</summary>
        private void Remove()
        {
            if (!_armed)
            {
                _armed = true;
                ((TextBlock)_remove.Child).Text = "Remove?";
                ((TextBlock)_remove.Child).Foreground = Theme.Bad;
                _removeArm.Start();
                return;
            }
            Disarm();
            FarmEdit.RemoveTable(_e.F, T);
            _e.Edited();
        }

        private void Disarm()
        {
            _removeArm.Stop(); _armed = false;
            ((TextBlock)_remove.Child).Text = "✕";
            ((TextBlock)_remove.Child).Foreground = Theme.Faint;
        }
    }
}
