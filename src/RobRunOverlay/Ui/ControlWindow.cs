#pragma warning disable WPF0001 // ThemeMode (Fluent dark) is marked experimental
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>The normal, clickable window: everything you set up or review outside the game.</summary>
public sealed class ControlWindow : Window
{
    public static readonly string[] PageNames = { "Home", "Session", "Keys", "Weed farm", "Collections", "Items", "General" };
    private static readonly string[] PageIcons = { "", "", "", "", "", "", "" };
    public static int PageCount => PageNames.Length;

    private readonly Store _s;
    private readonly Engine _engine;
    private readonly Ocr _ocr;
    private readonly Action _refreshOverlay;
    private readonly Updater? _updater;
    private readonly Action? _restartAndUpdate;
    private readonly Action? _exit;
    private readonly Border _ask;   // "Exit or minimize?", on top of the page
    private readonly List<Action> _updateViews = new();   // parts of the window that show the update state
    private readonly ContentControl _page = new();
    private readonly Border[] _nav = new Border[PageNames.Length];
    private readonly UIElement?[] _pages = new UIElement?[PageNames.Length];
    private readonly List<UIElement> _adv = new();     // shown only in advanced mode
    private readonly List<UIElement> _simple = new();  // shown only outside it
    private FarmEditor? _farmEditor;
    private int _current = -1;

    private bool Advanced => _s.Settings.AdvancedMode;

