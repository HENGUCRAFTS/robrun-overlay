using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;

namespace RobRunOverlay.Core;

/// <summary>
/// Notices a harvest by itself. While you harvest, the game shows a big HARVEST in the middle of the screen with a bar
/// under it that fills in about 5 seconds. A bar that got (nearly) full before it went away is a harvest; one that
/// stopped early is not. Pure logic: the engine feeds it what is on screen, the self-test feeds it sequences.
/// </summary>
public sealed class HarvestWatch
{
    /// <summary>Reads are up to half a second apart, so the last one seen can be a good bit short of full.</summary>
    public const double Done = 0.75;
    /// <summary>When the bar itself cannot be read: this long on screen is a finished harvest.</summary>
    public static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(3.8);

    private DateTime? _start, _last;
    private double _max;
    private int _missed;

    /// <summary>Text this size is missed now and then, at a different size for each reading scale: take turns, and one of them catches it.</summary>
    public static readonly double[] Scales = { 1.0, 0.6, 0.8 };

    public bool Active => _last != null;

    /// <summary>One look at the screen: how full the bar is, 0 when only the word was read, null when it is not there. True when a harvest just finished.</summary>
    public bool Feed(double? fill, DateTime now)
    {
        if (fill is double f)
        {
            // Straight on to the next bush: the bar starts over without going away.
            bool next = _max >= Done && f > 0 && f < 0.5;
            if (_last == null || next) { _start = now; _max = 0; }
            _max = Math.Max(_max, f); _last = now; _missed = 0;
            return next;
        }
        if (_last == null || ++_missed < Scales.Length) return false;       // a missed read or two in the middle is not the end
        bool done = _max >= Done || _last - _start >= LongEnough;
        _start = _last = null; _max = 0; _missed = 0;
        return done;
    }

    /// <summary>Where the word and its bar show up: the middle of the screen and down to the bottom, as the exact height is not known.</summary>
    public static Rectangle Region(Rectangle game) =>
        new(game.Left + game.Width * 24 / 100, game.Top + game.Height * 30 / 100, game.Width * 52 / 100, game.Height * 70 / 100);

    /// <summary>
    /// The HARVEST above the bar: capitals, centred. Not the "Harvest" choice in the table's menu, which sits
    /// between other choices and is not in capitals.
    /// </summary>
    public static OcrLine? Word(List<OcrLine> lines, Rectangle game)
    {
        if (lines.Any(l => Regex.IsMatch(l.Upper, @"MODIFICAT|GROW\s*TABLE"))) return null;
        return lines.FirstOrDefault(l =>
        {
            string t = l.Text.Trim();
            return t.Length is >= 6 and <= 9 && !t.Any(char.IsLower) && Store.Levenshtein("HARVEST", t) <= 1
                && Math.Abs(l.Box.Left + l.Box.Width / 2 - (game.Left + game.Width / 2)) < game.Width * 5 / 100;
        });
    }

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
