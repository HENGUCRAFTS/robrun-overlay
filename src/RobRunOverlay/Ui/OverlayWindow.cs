using System.Collections.Generic;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RobRunOverlay.Core;
using Rect = System.Drawing.Rectangle;

namespace RobRunOverlay.Ui;

/// <summary>Transparent, click-through, always-on-top window laid exactly over the game's client area.</summary>
public sealed class OverlayWindow : Window
{
    private readonly Store _s;
    private readonly Canvas _root = new() { IsHitTestVisible = false };
    private readonly ContentControl _card = new(), _pill = new(), _farm = new(), _toast = new(), _timer = new();
    private Rect? _game;
    private double _dpi = 1;
    private bool _pillExpanded, _farmVisible, _userHidden;
    private HoverInfo? _hover;
    private readonly DispatcherTimer _tick, _toastTimer, _maskTick;
    private IntPtr _hwnd;

    public event Action<int>? HotKey;

    public OverlayWindow(Store s)
    {
        _s = s;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
        Left = -10; Top = -10; Width = 1; Height = 1;
        Content = _root;
        foreach (var c in new[] { _card, _pill, _farm, _timer, _toast }) { c.Opacity = 0; _root.Children.Add(c); }
        TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Display);

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => RefreshPanels();
        _maskTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _maskTick.Tick += (_, _) => PublishMask();
        _maskTick.Start();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Fade(_toast, 0); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeClickThrough(_hwnd);
        ApplyCaptureSetting();
        var src = HwndSource.FromHwnd(_hwnd);
        src.AddHook(WndProc);
        uint m = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        Native.RegisterHotKey(_hwnd, 1, m, 0x4F); // O  control window
        Native.RegisterHotKey(_hwnd, 2, m, 0x48); // H  hide/show overlay
        Native.RegisterHotKey(_hwnd, 3, m, 0x53); // S  expand session
        Native.RegisterHotKey(_hwnd, 4, m, 0x47); // G  pin farm panel
        Native.RegisterHotKey(_hwnd, 5, m, 0x46); // F  I harvested everything: restart the farm timers
        Native.RegisterHotKey(_hwnd, 6, m, 0x4E); // N  new session
        Native.RegisterHotKey(_hwnd, 7, m, 0x54); // T  harvest timer on/off
        _tick.Start();
    }

    public void ApplyCaptureSetting() =>
        Native.SetWindowDisplayAffinity(_hwnd, _s.Settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            int id = w.ToInt32();
            if (id == 2) { _userHidden = !_userHidden; _root.Visibility = _userHidden ? Visibility.Hidden : Visibility.Visible; }
            else if (id == 3) { _pillExpanded = !_pillExpanded; RefreshPanels(); }
            else if (id == 7) { _s.Settings.ShowHarvestTimer = !_s.Settings.ShowHarvestTimer; _s.Save(); RefreshPanels(); Toast(_s.Settings.ShowHarvestTimer ? "Harvest timer on" : "Harvest timer hidden (Ctrl+Shift+T to show)"); }
            HotKey?.Invoke(id);
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void SetGame(Rect? game)
    {
        if (game == _game) return;
        _game = game;
        if (game is not Rect g)
        {
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, -10, -10, 1, 1, Native.SWP_NOACTIVATE);
            return;
        }
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, g.Left, g.Top, g.Width, g.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _root.Width = g.Width / _dpi; _root.Height = g.Height / _dpi;
        RefreshPanels();
    }

    /// <summary>Tells the screen reader where the overlay is visible, so grabs black those parts out.</summary>
    private void PublishMask()
    {
        if (_game is not Rect g || _userHidden) { Core.Mask.Rects = Array.Empty<System.Drawing.Rectangle>(); return; }
        var list = new List<System.Drawing.Rectangle>();
        foreach (var c in new[] { _card, _pill, _farm, _timer, _toast })
        {
            if (c.Opacity < 0.02 || c.ActualWidth < 1) continue;
            double x = Canvas.GetLeft(c), y = Canvas.GetTop(c);
            if (double.IsNaN(x) || double.IsNaN(y)) continue;
            int pad = 6;
            list.Add(new System.Drawing.Rectangle((int)(g.Left + x * _dpi) - pad, (int)(g.Top + y * _dpi) - pad,
                                                  (int)(c.ActualWidth * _dpi) + 2 * pad, (int)(c.ActualHeight * _dpi) + 2 * pad));
        }
        Core.Mask.Rects = list.ToArray();
    }

    private double Ui => _game is Rect g ? Math.Clamp(g.Height / 1080.0, 0.75, 2.0) / _dpi : 1;

    public void ShowHover(HoverInfo? h)
    {
        _hover = h;
        if (h == null || _game is not Rect g) { Fade(_card, 0, 60); return; }
        var view = Cards.HoverCard(h, _s);
        view.LayoutTransform = new ScaleTransform(Ui, Ui);
        _card.Content = view;
        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _card.DesiredSize;

        // Beside the game's tooltip, never on top of it.
        double tl = (h.Tip.Box.Left - g.Left) / _dpi, tr = (h.Tip.Box.Right - g.Left) / _dpi, tt = (h.Tip.Box.Top - g.Top) / _dpi;
        double gap = 8 * Ui;
        double x = tr + gap;
        if (x + size.Width > _root.Width - 4) x = tl - gap - size.Width;
        if (x < 4) x = Math.Max(4, _root.Width - size.Width - 4);
        double y = Math.Clamp(tt, 4, Math.Max(4, _root.Height - size.Height - 4));
        Canvas.SetLeft(_card, x); Canvas.SetTop(_card, y);
        Fade(_card, 1, 50);
    }

    public void SetFarmVisible(bool v) { _farmVisible = v; RefreshPanels(); }

    public void Toast(string text)
    {
        if (_game is null) return;
        var v = Cards.ToastView(text); v.LayoutTransform = new ScaleTransform(Ui, Ui);
        _toast.Content = v;
        _toast.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_toast, (_root.Width - _toast.DesiredSize.Width) / 2);
        Canvas.SetTop(_toast, 108 * Ui);
        Fade(_toast, 1, 120);
        _toastTimer.Stop(); _toastTimer.Start();
    }

    public void RefreshPanels()
    {
        if (_game is null) return;
        double ui = Ui;
        if (_s.Settings.ShowSessionPill)
        {
            var pill = Cards.SessionPill(_s, _pillExpanded); pill.LayoutTransform = new ScaleTransform(ui, ui);
            _pill.Content = pill;
            _pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_pill, _root.Width - _pill.DesiredSize.Width - 8 * ui);
            Canvas.SetTop(_pill, 4 * ui);
            if (_pill.Opacity < 0.9) Fade(_pill, 0.96, 200);
        }
        else Fade(_pill, 0);

        // Harvest countdown: always on (unless hidden), left of the pill over the EARLY ACCESS line.
        if (_s.Settings.ShowHarvestTimer && Cards.HarvestChip(_s) is { } chip)
        {
            chip.LayoutTransform = new ScaleTransform(ui, ui);
            _timer.Content = chip;
            _timer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double pillLeft = Canvas.GetLeft(_pill);
            double right = _s.Settings.ShowSessionPill && !double.IsNaN(pillLeft) ? pillLeft - 8 * ui : _root.Width - 8 * ui;
            Canvas.SetLeft(_timer, right - _timer.DesiredSize.Width);
            Canvas.SetTop(_timer, 4 * ui);
            if (_timer.Opacity < 0.9) Fade(_timer, 0.96, 200);
        }
        else if (_timer.Opacity > 0) Fade(_timer, 0, 200);

        if (_farmVisible)
        {
            var fp = Cards.FarmPanel(_s); fp.LayoutTransform = new ScaleTransform(ui, ui);
            _farm.Content = fp;
            _farm.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // Left side, under the minimap: the right half is taken by the game's bag and equipment panels.
            Canvas.SetLeft(_farm, 240 * ui);   // right of the game's streamer list
            Canvas.SetTop(_farm, 250 * ui);
            if (_farm.Opacity < 0.9) Fade(_farm, 1, 160);
        }
        else if (_farm.Opacity > 0) Fade(_farm, 0, 200);
    }

    private static void Fade(UIElement e, double to, int ms = 150) =>
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase() });

    protected override void OnClosed(EventArgs e)
    {
        for (int i = 1; i <= 7; i++) Native.UnregisterHotKey(_hwnd, i);
        base.OnClosed(e);
    }
}
