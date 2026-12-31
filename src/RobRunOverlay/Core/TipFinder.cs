using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>Raw pixels of a screen area, for fast checks.</summary>
public sealed class PixelGrid
{
    public readonly int W, H;
    public readonly Point Origin;
    public readonly int[] P;

    /// <param name="reuse">Memory of a grid that is no longer needed, for looks that come many times a second.</param>
    public PixelGrid(Bitmap b, Point origin, PixelGrid? reuse = null)
    {
        W = b.Width; H = b.Height; Origin = origin; P = reuse?.P.Length == W * H ? reuse.P : new int[W * H];
        var d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(d.Scan0 + y * d.Stride, P, y * W, W); }
        finally { b.UnlockBits(d); }
    }

    /// <summary>
    /// True when the picture is still the same. A few odd pixels are allowed; black ones are skipped, because that is
    /// where the overlay's own card or pill was blacked out. A changed digit in a price is enough to count as different.
    /// </summary>
    public bool Same(PixelGrid o)
    {
        if (W != o.W || H != o.H) return false;
        int diff = 0;
        for (int i = 0; i < P.Length; i++)
        {
            int a = P[i] & 0xFFFFFF, b = o.P[i] & 0xFFFFFF;
            if (a == b || a == 0 || b == 0) continue;
            if (Math.Abs((a >> 16) - (b >> 16)) + Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) + Math.Abs((a & 255) - (b & 255)) > 60 && ++diff > 12) return false;
        }
        return true;
    }

    /// <summary>A fingerprint of the picture, or null if the overlay itself covers part of it.</summary>
    public string? Fingerprint()
    {
        if (Mask.Hits(new Rectangle(Origin.X, Origin.Y, W, H))) return null;
        ulong h = 14695981039346656037;
        foreach (int p in P) h = (h ^ (uint)(p & 0xFFFFFF)) * 1099511628211;
        return $"{W}x{H}:{h:x}";
    }
}

/// <summary>
/// Finds the game's item box by its looks instead of by reading text: always the same width, a flat grey body and a
/// smooth coloured header. A thin strip of screen at the mouse's height is enough to tell whether one is open.
/// Only a fully faded-in box has the exact grey, so half-visible ones are never read.
/// </summary>
public static class TipFinder
{
    public const double Width = 352;                       // at 1080p; grows with the game's height
    private const int BodyR = 58, BodyG = 59, BodyB = 56;

