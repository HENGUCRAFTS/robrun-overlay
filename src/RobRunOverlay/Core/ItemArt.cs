using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>
/// An item's picture prepared for finding it on screen: up to a few hundred points of the picture itself, as offsets
/// from its middle in shares of a cell. Transparent parts are left out, because the slot's colour shows there.
/// </summary>
public sealed class ItemArt
{
    /// <summary>The pictures have 152 px a cell, twice what the game draws at 1080p, and are trimmed to the item.</summary>
    private const double CellPx = 152;
    private const int Points = 420;

    /// <summary>Cells across and down, and how much the game shrinks the picture to fit them.</summary>
    private readonly record struct Shape(int Wide, int High, double Size);
    private readonly Shape[] _shapes;
    private readonly float[] _x, _y;
    private readonly int[] _c;

    public ItemArt(Bitmap picture)
    {
        int most = Math.Max(picture.Width, picture.Height);
        var shapes = new List<Shape> { new(picture.Width > 135 ? 2 : 1, picture.Height > 135 ? 2 : 1, 1) };
        // A bag of electronics is a bit wider than a cell, but lies in one, made smaller.
        if (most is > 135 and < 180) shapes.Add(new(1, 1, 128.0 / most));
        _shapes = shapes.ToArray();
        // Half size, about what it is on screen: single pixels of the full picture are finer than anything the game shows.
        using var small = new Bitmap(Math.Max(1, picture.Width / 2), Math.Max(1, picture.Height / 2), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(picture, 0, 0, small.Width, small.Height);
        }
        double full = CellPx / 2;
        var p = new PixelGrid(small, Point.Empty);
        var solid = Enumerable.Range(0, p.P.Length).Where(i => ((p.P[i] >> 24) & 255) > 220).ToList();
        int step = Math.Max(1, (int)Math.Sqrt(solid.Count / (double)Points));
        var use = solid.Where(i => i % p.W % step == 0 && i / p.W % step == 0).ToList();
        _x = use.Select(i => (float)((i % p.W + 0.5 - p.W / 2.0) / full)).ToArray();
        _y = use.Select(i => (float)((i / p.W + 0.5 - p.H / 2.0) / full)).ToArray();
        _c = use.Select(i => p.P[i]).ToArray();
    }

    /// <summary>
    /// How well the picture fits with its middle at this place, -1 to 1. Brightness does not matter: the game darkens an
    /// item that is handed in. Its lime tick and the count in the corner are skipped.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]   // fast from the first table on
    private double Fit(PixelGrid s, double cx, double cy, double cell, Rectangle count, int step = 1)
    {
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0; int n = 0;
        for (int i = 0; i < _c.Length; i += step)
        {
            int x = (int)(cx + _x[i] * cell), y = (int)(cy + _y[i] * cell);
            if (count.Contains(x, y)) continue;
            x -= s.Origin.X; y -= s.Origin.Y;
            if (x < 0 || y < 0 || x >= s.W || y >= s.H) continue;
            int q = s.P[y * s.W + x], c = _c[i];
            if ((q & 0xFFFFFF) == 0) continue;                                               // the overlay's own card, blacked out
            if (CollectionTable.Limeish(q) && !CollectionTable.Limeish(c)) continue;   // the tick, not a yellow item
            for (int k = 0; k < 24; k += 8)
            {
                double a = (c >> k) & 255, b = (q >> k) & 255;
                sa += a; sb += b; saa += a * a; sbb += b * b; sab += a * b;
            }
            n += 3;
        }
        if (n * step < _c.Length) return -1;      // two thirds of it covered
        double va = saa - sa * sa / n, vb = sbb - sb * sb / n;
        if (vb < n * 12) return -1;        // an empty cell
        return (sab - sa * sb / n) / Math.Sqrt(Math.Max(1, va) * vb);
    }

    private static int[]? Cells(Shape s, int at)
    {
        if (at % CollectionTable.Columns + s.Wide > CollectionTable.Columns || at / CollectionTable.Columns + s.High > CollectionTable.Rows) return null;
        return Enumerable.Range(0, s.High).SelectMany(r => Enumerable.Range(0, s.Wide).Select(c => at + r * CollectionTable.Columns + c)).ToArray();
    }

    /// <summary>The best fit with the item's top left cell at <paramref name="at"/>, and the cells it covers there. -1 when it would stick out.</summary>
    public (double Fit, int[] Cells) FitAt(PixelGrid s, Rectangle grid, int at)
    {
        (double, int[]) best = (-1, Array.Empty<int>());
        foreach (var shape in _shapes)
            if (Cells(shape, at) is { } on && FitAt(s, grid, at, shape) is var f && f > best.Item1) best = (f, on);
        return best;
    }

