using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

public static class Theme
{
    public static readonly FontFamily Display = new("Bahnschrift SemiBold SemiCondensed, Bahnschrift, Segoe UI");
    public static readonly FontFamily Body = new("Bahnschrift, Segoe UI");

    public static readonly Brush Panel = Frozen(Color.FromArgb(0xEB, 0x14, 0x16, 0x1A));
    public static readonly Brush PanelSoft = Frozen(Color.FromArgb(0xD9, 0x14, 0x16, 0x1A));
    public static readonly Brush Line = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Text = Frozen(Color.FromRgb(0xEE, 0xEF, 0xF1));
    public static readonly Brush Dim = Frozen(Color.FromRgb(0x9A, 0xA0, 0xA8));
    public static readonly Brush Faint = Frozen(Color.FromRgb(0x6B, 0x71, 0x79));
    public static readonly Brush Lime = Frozen(Color.FromRgb(0xD4, 0xF5, 0x3C));     // the game's own accent
    public static readonly Brush Good = Frozen(Color.FromRgb(0x7D, 0xE0, 0x6A));
    public static readonly Brush Bad = Frozen(Color.FromRgb(0xFF, 0x6B, 0x5E));
    public static readonly Brush Gold = Frozen(Color.FromRgb(0xF2, 0xB6, 0x3A));

    // Drawn over the game: near-solid, square, 1 px edges.
    public static readonly Brush HudPanel = Frozen(Color.FromArgb(0xF0, 0x12, 0x14, 0x17));
    public static readonly Brush HudEdge = Frozen(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
    public static readonly Brush OnLime = Frozen(Color.FromRgb(0x14, 0x18, 0x06));   // text on a solid lime block

    public static Color RarityColor(Rarity r) => r switch
    {
        Rarity.Common => Color.FromRgb(0xB0, 0xB4, 0xBA),
        Rarity.Uncommon => Color.FromRgb(0x67, 0xF8, 0x35),
        Rarity.Rare => Color.FromRgb(0x4D, 0xA6, 0xFF),
        Rarity.Epic => Color.FromRgb(0xB9, 0x6B, 0xFF),
        Rarity.Legendary => Color.FromRgb(0xF7, 0xB2, 0x2E),
        Rarity.Exotic => Color.FromRgb(0xFF, 0x5A, 0x4E),
        _ => Color.FromRgb(0x80, 0x86, 0x8E),
    };

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static TextBlock T(string s, double size = 13, Brush? fg = null, bool display = false, FontWeight? w = null) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? Text, FontFamily = display ? Display : Body,
        FontWeight = w ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
    };

    public static Border Chip(string s, Color c, bool filled = false, bool square = false) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(filled ? (byte)0x55 : (byte)0x22, c.R, c.G, c.B)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, c.R, c.G, c.B)),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(square ? 0 : 3),
        Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 4, 4),
        Child = new TextBlock { Text = s, FontSize = 11.5, FontFamily = Body, Foreground = new SolidColorBrush(Color.FromRgb((byte)((c.R + 255 * 2) / 3), (byte)((c.G + 255 * 2) / 3), (byte)((c.B + 255 * 2) / 3))) },
    };

    public static Border Rule() => new() { Height = 1, Background = Line, Margin = new Thickness(0, 7, 0, 7) };

    public static Grid KeyValue(string k, string v, Brush? vb = null)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var a = T(k, 12.5, Dim); var b = T(v, 13, vb ?? Text, w: FontWeights.SemiBold);
        Grid.SetColumn(b, 1); g.Children.Add(a); g.Children.Add(b);
        return g;
    }
}