    private static bool Body(int p) => Math.Abs(((p >> 16) & 255) - BodyR) <= 6 && Math.Abs(((p >> 8) & 255) - BodyG) <= 6 && Math.Abs((p & 255) - BodyB) <= 6;
    private static int Dist(int a, int b) => Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) + Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) + Math.Abs((a & 255) - (b & 255));

    /// <summary>The strip to grab for <see cref="Lefts"/>.</summary>
    public static Rectangle Strip(Rectangle game, Point cursor, double ui) => Rectangle.Intersect(game, Rectangle.FromLTRB(
        cursor.X - (int)(700 * ui), cursor.Y - (int)(9 * ui), cursor.X + (int)(700 * ui), cursor.Y + (int)(9 * ui)));

    /// <summary>Possible left edges (screen x) of an item box crossing the strip, nearest to the mouse first.</summary>
    public static List<int> Lefts(PixelGrid s, Point cursor, double ui)
    {
        int w = (int)Math.Round(Width * ui), pad = (int)(15 * ui), tol = Math.Max(2, (int)(3 * ui));
        var found = new List<int>();
        if (s.W < w || s.H < 4) return found;
        // For each column: how many of its pixels have the body's grey.
        var full = new bool[s.W]; var sum = new int[s.W + 1];
        for (int x = 0; x < s.W; x++)
        {
            int n = 0;
            for (int y = 0; y < s.H; y++) if (Body(s.P[y * s.W + x])) n++;
            full[x] = n >= s.H * 0.9; sum[x + 1] = sum[x] + n;
        }
        bool Clean(int from, int to) { if (from < 0 || to >= s.W) return false; for (int x = from; x <= to; x++) if (!full[x]) return false; return true; }
        bool Fits(int l) => l >= 0 && l + w <= s.W && Clean(l + tol, l + pad) && Clean(l + w - pad, l + w - 1 - tol) && sum[l + w] - sum[l] > w * s.H * 0.4;
        for (int x = 1; x < s.W; x++)
        {
            if (full[x] && !full[x - 1] && Fits(x)) found.Add(x);
            if (!full[x] && full[x - 1] && Fits(x - w)) found.Add(x - w);
        }
        return found.Select(l => l + s.Origin.X).Distinct().OrderBy(l => Math.Abs(l + w / 2 - cursor.X)).ToList();
    }

    /// <summary>The column to grab to measure a box that starts at <paramref name="left"/>.</summary>
    public static Rectangle Column(Rectangle game, int left, Point cursor, double ui) => Rectangle.Intersect(game, Rectangle.FromLTRB(
        left - (int)(12 * ui), cursor.Y - (int)(520 * ui), left + (int)((Width + 12) * ui), cursor.Y + (int)(520 * ui)));

    /// <summary>Top to bottom of the box (screen pixels), or null when there is no header above the grey: not an item box.</summary>
    public static Rectangle? Measure(PixelGrid c, int left, Point cursor, double ui)
    {
        int w = (int)Math.Round(Width * ui), inset = (int)(9 * ui), slack = Math.Max(3, (int)(4 * ui));
        int cy = cursor.Y - c.Origin.Y;
        (int Top, int Head, int Bottom)? Walk(int x)
        {
            if (x < 0 || x >= c.W || cy < 0 || cy >= c.H) return null;
            int At(int y) => c.P[y * c.W + x];
            int head = cy, miss = 0;
            for (int y = cy; y >= 0; y--) { if (Body(At(y))) { miss = 0; head = y; } else if (++miss > slack) break; }
            int bottom = cy; miss = 0;
            for (int y = cy; y < c.H; y++) { if (Body(At(y))) { miss = 0; bottom = y; } else if (++miss > slack) break; }
            // The header is a smooth gradient that ends in a hard edge. Purple ones pass through the body's grey.
            if (head - slack - 1 < 0) return null;
            int prev = At(head - slack - 1), top = head;
            for (int y = head - slack - 1; y >= 0 && head - y < 90 * ui; y--) { int p = At(y); if (Dist(p, prev) >= 30) break; top = y; prev = p; }
            int hh = head - top;
            return hh >= 44 * ui && hh <= 66 * ui ? (top, head, bottom) : null;
        }
        int l = left - c.Origin.X;
        if (Walk(l + inset) is not { } a || Walk(l + w - 1 - inset) is not { } b) return null;
        if (Math.Abs(a.Top - b.Top) > slack || Math.Abs(a.Head - b.Head) > slack || Math.Abs(a.Bottom - b.Bottom) > slack) return null;
        if (a.Bottom - a.Head < 40 * ui) return null;
        return new Rectangle(left, a.Top + c.Origin.Y, w, a.Bottom - a.Top + 1);
    }

    /// <summary>The open item box near the mouse, or null. Costs two small grabs.</summary>
    public static Rectangle? Find(Func<Rectangle, Bitmap> grab, Rectangle game, Point cursor, double ui)
    {
        var strip = Strip(game, cursor, ui);
        if (strip.Width < 50 || strip.Height < 4) return null;
        List<int> lefts;
        using (var b = grab(strip)) lefts = Lefts(new PixelGrid(b, strip.Location), cursor, ui);
        foreach (int left in lefts.Take(4))
        {
            var col = Column(game, left, cursor, ui);
            using var b = grab(col);
            if (Measure(new PixelGrid(b, col.Location), left, cursor, ui) is { } box) return box;
        }
        return null;
    }
}