    private double FitAt(PixelGrid s, Rectangle grid, int at, Shape shape)
    {
        double cell = grid.Width / (double)CollectionTable.Columns, size = cell * shape.Size;
        double mx = grid.Left + (at % CollectionTable.Columns + shape.Wide / 2.0) * cell, my = grid.Top + (at / CollectionTable.Columns + shape.High / 2.0) * cell;
        double right = mx + shape.Wide / 2.0 * cell, bottom = my + shape.High / 2.0 * cell;
        var count = Rectangle.FromLTRB((int)(right - 0.55 * cell), (int)(bottom - 0.32 * cell), (int)right, (int)bottom);
        // Most cells hold something else: a rough look at a few points rules those out.
        double best = -1, bx = mx, by = my;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                if (Fit(s, mx + dx * cell * 0.025, my + dy * cell * 0.025, size, count, 5) is var f && f > best) { best = f; bx = mx + dx * cell * 0.025; by = my + dy * cell * 0.025; }
        if (best < 0.4) return best;
        double fine = -1;
        foreach (double z in new[] { 0.97, 1, 1.03 })
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    fine = Math.Max(fine, Fit(s, bx + dx * cell * 0.012, by + dy * cell * 0.012, size * z, count));
        return fine;
    }
}

/// <summary>Tells which collection lies in the game's Collection Table by comparing it with the items' pictures.</summary>
public static class ItemMatch
{
    /// <summary>How sure: the average fit of a set's items, and how far ahead of the next set it has to be.</summary>
    internal const double Enough = 0.5, Ahead = 0.15, One = 0.5;
    /// <summary>With an item box over the table: this good a fit for two of the items, and no other set close to it.</summary>
    internal const double Strong = 0.72;

    /// <param name="Cells">Per item the cells it lies in, none when it was not clearly found.</param>
    /// <param name="Whole">All of its items were found, but for one at most: a picture may differ from what the game shows.</param>
    public sealed record Found(CollectionSet Set, int[][] Cells, double Fit, double Next, bool Whole);

    /// <summary>Every set with how well it fits, best first. Sets with an item that has no picture are left out.</summary>
    internal static List<Found> Rank(PixelGrid shot, Rectangle grid, IEnumerable<CollectionSet> sets, Func<string, ItemArt?> art)
    {
        var seen = new Dictionary<string, (double Fit, int[] Cells)[]?>();
        (double Fit, int[] Cells)[]? Fits(string name)
        {
            if (seen.TryGetValue(name, out var had)) return had;
            return seen[name] = art(name) is { } a ? Enumerable.Range(0, CollectionTable.Columns * CollectionTable.Rows).Select(c => a.FitAt(shot, grid, c)).ToArray() : null;
        }
        var res = new List<Found>();
        foreach (var set in sets)
        {
            var fits = set.Items.Select(i => Fits(i.Name)).ToList();
            if (fits.Count == 0 || fits.Any(f => f == null)) continue;
            // The surest items choose their place first.
            var cells = Enumerable.Repeat(Array.Empty<int>(), fits.Count).ToArray(); double sum = 0, strong = 0; int many = 0;
            foreach (int i in Enumerable.Range(0, fits.Count).OrderByDescending(i => fits[i]!.Max(f => f.Fit)))
            {
                var best = fits[i]!.Where(f => !cells.Any(o => o.Intersect(f.Cells).Any())).DefaultIfEmpty((Fit: -1, Cells: Array.Empty<int>())).MaxBy(f => f.Fit);
                sum += Math.Max(0, best.Fit); strong += Math.Max(0, best.Fit - 0.55);
                if (best.Fit >= Strong) many++;
                if (best.Fit >= One) cells[i] = best.Cells;
            }
            res.Add(new Found(set, cells, sum / fits.Count, many >= 2 ? strong : 0, false));
        }
        return res.OrderByDescending(r => r.Fit).ToList();
    }

    public static Found? Find(PixelGrid shot, Rectangle grid, IEnumerable<CollectionSet> sets, Func<string, ItemArt?> art)
    {
        var rank = Rank(shot, grid, sets, art);
        if (rank.Count == 0) return null;
        double next = rank.Count > 1 ? rank[1].Fit : 0;
        if (rank[0].Fit - next < Ahead) return null;
        if (rank[0].Fit >= Enough && rank[0].Cells.Count(c => c.Length == 0) <= (rank[0].Cells.Length > 2 ? 1 : 0)) return rank[0] with { Next = next, Whole = true };
        return rank[0].Next > 0 ? rank[0] with { Next = next } : null;
    }
}
