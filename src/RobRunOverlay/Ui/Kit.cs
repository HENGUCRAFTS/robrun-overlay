using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace RobRunOverlay.Ui;

/// <summary>A sliding on/off switch: click it, or focus it and press Space.</summary>
public sealed class Toggle : Border
{
    private static readonly Brush OffTrack = Theme.Frozen(Color.FromRgb(0x3A, 0x3F, 0x46));
    private static readonly Brush OnKnob = Theme.Frozen(Color.FromRgb(0x14, 0x16, 0x1A));
    private static readonly Brush OffKnob = Theme.Frozen(Color.FromRgb(0xC8, 0xCC, 0xD2));
    private readonly Ellipse _knob = new() { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _slide = new();
    private readonly SolidColorBrush _track = new(Color.FromRgb(0x3A, 0x3F, 0x46));
    private bool _on;

    public event Action<bool>? Toggled;

    public Toggle(bool on)
    {
        Width = 42; Height = 24; CornerRadius = new CornerRadius(12);
        Background = _track; Cursor = Cursors.Hand; Focusable = true; FocusVisualStyle = null;
        VerticalAlignment = VerticalAlignment.Center;
        _knob.RenderTransform = _slide;
        _knob.Margin = new Thickness(4, 0, 0, 0);
        Child = _knob;
        Set(on, animate: false);
        MouseLeftButtonUp += (_, e) => { Flip(); e.Handled = true; };
        KeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { Flip(); e.Handled = true; } };
        GotKeyboardFocus += (_, _) => { BorderBrush = Theme.Lime; BorderThickness = new Thickness(1); };
        LostKeyboardFocus += (_, _) => BorderThickness = new Thickness(0);
    }

    public bool IsOn { get => _on; set => Set(value, animate: true); }

    public void Flip() { Set(!_on, animate: true); Toggled?.Invoke(_on); }

    private void Set(bool on, bool animate)
    {
        _on = on;
        var to = on ? 18.0 : 0.0;
        var c = on ? ((SolidColorBrush)Theme.Lime).Color : ((SolidColorBrush)OffTrack).Color;
        _knob.Fill = on ? OnKnob : OffKnob;
        if (!animate) { _slide.X = to; _track.Color = c; return; }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        _track.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }
}

