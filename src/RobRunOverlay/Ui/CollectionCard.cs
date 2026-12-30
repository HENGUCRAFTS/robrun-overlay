using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>The collection shopping list on the HUD: what the sets you are collecting still need.</summary>
public static class CollectionCard
{
    /// <summary>Card width (the farm panel's, they stack) and the tallest it gets, at 1080p. The game's own chat starts below that.</summary>
    public const double Width = 276, MaxHeight = 440;
    private const double HeadH = 27, DoneH = 21, LineH = 24, Edge = 1;
    /// <summary>Row heights: roomy, or tight when the four sets the game gives you (14 items) would not fit otherwise.</summary>
    private static (double Set, double Row) Rows(bool tight) => tight ? (20, 23) : (23, 34);

    private static readonly Brush HeadBg = Theme.Frozen(Color.FromArgb(0xF0, 0x0E, 0x10, 0x13));
    private static readonly Brush SetBg = Theme.Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TileBg = Theme.Frozen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TileEmpty = Theme.Frozen(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Quiet = Theme.Frozen(Color.FromRgb(0xB4, 0xBA, 0xC2));   // Theme.Dim is too dark over a bright scene

    /// <summary>One set on the list: what is still missing, then what is done (only when there is room for it).</summary>
    internal sealed record Block(CollectionSet Set, List<SetItem> Missing, List<SetItem> Done);

    /// <summary>What goes on the list: the sets with their rows, how many missing items did not fit, and the finished sets per tier.</summary>
    internal sealed record Plan(List<Block> Blocks, int More, List<(string Label, int Count)> Complete, bool Tight = false);

    internal static Plan Layout(Store s)
    {
        var sets = s.Sets.Where(x => x.Active && x.Items.Count > 0 && s.Settings.TierOn(x.Tier)).ToList();
        var complete = sets.Where(x => x.Complete()).OrderBy(x => x.TierOrder()).GroupBy(x => x.Label()).Select(g => (g.Key, g.Count())).ToList();
        // Best paid tier first, and in a tier the set closest to done.
        var open = sets.Where(x => !x.Complete()).OrderBy(x => x.TierOrder()).ThenByDescending(x => x.Have() / (double)x.Need())
                       .Select(x => new Block(x, x.Items.Where(i => !i.Done()).ToList(), x.Items.Where(i => i.Done()).ToList())).ToList();

        if (complete.Count > 4) complete = complete.Take(4).ToList();   // only a pile of the player's own sets gets here
        double room = MaxHeight - Edge * 2 - HeadH - complete.Count * LineH;
        int total = open.Sum(b => b.Missing.Count);
        double All(bool t) => open.Sum(b => Rows(t).Set + b.Missing.Count * Rows(t).Row);
        bool tight = All(false) > room;
        var (SetH, RowH) = Rows(tight);
        if (All(tight) > room) room -= LineH;   // the "+N more" line
        var blocks = new List<Block>();
        foreach (var b in open)
        {
            int fit = (int)Math.Floor((room - SetH) / RowH);
            if (fit < 1) break;
            var rows = b.Missing.Take(fit).ToList();
            blocks.Add(new Block(b.Set, rows, new()));
            room -= SetH + rows.Count * RowH;
            if (rows.Count < b.Missing.Count) break;
        }
        int more = total - blocks.Sum(b => b.Missing.Count);
        // Ticked items are nice to see, but never at the cost of something still missing.
        if (more == 0)
            for (int i = 0; i < blocks.Count; i++)
            {
                var done = open[i].Done.Take((int)Math.Max(0, Math.Floor(room / DoneH))).ToList();
                blocks[i] = blocks[i] with { Done = done };
                room -= done.Count * DoneH;
            }
        return new Plan(blocks, more, complete, tight);
    }

    /// <summary>Null when the list is off, or nothing is being collected in the tiers that are switched on.</summary>
    public static FrameworkElement? View(Store s)
    {
        if (!s.Settings.ShowCollections) return null;
        var plan = Layout(s);
        if (plan.Blocks.Count == 0 && plan.Complete.Count == 0) return null;

        var p = new StackPanel();
        p.Children.Add(new Border
        {
            Height = HeadH, Background = HeadBg, Padding = new Thickness(9, 0, 9, 0),
            Child = Line("COLLECTIONS", 13.5, Theme.Lime, display: true),
        });
        foreach (var b in plan.Blocks)
        {
            p.Children.Add(SetHeader(b.Set, Rows(plan.Tight).Set));
            foreach (var it in b.Missing) p.Children.Add(MissingRow(it, plan.Tight));
            foreach (var it in b.Done) p.Children.Add(DoneRow(it, plan.Tight));
        }
        if (plan.More > 0) p.Children.Add(Foot(Line($"+{plan.More} more", 12.5, Quiet)));
        foreach (var (label, count) in plan.Complete) p.Children.Add(Foot(CompleteLine(label, count)));

        // Flush against the left edge of the screen: a lime strip there, thin lines on the other sides.
        var body = new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, Edge, Edge, Edge), Child = p };
        var strip = new Border { Width = 3, Background = Theme.Lime };
        DockPanel.SetDock(strip, Dock.Left);
        return new Border
        {
            Width = Width, Background = Theme.HudPanel, SnapsToDevicePixels = true, UseLayoutRounding = true,
            Child = new DockPanel { Children = { strip, body } },
        };
    }

    public static Color TierColor(string tier) => tier switch
    {
        "Unique" => Theme.RarityColor(Rarity.Legendary),
        "Special" => Theme.RarityColor(Rarity.Epic),
        "Uncommon" => Theme.RarityColor(Rarity.Uncommon),
        "Basic" => Color.FromRgb(0xC8, 0xCC, 0xD2),
        _ => ((SolidColorBrush)Theme.Lime).Color,
    };

    /// <summary>An item's picture on a square tile. Until its picture is known: an empty tile with the first letter.</summary>
    internal static FrameworkElement Tile(string name, double size)
    {
        var img = Icons.Item(name);
        UIElement inner;
        if (img != null)
        {
            var i = new Image { Source = img, Stretch = Stretch.Uniform, Margin = new Thickness(1) };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            inner = i;
        }
        else
            inner = new TextBlock
            {
                Text = name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != 0 ? char.ToUpperInvariant(c).ToString() : "?",
                FontSize = size * 0.45, FontFamily = Theme.Display, Foreground = Theme.Dim,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        return new Border
        {
            Width = size, Height = size, Background = img != null ? TileBg : TileEmpty, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Child = inner,
        };
    }

    private static UIElement SetHeader(CollectionSet set, double height)
    {
        var t = new TextBlock { FontSize = 12.5, FontFamily = Theme.Display, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.Inlines.Add(new System.Windows.Documents.Run(set.Label().ToUpperInvariant()) { Foreground = Theme.Frozen(TierColor(set.Tier)) });
        if (set.Payout > 0) t.Inlines.Add(new System.Windows.Documents.Run("  " + Fmt.Money(set.Payout)) { Foreground = Quiet });
        return new Border { Height = height, Background = SetBg, Padding = new Thickness(9, 0, 9, 0), Child = t };
    }

    private static UIElement MissingRow(SetItem it, bool tight)
    {
        var count = Line($"{it.Have}/{it.Need()}", tight ? 14 : 16, it.Have > 0 ? Theme.Lime : Theme.Text, display: true);
        count.Margin = new Thickness(8, 0, 0, 0);
        // Long names get a second line: two "Professional Gun ..." items have to be told apart.
        var name = Line(it.Name, tight ? 12.5 : 13, Theme.Text);
        if (!tight) { name.TextWrapping = TextWrapping.Wrap; name.LineHeight = 15; name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; name.MaxHeight = 30; }
        name.Margin = new Thickness(9, 0, 0, 0);
        return Row(Rows(tight).Row, Tile(it.Name, tight ? 21 : 30), name, count);
    }

    private static UIElement DoneRow(SetItem it, bool tight)
    {
        var tick = Line("✓", 12.5, Theme.Good);
        tick.Width = tight ? 21 : 30; tick.TextAlignment = TextAlignment.Center;
        var name = Line(it.Name, 12, Theme.Dim);
        name.TextDecorations = TextDecorations.Strikethrough;
        name.Margin = new Thickness(9, 0, 0, 0);
        var count = Line($"{it.Have}/{it.Need()}", 12, Theme.Dim);
        count.Margin = new Thickness(8, 0, 0, 0);
        return Row(DoneH, tick, name, count);
    }

    private static UIElement CompleteLine(string label, int count)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var tick = Line("✓", 13, Theme.Good); tick.Margin = new Thickness(0, 0, 7, 0);
        line.Children.Add(tick);
        line.Children.Add(Line(count == 1 ? $"{label} set complete" : $"{count} {label} sets complete", 13, Theme.Good, display: true));
        return line;
    }

    private static Border Foot(UIElement e) => new() { Height = LineH, Padding = new Thickness(9, 0, 9, 0), BorderBrush = SetBg, BorderThickness = new Thickness(0, 1, 0, 0), Child = e };

    private static Grid Row(double height, UIElement left, UIElement name, UIElement right)
    {
        var g = new Grid { Height = height, Margin = new Thickness(6, 0, 9, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(name, 1); Grid.SetColumn(right, 2);
        g.Children.Add(left); g.Children.Add(name); g.Children.Add(right);
        return g;
    }

    private static TextBlock Line(string s, double size, Brush fg, bool display = false) => new()
    {
        Text = s, FontSize = size, Foreground = fg, FontFamily = display ? Theme.Display : Theme.Body,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };
}
