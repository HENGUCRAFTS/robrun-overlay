using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading.Tasks;

namespace RobRunOverlay.Core;

/// <summary>
/// Notices a harvest by itself. While you harvest a table, the game shows a small HARVEST low in the middle of the
/// screen, with a bar under it that fills in 5 seconds; one bar takes the whole table. The table's own menu (Harvest,
/// Open, Modification) stays up all the while. A bar that got (nearly) full before it went away is a harvest; one that
/// stopped early is not. Pure logic: the engine feeds it what is on screen, the self-test feeds it sequences.
/// </summary>
public sealed class HarvestWatch
{
    /// <summary>The last look before the end can be a good bit short of full.</summary>
    public const double Done = 0.75;

    private double _max;
    private int _missed, _sinceDone = 1000;
    private bool _seenBefore;

    public bool Active { get; private set; }
    /// <summary>How far the last bar got, for the log.</summary>
    public double Reached { get; private set; }

    /// <summary>One look at the screen: how full the bar is, 0 when only the word was read, null when it is not there. True when a harvest just finished.</summary>
    public bool Feed(double? fill)
    {
        _sinceDone++;
        if (fill is double f)
        {
            // Straight on to the next table: the bar starts over without going away.
            bool next = _max >= Done && f > 0 && f < 0.5;
            bool counts = next && !_seenBefore;
            if (!Active || next) _max = 0;
            // The bar just counted, back after a few looks that could not read it: not another harvest.
            if (!Active) _seenBefore = _sinceDone <= 14 && f >= 0.5;
            else if (next) _seenBefore = false;
            Active = true; _missed = 0;
            Reached = _max = Math.Max(_max, f);
            if (next) _sinceDone = 0;
            return counts;
        }
        if (!Active || ++_missed < (_max >= 0.95 ? 2 : 4)) return false;       // a missed read or two in the middle is not the end
        bool done = _max >= Done && !_seenBefore;
        if (done) _sinceDone = 0;
        Active = false; _max = 0; _missed = 0;
        return done;
    }

    /// <summary>Where the game writes HARVEST: always the same spot, just above the SHIPMENTS sign. Sizes follow the screen height.</summary>
    public static Rectangle WordBox(Rectangle game)
    {
        double u = game.Height / 1080.0;
        return new((int)(game.Left + game.Width / 2.0 - 35 * u), (int)(game.Top + 870.5 * u), (int)Math.Round(70 * u), (int)Math.Round(15 * u));
    }

    /// <summary>The word and its bar, with some room around them.</summary>
    public static Rectangle Region(Rectangle game)
    {
        var r = WordBox(game);
        r.Inflate(r.Width * 5 / 4, r.Height * 3);
        return Rectangle.Intersect(r, game);
    }

    /// <summary>
    /// One look at the spot, for <see cref="Feed"/>. The bar alone is enough once a harvest is being followed
    /// (<paramref name="active"/>): on bright ground the word can be hard to read.
    /// </summary>
    public static async Task<double?> Look(Ocr ocr, Bitmap shot, Point origin, Rectangle game, bool active)
    {
        var box = WordBox(game);
        if (await ReadsHarvest(ocr, shot, origin, box)) return Fill(shot, origin, box);
        return active && Fill(shot, origin, box) is > 0 and var bar ? bar : null;
    }

    /// <summary>
    /// Is HARVEST written there? Windows skips a short word standing alone, so it gets the word three times in a row,
    /// black on white. Capitals only: the "Harvest" choice in the table's menu is not the bar.
    /// </summary>
    private static async Task<bool> ReadsHarvest(Ocr ocr, Bitmap shot, Point origin, Rectangle word)
    {
        var cut = word;
        cut.Inflate(word.Width / 5, word.Height / 2);
        cut.Offset(-origin.X, -origin.Y);
        cut.Intersect(new Rectangle(Point.Empty, shot.Size));
        if (cut.Width < 8 || cut.Height < 8) return false;
        double z = 28.0 / word.Height;
        int w = (int)(cut.Width * z), h = (int)(cut.Height * z);
        using var line = new Bitmap(w * 3 + 40, h + 40, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(line))
        using (var ink = new ImageAttributes())
        {
            const float k = 2.2f / 3;
            ink.SetColorMatrix(new ColorMatrix(new[] { new[] { -k, -k, -k, 0, 0 }, new[] { -k, -k, -k, 0, 0 }, new[] { -k, -k, -k, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new[] { 1.9f, 1.9f, 1.9f, 0, 1 } }));
            g.Clear(Color.White);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            for (int i = 0; i < 3; i++) g.DrawImage(shot, new Rectangle(20 + i * w, 20, w, h), cut.X, cut.Y, cut.Width, cut.Height, GraphicsUnit.Pixel, ink);
        }
        return IsHarvest((await ocr.ReadAsync(line, Point.Empty)).Select(l => l.Text));
    }

    public static bool IsHarvest(IEnumerable<string> lines) => lines.SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .Any(t => t.Length is >= 6 and <= 8 && !t.Any(char.IsLower) && Store.Levenshtein("HARVEST", t) <= 1);

    /// <summary>
    /// How full the bar under the word is (0..1), 0 when no bar is found. The bar is centred under the word and about
    /// 2.8 times as wide; the white fill grows from its left end.
    /// </summary>
    public static double Fill(Bitmap shot, Point origin, Rectangle word)
    {
        double full = word.Width * 2.82;
        int cx = word.Left + word.Width / 2 - origin.X, left = (int)(cx - full / 2);
        double best = 0;
        // From halfway down the word: the box is sometimes read too tall. The letters never reach out to the bar's left end.
        for (int y = word.Top + word.Height / 2 - origin.Y; y < word.Bottom - origin.Y + word.Height * 2 && y < shot.Height; y++)
        {
            // The fill has to begin at the bar's left end; its exact place depends on how tightly the word was boxed.
            int slack = (int)(full * 0.07), start = -1;
            for (int x = Math.Max(0, left - slack); x <= left + slack && x < shot.Width; x++) if (White(shot.GetPixel(x, y))) { start = x; break; }
            if (start < 0 || start > 0 && start == left - slack) continue;      // nothing white, or something wider than the bar
            int end = start;
            while (end + 1 < shot.Width && White(shot.GetPixel(end + 1, y))) end++;
            double f = (end - start + 1) / full;
            if (f > 1.12) continue;
            best = Math.Max(best, Math.Min(1, f));
        }
        return best < 0.02 ? 0 : best;
    }

    private static bool White(Color c) => Math.Min(c.R, Math.Min(c.G, c.B)) > 190;
}
