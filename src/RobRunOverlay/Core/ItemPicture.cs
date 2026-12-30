using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace RobRunOverlay.Core;

/// <summary>
/// Cuts the picture of an item out of the player's own screen. The game puts its item box right beside the hovered
/// slot, so the slot is looked for there: a rectangle of whole grid cells with the mouse in it and a clear line on all
/// four sides. When anything is unclear the answer is null: no picture is better than a bad one.
/// </summary>
public static class ItemPicture
{
    /// <summary>Inventory grid at 1080p: one cell every 76 px with a 2 px line between, the item box 8 px beside the slot.</summary>
    private const double Pitch = 76, Line = 2, TipGap = 8;
    private const int MaxW = 4, MaxH = 3;
    /// <summary>Longest side of a saved picture.</summary>
    public const int MaxSide = 160;

    /// <summary>The part of the screen a hovered slot can be in, or empty when the mouse is not beside the item box.</summary>
    public static Rectangle Area(Rectangle tip, Point cursor, Rectangle game, double s)
    {
        if (cursor.X >= tip.Left && cursor.X < tip.Right) return Rectangle.Empty;
        int w = (int)((MaxW * Pitch + TipGap + 8) * s), h = (int)((MaxH * Pitch + 8) * s);
        int x = cursor.X >= tip.Right ? tip.Right : tip.Left - w;
        return Rectangle.Intersect(game, new Rectangle(x, cursor.Y - h, w, 2 * h));
    }