    public ControlWindow(Store s, Engine engine, Ocr ocr, Action refreshOverlay, Updater? updater = null, Action? restartAndUpdate = null, Action? exit = null)
    {
        _exit = exit;
        _updater = updater; _restartAndUpdate = restartAndUpdate;
        _s = s; _engine = engine; _ocr = ocr; _refreshOverlay = refreshOverlay;
        Title = "ROB RUN Overlay";
        Width = 1260; Height = 860; MinWidth = 860; MinHeight = 560;
        ThemeMode = ThemeMode.Dark;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Theme.Body;
        Background = Kit.Page;
        Kit.UseLimeAccent(Resources);

        var root = new Grid { Background = Kit.Page };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(Sidebar());
        Grid.SetColumn(_page, 1); root.Children.Add(_page);
        _ask = AskCard();
        Grid.SetColumnSpan(_ask, 2); root.Children.Add(_ask);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _ask.Visibility == Visibility.Visible) { _ask.Visibility = Visibility.Collapsed; e.Handled = true; } };
        Content = root;
        ShowTab(0);
        if (updater != null) updater.Changed += () => Dispatcher.BeginInvoke(() => { foreach (var v in _updateViews) v(); });
        s.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) RefreshSession(); });
    }

    // ------------------------------------------------------------ frame

    private UIElement Sidebar()
    {
        var p = new StackPanel { Margin = new Thickness(14, 22, 14, 14) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 24) };
        brand.Children.Add(new TextBlock { Text = "ROB RUN", FontSize = 20, FontFamily = Theme.Display, Foreground = Theme.Lime });
        brand.Children.Add(new TextBlock { Text = " overlay", FontSize = 20, FontFamily = Theme.Display, Foreground = Theme.Dim });
        p.Children.Add(brand);
        for (int i = 0; i < PageNames.Length; i++)
        {
            int idx = i;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = PageIcons[i], FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, Width = 30, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Dim });
            row.Children.Add(new TextBlock { Text = PageNames[i], FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Text });
            var b = new Border { Child = row, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            b.MouseEnter += (_, _) => { if (idx != _current) b.Background = Kit.NavHover; };
            b.MouseLeave += (_, _) => { if (idx != _current) b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += (_, _) => ShowTab(idx);
            _nav[i] = b;
            p.Children.Add(b);
        }
        var side = new DockPanel { Background = Kit.Sidebar };
        var foot = new StackPanel { Margin = new Thickness(24, 0, 14, 18) };
        var update = Kit.Button("Restart and update", () => _restartAndUpdate?.Invoke(), primary: true);
        update.Margin = new Thickness(-10, 0, 0, 14);
        void ShowUpdate() => update.Visibility = _updater?.State == UpdateState.Ready ? Visibility.Visible : Visibility.Collapsed;
        _updateViews.Add(ShowUpdate); ShowUpdate();
        foot.Children.Add(update);
        foot.Children.Add(new TextBlock { Text = $"Reads the screen only.\nNever touches the game.\nVersion {AppInfo.Version}", FontSize = 11.5, Foreground = Theme.Faint });
        DockPanel.SetDock(foot, Dock.Bottom); side.Children.Add(foot);
        side.Children.Add(p);
        return side;
    }

    public void ShowTab(int i)
    {
        i = Math.Clamp(i, 0, PageNames.Length - 1);
        _pages[i] ??= i switch
        {
            0 => HomePage(), 1 => SessionPage(), 2 => KeysPage(), 3 => FarmPage(), 4 => CollectionsPage(), 5 => ItemsPage(), _ => GeneralPage(),
        };
        _current = i;
        for (int k = 0; k < _nav.Length; k++)
        {
            bool sel = k == i;
            _nav[k].Background = sel ? Kit.NavSel : Brushes.Transparent;
            var row = (StackPanel)_nav[k].Child;
            ((TextBlock)row.Children[0]).Foreground = sel ? Theme.Lime : Theme.Dim;
            ((TextBlock)row.Children[1]).FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _page.Content = _pages[i];
        if (i == 1) { RefreshSession(); RefreshResume(); }
        ApplyAdvanced();
    }

    private T Adv<T>(T e) where T : UIElement { _adv.Add(e); return e; }
    private T Simple<T>(T e) where T : UIElement { _simple.Add(e); return e; }

    private void ApplyAdvanced()
    {
        foreach (var e in _adv) e.Visibility = Advanced ? Visibility.Visible : Visibility.Collapsed;
        foreach (var e in _simple) e.Visibility = Advanced ? Visibility.Collapsed : Visibility.Visible;
        _farmEditor?.SetAdvanced(Advanced);
    }

    private static ScrollViewer Scroll(UIElement e, double maxWidth = 900) => new()
    {
        Content = new Border { Padding = new Thickness(36, 30, 36, 30), Child = e, MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Left },
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    private static StackPanel Page(string title, string lead)
    {
        var p = new StackPanel();
        p.Children.Add(Kit.Title(title));
        p.Children.Add(Kit.Lead(lead));
        return p;
    }

    /// <summary>Keeps a shortcut like Ctrl+Shift+F on one line when text wraps.</summary>
    private static string NoBreak(string s) => s.Replace("+", "\u2060+\u2060");

    private static long Num(string s) { var d = new string(s.Where(char.IsDigit).ToArray()); return d.Length is > 0 and < 13 ? long.Parse(d) : 0; }

    // ------------------------------------------------------------ home

    private UIElement HomePage()
    {
        var p = Page("Welcome", "Play as normal. The overlay watches the screen and shows what matters, then gets out of the way.");

        var steps = new UniformGrid { Columns = 3, Margin = new Thickness(-5, 0, -5, 0) };
        void Step(string n, string title, string text)
        {
            var sp = new StackPanel();
            sp.Children.Add(new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Kit.NavSel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10),
                Child = new TextBlock { Text = n, FontFamily = Theme.Display, FontSize = 14, Foreground = Theme.Lime, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            sp.Children.Add(new TextBlock { Text = title, FontSize = 15.5, FontFamily = Theme.Display, Foreground = Theme.Text });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            steps.Children.Add(Kit.Card(sp, new Thickness(18, 16, 18, 18), new Thickness(5, 0, 5, 10)));
        }
        Step("1", "Hover anything", "Items show their value and sets. Keys show what is in the room and what to bring.");
        Step("2", "Track your money", "Sales and buys are counted for you. The pill top right shows net and $/hr.");
        Step("3", "Time your weed", "Set up your tables once. The timer starts by itself when you harvest.");
        p.Children.Add(steps);
        p.Children.Add(Kit.Hint("Play in borderless windowed mode. In exclusive fullscreen nothing can show on top of the game."));

        // The game is read as English text; another Windows language reads it worse, or not at all.
        if (!_ocr.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            var fix = Kit.Button("Open settings", () => OpenUrl("ms-settings:regionlanguage"));
            fix.Margin = new Thickness(0);
            p.Children.Add(Kit.Card(Kit.Row("Add English for better reading", $"Windows is reading the game as \"{_ocr.LanguageTag}\". Add English (United States) as a language, then restart the overlay.", fix), margin: new Thickness(0, 14, 0, 0)));
        }

        p.Children.Add(Kit.Section("Patch notes"));
        p.Children.Add(NotesCard());

        p.Children.Add(Kit.Section("Shortcuts"));
        var keys = new StackPanel();
        keys.Children.Add(Kit.Hotkey("Ctrl+Shift+O", "Open this window"));
        keys.Children.Add(Kit.Hotkey("Ctrl+Shift+H", "Hide or show the overlay"));
        keys.Children.Add(Kit.Hotkey("Ctrl+Shift+F", "Restart the farm timer by hand, if it missed a harvest"));
        var listKey = new ContentControl { Focusable = false };
        void ShowListKey() => listKey.Content = Kit.Hotkey(QuickKey.Fits(_s.Settings.ListKey) ? QuickKey.Name(_s.Settings.ListKey) : "Ctrl+Shift+L", "Show or hide the collection list");
        ShowListKey(); listKey.IsVisibleChanged += (_, _) => ShowListKey();
        keys.Children.Add(listKey);
        keys.Children.Add(Kit.Hotkey("Ctrl+Shift+S", "Open up the session pill"));
        keys.Children.Add(Adv(Kit.Hotkey("Ctrl+Shift+G", "Pin the farm panel")));
        keys.Children.Add(Adv(Kit.Hotkey("Ctrl+Shift+T", "Hide or show the harvest timer")));
        keys.Children.Add(Adv(Kit.Hotkey("Ctrl+Shift+N", "Start a new session")));
        p.Children.Add(Kit.Card(keys));

        p.Children.Add(Kit.Section("Next"));
        var next = new WrapPanel();
        next.Children.Add(Kit.Button("Set up my weed farm", () => ShowTab(3), primary: true));
        next.Children.Add(Kit.Button("Choose what shows", () => ShowTab(6)));
        p.Children.Add(next);
        return Scroll(p);
    }

    /// <summary>One version at a time. The left arrow goes back to older versions, the right one to newer.</summary>
    private static UIElement NotesCard()
    {
        var notes = PatchNotes.All;
        int at = 0;
        var title = new TextBlock { FontSize = 15.5, FontFamily = Theme.Display, Foreground = Theme.Text };
        var date = new TextBlock { FontSize = 12.5, Foreground = Theme.Dim, Margin = new Thickness(0, 1, 0, 0) };
        // Every version is laid out and only one is shown, so the card and its arrows never move.
        var pages = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var n in notes)
        {
            var list = new StackPanel();
            foreach (var line in n.Lines)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var dot = Kit.Dot(Color.FromRgb(0xD4, 0xF5, 0x3C), 6);
                dot.Margin = new Thickness(1, 7, 11, 0); dot.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = line, FontSize = 13.5, Foreground = Theme.Text, TextWrapping = TextWrapping.Wrap });
                list.Children.Add(row);
            }
            pages.Children.Add(list);
        }
        Border older = null!, newer = null!;
        void Go(int to)
        {
            at = Math.Clamp(to, 0, notes.Count - 1);
            title.Text = "Version " + notes[at].Version;
            date.Text = notes[at].Date.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + (at == 0 ? " · newest" : "");
            for (int i = 0; i < pages.Children.Count; i++) pages.Children[i].Visibility = i == at ? Visibility.Visible : Visibility.Hidden;
            older.IsEnabled = at < notes.Count - 1; newer.IsEnabled = at > 0;
        }
        Border Arrow(string glyph, string tip, Action go)
        {
            var b = Kit.Button(glyph, go, tip: tip);
            var t = (TextBlock)b.Child;
            t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"); t.FontSize = 12; t.VerticalAlignment = VerticalAlignment.Center;
            b.Width = b.Height = 34; b.Padding = new Thickness(0); b.Margin = new Thickness(6, 0, 0, 0);
            return b;
        }
        older = Arrow("\uE76B", "Older version", () => Go(at + 1));
        newer = Arrow("\uE76C", "Newer version", () => Go(at - 1));

        var head = new DockPanel();
        var arrows = Kit.Line(older, newer);
        arrows.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(arrows, Dock.Right); head.Children.Add(arrows);
        var names = new StackPanel(); names.Children.Add(title); names.Children.Add(date);
        head.Children.Add(names);
        var all = new StackPanel(); all.Children.Add(head); all.Children.Add(pages);
        Go(0);
        return Kit.Card(all);
    }

    // ------------------------------------------------------------ session

    private TextBlock _time = new(), _net = new(), _hour = new(), _risk = new(), _runs = new();
    private readonly StackPanel _eventList = new();
    private Border _resume = new();
    private TextBlock _resumeText = new();

    private void RefreshResume()
    {
        var last = _s.PeekLast();
        _resume.IsEnabled = last != null;
        _resumeText.Text = last != null ? $"Your last session ({last.Start:ddd HH:mm}, net {Fmt.Money(last.Net)}) is saved." : "Each start of the overlay begins a new session.";
    }

    private UIElement SessionPage()
    {
        var p = Page("Session", "A new session starts each time you open the overlay. Fenced money counts once it is on your laundry table or in Lenny's stash.");

        var tiles = new UniformGrid { Columns = 5, Margin = new Thickness(0, 0, -10, 0) };
        tiles.Children.Add(Kit.Stat("Time", out _time));
        tiles.Children.Add(Kit.Stat("Net", out _net));
        tiles.Children.Add(Kit.Stat("At risk", out _risk));
        tiles.Children.Add(Kit.Stat("Per hour", out _hour));
        tiles.Children.Add(Kit.Stat("Runs", out _runs));
        p.Children.Add(tiles);

        // Crash recovery, kept short.
        var rg = new Grid();
        rg.ColumnDefinitions.Add(new ColumnDefinition());
        rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rt.Children.Add(new TextBlock { Text = "Crashed or closed by mistake?", FontSize = 14.5, FontFamily = Theme.Display, Foreground = Theme.Text });
        _resumeText = new TextBlock { FontSize = 12.5, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap };
        rt.Children.Add(_resumeText);
        rg.Children.Add(rt);
        _resume = Kit.Button("Resume last session", () =>
        {
            if (_s.PeekLast() is not { } last) { RefreshResume(); return; }
            var ask = $"Bring back the session from {last.Start:ddd dd.MM HH:mm} (net {Fmt.Full(last.Net)})?" +
                      (_s.Session.Events.Count > 0 ? $"\n\nThe {_s.Session.Events.Count} entries logged since then are added to it." : "");
            if (MessageBox.Show(this, ask, "Resume last session", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { _s.ResumeLast(); RefreshSession(); }
            RefreshResume();
        });
        _resume.Margin = new Thickness(0);
        Grid.SetColumn(_resume, 1); rg.Children.Add(_resume);
        p.Children.Add(Kit.Card(rg));

        p.Children.Add(Kit.Section("Money in and out"));
        p.Children.Add(Kit.Card(_eventList, new Thickness(6, 6, 6, 6)));

        // Fixing the log by hand: advanced.
        var add = new WrapPanel();
        var amount = Kit.Box(120); var what = Kit.Box(220);
        add.Children.Add(new TextBlock { Text = "$", Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        add.Children.Add(amount);
        add.Children.Add(new TextBlock { Text = "for", Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
        add.Children.Add(what);
        var earned = Kit.Button("+ Earned", () => { _engine.AddMoney(MoneyKind.Income, Num(amount.Text), what.Text.Length > 0 ? what.Text : "Manual", false); amount.Clear(); });
        var spent = Kit.Button("− Spent", () => { _engine.AddMoney(MoneyKind.Expense, Num(amount.Text), what.Text.Length > 0 ? what.Text : "Manual", false); amount.Clear(); });
        earned.Margin = spent.Margin = new Thickness(10, 0, 0, 0);
        add.Children.Add(earned); add.Children.Add(spent);
        var addCard = new StackPanel();
        addCard.Children.Add(add);
        addCard.Children.Add(Kit.Hint("Missed a sale? Add it here. Hover a line above and press × to remove a wrong one."));
        p.Children.Add(Adv(Kit.Card(addCard)));

        var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(Kit.Button("Start a new session", () =>
        {
            if (MessageBox.Show(this, "Put this session away and start a new one?", "New session", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { _s.NewSession(); RefreshSession(); RefreshResume(); }
        }));
        p.Children.Add(actions);

        p.Children.Add(Kit.Section("Past sessions"));
        p.Children.Add(Kit.Card(PastSessions(), new Thickness(6, 6, 6, 6)));
        RefreshSession();
        RefreshResume();
        return Scroll(p);
    }

    private UIElement PastSessions()
    {
        var list = new StackPanel();
        try
        {
            foreach (var f in Directory.GetFiles(Path.Combine(_s.Dir, "sessions"), "*.json").OrderByDescending(f => f).Take(12))
            {
                var ss = JsonSerializer.Deserialize<Session>(File.ReadAllText(f), new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
                if (ss == null) continue;
                var end = ss.LastSeen ?? (ss.Events.Count > 0 ? ss.Events.Max(e => e.Time) : ss.Start);
                double hrs = Math.Max(0.01, (end - ss.Start).TotalHours - ss.PausedMinutes / 60);
                list.Children.Add(ListRow($"{ss.Start:ddd dd.MM  HH:mm}", $"{ss.Runs().Count} runs  ·  {Fmt.Money((long)(ss.Net / hrs))}/h",
                    (ss.Net >= 0 ? "+" : "") + Fmt.Money(ss.Net), ss.Net >= 0 ? Theme.Good : Theme.Bad));
            }
        }
        catch { }
        if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "None yet. Finished sessions land here.", Foreground = Theme.Faint, Margin = new Thickness(12, 8, 12, 8) });
        return list;
    }

    private static Grid ListRow(string left, string middle, string right, Brush rightFg, Action? remove = null)
    {
        var g = new Grid { Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(remove != null ? 30 : 0) });
        var bg = new Border { CornerRadius = new CornerRadius(7) };
        Grid.SetColumnSpan(bg, 4); g.Children.Add(bg);
        var a = new TextBlock { Text = left, Foreground = Theme.Dim, FontSize = 13, Margin = new Thickness(12, 7, 8, 7), VerticalAlignment = VerticalAlignment.Center };
        var b = new TextBlock { Text = middle, Foreground = Theme.Text, FontSize = 13, Margin = new Thickness(0, 7, 8, 7), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var c = new TextBlock { Text = right, Foreground = rightFg, FontSize = 14, FontFamily = Theme.Display, Margin = new Thickness(0, 7, 12, 7), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(b, 1); Grid.SetColumn(c, 2);
        g.Children.Add(a); g.Children.Add(b); g.Children.Add(c);
        if (remove != null)
        {
            var x = new TextBlock { Text = "×", FontSize = 16, Foreground = Theme.Faint, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Hidden, ToolTip = "Remove" };
            x.MouseLeftButtonUp += (_, e) => { remove(); e.Handled = true; };
            Grid.SetColumn(x, 3); g.Children.Add(x);
            g.MouseEnter += (_, _) => x.Visibility = Visibility.Visible;
            g.MouseLeave += (_, _) => x.Visibility = Visibility.Hidden;
        }
        g.MouseEnter += (_, _) => bg.Background = Kit.NavHover;
        g.MouseLeave += (_, _) => bg.Background = null;
        return g;
    }

    private void RefreshSession()
    {
        if (_pages[1] == null) return;
        var ss = _s.Session;
        _time.Text = Fmt.Span(ss.Elapsed);
        _net.Text = (ss.Net >= 0 ? "+" : "") + Fmt.Money(ss.Net);
        _net.Foreground = ss.Net >= 0 ? Theme.Good : Theme.Bad;
        _risk.Text = Fmt.Money(ss.AtRisk);
        _risk.Foreground = ss.AtRisk > 0 ? Theme.Gold : Theme.Dim;
        _hour.Text = Fmt.Money((long)ss.PerHour);
        _runs.Text = ss.Runs().Count.ToString();
        _eventList.Children.Clear();
        foreach (var ev in ss.Events.OrderByDescending(e => e.Time).Take(Advanced ? 200 : 12))
        {
            bool inc = ev.Kind == MoneyKind.Income;
            var row = ListRow(ev.Time.ToString("HH:mm"), ev.Source, (inc ? "+" : "−") + Fmt.Money(ev.Amount), inc ? Theme.Good : Theme.Bad,
                Advanced ? () => { _s.Session.Events.Remove(ev); _s.NotifyChanged(); RefreshSession(); } : null);
            _eventList.Children.Add(row);
        }
        if (ss.Events.Count == 0) _eventList.Children.Add(new TextBlock { Text = "Nothing yet. Sell at a fence and it shows up here.", Foreground = Theme.Faint, Margin = new Thickness(12, 8, 12, 8) });
    }

    // ------------------------------------------------------------ keys

    private UIElement KeysPage()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        // Best keys first: red ID cards, gold, purple, then the green safe keys.
        var locks = _s.Locks.OrderByDescending(l => l.Rarity).ThenBy(l => l.KeyType).ThenBy(l => l.Building).ThenBy(l => l.District).ToList();
        var list = new ListBox { ItemsSource = locks, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(18, 24, 6, 18) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemTemplate = KeyTemplate();
        list.ItemContainerStyle = new Style(typeof(ListBoxItem)) { BasedOn = (Style?)TryFindResource(typeof(ListBoxItem)), Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(10, 4, 10, 4)), new Setter(MinHeightProperty, 0.0) } };
        Grid.SetColumn(list, 0); grid.Children.Add(list);

        var detail = new StackPanel();
        var host = Scroll(detail); Grid.SetColumn(host, 1); grid.Children.Add(host);
        void Empty()
        {
            detail.Children.Clear();
            detail.Children.Add(Kit.Title("Keys"));
            detail.Children.Add(Kit.Lead("Pick a key to see what's in the room and what to bring. In game, just hover the key."));
            var legend = new StackPanel();
            foreach (var (r, t) in new[] { (Rarity.Uncommon, "Green: one small safe. Nothing to bring."), (Rarity.Epic, "Purple: a room. Bring Mini Drills."), (Rarity.Legendary, "Gold: a big room. Drills and a USB Hacking Tool."), (Rarity.Exotic, "Red ID card: the best rooms. Check the card for what to bring.") })
            {
                var line = Kit.Line(Kit.Dot(Theme.RarityColor(r), 10), new TextBlock { Text = t, Foreground = Theme.Text, FontSize = 13.5, Margin = new Thickness(10, 0, 0, 0) });
                line.Margin = new Thickness(0, 4, 0, 4);
                legend.Children.Add(line);
            }
            detail.Children.Add(Kit.Card(legend));
        }
        Empty();

        list.SelectionChanged += (_, _) =>
        {
            detail.Children.Clear();
            if (list.SelectedItem is not LockInfo l) { Empty(); return; }
            detail.Children.Add(Kit.Title(l.Title));
            string rar = l.Rarity != Rarity.Unknown ? $"{l.Rarity} " : "";
            detail.Children.Add(Kit.Lead($"{rar}{l.KeyName()}  ·  opens {l.Kind}"));
            if (l.Requires.Length > 0) detail.Children.Add(Kit.Card(new TextBlock { Text = "How to get it: " + l.Requires, Foreground = Theme.Gold, TextWrapping = TextWrapping.Wrap, FontSize = 13 }));
            detail.Children.Add(Kit.Card(Cards.KeyFacts(l)));
            detail.Children.Add(Kit.Hint("From community guides, Dec 2026. A \"?\" means only one guide says so."));

            // Your own notes: a simple text box, with the detailed checklist in advanced mode.
            detail.Children.Add(Kit.Section("Your notes"));
            var notes = new TextBox { Text = l.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
            var notesCard = new StackPanel();
            notesCard.Children.Add(notes);

            var drills = Kit.Box(56, l.Drills?.ToString() ?? ""); var cams = Kit.Box(56, l.Cameras?.ToString() ?? ""); var opened = Kit.Box(56, l.Opened.ToString());
            TextBlock L(string s) => new() { Text = s, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            var nums = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            nums.Children.Add(L("Drills")); nums.Children.Add(drills);
            nums.Children.Add(L("   Cameras")); nums.Children.Add(cams);
            nums.Children.Add(L("   Opened")); nums.Children.Add(opened);
            CheckBox Tri(string label, bool? v) => new() { Content = label, IsThreeState = true, IsChecked = v, Margin = new Thickness(0, 6, 18, 0) };
            var usb = Tri("USB station", l.UsbStation); var weed = Tri("Weed", l.WeedPlants); var med = Tri("Medical", l.Medical);
            var jew = Tri("Jewelry", l.Jewelry); var ele = Tri("Electronics", l.Electronics); var wep = Tri("Weapons", l.Weapons);
            var cash = Tri("Cash", l.Cash); var art = Tri("Art", l.Art);
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var c in new[] { usb, weed, med, jew, ele, wep, cash, art }) wrap.Children.Add(c);
            var advBox = new StackPanel { Visibility = Advanced ? Visibility.Visible : Visibility.Collapsed };
            advBox.Children.Add(nums); advBox.Children.Add(wrap);
            advBox.Children.Add(Kit.Hint("Ticked = yes, empty = no, filled = not checked yet."));
            _adv.Add(advBox);
            notesCard.Children.Add(advBox);

            var btns = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            btns.Children.Add(Kit.Button("Save", () =>
            {
                l.Notes = notes.Text.Trim();
                if (Advanced)
                {
                    l.Drills = int.TryParse(drills.Text, out var d) ? d : null;
                    l.Cameras = int.TryParse(cams.Text, out var c) ? c : null;
                    l.Opened = int.TryParse(opened.Text, out var op) && op >= 0 ? op : l.Opened;
                    l.UsbStation = usb.IsChecked; l.WeedPlants = weed.IsChecked; l.Medical = med.IsChecked; l.Jewelry = jew.IsChecked;
                    l.Electronics = ele.IsChecked; l.Weapons = wep.IsChecked; l.Cash = cash.IsChecked; l.Art = art.IsChecked;
                }
                _s.NotifyChanged();
                list.Items.Refresh();
            }, primary: true));
            btns.Children.Add(Kit.Button("Open the map", () => OpenUrl("https://metaforge.app/rob-run/map/looty-bay")));
            notesCard.Children.Add(btns);
            detail.Children.Add(Kit.Card(notesCard));
        };
        return grid;
    }

    private static DataTemplate KeyTemplate()
    {
        var t = new DataTemplate();
        var root = new FrameworkElementFactory(typeof(StackPanel));
        root.SetValue(StackPanel.MarginProperty, new Thickness(2, 5, 2, 5));
        var top = new FrameworkElementFactory(typeof(StackPanel));
        top.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(Border.WidthProperty, 8.0); dot.SetValue(Border.HeightProperty, 8.0);
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        dot.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Center);
        dot.SetValue(Border.MarginProperty, new Thickness(0, 1, 10, 0));
        dot.SetBinding(Border.BackgroundProperty, new Binding(".") { Converter = new FuncConverter(o => Theme.Frozen(Theme.RarityColor(((LockInfo)o).Rarity))) });
        top.AppendChild(dot);
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding(".") { Converter = new FuncConverter(o => ((LockInfo)o).Title) });
        title.SetValue(TextBlock.FontSizeProperty, 14.0);
        top.AppendChild(title);
        root.AppendChild(top);
        var sub = new FrameworkElementFactory(typeof(TextBlock));
        sub.SetBinding(TextBlock.TextProperty, new Binding(".") { Converter = new FuncConverter(o => ((LockInfo)o).KitLine(compact: true)) });
        sub.SetValue(TextBlock.FontSizeProperty, 12.0);
        sub.SetValue(TextBlock.ForegroundProperty, Theme.Dim);
        sub.SetValue(TextBlock.MarginProperty, new Thickness(18, 1, 0, 0));
        sub.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        root.AppendChild(sub);
        t.VisualTree = root;
        return t;
    }

    private sealed class FuncConverter(Func<object, object> f) : IValueConverter
    {
        // Item containers being recycled hand over a placeholder object, not the item: leave those alone.
        public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c)
        {
            try { return v == null ? DependencyProperty.UnsetValue : f(v); }
            catch (InvalidCastException) { return DependencyProperty.UnsetValue; }
        }
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    internal static void OpenUrl(string u) { try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { } }

    // ------------------------------------------------------------ farm

    private UIElement FarmPage()
    {
        var p = Page("Weed farm", "Drag plants and upgrades onto your tables. The timer starts by itself when you harvest. If it missed one, press the lime button or Ctrl+Shift+F in game.");
        _farmEditor = new FarmEditor(_s);
        _farmEditor.SetAdvanced(Advanced);
        p.Children.Add(_farmEditor);
        // Uses the whole width up to a point, so the tables can be as big as the window allows.
        var fill = new Grid { Margin = new Thickness(36, 30, 36, 30) };
        fill.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 1060 });
        fill.Children.Add(p);
        var sv = new ScrollViewer { Content = fill, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _farmEditor.StickTo(sv);
        return sv;
    }

    // ------------------------------------------------------------ collections

    private UIElement CollectionsPage()
    {
        var st = _s.Settings;
        var p = Page("Collections", "Open your Collection Table in game and the overlay shows what's missing. If it doesn't know the set, point at an item.");
        void Changed() { _s.NotifyChanged(); _refreshOverlay(); }

        // What the list in game shows.
        Toggle Sw(bool on, Action<bool> set) { var t = new Toggle(on); t.Toggled += v => { set(v); Changed(); }; return t; }
        var show = Sw(st.ShowCollections, v => st.ShowCollections = v);
        string Pays(string tier) => _s.Sets.FirstOrDefault(x => x.Tier == tier) is { Payout: > 0 } x ? $"Sets that pay {Fmt.Money(x.Payout)}." : "";
        p.Children.Add(Kit.Group(
            Kit.Row("Show the list in game", "What you still need, on the right side of your screen.", show),
            Kit.Row("Key to show or hide it", "Works while you play, not in menus or chat. Click, then press a key. Backspace turns it off.", KeyPicker()),
            Kit.Row("Unique", Pays("Unique"), Sw(st.ShowTierUnique, v => st.ShowTierUnique = v)),
            Kit.Row("Special", Pays("Special"), Sw(st.ShowTierSpecial, v => st.ShowTierSpecial = v)),
            Kit.Row("Uncommon", Pays("Uncommon"), Sw(st.ShowTierUncommon, v => st.ShowTierUncommon = v)),
            Kit.Row("Basic", Pays("Basic"), Sw(st.ShowTierBasic, v => st.ShowTierBasic = v))));

        var sets = new StackPanel();
        Action syncEditor = () => { };
        // One card per set. It redraws in place, so nothing jumps while you click; the order is set when the page opens.
        FrameworkElement SetCard(CollectionSet set)
        {
            var host = new ContentControl { Focusable = false };
            void Draw()
            {
                var tg = new Toggle(set.Active) { ToolTip = "Collecting this set" };
                tg.Toggled += on => { set.Active = on; Changed(); syncEditor(); Draw(); };
                tg.Margin = new Thickness(12, 0, 0, 0);
                var head = new DockPanel();
                DockPanel.SetDock(tg, Dock.Right); head.Children.Add(tg);
                var body = new StackPanel();
                body.Children.Add(head);
                if (!set.Active)
                {
                    string names = string.Join(", ", set.Items.Select(i => i.Qty > 1 ? $"{i.Name}\u00A0×{i.Qty}" : i.Name));
                    var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    if (set.Label() != set.Tier) what.Children.Add(new TextBlock { Text = set.Name, FontSize = 14.5, FontFamily = Theme.Display, Foreground = Theme.Text });
                    what.Children.Add(new TextBlock { Text = names, FontSize = 13, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap });
                    if (set.Have() > 0) what.Children.Add(new TextBlock { Text = $"{set.Have()} of {set.Need()} counted", FontSize = 12, Foreground = Theme.Lime, Margin = new Thickness(0, 2, 0, 0) });
                    head.Children.Add(what);
                    host.Content = Kit.Card(body, new Thickness(16, 10, 14, 10), new Thickness(5, 0, 5, 10));
                    return;
                }

                var reset = Kit.Button("Reset", () => { foreach (var i in set.Items) i.Count(0); Changed(); Draw(); }, tip: "Handed it in? Start this set again from zero");
                reset.Padding = new Thickness(11, 3, 11, 4); reset.Margin = new Thickness(0); ((TextBlock)reset.Child).FontSize = 12.5; reset.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(reset, Dock.Right); head.Children.Add(reset);
                var title = Kit.Line(new TextBlock { Text = set.Label(), FontSize = 15.5, FontFamily = Theme.Display, Foreground = Theme.Frozen(CollectionCard.TierColor(set.Tier)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 });
                if (set.Payout > 0) title.Children.Add(new TextBlock { Text = "  " + Fmt.Money(set.Payout), FontSize = 15.5, FontFamily = Theme.Display, Foreground = Theme.Gold });
                title.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(title);
                var prog = new ContentControl { Focusable = false, Margin = new Thickness(0, 7, 0, 6) };
                body.Children.Add(prog);
                void Progress()
                {
                    int have = set.Have(), need = set.Need();
                    bool all = set.Complete();
                    prog.Content = Kit.Line(Kit.Bar(need == 0 ? 0 : have / (double)need, all ? Theme.Good : Theme.Lime, 140),
                        new TextBlock { Text = all ? "Complete" : $"{have} of {need}", FontSize = 12, Foreground = all ? Theme.Good : Theme.Dim, Margin = new Thickness(10, 0, 0, 0) });
                    reset.Visibility = have > 0 ? Visibility.Visible : Visibility.Hidden;
                }
                foreach (var it in set.Items) body.Children.Add(CountRow(it, () => { Changed(); Progress(); }));
                Progress();
                host.Content = Kit.Card(body, new Thickness(16, 12, 14, 10), new Thickness(5, 0, 5, 10));
            }
            Draw();
            return host;
        }
        void Fill()
        {
            sets.Children.Clear();
            foreach (var tier in _s.Sets.GroupBy(x => x.TierOrder()).OrderBy(g => g.Key))
            {
                sets.Children.Add(Kit.Section(tier.Key < CollectionSet.Tiers.Length ? CollectionSet.Tiers[tier.Key] : "Your own sets"));
                // Two columns that fill up on their own, so a tall card leaves no hole beside it.
                var cols = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 0, -5, 0) };
                var col = new[] { new StackPanel(), new StackPanel() };
                var tall = new double[2];
                foreach (var c in col) cols.Children.Add(c);
                // The ones you're collecting first, then the closest to done.
                foreach (var set in tier.OrderByDescending(x => x.Active).ThenByDescending(x => x.Have() / (double)Math.Max(1, x.Need())))
                {
                    int c = tall[0] <= tall[1] ? 0 : 1;
                    tall[c] += set.Active ? 80 + 42 * set.Items.Count : 68;
                    col[c].Children.Add(SetCard(set));
                }
                sets.Children.Add(cols);
            }
            if (_s.Sets.Count == 0) sets.Children.Add(Kit.Card(new TextBlock { Text = "No sets yet. Turn on Advanced mode in General to type them in.", Foreground = Theme.Dim }));
        }
        p.Children.Add(sets);

        // Editing the set list by hand or reading it off the screen: advanced.
        var adv = new StackPanel();
        adv.Children.Add(Kit.Section("Edit the set list"));
        var editor = new TextBox
        {
            Text = _s.Sets.Count > 0 ? Store.FormatSets(_s.Sets) : "[Basic 1] 50000\nBlack Pirate Bottle\nSeverka Bottle\nHappy Forester Bottle\nAlcohol x10",
            AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 260, FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        // Switches flipped above belong in the text too, unless it is being edited.
        string clean = editor.Text;
        syncEditor = () => { if (editor.Text == clean && _s.Sets.Count > 0) editor.Text = clean = Store.FormatSets(_s.Sets); };
        var captured = new TextBox { AcceptsReturn = true, Height = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 10, 0, 0) };
        var ec = new StackPanel();
        ec.Children.Add(editor);
        ec.Children.Add(Kit.Hint("A [Set name] line, then one item per line. x10 for amounts. A * after the payout marks it as collecting."));
        var eb = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        eb.Children.Add(Kit.Button("Save sets", () =>
        {
            var typed = Store.ParseSets(editor.Text, _s.Sets);   // before the old sets go: it takes their counts over
            _s.Sets.Clear(); _s.Sets.AddRange(typed);
            clean = editor.Text;
            Changed(); Fill();
        }, primary: true));
        eb.Children.Add(Kit.Button("Read from game screen", async () =>
        {
            var r = GameRect();
            if (r is not System.Drawing.Rectangle g) { captured.Text = "Game window not found."; return; }
            using var shot = Ocr.Grab(g);
            var lines = await _ocr.ReadAsync(shot, g.Location, 1.25);
            captured.Text = string.Join("\n", lines.OrderBy(l => l.Box.Top / 12).ThenBy(l => l.Box.Left).Select(l => l.Text));
        }, tip: "Open the collection table in game, alt-tab here and press this"));
        ec.Children.Add(eb);
        ec.Children.Add(captured);
        adv.Children.Add(Kit.Card(ec));
        p.Children.Add(Adv(adv));
        Fill();
        p.IsVisibleChanged += (_, _) => { if (p.IsVisible) { Fill(); syncEditor(); } };
        FollowHotkey(p, show);
        return Scroll(p, 1120);
    }

    /// <summary>One item of a set you're collecting: picture, name and a counter. A click anywhere on the row adds one.</summary>
    private static UIElement CountRow(SetItem it, Action changed)
    {
        var count = new TextBlock { FontSize = 15, FontFamily = Theme.Display, Width = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = it.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 8, 0), ToolTip = it.Name };
        Border minus = null!, plus = null!;
        void Show()
        {
            count.Text = $"{it.Have}/{it.Need()}";
            count.Foreground = it.Done() ? Theme.Good : it.Have > 0 ? Theme.Lime : Theme.Text;
            name.Foreground = it.Done() ? Theme.Dim : Theme.Text;
            minus.IsEnabled = it.Have > 0; plus.IsEnabled = !it.Done();
        }
        void Add(int n) { if (it.Count(it.Have + n)) { Show(); changed(); } }
        Border Step(string sign, int n, string tip)
        {
            var b = Kit.Button(sign, () => Add(n), tip: tip);
            b.Width = b.Height = 28; b.Padding = new Thickness(0); b.Margin = new Thickness(0); b.VerticalAlignment = VerticalAlignment.Center;
            var t = (TextBlock)b.Child; t.FontSize = 16; t.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }
        minus = Step("−", -1, "One less"); plus = Step("+", 1, "One more");
        var counter = Kit.Line(minus, count, plus);
        // A click that just misses a button, or lands on a greyed out one, must not count as a click on the row.
        counter.Background = Brushes.Transparent;
        counter.MouseLeftButtonUp += (_, e) => e.Handled = true;
        var g = new DockPanel { Margin = new Thickness(6, 4, 4, 4) };
        var tile = CollectionCard.Tile(it.Name, 34);
        DockPanel.SetDock(tile, Dock.Left); DockPanel.SetDock(counter, Dock.Right);
        g.Children.Add(tile); g.Children.Add(counter); g.Children.Add(name);
        var row = new Border { Child = g, CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(-6, 0, -4, 0) };
        row.MouseEnter += (_, _) => row.Background = Kit.NavHover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => Add(1);
        Show();
        return row;
    }

    /// <summary>A button with the list's key on it. Click it and the next key pressed becomes the key.</summary>
    private FrameworkElement KeyPicker()
    {
        var host = new ContentControl { Focusable = false };
        System.Windows.Input.KeyEventHandler? wait = null;
        void Stop() { if (wait != null) PreviewKeyDown -= wait; wait = null; host.Content = Kit.Button(QuickKey.Name(_s.Settings.ListKey), Start); }
        void Start()
        {
            Stop();
            host.Content = Kit.Button("Press a key", Stop, primary: true);
            Activate(); Focus();
            PreviewKeyDown += wait = (_, e) =>
            {
                e.Handled = true;
                if (e.Key == System.Windows.Input.Key.Escape) { Stop(); return; }
                int vk = e.Key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete ? 0 : System.Windows.Input.KeyInterop.VirtualKeyFromKey(e.Key);
                if (vk != 0 && !QuickKey.Fits(vk)) return;       // not one that can be used: keep waiting
                _s.Settings.ListKey = vk; _s.Save(); Stop();
            };
        }
        Stop();
        host.IsVisibleChanged += (_, _) => { if (!host.IsVisible) Stop(); };
        return host;
    }

    /// <summary>Keeps a page's collection list switch right: its keys and the switch on the other page change it too.</summary>
    private void FollowHotkey(FrameworkElement page, Toggle show)
    {
        void Sync() { if (show.IsOn != _s.Settings.ShowCollections) show.IsOn = _s.Settings.ShowCollections; }
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        t.Tick += (_, _) => Sync();
        page.IsVisibleChanged += (_, _) => { if (page.IsVisible) { Sync(); t.Start(); } else t.Stop(); };
    }

    private System.Drawing.Rectangle? GameRect()
    {
        foreach (var p in Process.GetProcessesByName(_s.Settings.ProcessName))
            using (p)
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    Native.GetClientRect(p.MainWindowHandle, out var cr);
                    var tl = new Native.POINT(); Native.ClientToScreen(p.MainWindowHandle, ref tl);
                    return new System.Drawing.Rectangle(tl.X, tl.Y, cr.Width, cr.Height);
                }
        return null;
    }

    // ------------------------------------------------------------ items

    private UIElement ItemsPage()
    {
        var p = new DockPanel { Margin = new Thickness(36, 30, 36, 24) };
        var top = Page("Items", "Everything you've hovered, best value per slot first. Type a size (W × H) once to get value per slot.");
        var filter = Kit.Box(280);
        var search = Kit.Line(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, filter);
        search.Margin = new Thickness(0, 0, 0, 12);
        top.Children.Add(search);
        DockPanel.SetDock(top, Dock.Top); p.Children.Add(top);

        var grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None, Background = Brushes.Transparent, BorderThickness = new Thickness(0), RowBackground = Brushes.Transparent,
        };
        DataGridTextColumn Col(string h, string path, bool ro = true, string? fmt = null)
        {
            var c = new DataGridTextColumn { Header = h, Binding = new Binding(path) { StringFormat = fmt, Mode = ro ? BindingMode.OneWay : BindingMode.TwoWay }, IsReadOnly = ro };
            grid.Columns.Add(c); return c;
        }
        Col("Item", nameof(ItemInfo.Name)).Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        Col("Rarity", nameof(ItemInfo.Rarity));
        Col("Price", nameof(ItemInfo.Price), fmt: "$#,0");
        Col("W", nameof(ItemInfo.W), false); Col("H", nameof(ItemInfo.H), false);
        Col("Per slot", nameof(ItemInfo.PerSlot), fmt: "$#,0");
        var seen = Col("Seen", nameof(ItemInfo.Seen));
        var where = Col("Mostly in", nameof(ItemInfo.TopSource));
        var inSets = new DataGridTextColumn { Header = "In sets", IsReadOnly = true, Binding = new Binding(".") { Converter = new FuncConverter(o => string.Join(", ", _s.SetsContaining(((ItemInfo)o).Name).Select(x => x.Set.Name))) } };
        grid.Columns.Add(inSets);
        var all = new List<ItemInfo>();
        grid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(() => _s.NotifyChanged());
        void Show() => grid.ItemsSource = all.Where(i => i.Name.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToList();
        filter.TextChanged += (_, _) => Show();

        var remove = Kit.Button("Remove selected", () =>
        {
            foreach (var it in grid.SelectedItems.OfType<ItemInfo>().ToList()) { _s.Items.Remove(it.Name); all.Remove(it); }
            _s.NotifyChanged();
            Show();
        }, tip: "For misread names");
        remove.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(remove, Dock.Bottom); p.Children.Add(Adv(remove));
        // Seen count and source columns only in advanced mode.
        void Cols() { var v = Advanced ? Visibility.Visible : Visibility.Collapsed; seen.Visibility = v; where.Visibility = v; }
        var empty = Kit.Card(new TextBlock { Text = "Nothing yet. Hover items in game and they appear here.", Foreground = Theme.Dim });
        empty.VerticalAlignment = VerticalAlignment.Top;
        var gridCard = Kit.Card(grid, new Thickness(6));
        var body = new Grid();
        body.Children.Add(gridCard); body.Children.Add(empty);
        p.Children.Add(body);
        // Reload every time the page is shown: new items arrive while you play.
        void Reload()
        {
            all.Clear(); all.AddRange(_s.Items.Values.OrderByDescending(i => i.PerSlot));
            Show(); Cols();
            empty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            gridCard.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        Reload();
        p.IsVisibleChanged += (_, _) => { if (p.IsVisible) Reload(); };
        return p;
    }

    // ------------------------------------------------------------ general

    private UIElement GeneralPage()
    {
        var st = _s.Settings;
        var p = Page("General", "Changes apply right away.");
        void Saved() { _s.NotifyChanged(); _refreshOverlay(); }
        Toggle Sw(bool on, Action<bool> set) { var t = new Toggle(on); t.Toggled += v => { set(v); Saved(); }; return t; }

        var list = Sw(st.ShowCollections, v => st.ShowCollections = v);
        FollowHotkey(p, list);
        p.Children.Add(Kit.Section("On screen"));
        p.Children.Add(Kit.Group(
            Kit.Row("Hover cards", "Value, sets and room info when you hover an item or key.", Sw(st.AutoHoverCard, v => st.AutoHoverCard = v)),
            Kit.Row("Session pill", "Time, net and $/hr in the top right corner.", Sw(st.ShowSessionPill, v => st.ShowSessionPill = v)),
            Kit.Row("Harvest timer", "Countdown to your next weed harvest, next to the pill.", Sw(st.ShowHarvestTimer, v => st.ShowHarvestTimer = v)),
            Kit.Row("Collection list", "What you still need for your sets, on the right side.", list),
            Kit.Row("Hide from recordings", "Keeps the overlay out of clips. Leave on: it helps the overlay read the screen.", Sw(st.HideFromCapture, v => st.HideFromCapture = v))));

        var scale = new Slider { Minimum = 0.8, Maximum = 1.5, Value = st.CardScale, Width = 180, TickFrequency = 0.05, IsSnapToTickEnabled = true };
        var scaleText = new TextBlock { Text = $"{st.CardScale * 100:0}%", Foreground = Theme.Dim, Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        scale.ValueChanged += (_, _) => { st.CardScale = scale.Value; scaleText.Text = $"{scale.Value * 100:0}%"; };
        scale.PreviewMouseLeftButtonUp += (_, _) => Saved();
        scale.LostKeyboardFocus += (_, _) => Saved();
        p.Children.Add(Kit.Group(Kit.Row("Card size", "", Kit.Line(scale, scaleText))));

        p.Children.Add(Kit.Section("Your server"));
        var day = new ComboBox { Width = 140, ItemsSource = new[] { "Not set" }.Concat(Enum.GetNames<DayOfWeek>()).ToList(), SelectedIndex = st.WipeDay is DayOfWeek d ? (int)d + 1 : 0 };
        var time = Kit.Box(70, st.WipeTime);
        void SaveWipe()
        {
            st.WipeDay = day.SelectedIndex <= 0 ? null : (DayOfWeek)(day.SelectedIndex - 1);
            st.WipeTime = TimeSpan.TryParse(time.Text, out _) ? time.Text : "18:00";
            Saved();
        }
        day.SelectionChanged += (_, _) => SaveWipe();
        time.LostKeyboardFocus += (_, _) => SaveWipe();
        var bonus = Kit.Box(60, st.FenceBonusPercent.ToString());
        bonus.LostKeyboardFocus += (_, _) => { st.FenceBonusPercent = (int)Num(bonus.Text); bonus.Text = st.FenceBonusPercent.ToString(); Saved(); };
        p.Children.Add(Kit.Group(
            Kit.Row("Weekly wipe", "The day and time your server opened. Shows a countdown in the pill.", Kit.Line(day, new TextBlock { Text = "at", Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) }, time)),
            Kit.Row("Fence bonus", "Read from the fence screen for you. Fix it here if it's wrong.", Kit.Line(bonus, new TextBlock { Text = "%", Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }))));

        p.Children.Add(Kit.Section("Updates"));
        var upRow = new StackPanel();
        void ShowUpdateRow()
        {
            upRow.Children.Clear();
            bool ready = _updater?.State == UpdateState.Ready;
            var b = ready ? Kit.Button("Restart and update", () => _restartAndUpdate?.Invoke(), primary: true)
                          : Kit.Button("Check now", () => { if (_updater != null) _ = System.Threading.Tasks.Task.Run(_updater.CheckAsync); });
            b.Margin = new Thickness(0);
            b.IsEnabled = _updater?.State is not (null or UpdateState.NotInstalled or UpdateState.Checking or UpdateState.Downloading);
            string news = ready && _updater!.Notes.Trim().Length > 0 ? "\n" + _updater.Notes.Trim() : "";
            upRow.Children.Add(Kit.Row($"Version {AppInfo.Version}", (_updater?.StatusText ?? "") + news, b));
        }
        _updateViews.Add(ShowUpdateRow); ShowUpdateRow();
        p.Children.Add(Kit.Group(upRow,
            Kit.Row("Get updates automatically", "Downloads new versions quietly. They never install while you play.", Sw(st.AutoUpdate, v => st.AutoUpdate = v))));

        p.Children.Add(Kit.Section("More"));
        var advCheck = new CheckBox { IsChecked = st.AdvancedMode };
        advCheck.Checked += (_, _) => { st.AdvancedMode = true; Saved(); ApplyAdvanced(); RefreshSession(); };
        advCheck.Unchecked += (_, _) => { st.AdvancedMode = false; Saved(); ApplyAdvanced(); RefreshSession(); };
        p.Children.Add(Kit.Group(Kit.Row("Advanced mode", "Shows every detail: grow times, bag prices, boost percents, per-table timers, manual money entries and more.", advCheck)));

        // Advanced: where things live.
        var adv = new StackPanel();
        adv.Children.Add(Kit.Section("Advanced"));
        adv.Children.Add(Kit.Group(
            Kit.Row("Data folder", _s.Dir, Kit.Button("Open", () => OpenUrl(_s.Dir))),
            Kit.Row("Screen reading", $"Windows OCR ({_ocr.LanguageTag}). Never opens or reads the game process.", new TextBlock())));
        p.Children.Add(Adv(adv));
        return Scroll(p);
    }


    // ------------------------------------------------------------ the X

    /// <summary>Set once the program really is going down (tray Quit, an update, Windows shutting off): then nothing is asked.</summary>
    public static bool Quitting { get; set; }

    private Border AskCard()
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Exit or minimize?", FontSize = 20, FontFamily = Theme.Display, Foreground = Theme.Text });
        p.Children.Add(new TextBlock
        {
            Text = "Minimize keeps the overlay running in your game. Exit turns it off.",
            FontSize = 13.5, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 18),
        });
        var buttons = new WrapPanel();
        buttons.Children.Add(Kit.Button("Minimize to taskbar", () => { HideAsk(); WindowState = WindowState.Minimized; }, primary: true));
        buttons.Children.Add(Kit.Button("Exit", () => { HideAsk(); _exit?.Invoke(); }));
        buttons.Children.Add(Kit.Button("Cancel", HideAsk));
        p.Children.Add(buttons);
        var card = Kit.Card(p, new Thickness(26, 22, 18, 24), new Thickness(0));
        card.Width = 400; card.HorizontalAlignment = HorizontalAlignment.Center; card.VerticalAlignment = VerticalAlignment.Center;
        return new Border { Background = Theme.Frozen(Color.FromArgb(0xB4, 0, 0, 0)), Child = card, Visibility = Visibility.Collapsed };
    }

    private void HideAsk() => _ask.Visibility = Visibility.Collapsed;

    /// <summary>Bring the window to the front, as big as it was before it was minimized.</summary>
    public void Bring()
    {
        Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Quitting) return;
        e.Cancel = true;
        _ask.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(Bring);   // closed from the taskbar while minimized: the question has to be seen. Not allowed during the close itself
    }
}
