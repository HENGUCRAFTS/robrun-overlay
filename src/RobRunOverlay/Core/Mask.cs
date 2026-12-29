using System;
using System.Drawing;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>
/// Where the overlay is drawing right now, in screen pixels. Windows will not hide this kind of see-through
/// window from screen capture on every PC, so every grab blacks these areas out instead: the reader never
/// mistakes the overlay's own text (pill, card) for the game's.
/// </summary>
public static class Mask
{
    private static volatile Rectangle[] _rects = Array.Empty<Rectangle>();
    public static Rectangle[] Rects { get => _rects; set => _rects = value; }

    public static bool Hits(Rectangle r) => _rects.Any(m => m.IntersectsWith(r));

    public static void Apply(Bitmap bmp, Point origin)
    {
        var rs = _rects;
        if (rs.Length == 0) return;
        using var g = Graphics.FromImage(bmp);
        foreach (var r in rs)
        {
            var local = new Rectangle(r.X - origin.X, r.Y - origin.Y, r.Width, r.Height);
            local.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
            if (!local.IsEmpty) g.FillRectangle(Brushes.Black, local);
        }
    }
}