/// <summary>The small building blocks the control window is made of: soft cards, setting rows, buttons, keycaps.</summary>
public static class Kit
{
    public static readonly Brush Sidebar = Theme.Frozen(Color.FromRgb(0x14, 0x16, 0x19));
    public static readonly Brush Page = Theme.Frozen(Color.FromRgb(0x1A, 0x1C, 0x20));
    public static readonly Brush CardBg = Theme.Frozen(Color.FromRgb(0x22, 0x25, 0x2A));
    public static readonly Brush CardHover = Theme.Frozen(Color.FromRgb(0x29, 0x2D, 0x33));
    public static readonly Brush CardEdge = Theme.Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Soft = Theme.Frozen(Color.FromRgb(0x30, 0x34, 0x3B));
    public static readonly Brush SoftHover = Theme.Frozen(Color.FromRgb(0x3A, 0x3F, 0x47));
    public static readonly Brush LimeHover = Theme.Frozen(Color.FromRgb(0xE2, 0xFA, 0x6E));
    public static readonly Brush NavSel = Theme.Frozen(Color.FromArgb(0x1F, 0xD4, 0xF5, 0x3C));
    public static readonly Brush NavHover = Theme.Frozen(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));

    /// <summary>Makes the window's switches, sliders and checkboxes lime (the game's accent) instead of the Windows accent colour.</summary>
    public static void UseLimeAccent(ResourceDictionary r)
    {
        var lime = Color.FromRgb(0xD4, 0xF5, 0x3C);
        r["SystemAccentColor"] = lime;
        r["SystemAccentColorLight1"] = Color.FromRgb(0xDC, 0xF7, 0x60);
        r["SystemAccentColorLight2"] = Color.FromRgb(0xE4, 0xF9, 0x84);
        r["SystemAccentColorLight3"] = Color.FromRgb(0xEC, 0xFB, 0xA8);
        r["SystemAccentColorDark1"] = Color.FromRgb(0xBC, 0xDA, 0x30);
        r["SystemAccentColorDark2"] = Color.FromRgb(0xA0, 0xBA, 0x26);
        r["SystemAccentColorDark3"] = Color.FromRgb(0x84, 0x9A, 0x1E);
        foreach (var k in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush" })
            r[k] = Theme.Frozen(lime);
        // The Fluent styles pick these up by name (they were resolved from the accent once, at load).
        var hover = Theme.Frozen(Color.FromRgb(0xDC, 0xF7, 0x60)); var press = Theme.Frozen(Color.FromRgb(0xBC, 0xDA, 0x30));
        foreach (var k in new[] { "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked", "SliderThumbBackground", "SliderOuterThumbBackground", "AccentButtonBackground" })
            r[k] = Theme.Frozen(lime);
        foreach (var k in new[] { "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "SliderThumbBackgroundPointerOver", "AccentButtonBackgroundPointerOver" })
            r[k] = hover;
        foreach (var k in new[] { "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed", "AccentButtonBackgroundPressed" })
            r[k] = press;
        r["CheckBoxCheckGlyphForeground"] = Brushes.Black;
        r["CheckBoxCheckGlyphForegroundChecked"] = Brushes.Black;
        r["AccentButtonForeground"] = Brushes.Black;
        r["TextOnAccentFillColorPrimaryBrush"] = Brushes.Black;
        r["TextOnAccentFillColorSecondaryBrush"] = Brushes.Black;
    }

    public static TextBlock Title(string s) => new() { Text = s, FontSize = 26, FontFamily = Theme.Display, Foreground = Theme.Text, Margin = new Thickness(0, 0, 0, 2) };
    public static TextBlock Lead(string s) => new() { Text = s, FontSize = 13.5, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) };
    public static TextBlock Section(string s) => new() { Text = s.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Faint, Margin = new Thickness(2, 18, 0, 8) };
    public static TextBlock Hint(string s) => new() { Text = s, FontSize = 12, Foreground = Theme.Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public static Border Card(UIElement child, Thickness? pad = null, Thickness? margin = null) => new()
    {
        Background = CardBg, CornerRadius = new CornerRadius(12), BorderBrush = CardEdge, BorderThickness = new Thickness(1),
        Padding = pad ?? new Thickness(18, 14, 18, 14), Margin = margin ?? new Thickness(0, 0, 0, 10), Child = child,
    };

    /// <summary>A settings line: name and a one-line summary on the left, the control on the right.</summary>
    public static Grid Row(string title, string summary, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14.5, Foreground = Theme.Text, FontFamily = Theme.Display });
        if (summary.Length > 0) text.Children.Add(new TextBlock { Text = summary, FontSize = 12.5, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        g.Children.Add(text);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1); g.Children.Add(control);
        return g;
    }

    /// <summary>Rows stacked in one card with thin lines between them.</summary>
    public static Border Group(params UIElement[] rows)
    {
        var p = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) p.Children.Add(new Border { Height = 1, Background = Theme.Frozen(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 8, 0, 8) });
            p.Children.Add(rows[i]);
        }
        return Card(p);
    }

    public static Border Button(string text, Action click, bool primary = false, string? tip = null)
    {
        var tb = new TextBlock { Text = text, FontSize = 13.5, FontFamily = Theme.Display, Foreground = primary ? Brushes.Black : Theme.Text, HorizontalAlignment = HorizontalAlignment.Center };
        var b = new Border
        {
            Background = primary ? Theme.Lime : Soft, CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 8, 16, 9),
            Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Child = tb, ToolTip = tip, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var normal = b.Background; var hover = primary ? LimeHover : SoftHover;
        b.MouseEnter += (_, _) => { if (b.IsEnabled) b.Background = hover; };
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonUp += (_, e) => { if (b.IsEnabled) { click(); e.Handled = true; } };
        b.IsEnabledChanged += (_, _) => b.Opacity = b.IsEnabled ? 1 : 0.4;
        return b;
    }

    public static void SetText(Border button, string text) { if (button.Child is TextBlock t) t.Text = text; }

    public static Border Keycap(string k) => new()
    {
        Background = Soft, CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(0, 0, 4, 0),
        BorderBrush = Theme.Frozen(Color.FromArgb(0x30, 0x00, 0x00, 0x00)), BorderThickness = new Thickness(0, 0, 0, 2),
        Child = new TextBlock { Text = k, FontSize = 12, FontFamily = Theme.Display, Foreground = Theme.Text },
    };

    /// <summary>Ctrl + Shift + O and what it does, on one line.</summary>
    public static Grid Hotkey(string keys, string what)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var k in keys.Split('+')) caps.Children.Add(Keycap(k.Trim()));
        g.Children.Add(caps);
        var t = new TextBlock { Text = what, FontSize = 13, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(t, 1); g.Children.Add(t);
        return g;
    }

    /// <summary>A number with a small label over it, as on the session page.</summary>
    public static Border Stat(string label, out TextBlock value, Brush? fg = null)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Faint });
        value = new TextBlock { FontSize = 24, FontFamily = Theme.Display, Foreground = fg ?? Theme.Text, Margin = new Thickness(0, 2, 0, 0) };
        p.Children.Add(value);
        return Card(p, new Thickness(16, 12, 16, 12), new Thickness(0, 0, 10, 10));
    }

    public static TextBox Box(double width, string text = "") => new() { Width = width, Text = text, VerticalContentAlignment = VerticalAlignment.Center };

    public static StackPanel Line(params UIElement[] es)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in es) p.Children.Add(e);
        return p;
    }

    public static Border Dot(Color c, double size = 9) => new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Theme.Frozen(c), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A thin progress bar (0 to 1).</summary>
    public static Grid Bar(double v, Brush fill, double width = 120)
    {
        var g = new Grid { Width = width, Height = 5, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Border { Background = Soft, CornerRadius = new CornerRadius(2.5) });
        g.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Clamp(v, 0, 1) * width });
        return g;
    }
}
