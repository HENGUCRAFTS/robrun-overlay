#pragma warning disable WPF0001 // ThemeMode (Fluent dark) is marked experimental
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>
/// --renderui outDir: draws the overlay pills (big, so centring can be checked) and every page of the control window
/// to PNGs, and writes pills.txt with the gap above and below the text in each pill (equal = centred).
/// </summary>
internal static class UiRender
{
    private static double _scale = 1;   // scale=2 draws everything twice as sharp (pictures for the website)

    public static int Run(string[] args)
    {
        if (args.FirstOrDefault(a => a.StartsWith("scale=")) is { } sc) _scale = double.Parse(sc[6..], System.Globalization.CultureInfo.InvariantCulture);
        string outDir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(outDir);
        string tmp = Path.Combine(Path.GetTempPath(), "rro-ui-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            Directory.CreateDirectory(tmp);
            Log.Init(tmp);
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { app.ThemeMode = ThemeMode.Dark; } catch { }
            var s = new Store(Path.Combine(tmp, "data"));
            Demo(s);
            if (args.Contains("advanced")) s.Settings.AdvancedMode = true;

            var report = new StringBuilder();
            Pills(s, outDir, report);
            File.WriteAllText(Path.Combine(outDir, "pills.txt"), report.ToString());
            Console.Write(report);

            // hud=shot.png: the whole overlay laid over a screenshot of the game, at that size (size=1920x1080 for another).
            if (args.Contains("icons") && Tests.EditorTests.TestData() is string td) Tests.EditorTests.CaptureFromTestData(td);
            foreach (var a in args.Where(a => a.StartsWith("hud="))) Hud(s, a[4..], args.FirstOrDefault(x => x.StartsWith("size=")), outDir);
            if (args.Contains("hudonly")) return 0;

            var ocr = new Ocr();
            var engine = new Engine(s, ocr);
            // updates=folder: show the update row as an installed copy sees it when that folder holds a newer release.
            Updater? up = null;
            if (args.FirstOrDefault(a => a.StartsWith("updates=")) is { } uf) { up = new Updater(uf[8..]); System.Threading.Tasks.Task.Run(up.CheckAsync).Wait(); }
            var w = new ControlWindow(s, engine, ocr, () => { }, up) { Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            w.Show();
            for (int i = 0; i < ControlWindow.PageCount; i++)
            {
                w.ShowTab(i);
                w.UpdateLayout();
                var root = (FrameworkElement)w.Content;
                Save(root, (int)root.ActualWidth, (int)root.ActualHeight, Path.Combine(outDir, $"page{i}-{ControlWindow.PageNames[i].Replace(' ', '_')}.png"));
            }
            w.ShowTab(0); w.Close();   // the X: asks, does not close
            w.UpdateLayout();
            var asked = (FrameworkElement)w.Content;
            Save(asked, (int)asked.ActualWidth, (int)asked.ActualHeight, Path.Combine(outDir, "ask.png"));
            ControlWindow.Quitting = true; w.Close();
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.ToString()); return 1; }
        finally { Icons.Init(""); try { Directory.Delete(tmp, true); } catch { } }
    }

    private static void Demo(Store s)
    {
        var now = DateTime.Now;
        var ss = s.Session;
        ss.Start = now.AddMinutes(-74);
        ss.Events.Add(new MoneyEvent { Time = now.AddMinutes(-50), Kind = MoneyKind.Income, Amount = 48_500, Source = "Fence: 6 items" });
        ss.Events.Add(new MoneyEvent { Time = now.AddMinutes(-31), Kind = MoneyKind.Expense, Amount = 3_000, Source = "Mini Drill" });
        ss.Events.Add(new MoneyEvent { Time = now.AddMinutes(-9), Kind = MoneyKind.Income, Amount = 112_000, Source = "Fence: 9 items" });
        s.Settings.WipeDay = now.AddDays(3).DayOfWeek;
        var f = s.Farm;
        f.Tables.Clear();
        var t = FarmEdit.AddTable(f)!;
        for (int i = 0; i < 6; i++) FarmEdit.Plant(t, i, i < 4 ? Rarity.Uncommon : Rarity.Epic, now.AddMinutes(-20));
        var t2 = FarmEdit.AddTable(f)!;
        for (int i = 0; i < 6; i++) FarmEdit.Plant(t2, i, Rarity.Legendary, now.AddMinutes(-200));
        // One set of each tier, as in the game.
        foreach (var n in new[] { "High-precision Stove", "DIGITAL SOUL", "Fine Wine", "Vial With Supplements" }) s.Sets.First(x => x.Name.Contains(n)).Active = true;
        s.Sets.First(x => x.Name.Contains("Fine Wine")).Items[3].Count(4);
        s.Sets.First(x => x.Name.Contains("DIGITAL SOUL")).Items[1].Count(1);
    }