    /// <summary>The hovered slot in screen pixels, without the lines around it, or null when its four sides are not clear.</summary>
    public static Rectangle? FindCell(PixelGrid g, Rectangle tip, Point cursor, double s)
    {
        if (cursor.X >= tip.Left && cursor.X < tip.Right) return null;
        bool right = cursor.X >= tip.Right;
        int near = right ? tip.Right + (int)Math.Round(TipGap * s) : tip.Left - (int)Math.Round(TipGap * s);
        var sizes = Enumerable.Range(1, MaxW).SelectMany(n => Enumerable.Range(1, MaxH).Select(m => (N: n, M: m))).OrderBy(z => z.N * z.M).ThenBy(z => z.M);
        foreach (var (n, m) in sizes)
        {
            Rectangle best = default; double bestScore = 0;
            int w0 = (int)Math.Round((n * Pitch - Line) * s), h0 = (int)Math.Round((m * Pitch - Line) * s);
            for (int h = h0 - 1; h <= h0 + 1; h++)
                for (int top = cursor.Y - h + 1; top <= cursor.Y; top++)
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int nx = near + dx;                                  // the slot's side nearest the item box
                        double a = Side(g, right ? nx : nx - 1, top, h, right ? -1 : 1, false, s);
                        if (a == 0) continue;
                        for (int w = w0 - 1; w <= w0 + 1; w++)
                        {
                            var r = new Rectangle(right ? nx : nx - w, top, w, h);
                            if (!r.Contains(cursor)) continue;
                            double b = Side(g, right ? r.Right - 1 : r.Left, top, h, right ? 1 : -1, false, s);
                            if (b == 0) continue;
                            double c = Side(g, r.Top, r.Left, w, -1, true, s);
                            if (c == 0) continue;
                            double d = Side(g, r.Bottom - 1, r.Left, w, 1, true, s);
                            if (d > 0 && a + b + c + d > bestScore) { bestScore = a + b + c + d; best = r; }
                        }
                    }
            if (bestScore > 0) return best;
        }
        return null;
    }

    /// <summary>
    /// How clear a side of a slot is, 0 when it is not one. <paramref name="at"/> is the slot's last pixel on that side and
    /// <paramref name="dir"/> points out of the slot. Looked at in short pieces: the line outside must differ from the slot
    /// along nearly the whole side, and be about the same colour from piece to piece (an item's own edges are not).
    /// </summary>
    private static double Side(PixelGrid g, int at, int from, int length, int dir, bool level, double s)
    {
        int skip = (int)Math.Ceiling(5 * s), step = Math.Max(4, (int)(5 * s));
        int count = (length - 2 * skip) / step;
        if (count < 4) return 0;
        int bad = 0, jumps = 0; double sum = 0; (double R, double G, double B)? last = null;
        for (int i = 0; i < count; i++)
        {
            int p = from + skip + i * step;
            if (Mean(g, at + dir, p, step, level) is not { } o1 || Mean(g, at + 2 * dir, p, step, level) is not { } o2 || Mean(g, at - 3 * dir, p, step, level) is not { } inside) return 0;
            double d1 = Diff(o1, inside), d2 = Diff(o2, inside);
            double d = Math.Max(d1, d2); var o = d1 >= d2 ? o1 : o2;
            if (d < 10 && ++bad > count * 0.2) return 0;
            if (last is { } l && Diff(l, o) > 30 && ++jumps > count * 0.2) return 0;
            // The slot starts right after the line: its last pixel already looks like the rest of it.
            last = o; sum += Math.Min(d, 60) - (Mean(g, at, p, step, level) is { } own ? Math.Min(Diff(own, inside), 60) : 60);
        }
        return Math.Max(0.01, sum / count);
    }

    private static double Diff((double R, double G, double B) a, (double R, double G, double B) b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    /// <summary>Average colour of a short piece of one row (level) or column, in screen pixels. Null outside the grab.</summary>
    private static (double R, double G, double B)? Mean(PixelGrid g, int at, int from, int n, bool level)
    {
        int x = (level ? from : at) - g.Origin.X, y = (level ? at : from) - g.Origin.Y;
        if (x < 0 || y < 0 || x + (level ? n : 1) > g.W || y + (level ? 1 : n) > g.H) return null;
        int r = 0, gr = 0, b = 0, o = y * g.W + x, inc = level ? 1 : g.W;
        for (int i = 0; i < n; i++, o += inc) { int p = g.P[o]; r += (p >> 16) & 255; gr += (p >> 8) & 255; b += p & 255; }
        return ((double)r / n, (double)gr / n, (double)b / n);
    }

    /// <summary>The whole way from a grab to a finished picture. <paramref name="why"/> says what was wrong when it gives null.</summary>
    public static Bitmap? Take(Bitmap shot, Point origin, Rectangle tip, Point cursor, Rectangle[] covered, out string why)
    {
        double s = tip.Width / TipFinder.Width;
        if (s is < 0.6 or > 3) { why = "item box size"; return null; }
        if (FindCell(new PixelGrid(shot, origin), tip, cursor, s) is not { } cell) { why = "slot not found"; return null; }
        if (cell.IntersectsWith(tip) || covered.Any(cell.IntersectsWith)) { why = "slot covered"; return null; }
        // A little off each side: the lines are not always sharp.
        int trim = Math.Max(2, (int)Math.Round(2 * s));
        cell.Inflate(-trim, -trim);
        using var crop = shot.Clone(new Rectangle(cell.X - origin.X, cell.Y - origin.Y, cell.Width, cell.Height), PixelFormat.Format32bppArgb);
        return Cut(crop, s, out why);
    }

    // ---------------------------------------------------------------- cutting out

    /// <summary>
    /// The item alone on a see-through background, tightly trimmed. The slot's own background is a gradient from top to
    /// bottom, so its colour is known for every row from the slot's left and right sides. Counts, prices and the progress
    /// bar are left out; when one runs into the item the answer is null.
    /// </summary>
    public static Bitmap? Cut(Bitmap cell, double s, out string why)
    {
        int w = cell.Width, h = cell.Height;
        var px = Read(cell);
        why = "";
        if (w < 16 || h < 16) { why = "too small"; return null; }
        var bg = Background(px, w, h, out double sidesAgree);
        if (sidesAgree < 0.8 || Jumps(bg, h, Math.Max(2, (int)(3 * s)))) { why = "not one slot"; return null; }

        var dist = new double[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                dist[y * w + x] = Far(px[o + 2] - bg[y, 2], px[o + 1] - bg[y, 1], px[o] - bg[y, 0]);
            }

        // Background: everything near the slot's colour that is joined to the edge, and holes of the same colour.
        var back = new bool[w * h];
        foreach (var part in Parts(w, h, i => dist[i] < 16, false))
            if (part.Any(i => i % w == 0 || i % w == w - 1 || i < w || i >= w * (h - 1)) || (part.Count >= 6 * s * s && part.Average(i => dist[i]) < 9))
                foreach (int i in part) back[i] = true;

        // The slot's colour seen through the item's own shadow (inside a necklace, under a stand): shadow stays, colour goes.
        var shade = new double[w * h];
        for (int i = 0; i < shade.Length; i++) if (!back[i]) shade[i] = Shade(px, i, bg, i / w);
        foreach (var part in Parts(w, h, i => shade[i] > 0, false))
            if (part.Count < 10 * s * s) foreach (int i in part) shade[i] = 0;

        var keep = new bool[w * h]; int kept = 0, strong = 0;
        foreach (var part in Parts(w, h, i => !back[i], true))
        {
            int l = part.Min(i => i % w), r = part.Max(i => i % w), t = part.Min(i => i / w), b = part.Max(i => i / w);
            if (part.Count < 8 * s * s) continue;                                                             // specks, slot corners
            if (b - t < 6 * s && r - l > w * 0.6 && t > h * 0.8) continue;                          // progress bar
            bool count = t > h - 24 * s && l > w - 40 * s, price = b < 22 * s && l > w - 64 * s;
            if ((count || price) && part.Count(i => White(px, i)) > part.Count * 0.1) continue;
            foreach (int i in part) { keep[i] = true; kept++; if (dist[i] > 60) strong++; }
        }
        if (kept < w * h * 0.04 || strong < w * h * 0.01) { why = "looks empty"; return null; }
        if (kept > w * h * 0.85) { why = "no background"; return null; }
        int edge = Enumerable.Range(0, w).Count(x => keep[x]) + Enumerable.Range(0, w).Count(x => keep[(h - 1) * w + x])
                 + Enumerable.Range(0, h).Count(y => keep[y * w]) + Enumerable.Range(0, h).Count(y => keep[y * w + w - 1]);
        if (edge > (w + h) * 0.1) { why = "runs off the slot"; return null; }
        // White text that touches the item: the price along the top right, the count at the bottom right.
        int text = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (keep[y * w + x] && White(px, y * w + x) && ((y < 19 * s && x > w - 58 * s) || (y > h - 20 * s && x > w - 32 * s))) text++;
        if (text > 14 * s * s) { why = "text on the item"; return null; }
        if (Enumerable.Range((int)(h * 0.8), h - (int)(h * 0.8)).Any(y => Enumerable.Range(0, w).Count(x => keep[y * w + x]) > w * 0.8)) { why = "progress bar"; return null; }

        // Soft edge: a pixel beside the background is a mix of the background and the item's outline next to it.
        var outPx = new byte[w * h * 4];
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, o = i * 4;
                if (!keep[i]) continue;
                double a = 1; bool rim = false; double full = dist[i];
                for (int yy = Math.Max(0, y - 2); yy <= Math.Min(h - 1, y + 2); yy++)
                    for (int xx = Math.Max(0, x - 2); xx <= Math.Min(w - 1, x + 2); xx++)
                    {
                        int j = yy * w + xx;
                        if (back[j]) rim |= Math.Abs(yy - y) + Math.Abs(xx - x) <= 2;
                        else full = Math.Max(full, dist[j]);
                    }
                if (shade[i] > 0) { outPx[o + 3] = (byte)(shade[i] * 255); continue; }
                if (rim) a = Math.Clamp(dist[i] / Math.Min(full, 0.9 * Math.Max(40, Far(bg[y, 0], bg[y, 1], bg[y, 2]))), 0, 1);   // outlines are black
                if (a < 0.05) continue;
                for (int c = 0; c < 3; c++) outPx[o + c] = (byte)Math.Clamp((px[o + c] - (1 - a) * bg[y, c]) / a, 0, 255);
                outPx[o + 3] = (byte)(a * 255);
                if (a > 0.2) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
            }
        if (maxX < 0) { why = "looks empty"; return null; }

        using var all = Write(outPx, w, h);
        int iw = maxX - minX + 1, ih = maxY - minY + 1, pad = Math.Max(2, Math.Max(iw, ih) / 30);
        double k = Math.Min(1, (MaxSide - 2.0 * pad) / Math.Max(iw, ih));
        int ow = Math.Max(1, (int)Math.Round(iw * k)), oh = Math.Max(1, (int)Math.Round(ih * k));
        var res = new Bitmap(ow + 2 * pad, oh + 2 * pad, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(res))
        {
            g.InterpolationMode = k < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(all, new Rectangle(pad, pad, ow, oh), new Rectangle(minX, minY, iw, ih), GraphicsUnit.Pixel);
        }
        return res;
    }

    private static double Far(double r, double g, double b) => Math.Sqrt(r * r + g * g + b * b);
    private static bool White(byte[] px, int i) { int b = px[i * 4], g = px[i * 4 + 1], r = px[i * 4 + 2]; int lo = Math.Min(r, Math.Min(g, b)); return lo > 185 && Math.Max(r, Math.Max(g, b)) - lo < 28; }

    /// <summary>How dark a shadow (0 to 1) turns the slot's colour into this pixel, or 0 when it is not that colour.</summary>
    private static double Shade(byte[] px, int i, double[,] bg, int y)
    {
        double b = bg[y, 0], g = bg[y, 1], r = bg[y, 2], pb = px[i * 4], pg = px[i * 4 + 1], pr = px[i * 4 + 2];
        double k = (pb * b + pg * g + pr * r) / Math.Max(1, b * b + g * g + r * r);
        if (k is < 0.35 or > 0.97 || k * (Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r))) < 12) return 0;   // a grey slot's shadow could be anything
        return Far(pr - k * r, pg - k * g, pb - k * b) < 6 ? 1 - k : 0;
    }

    /// <summary>True when the background changes suddenly from top to bottom: two slots, not one.</summary>
    private static bool Jumps(double[,] bg, int h, int step)
    {
        for (int y = 0; y + step < h; y++)
            if (Math.Abs(bg[y, 0] - bg[y + step, 0]) + Math.Abs(bg[y, 1] - bg[y + step, 1]) + Math.Abs(bg[y, 2] - bg[y + step, 2]) > 40) return true;
        return false;
    }

    /// <summary>The slot's background colour per row (blue, green, red), read off both sides and smoothed over nearby rows.</summary>
    private static double[,] Background(byte[] px, int w, int h, out double sidesAgree)
    {
        int edge = Math.Max(2, w / 24), agree = 0;
        var rows = new double[h, 3];
        double Med(IEnumerable<double> v) { var a = v.Order().ToArray(); return a[a.Length / 2]; }
        for (int y = 0; y < h; y++)
        {
            double off = 0;
            for (int c = 0; c < 3; c++)
            {
                double L = Med(Enumerable.Range(0, edge).Select(x => (double)px[(y * w + x) * 4 + c]));
                double R = Med(Enumerable.Range(w - edge, edge).Select(x => (double)px[(y * w + x) * 4 + c]));
                rows[y, c] = (L + R) / 2; off += Math.Abs(L - R);
            }
            if (off < 24) agree++;
        }
        sidesAgree = (double)agree / h;
        int win = Math.Max(3, h / 12);
        var bg = new double[h, 3];
        for (int y = 0; y < h; y++)
            for (int c = 0; c < 3; c++)
            {
                int ww = Math.Min(win, Math.Min(y, h - 1 - y));   // even on both sides, so the gradient's ends stay right
                int cc = c;
                bg[y, c] = Med(Enumerable.Range(y - ww, 2 * ww + 1).Select(yy => rows[yy, cc]));
            }
        return bg;
    }

    /// <summary>Joined groups of pixels.</summary>
    private static List<List<int>> Parts(int w, int h, Func<int, bool> on, bool diagonal)
    {
        var seen = new bool[w * h]; var parts = new List<List<int>>(); var todo = new Stack<int>();
        for (int start = 0; start < w * h; start++)
        {
            if (seen[start] || !on(start)) continue;
            var part = new List<int>(); seen[start] = true; todo.Push(start);
            while (todo.Count > 0)
            {
                int i = todo.Pop(), x = i % w, y = i / w; part.Add(i);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0) || (!diagonal && dx != 0 && dy != 0)) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int j = ny * w + nx;
                        if (!seen[j] && on(j)) { seen[j] = true; todo.Push(j); }
                    }
            }
            parts.Add(part);
        }
        return parts;
    }

    private static byte[] Read(Bitmap b)
    {
        var px = new byte[b.Width * b.Height * 4];
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { for (int y = 0; y < b.Height; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * b.Width * 4, b.Width * 4); }
        finally { b.UnlockBits(d); }
        return px;
    }

    private static Bitmap Write(byte[] px, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try { for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, d.Scan0 + y * d.Stride, w * 4); }
        finally { b.UnlockBits(d); }
        return b;
    }
}
