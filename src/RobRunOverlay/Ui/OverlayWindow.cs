using System.Collections.Generic;
using System;
using System.Linq;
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
    private readonly ContentControl _card = new(), _pill = new(), _farm = new(), _toast = new(), _timer = new(), _list = new();
    private Rect? _game;
    private double _dpi = 1;
    private bool _pillExpanded, _farmVisible, _userHidden, _listAside;
    private HoverInfo? _hover;
    private readonly DispatcherTimer _tick, _toastTimer, _maskTick;
    private IntPtr _hwnd;

    /// <summary>Everything drawn over the game, bottom to top: the hover card covers the panels, a message covers all.</summary>
    private ContentControl[] Layers => new[] { _list, _farm, _pill, _timer, _card, _toast };

    public event Action<int>? HotKey;

    public OverlayWindow(Store s)
    {
        _s = s;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
        Left = -10; Top = -10; Width = 1; Height = 1;
        Content = _root;
        foreach (var c in Layers) { c.Opacity = 0; c.HorizontalContentAlignment = HorizontalAlignment.Stretch; c.VerticalContentAlignment = VerticalAlignment.Stretch; _root.Children.Add(c); }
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
        Native.RegisterHotKey(_hwnd, 8, m, 0x4C); // L  collection shopping list on/off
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
            else if (id == 8) ToggleList(quick: false);
            HotKey?.Invoke(id);
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <param name="quick">By its own key: no message when the list is simply back.</param>
    public void ToggleList(bool quick)
    {
        if (_userHidden) return;
        bool on = _s.Settings.ShowCollections = !_s.Settings.ShowCollections;
        _s.Save(); RefreshPanels();
        string key = QuickKey.Fits(_s.Settings.ListKey) ? QuickKey.Name(_s.Settings.ListKey) : "Ctrl+Shift+L";
        if (!on) Toast($"Collection list hidden ({key} to show)");
        else if (CollectionCard.View(_s) == null) Toast("Collection list on. Open your Collection Table to fill it.");
        else if (!quick) Toast("Collection list on");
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
        foreach (var c in Layers)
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
        double? mouse = Native.CursorVisible(out var pos) ? (pos.X - g.Left) / _dpi : null;
        double x = HudLayout.CardLeft(tl, tr, mouse, size.Width, _root.Width, gap);
        double y = Math.Clamp(tt, 4, Math.Max(4, _root.Height - size.Height - 4));
        Canvas.SetLeft(_card, x); Canvas.SetTop(_card, y);
        Fade(_card, 1, 50);
    }

    /// <summary>The list steps aside while a game screen is open: the player's equipment and cash are in that corner.</summary>
    public void SetListAside(bool v) { _listAside = v; RefreshPanels(); }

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
        var st = _s.Settings;
        // Each size at this screen's scale; null = not showing.
        var session = Fill(_pill, st.ShowSessionPill ? Cards.SessionPill(_s, _pillExpanded) : null, ui);
        var timer = Fill(_timer, st.ShowHarvestTimer ? Cards.HarvestChip(_s) : null, ui);
        var farm = Fill(_farm, _farmVisible ? Cards.FarmPanel(_s) : null, ui);
        var list = Fill(_list, _listAside ? null : CollectionCard.View(_s), ui);

        var at = HudLayout.Place(new Size(_root.Width, _root.Height), ui, session, timer, farm, list, _dpi);
        if (at.ListScale < 1 && _list.Content is FrameworkElement lv) lv.LayoutTransform = new ScaleTransform(ui * at.ListScale, ui * at.ListScale);
        Put(_pill, at.Session, 0.96);
        Put(_timer, at.Timer, 0.96);
        Put(_farm, at.Farm, 1);
        Put(_list, at.List, 1);
    }

    private static Size? Fill(ContentControl host, FrameworkElement? view, double scale)
    {
        if (view == null) return null;   // the old picture stays in place while it fades out
        view.LayoutTransform = new ScaleTransform(scale, scale);
        host.Content = view;
        host.Width = host.Height = double.NaN;
        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return host.DesiredSize;
    }

    private static void Put(ContentControl host, System.Windows.Rect at, double opacity)
    {
        if (at.IsEmpty) { if (host.Opacity > 0) Fade(host, 0, 200); return; }
        host.Width = at.Width; host.Height = at.Height;
        Canvas.SetLeft(host, at.X); Canvas.SetTop(host, at.Y);
        if (host.Opacity < 0.9) Fade(host, opacity, 180);
    }

    /// <summary>
    /// For the self test and --renderui: lays everything out for a game of this size without opening a window, and returns
    /// the finished surface with what is showing, bottom to top.
    /// </summary>
    internal (Canvas Root, List<(string Name, System.Windows.Rect At)> Shown) Preview(int width, int height, bool farm, bool expanded = false, HoverInfo? hover = null, string? toast = null)
    {
        _game = new Rect(0, 0, width, height);
        _root.Width = width; _root.Height = height;
        _farmVisible = farm; _pillExpanded = expanded;
        RefreshPanels();
        ShowHover(hover);
        if (toast != null) Toast(toast);
        _toastTimer.Stop(); _maskTick.Stop();
        var names = new Dictionary<ContentControl, string> { [_list] = "list", [_farm] = "farm", [_pill] = "session", [_timer] = "timer", [_card] = "card", [_toast] = "toast" };
        bool On(ContentControl c) => c == _card ? hover != null : c == _toast ? toast != null : c == _farm ? farm : c.Content != null;
        foreach (var c in Layers) { c.BeginAnimation(OpacityProperty, null); c.Opacity = On(c) ? 1 : 0; }   // no fading in a still
        Content = null;   // out of the window, so it can be drawn on its own
        _root.Measure(new Size(width, height));
        _root.Arrange(new System.Windows.Rect(0, 0, width, height));
        _root.UpdateLayout();
        var shown = Layers.Where(On).Select(c => (names[c], new System.Windows.Rect(Canvas.GetLeft(c), Canvas.GetTop(c), c.ActualWidth, c.ActualHeight))).ToList();
        PublishMask();
        return (_root, shown);
    }

    private static void Fade(UIElement e, double to, int ms = 150) =>
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase() });

    protected override void OnClosed(EventArgs e)
    {
        for (int i = 1; i <= 8; i++) Native.UnregisterHotKey(_hwnd, i);
        base.OnClosed(e);
    }
}
