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
/// </summary>
internal static class FarmEditorRender
{
    public static int Run(string[] args)
    {
        string outPath = Path.GetFullPath(args[1]);
        bool icons = args.Skip(2).Contains("icons");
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
            Demo(s.Farm, now, icons ? 4 : 6);
            s.Settings.FenceBonusPercent = 10;
            var ed = new FarmEditor(s) { Clock = () => now };
            ed.RefreshAll();
            const double W = 1000;
            var root = new Border { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), Padding = new Thickness(20, 16, 20, 16), Child = ed, Width = W };
            System.Windows.Documents.TextElement.SetForeground(root, Theme.Text);
            root.Measure(new Size(W, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)W, (int)Math.Ceiling(root.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            using (var fs = File.Create(outPath)) enc.Save(fs);
            Console.WriteLine($"wrote {outPath} {rtb.PixelWidth}x{rtb.PixelHeight}");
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
