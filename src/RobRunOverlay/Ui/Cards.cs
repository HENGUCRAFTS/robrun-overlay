using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>Builds the overlay's three surfaces. Pure functions of state, so the test mode can render them to PNG.</summary>
public static class Cards
{
    private static Border Shell(UIElement content, Color accent, double width)
    {
        return new Border
        {
            Width = width,
            Background = Theme.Panel,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.55, Color = Colors.Black },
            Child = new DockPanel
            {
                Children =
                {
                    Dock(new Border { Height = 3, CornerRadius = new CornerRadius(6, 6, 0, 0), Background = new LinearGradientBrush(accent, Color.FromArgb(0, accent.R, accent.G, accent.B), 0) }, System.Windows.Controls.Dock.Top),
                    new Border { Padding = new Thickness(12, 9, 12, 11), Child = content },
                },
            },
        };
    }

    private static T Dock<T>(T e, System.Windows.Controls.Dock d) where T : UIElement { DockPanel.SetDock(e, d); return e; }

    // ------------------------------------------------------------ hover card

    public static FrameworkElement HoverCard(HoverInfo h, Store s)
    {
        var it = h.Item;
        var rc = RarityColor(it.Rarity);
        var p = new StackPanel();

        var head = new DockPanel { LastChildFill = true };
        var rar = Theme.T(Fmt.RarityName(it.Rarity).ToUpperInvariant(), 11, new SolidColorBrush(rc), w: FontWeights.SemiBold);
        rar.VerticalAlignment = VerticalAlignment.Center; rar.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(Dock(rar, System.Windows.Controls.Dock.Right));
        head.Children.Add(Theme.T(it.Name, 18, display: true));
        p.Children.Add(head);

        // Value block
        double mult = 1 + s.Settings.FenceBonusPercent / 100.0;
        long fence = (long)Math.Round(it.Price * mult);
        p.Children.Add(Theme.Rule());
        p.Children.Add(Theme.KeyValue(s.Settings.FenceBonusPercent > 0 ? $"Fence at +{s.Settings.FenceBonusPercent}%" : "Fence price", it.Price > 0 ? Fmt.Full(fence) : "?", Theme.Lime));
        if (it.Slots > 0)
        {
            long per = (long)Math.Round(fence / (double)it.Slots);
            string rank = h.Rank > 0 && h.RankOf >= 5 ? $"   #{h.Rank} of {h.RankOf}" : "";
            p.Children.Add(Theme.KeyValue($"Per slot ({it.SizeText}){rank}", Fmt.Full(per), per >= 10000 ? Theme.Gold : Theme.Text));
        }
        else p.Children.Add(Theme.KeyValue("Per slot", "set size in Items tab", Theme.Faint));

        // Key / lock block: what to bring, what is inside, what to watch out for.
        if (h.Match is { } m)
        {
            p.Children.Add(Theme.Rule());
            KeyBlock(p, m, it);
        }
        if (h.Match != null || WipedItems.Any(w => it.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            var wipe = WipeIn(s.Settings);
            string when = wipe is { } wi ? $" in {(wi.TotalDays >= 1 ? $"{(int)wi.TotalDays}d {wi.Hours}h" : Fmt.Span(wi))}" : "";
            var raid = Theme.T($"Lost at the Federal Raid{when}. Use it or sell it.", 11.5, wipe is { } w2 && w2.TotalHours < 12 ? Theme.Bad : Theme.Faint);
            raid.Margin = new Thickness(0, 4, 0, 0);
            p.Children.Add(raid);
        }

        // Collections block: worth keeping, and how much of each set you have already found.
        if (h.Sets.Count > 0)
        {
            p.Children.Add(Theme.Rule());
            p.Children.Add(Theme.T("COLLECTION ITEM  ·  KEEP IT", 11, Theme.Gold, w: FontWeights.SemiBold));
            foreach (var (set, need) in h.Sets.OrderByDescending(x => x.Set.Active).ThenByDescending(x => x.Set.Payout).Take(3))
            {
                int found = set.Items.Count(i => s.IsFound(i.Name));
                string q = need.Qty > 1 ? $"  ·  need ×{need.Qty}" : "";
                string pay = set.Payout > 0 ? $"{set.Tier} crate {Fmt.Money(set.Payout)}" : set.Name;
                p.Children.Add(Theme.T($"{(set.Active ? "★ " : "")}{pay}  ·  {found}/{set.Items.Count} found{q}", 13, set.Active ? Theme.Gold : Theme.Text, w: FontWeights.SemiBold));
                var rest = set.Items.Where(i => !string.Equals(i.Name, need.Name, StringComparison.OrdinalIgnoreCase))
                                    .Select(i => (s.IsFound(i.Name) ? "✓ " : "○ ") + (i.Qty > 1 ? $"{i.Qty}× " : "") + i.Name);
                p.Children.Add(Theme.T(string.Join("   ", rest), 11.5, Theme.Dim));
            }
            if (h.Sets.Count > 3) p.Children.Add(Theme.T($"+{h.Sets.Count - 3} more sets", 12, Theme.Faint));
        }

        // Footer
        string where = it.TopSource.Length > 0 ? $"  ·  mostly in {Title(it.TopSource)}" : "";
        p.Children.Add(Theme.Rule());
        p.Children.Add(Theme.T($"Seen {it.Seen}×{where}", 11.5, Theme.Faint));

        return Shell(p, rc, 300 * s.Settings.CardScale);
    }

    /// <summary>Items the weekly Federal Raid takes with it, besides keys.</summary>
    private static readonly string[] WipedItems = { "Evidence", "Deposit Box Keys", "USB Hacking Tool" };

    /// <summary>Rarity colour, with red for the Exotic ID cards (not in the shared theme).</summary>
    public static Color RarityColor(Rarity r) => r == Rarity.Exotic ? Color.FromRgb(0xFF, 0x4D, 0x4D) : Theme.RarityColor(r);

    private static readonly Color DrillColor = Color.FromRgb(0xFF, 0x9F, 0x43), UsbColor = Color.FromRgb(0x4D, 0xA6, 0xFF), ToolColor = Color.FromRgb(0xFF, 0x6B, 0x5E);

    private static void KeyBlock(StackPanel p, LockMatch m, ItemInfo it)
    {
        var lk = m.Lock;
        string tier = lk.KeyName().ToUpperInvariant();
        if (m.Ambiguous)
        {
            // The key only names an area. Same kit everywhere (two hotel safes): say it once. Otherwise one line each.
            var all = m.Candidates;
            p.Children.Add(Section($"{tier}  ·  ONE OF {all.Count}"));
            if (all.Select(c => c.KitLine()).Distinct().Count() == 1)
            {
                string places = all.Select(c => c.District).Distinct().Count() == 1 && lk.District.Length > 0
                    ? string.Join(" or ", all.Select(c => c.Building)) + " · " + lk.District
                    : string.Join(" or ", all.Select(c => c.Title));
                p.Children.Add(Theme.T(places, 14, Theme.Text, display: true));
                Contents(p, lk, it, brief: true);
            }
            else
            {
                foreach (var c in all)
                {
                    var t = Theme.T(c.Title, 13.5, Theme.Text, display: true); t.Margin = new Thickness(0, 3, 0, 0);
                    p.Children.Add(t);
                    p.Children.Add(Theme.T(c.KitLine(compact: true), 11.5, Theme.Dim));
                }
                if (all.Any(c => !c.IsSmallSafe())) p.Children.Add(Theme.T("No decoder needed.", 11, Theme.Faint));
            }
            p.Children.Add(Theme.T("Picking it up marks the exact lock on your map.", 11, Theme.Faint));
            return;
        }

        p.Children.Add(Section($"{tier}  ·  OPENS {lk.Kind.ToUpperInvariant()}"));
        p.Children.Add(Theme.T(lk.Title, 14.5, Theme.Text, display: true));
        Contents(p, lk, it, brief: false);

        // The player's own notes, kept apart from the guide facts.
        if (lk.HasNotes)
        {
            var chips = LockChips(lk);
            if (chips.Children.Count > 0 || lk.Notes.Length > 0) p.Children.Add(Section("YOUR NOTES", 4));
            if (chips.Children.Count > 0) { chips.Margin = new Thickness(0, 2, 0, 0); p.Children.Add(chips); }
            if (lk.Notes.Length > 0) p.Children.Add(Theme.T(lk.Notes, 12, Theme.Dim));
        }
        else if (!lk.IsSmallSafe() && lk.InsideList().Count == 0 && lk.BringList().Count == 0)
            p.Children.Add(Theme.T("Nothing known yet. Ctrl+Shift+O, Keys & locks, to note what is inside.", 11.5, Theme.Faint));
        if (lk.Opened > 0) p.Children.Add(Theme.T($"Opened {lk.Opened}×", 11.5, Theme.Faint));
    }

    /// <summary>The facts for one lock: one line for a small safe; BRING / INSIDE / WATCH rows for rooms and vaults.</summary>
    /// <summary>The same facts the hover card shows (bring, inside, watch, notes from the guides), for the Keys tab.</summary>
    public static FrameworkElement KeyFacts(LockInfo lk)
    {
        var p = new StackPanel();
        Contents(p, lk, null, brief: false);
        return p;
    }

    private static void Contents(StackPanel p, LockInfo lk, ItemInfo? it, bool brief)
    {
        if (lk.IsSmallSafe())
        {
            p.Children.Add(Theme.T("Opens 1 small safe. Nothing to bring.", 13, Theme.Good, w: FontWeights.SemiBold));
            if (!brief) foreach (var k in lk.Known) p.Children.Add(Theme.T("• " + k, 11.5, Theme.Dim));
            return;
        }

        var bring = new WrapPanel();
        var keyRarity = lk.Rarity != Rarity.Unknown ? lk.Rarity : it?.Rarity ?? Rarity.Unknown;
        bring.Children.Add(Theme.Chip(lk.KeyChip(), RarityColor(keyRarity), true));
        if (lk.MiniDrills is int d && d > 0) bring.Children.Add(Theme.Chip(lk.BringList()[0], DrillColor, true));
        foreach (var b in lk.BringList().Skip(lk.MiniDrills > 0 ? 1 : 0))
            bring.Children.Add(Theme.Chip(b, b.Contains("USB") ? UsbColor : ToolColor, true));
        p.Children.Add(Labeled("BRING", bring, 7));

        var small = new List<string>();
        if (lk.NoDecoder) small.Add("No decoder needed");
        if (lk.DrillTime().Length > 0) small.Add(lk.DrillTime());
        if (small.Count > 0) { var sm = Theme.T(string.Join("  ·  ", small), 11, Theme.Faint); sm.Margin = new Thickness(LabelWidth, -2, 0, 2); p.Children.Add(sm); }

        var inside = lk.InsideList();
        p.Children.Add(Labeled("INSIDE", inside.Count > 0 ? Flow(inside, 12.5, Theme.Text) : Theme.T("not reported yet", 12, Theme.Faint), 3));
        if (lk.Watch.Count > 0)
        {
            var w = new StackPanel();
            foreach (var x in lk.Watch) w.Children.Add(Theme.T(x, 12, new SolidColorBrush(DrillColor)));
            p.Children.Add(Labeled("WATCH", w, 3));
        }
        if (brief) return;
        foreach (var k in lk.Known) { var kt = Theme.T("• " + k, 11.5, Theme.Dim); kt.Margin = new Thickness(0, 2, 0, 0); p.Children.Add(kt); }
        foreach (var n in lk.FactNotes()) { var nt = Theme.T(n, 10.5, Theme.Faint); nt.Margin = new Thickness(0, 3, 0, 0); p.Children.Add(nt); }
    }

    private const double LabelWidth = 50;

    /// <summary>Short items with dots between them, wrapping between items rather than inside one.</summary>
    private static WrapPanel Flow(List<string> items, double size, Brush fg)
    {
        var w = new WrapPanel();
        for (int i = 0; i < items.Count; i++)
        {
            var t = Theme.T(items[i] + (i < items.Count - 1 ? "  ·  " : ""), size, fg);
            t.TextWrapping = TextWrapping.NoWrap;
            w.Children.Add(t);
        }
        return w;
    }

    /// <summary>A small grey label on the left ("BRING") and its content beside it.</summary>
    private static Grid Labeled(string label, UIElement content, double top)
    {
        var g = new Grid { Margin = new Thickness(0, top, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Theme.T(label, 10, Theme.Faint, w: FontWeights.SemiBold); l.Margin = new Thickness(0, 3, 0, 0);
        g.Children.Add(l);
        Grid.SetColumn(content, 1); g.Children.Add(content);
        return g;
    }

    private static TextBlock Section(string s, double top = 0) { var t = Theme.T(s, 11, Theme.Faint, w: FontWeights.SemiBold); t.Margin = new Thickness(0, top, 0, 1); return t; }

    private static WrapPanel LockChips(LockInfo lk)
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var warn = Color.FromRgb(0xFF, 0x9F, 0x43);
        var ok = Color.FromRgb(0x7D, 0xE0, 0x6A);
        if (lk.Drills is int d) chips.Children.Add(Theme.Chip(d == 0 ? "No drill" : $"{d} drill{(d == 1 ? "" : "s")}", warn, true));
        if (lk.UsbStation == true) chips.Children.Add(Theme.Chip("USB flashing station", Color.FromRgb(0x4D, 0xA6, 0xFF), true));
        if (lk.WeedPlants == true) chips.Children.Add(Theme.Chip("Weed plants", ok));
        if (lk.Medical == true) chips.Children.Add(Theme.Chip("Medical crates", Color.FromRgb(0xFF, 0x6B, 0x8B)));
        if (lk.Jewelry == true) chips.Children.Add(Theme.Chip("Jewelry", Color.FromRgb(0xF7, 0xB2, 0x2E)));
        if (lk.Electronics == true) chips.Children.Add(Theme.Chip("Electronics", Color.FromRgb(0x4D, 0xD0, 0xE1)));
        if (lk.Weapons == true) chips.Children.Add(Theme.Chip("Weapons", Color.FromRgb(0xC8, 0xC8, 0xC8)));
        if (lk.Cash == true) chips.Children.Add(Theme.Chip("Cash", ok));
        if (lk.Art == true) chips.Children.Add(Theme.Chip("Art", Color.FromRgb(0xB9, 0x6B, 0xFF)));
        if (lk.Cameras is int c && c > 0) chips.Children.Add(Theme.Chip($"{c} camera{(c == 1 ? "" : "s")}", Color.FromRgb(0xFF, 0x6B, 0x5E)));
        return chips;
    }

    private static string Title(string s) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());

    // ------------------------------------------------------------ session pill

    // A font's capitals do not sit in the middle of its line box (there is room for accents above and descenders
    // below), so centring boxes leaves the letters low. CapCentred shifts each text so the middle of its capitals
    // and digits is the middle of its box; the label and the value then share one centre line, and equal padding
    // puts that line in the middle of the pill. Extra nudges stay settable for ROBRUN_NUDGE experiments.
    public static double PillLabelNudge = 0, PillValueNudge = 0, PillPadTop = 5.5, PillPadBottom = 5.5;

    private static readonly Dictionary<(string, double, int), double> CapShift = new();

    /// <summary>How far (in px) to move text up so its capitals sit in the middle of its line box.</summary>
    public static double CapOffset(FontFamily family, double size, FontWeight weight)
    {
        var key = (family.Source, size, weight.ToOpenTypeWeight());
        if (CapShift.TryGetValue(key, out var v)) return v;
        var ft = new FormattedText("H0", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal), size, Brushes.White, 1.0);
        var ink = ft.BuildGeometry(new Point(0, 0)).Bounds;
        v = ink.IsEmpty ? 0 : (ink.Top + ink.Bottom) / 2 - ft.Height / 2;
        CapShift[key] = v;
        return v;
    }

    public static TextBlock CapCentred(string text, double size, FontFamily family, FontWeight weight, Brush fg, double nudge = 0) => new()
    {
        Text = text, FontSize = size, FontFamily = family, FontWeight = weight, Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
        RenderTransform = new TranslateTransform(0, -CapOffset(family, size, weight) + nudge),
    };

    /// <summary>"SESSION 1h 14m": a small grey label and a value, centred on one line, as in the session pill.</summary>
    private static StackPanel PillPair(string label, string value, Brush vb)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var l = CapCentred(label, 10.5, Theme.Body, FontWeights.SemiBold, Theme.Faint, PillLabelNudge);
        l.Margin = new Thickness(0, 0, 5, 0);
        sp.Children.Add(l);
        sp.Children.Add(CapCentred(value, 13.5, Theme.Display, FontWeights.Normal, vb, PillValueNudge));
        return sp;
    }

    private static Thickness PillPadding => new(12, PillPadTop, 12, PillPadBottom);

    public static FrameworkElement SessionPill(Store s, bool expanded)
    {
        var ss = s.Session;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string label, string value, Brush vb)
        {
            if (row.Children.Count > 0) row.Children.Add(new Border { Width = 1, Background = Theme.Line, Margin = new Thickness(10, 3, 10, 3) });
            row.Children.Add(PillPair(label, value, vb));
        }
        Add("SESSION", Fmt.Span(ss.Elapsed), Theme.Text);
        Add("NET", (ss.Net >= 0 ? "+" : "") + Fmt.Money(ss.Net), ss.Net >= 0 ? Theme.Good : Theme.Bad);
        if (ss.PerHour != 0) Add("/HR", Fmt.Money((long)ss.PerHour), Theme.Text);
        if (ss.LastBagValue > 0) Add("AT RISK", Fmt.Money(ss.LastBagValue), Theme.Gold);
        if (WipeIn(s.Settings) is { } w) Add("WIPE", w.TotalDays >= 1 ? $"{(int)w.TotalDays}d {w.Hours}h" : Fmt.Span(w), w.TotalHours < 12 ? Theme.Bad : Theme.Dim);

        var root = new StackPanel();
        root.Children.Add(row);
        if (expanded)
        {
            root.Children.Add(Theme.Rule());
            root.Children.Add(Theme.KeyValue("Earned", Fmt.Full(ss.Earned), Theme.Good));
            root.Children.Add(Theme.KeyValue("Spent", Fmt.Full(ss.Spent), Theme.Bad));
            if (ss.LastCash is long cash) root.Children.Add(Theme.KeyValue("Cash", $"{Fmt.Full(cash)}  ·  {(ss.LastCashAt is DateTime at ? at.ToString("HH:mm") : "")}", Theme.Dim));
            var runs = ss.Runs();
            if (runs.Count > 0)
            {
                root.Children.Add(Theme.Rule());
                root.Children.Add(Theme.T("RUNS", 10.5, Theme.Faint, w: FontWeights.SemiBold));
                foreach (var r in runs.TakeLast(6).Reverse())
                    root.Children.Add(Theme.KeyValue($"#{r.No}  {r.To:HH:mm}  ·  {Fmt.Span(r.To - r.From)}", (r.Income - r.Spent >= 0 ? "+" : "") + Fmt.Money(r.Income - r.Spent), r.Income - r.Spent >= 0 ? Theme.Good : Theme.Bad));
                var best = runs.OrderByDescending(r => r.Income - r.Spent).First();
                root.Children.Add(Theme.T($"Best run #{best.No}: {Fmt.Money(best.Income - best.Spent)}", 11.5, Theme.Faint));
            }
            else root.Children.Add(Theme.T("No sales yet. Runs appear when you complete a fence deal.", 11.5, Theme.Faint));
        }

        return new Border
        {
            Background = Theme.PanelSoft, CornerRadius = new CornerRadius(expanded ? 8 : 14),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Padding = expanded ? new Thickness(12, PillPadTop, 12, 8) : PillPadding, Child = root,
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.45 },
            MinWidth = expanded ? 300 : 0,
        };
    }

    public static TimeSpan? WipeIn(Settings st)
    {
        if (st.WipeDay is not DayOfWeek day || !TimeSpan.TryParse(st.WipeTime, out var at)) return null;
        var now = DateTime.Now;
        var next = now.Date.AddDays(((int)day - (int)now.DayOfWeek + 7) % 7).Add(at);
        if (next <= now) next = next.AddDays(7);
        return next - now;
    }

    // ------------------------------------------------------------ farm

    /// <summary>Minutes from planting to ready on this table, with its boosts.</summary>
    public static double? CycleMinutes(FarmState f, FarmTable t) => FarmTimer.Cycle(f, t).TotalMinutes;

    public static TimeSpan? FarmNextReady(Store s) => FarmTimer.NextReady(s.Farm, DateTime.Now);

    public static (double PerHour, double PerCycle) FarmIncome(Store s) => FarmTimer.Income(s.Farm, 1 + s.Settings.FenceBonusPercent / 100.0);

    private static readonly Color FarmAccent = Color.FromRgb(0xD4, 0xF5, 0x3C);

    /// <summary>The small always-on harvest countdown next to the session pill (Ctrl+Shift+T hides it). Hidden while nothing is timed.</summary>
    public static FrameworkElement? HarvestChip(Store s)
    {
        if (FarmNextReady(s) is not { } left) return null;
        bool ready = left <= TimeSpan.Zero;
        var row = PillPair("HARVEST", ready ? "READY" : Fmt.Span(left), ready ? Theme.Lime : Theme.Text);
        return new Border
        {
            Background = Theme.PanelSoft, CornerRadius = new CornerRadius(14),
            BorderBrush = new SolidColorBrush(ready ? Color.FromArgb(0x90, 0xD4, 0xF5, 0x3C) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Padding = PillPadding, Child = row,
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.45 },
        };
    }

    public static FrameworkElement FarmPanel(Store s)
    {
        var f = s.Farm; var now = DateTime.Now;
        var p = new StackPanel();
        p.Children.Add(Theme.T("WEED FARM", 17, Theme.Lime, display: true));
        p.Children.Add(Theme.Rule());

        var planted = f.Tables.Where(t => t.Planted > 0).ToList();
        if (planted.Count == 0)
        {
            p.Children.Add(Theme.T("Set up your tables in Ctrl+Shift+O → Weed farm, or open each grow table.", 12.5, Theme.Text));
            return Shell(p, FarmAccent, 300);
        }

        var next = FarmNextReady(s);
        bool readyNow = next is { } n0 && n0 <= TimeSpan.Zero;
        p.Children.Add(Theme.T("NEXT HARVEST", 10.5, Theme.Faint, w: FontWeights.SemiBold));
        p.Children.Add(Theme.T(next is { } n ? (readyNow ? "READY" : Fmt.Span(n)) : "not timed", 24, readyNow ? Theme.Lime : next == null ? Theme.Dim : Theme.Text, display: true));
        var (perHour, perCycle) = FarmIncome(s);
        bool adv = s.Settings.AdvancedMode;
        if (adv) p.Children.Add(Theme.KeyValue("Per hour", "≈ " + Fmt.Money((long)perHour), Theme.Good));
        p.Children.Add(Theme.KeyValue("Per harvest", "≈ " + Fmt.Money((long)perCycle), Theme.Gold));
        p.Children.Add(Theme.Rule());
        if (!adv)
        {
            p.Children.Add(Theme.T(FarmTimer.AnyUntimed(f) ? "Harvested? Ctrl+Shift+F starts the timer." : "After a harvest: Ctrl+Shift+F", 12, Theme.Faint));
            return Shell(p, FarmAccent, 260);
        }

        int g = planted.Sum(t => t.Slots.Count(r => r == Rarity.Uncommon)), pu = planted.Sum(t => t.Slots.Count(r => r == Rarity.Epic)), y = planted.Sum(t => t.Slots.Count(r => r == Rarity.Legendary));
        var mix = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        mix.Children.Add(Theme.Chip($"{g} green", Theme.RarityColor(Rarity.Uncommon)));
        mix.Children.Add(Theme.Chip($"{pu} purple", Theme.RarityColor(Rarity.Epic)));
        mix.Children.Add(Theme.Chip($"{y} yellow", Theme.RarityColor(Rarity.Legendary)));
        p.Children.Add(mix);

        foreach (var t in planted)
        {
            var ra = FarmTimer.IsTimed(t) ? FarmTimer.ReadyAt(f, t) : null;
            bool ready = ra is DateTime r0 && r0 <= now;
            string eta = ra is DateTime r ? (ready ? "READY" : "ready in " + FarmTimer.Short(r - now)) : "not timed";
            string boost = t.SpeedBonus > 0 ? $"  ·  +{t.SpeedBonus * 100:0}%" : "";
            p.Children.Add(Theme.KeyValue($"{t.Name}  ·  {t.Planted} plant{(t.Planted == 1 ? "" : "s")}{boost}", eta, ready ? Theme.Lime : ra == null ? Theme.Faint : Theme.Dim));
        }

        p.Children.Add(Theme.Rule());
        p.Children.Add(Theme.T(FarmTimer.AnyUntimed(f) ? "Harvested? Ctrl+Shift+F starts the timer." : "After a harvest: Ctrl+Shift+F", 12, Theme.Faint));
        return Shell(p, FarmAccent, 300);
    }

    public static FrameworkElement ToastView(string text) => new Border
    {
        Background = Theme.Panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6, 14, 7),
        BorderBrush = Theme.Lime, BorderThickness = new Thickness(1),
        Child = new TextBlock { Text = text, Foreground = Theme.Text, FontSize = 13.5, FontFamily = Theme.Display },
    };
}
