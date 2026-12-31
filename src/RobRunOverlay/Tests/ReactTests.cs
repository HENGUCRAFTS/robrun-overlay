using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

/// <summary>The whole way from a picture of the game to a changed net or farm: one read has to be enough, two for plants.</summary>
internal static class ReactTests
{
    /// <summary>Where the 9 and the 5 of $297.150 are in the shop picture.</summary>
    private static readonly Rectangle FiveAt = new(1943, 50, 9, 15);
    private static readonly Point NineAt = new(1916, 50);

    public static void Run(Action<string, bool, string> check)
    {
        var w = new HarvestWatch(); int n = 0;
        void Bar(params double?[] looks) { foreach (var f in looks) if (w.Feed(f)) n++; }
        Bar(0.1, 0.4, 0.8, 0.97, null, null);
        check("harvest: a full bar counts two looks after it is gone", n == 1 && !w.Active, $"{n}");
        n = 0; w = new HarvestWatch(); Bar(0.1, 0.5, 0.8, null, null, null, null, 0.9, 1.0, null, null);
        check("harvest: a bar that could not be read for a moment counts once", n == 1, $"{n}");
        Bar(0.05, 0.5, 0.99, null, null);
        check("harvest: the next table counts again", n == 2, $"{n}");

        if (EditorTests.TestData() is not { } data) return;
        string dir = Path.Combine(Path.GetTempPath(), "rro-react-" + Guid.NewGuid().ToString("N")[..6]), prev = Icons.Dir;
        Bitmap? screen = null;
        try
        {
            foreach (var size in new[] { new Size(2000, 1125), new Size(2560, 1440), new Size(1920, 1080) })
            {
                var game = new Rectangle(Point.Empty, size); string at = $"react at {size.Height}p";
                void Show(string file, bool spent = false)
                {
                    screen?.Dispose(); screen = new Bitmap(size.Width, size.Height);
                    using var raw = new Bitmap(Path.Combine(data, file));
                    if (spent)
                    {
                        // $297.150 becomes $257.150 with the figure's own 5.
                        using var five = raw.Clone(FiveAt, raw.PixelFormat); using var r = Graphics.FromImage(raw);
                        r.DrawImage(five, new Rectangle(NineAt, five.Size));
                    }
                    // The overlay as it was then is in this picture; its figures are not the game's.
                    if (file == "desk.png") using (var old = Graphics.FromImage(raw)) old.FillRectangle(Brushes.DimGray, 1636, 0, 364, 124);
                    using var g = Graphics.FromImage(screen);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(raw, game);
                }
                var s = new Store(Path.Combine(dir, size.Height.ToString())); var ses = s.Session;
                var e = new Engine(s, new Ocr()) { GrabScreen = r => screen!.Clone(r, screen.PixelFormat) };
                void Read() => e.ReadAllForTest(game).GetAwaiter().GetResult();
                string Net() => $"net {ses.Net} cash {ses.LastCash} table {ses.LastDesk}; " + string.Join(", ", ses.Events.Select(x => $"{x.Kind} {x.Amount} {x.Source}"));

                Show("shot3_cash.png"); Read();
                Show("shot3_cash.png", spent: true); Read();
                check($"{at}: buying shows after one read", ses.Net == -40_000 && ses.LastCash == 257_150, Net());
                ses.LastDesk = 1_462; Show("desk.png"); Read();
                check($"{at}: money on the laundry table after one read", ses.LastDesk == 11_462 && ses.LastCash == 257_150 && ses.Net == -40_000, Net());
                ses.LastDesk = 1_462; ses.LastCash = 5_000; Read();
                check($"{at}: more than you had is income after one read", ses.Net == -40_000 + 6_462 && ses.LastCash == 11_462, Net());
                s.Farm.Tables.Clear(); Show("growtable.png"); Read(); Read();
                check($"{at}: a grow table after two reads", s.Farm.Tables.Count == 1 && s.Farm.Tables[0].Planted == 6, $"{s.Farm.Tables.Count} tables");
            }
        }
        finally { screen?.Dispose(); Icons.Init(prev); try { Directory.Delete(dir, true); } catch { } }
    }
}
