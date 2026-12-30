#pragma warning disable WPF0001 // ThemeMode (Fluent dark) is marked experimental
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RobRunOverlay.Core;

namespace RobRunOverlay.Ui;

/// <summary>
/// --rendereditor out.png [icons]: draws the farm editor with demo tables to a PNG, without opening a window.
/// With "icons", the plant and boost pictures are first cropped from testdata\growtable.png and modify.png.
/// iconsfrom=folder uses the pictures in that folder, tables=3 sets how many tables, "advanced" turns advanced mode on.
/// window=1260x860 draws the whole Weed farm page in a control window of that size (kept off screen), scroll=300 scrolls it.
/// </summary>
internal static class FarmEditorRender
{
    public static int Run(string[] args)
    {
        string outPath = Path.GetFullPath(args[1]);
        bool icons = args.Skip(2).Contains("icons"), advanced = args.Contains("advanced");
        string? Opt(string key) => args.FirstOrDefault(a => a.StartsWith(key + "="))?[(key.Length + 1)..];
        string tmp = Path.Combine(Path.GetTempPath(), "rro-render-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            Directory.CreateDirectory(tmp);
            Log.Init(tmp);
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { app.ThemeMode = ThemeMode.Dark; } catch { }
            var s = new Store(Path.Combine(tmp, "data"));   // points Icons at data\icons
            if (icons && Tests.EditorTests.TestData() is string td) Tests.EditorTests.CaptureFromTestData(td);
            var now = new DateTime(2026, 12, 28, 18, 0, 0);
            if (Opt("iconsfrom") is string from)
            {
                Directory.CreateDirectory(Icons.Dir);
                foreach (var f in Directory.GetFiles(from, "*.png")) File.Copy(f, Path.Combine(Icons.Dir, Path.GetFileName(f)), true);
            }
            Demo(s.Farm, now, Opt("tables") is string n ? int.Parse(n) : icons ? 4 : 6);
            s.Settings.FenceBonusPercent = 10;
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            if (Opt("window") is string size)
            {
                var wh = size.Split('x').Select(int.Parse).ToArray();
                // The page uses the real clock, so move the demo plants to it.
                var shift = DateTime.Now - now;
                foreach (var t in s.Farm.Tables) for (int i = 0; i < t.PlantedAt.Count; i++) if (t.PlantedAt[i] is DateTime d) t.PlantedAt[i] = d + shift;
                s.Settings.AdvancedMode = advanced;
                var ocr = new Ocr();
                var w = new ControlWindow(s, new Engine(s, ocr), ocr, () => { }) { Left = -6000, Top = 0, Width = wh[0], Height = wh[1], ShowActivated = false, ShowInTaskbar = false };
                w.Show(); w.ShowTab(3); w.UpdateLayout();
                var page = (FrameworkElement)w.Content;
                if (Opt("scroll") is string y && Find<ScrollViewer>(page) is { } sv) { sv.ScrollToVerticalOffset(double.Parse(y)); w.UpdateLayout(); w.UpdateLayout(); }
                Save(page, (int)page.ActualWidth, (int)page.ActualHeight, outPath);
                ControlWindow.Quitting = true; w.Close();
                return 0;
            }
            var ed = new FarmEditor(s) { Clock = () => now };
            ed.SetAdvanced(advanced);
            ed.RefreshAll();
            const double W = 1000;
            var root = new Border { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), Padding = new Thickness(20, 16, 20, 16), Child = ed, Width = W };
            System.Windows.Documents.TextElement.SetForeground(root, Theme.Text);
            root.Measure(new Size(W, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            Save(root, (int)W, (int)Math.Ceiling(root.DesiredSize.Height), outPath);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.ToString()); return 1; }
        finally
        {
            Icons.SaveInline = false;
            Icons.Init("");
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static T? Find<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if ((c as T ?? Find<T>(c)) is { } hit) return hit;
        }
        return null;
    }

    private static void Save(Visual v, int w, int h, string path)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        Console.WriteLine($"wrote {path} {w}x{h}");
    }

    /// <summary>Six tables in different states: timed, ready, not timed, empty, with and without boosts.</summary>
    private static void Demo(FarmState f, DateTime now, int count)
    {
        const Rarity G = Rarity.Uncommon, P = Rarity.Epic, Y = Rarity.Legendary, E = Rarity.Unknown;
        f.Tables.Clear();
        f.GrowMinutes = 56; f.GrowMinutesLearned = true;
        void Add(Rarity[] slots, Rarity[] boosts, double? minutesAgo, int?[]? pct = null)
        {
            var t = FarmEdit.AddTable(f)!;
            for (int i = 0; i < 6; i++) FarmEdit.Plant(t, i, slots[i], minutesAgo is double m ? now.AddMinutes(-m) : now);
            if (minutesAgo == null) for (int i = 0; i < 6; i++) t.PlantedAt[i] = null;
            for (int k = 0; k < 3; k++) FarmEdit.SetBoost(t, k, boosts[k]);
            if (pct != null) for (int k = 0; k < 3; k++) FarmEdit.SetPercent(t, k, pct[k]);
        }
        Add(new[] { G, G, G, G, P, G }, new[] { E, P, G }, 20);
        Add(new[] { Y, Y, P, E, E, E }, new[] { E, E, E }, null);
        Add(new[] { P, P, P, P, P, P }, new[] { Y, P, G }, 60);
        Add(new[] { G, G, P, P, Y, Y }, new[] { G, E, E }, 5, new int?[] { 30, null, null });
        Add(new[] { E, E, E, E, E, E }, new[] { E, E, E }, null);
        Add(new[] { G, G, G, G, G, G }, new[] { G, G, G }, 16);
        while (f.Tables.Count > count) f.Tables.RemoveAt(f.Tables.Count - 1);
    }
}