    /// <summary>hud-NAME.png (bar, countdown, farm panel, list, a message, an item's card) and hud-NAME-open.png (opened session, detailed farm panel).</summary>
    private static void Hud(Store s, string shot, string? size, string outDir)
    {
        int w = 1920, h = 1080;
        if (size != null) { var n = size[5..].Split('x').Select(int.Parse).ToArray(); (w, h) = (n[0], n[1]); }
        var bg = new BitmapImage(); bg.BeginInit(); bg.CacheOption = BitmapCacheOption.OnLoad; bg.UriSource = new Uri(Path.GetFullPath(shot)); bg.EndInit();
        s.Settings.ShowCollections = true;
        void Draw(string name, bool expanded, HoverInfo? hover, string? toast)
        {
            var (root, _) = new OverlayWindow(s).Preview(w, h, true, expanded, hover, toast);
            Mask.Rects = Array.Empty<System.Drawing.Rectangle>();
            root.Background = new ImageBrush(bg) { Stretch = Stretch.UniformToFill };
            root.InvalidateVisual(); root.UpdateLayout();
            Save(root, w, h, Path.Combine(outDir, name + ".png"));
        }
        double k = h / 1080.0;
        var item = new ItemInfo { Name = "Severka Bottle", Rarity = Rarity.Epic, Price = 3_400, Seen = 4, W = 1, H = 2, FoundIn = { ["LIQUOR CABINET"] = 4 } };
        s.Items[item.Name] = item;
        var box = new System.Drawing.Rectangle((int)(980 * k), (int)(420 * k), (int)(352 * k), (int)(178 * k));
        var tip = new Tooltip(item.Name, "A bottle of vodka.", item.Price, item.Rarity, box, null, System.Drawing.Rectangle.Empty);
        string name = "hud-" + Path.GetFileNameWithoutExtension(shot);
        Draw(name, false, new HoverInfo(tip, item, null, s.SetsContaining(item.Name).ToList(), 0, 0), "Farm timer restarted");
        // Second picture: nothing ready yet, a third table without a time, details on.
        var f = s.Farm; var now = DateTime.Now; bool adv = s.Settings.AdvancedMode;
        foreach (var t in f.Tables) for (int i = 0; i < 6; i++) if (t.PlantedAt[i] != null) t.PlantedAt[i] = now.AddMinutes(-20 - 7 * f.Tables.IndexOf(t));
        if (f.Tables.Count == 2)
        {
            var t3 = FarmEdit.AddTable(f)!;
            for (int i = 0; i < 4; i++) { FarmEdit.Plant(t3, i, Rarity.Epic, now); t3.PlantedAt[i] = null; }
            FarmTimer.SetBoost(f.Tables[0], 1, Rarity.Uncommon); FarmTimer.SetBoost(f.Tables[0], 2, Rarity.Uncommon);
        }
        s.Settings.AdvancedMode = true;
        Draw(name + "-open", true, null, null);
        s.Settings.AdvancedMode = adv;
    }

    private static void Pills(Store s, string outDir, StringBuilder report)
    {
        var sp = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(0x3a, 0x34, 0x2c)) };
        void Add(string name, FrameworkElement e)
        {
            e.Margin = new Thickness(0); e.HorizontalAlignment = HorizontalAlignment.Left;
            var host = new Border { Padding = new Thickness(24), Child = e, Background = sp.Background };
            sp.Children.Add(host);
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            report.AppendLine($"{name,-16} {Measure(host, e)}");
        }
        const double Z = 4;
        FrameworkElement Big(FrameworkElement e) { e.LayoutTransform = new ScaleTransform(Z, Z); return e; }

        Add("session pill", Big(Cards.SessionPill(s, false)));
        Add("harvest ready", Big(Cards.HarvestChip(s)!));
        var t2 = s.Farm.Tables[1];
        var keep = t2.PlantedAt.ToArray();
        for (int i = 0; i < 6; i++) t2.PlantedAt[i] = DateTime.Now.AddMinutes(-10);
        Add("harvest timer", Big(Cards.HarvestChip(s)!));
        for (int i = 0; i < 6; i++) t2.PlantedAt[i] = keep[i];
        Add("toast", Big(Cards.ToastView("Farm timer restarted")));
        var farm = Cards.FarmPanel(s); farm.LayoutTransform = new ScaleTransform(1.5, 1.5);
        sp.Children.Add(new Border { Padding = new Thickness(24), Child = farm, Background = sp.Background });

        sp.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        sp.Arrange(new Rect(sp.DesiredSize));
        sp.UpdateLayout();
        Save(sp, (int)Math.Ceiling(sp.DesiredSize.Width), (int)Math.Ceiling(sp.DesiredSize.Height), Path.Combine(outDir, "pills.png"));
    }

    /// <summary>Gaps (in unscaled px) between the text ink and the pill's edge on each side.</summary>
    private static string Measure(Border host, FrameworkElement pill)
    {
        int W = (int)Math.Ceiling(host.ActualWidth), H = (int)Math.Ceiling(host.ActualHeight);
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        var px = new byte[W * H * 4];
        rtb.CopyPixels(px, W * 4, 0);
        var box = pill.TransformToAncestor(host).TransformBounds(new Rect(pill.RenderSize));
        // Clear of the edges and the accent bars.
        int x0 = (int)box.Left + 28, x1 = (int)box.Right - 28, y0 = (int)box.Top + 12, y1 = (int)box.Bottom - 8;
        int top = int.MaxValue, bottom = -1, left = int.MaxValue, right = -1;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 4;
                if (Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) < 0x58) continue;
                top = Math.Min(top, y); bottom = Math.Max(bottom, y); left = Math.Min(left, x); right = Math.Max(right, x);
            }
        if (bottom < 0) return "no ink found";
        const double Z = 4;
        double gt = (top - box.Top) / Z, gb = (box.Bottom - 1 - bottom) / Z, gl = (left - box.Left) / Z, gr = (box.Right - 1 - right) / Z;
        return $"above {gt:0.00}  below {gb:0.00}  (off by {gt - gb:+0.00;-0.00;0})   left {gl:0.00}  right {gr:0.00}  (off by {gl - gr:+0.00;-0.00;0})   size {box.Width / Z:0.#}x{box.Height / Z:0.#}";
    }

    private static void Save(Visual v, int w, int h, string path)
    {
        var rtb = new RenderTargetBitmap((int)Math.Max(1, w * _scale), (int)Math.Max(1, h * _scale), 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        rtb.Render(v);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }
}
