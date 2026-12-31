using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace RobRunOverlay.Core;

/// <summary>One recognised line, in screen pixels.</summary>
public sealed record OcrLine(string Text, Rectangle Box, double WordHeight)
{
    public string Upper => Text.ToUpperInvariant();
    public override string ToString() => $"[{Box.X},{Box.Y} {Box.Width}x{Box.Height} h{WordHeight:0}] {Text}";
}

/// <summary>Screen grab + Windows' built-in OCR. Reads pixels only, never the game process.</summary>
public sealed class Ocr
{
    public string LanguageTag { get; }

    public Ocr()
    {
        var engine = Create();   // fails here, at start, if Windows has no OCR language
        LanguageTag = engine.RecognizerLanguage.LanguageTag;
        _spare.Add(engine);
    }

    private static OcrEngine Create() => OcrEngine.TryCreateFromLanguage(new Language("en-US"))
        ?? OcrEngine.TryCreateFromUserProfileLanguages()
        ?? throw new InvalidOperationException("Windows OCR has no language installed. Add English in Settings > Time & Language.");

    public static Bitmap Grab(Rectangle screenRect)
    {
        var bmp = new Bitmap(Math.Max(1, screenRect.Width), Math.Max(1, screenRect.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(screenRect.Left, screenRect.Top, 0, 0, bmp.Size, CopyPixelOperation.SourceCopy);
        g.Dispose();
        Mask.Apply(bmp, screenRect.Location);
        return bmp;
    }

    // One Windows reader refuses a second read while it is busy, so side-by-side reads each borrow their own.
    // Four at a time at most: enough to be quick, without taking the CPU from the game.
    private const int MaxReaders = 4;
    private static readonly System.Threading.SemaphoreSlim _slots = new(MaxReaders);
    private static readonly System.Collections.Concurrent.ConcurrentBag<OcrEngine> _spare = new();

    private static async Task<OcrResult> Recognize(SoftwareBitmap sb)
    {
        await _slots.WaitAsync();
        OcrEngine? engine = null;
        try
        {
            if (!_spare.TryTake(out engine)) engine = Create();
            return await engine.RecognizeAsync(sb);
        }
        finally { if (engine != null) _spare.Add(engine); _slots.Release(); }
    }

    /// <summary>Recognise text. <paramref name="origin"/> is the bitmap's top-left on screen; <paramref name="scale"/> upsizes small text.</summary>
    public async Task<List<OcrLine>> ReadAsync(Bitmap src, Point origin, double scale = 1.0)
    {
        Bitmap work = src;
        bool owned = false;
        int maxDim = (int)OcrEngine.MaxImageDimension;
        double s = scale;
        if (src.Width * s > maxDim || src.Height * s > maxDim) s = Math.Min(maxDim / (double)src.Width, maxDim / (double)src.Height);
        if (Math.Abs(s - 1.0) > 0.01)
        {
            work = new Bitmap((int)(src.Width * s), (int)(src.Height * s), PixelFormat.Format32bppArgb);
            owned = true;
            using var g = Graphics.FromImage(work);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, work.Width, work.Height);
        }

        try
        {
            using var sb = ToSoftwareBitmap(work);
            var result = await Recognize(sb);
            var lines = new List<OcrLine>(result.Lines.Count);
            foreach (var l in result.Lines)
            {
                if (l.Words.Count == 0) continue;
                double x0 = l.Words.Min(w => w.BoundingRect.X), y0 = l.Words.Min(w => w.BoundingRect.Y);
                double x1 = l.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width), y1 = l.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height);
                double h = l.Words.Average(w => w.BoundingRect.Height);
                var box = new Rectangle(origin.X + (int)(x0 / s), origin.Y + (int)(y0 / s), (int)((x1 - x0) / s), (int)((y1 - y0) / s));
                lines.Add(new OcrLine(l.Text, box, h / s));
            }
            return lines;
        }
        finally { if (owned) work.Dispose(); }
    }

    /// <summary>
    /// Re-reads a heading in the game's heavy condensed italic font. The strip is turned into black text on white,
    /// the slant is taken out at a few angles, and the cleanest all-caps reading wins.
    /// </summary>
    public async Task<string?> ReadHeadingAsync(Bitmap src, Rectangle local)
    {
        string? best = null; int bestScore = int.MinValue;
        foreach (var text in await ReadVariantsAsync(src, local))
        {
            int score = HeadingScore(text);
            if (score > bestScore) { bestScore = score; best = text; }
        }
        return bestScore > 0 ? best : null;
    }

    /// <summary>The strip as black text on white, with the italic slant taken out at a few angles; one reading per angle.</summary>
    internal async Task<List<string>> ReadVariantsAsync(Bitmap src, Rectangle local)
    {
        var reads = new List<Task<List<OcrLine>>>();   // the pictures are made one by one, the reading runs side by side
        local = Rectangle.Intersect(local, new Rectangle(0, 0, src.Width, src.Height));
        if (local.Width < 8 || local.Height < 6) return new List<string>();
        const int scale = 3;
        int w = local.Width * scale, h = local.Height * scale;
        using var big = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, new Rectangle(0, 0, w, h), local, GraphicsUnit.Pixel);
        }
        var px = Pixels(big);
        try
        {

        // Background = median of the border; text = the pixels furthest from it.
        var border = new List<int>();
        for (int x = 0; x < w; x += 2) { border.Add(px[x]); border.Add(px[(h - 1) * w + x]); }
        for (int y = 0; y < h; y += 2) { border.Add(px[y * w]); border.Add(px[y * w + w - 1]); }
        int bg = border.OrderBy(Lum).ElementAt(border.Count / 2);
        int n = w * h;
        var dist = System.Buffers.ArrayPool<int>.Shared.Rent(n);
        try
        {
        int maxD = 1;
        for (int i = 0; i < n; i++) { dist[i] = ColorDist(px[i], bg); if (dist[i] > maxD) maxD = dist[i]; }
        int thr = (int)(maxD * 0.42);

        foreach (double deg in new[] { 13.0, 9.0, 17.0, 0.0 })
        {
            double k = Math.Tan(deg * Math.PI / 180);
            int pad = 24, ow = w + (int)(h * k) + pad * 2, oh = h + pad * 2;
            var outPx = System.Buffers.ArrayPool<int>.Shared.Rent(ow * oh);
            try
            {
            Array.Fill(outPx, unchecked((int)0xFFFFFFFF), 0, ow * oh);
            for (int y = 0; y < h; y++)
            {
                int shift = (int)((h - y) * k);        // top rows lean right in italics: move them left
                for (int x = 0; x < w; x++)
                    if (dist[y * w + x] > thr) outPx[(y + pad) * ow + (x - shift + (int)(h * k)) + pad] = unchecked((int)0xFF000000);
            }
            using var bin = FromPixels(outPx, ow, oh);
            reads.Add(ReadAsync(bin, Point.Empty, 1.0));   // has its own copy of the pixels before this returns
            }
            finally { System.Buffers.ArrayPool<int>.Shared.Return(outPx); }
        }
        }
        finally { System.Buffers.ArrayPool<int>.Shared.Return(dist); }
        }
        finally { System.Buffers.ArrayPool<int>.Shared.Return(px); }
        return (await Task.WhenAll(reads)).Select(Joined).ToList();
    }

    private static string Joined(List<OcrLine> lines) => string.Join(" ", lines.Select(l => l.Text)).Trim();

    /// <summary>
    /// The strip as it is, at several text heights (in pixels), one reading per height. For the narrow upright price
    /// font: enlarged, OCR takes "$2" for one digit; around 14 px it usually reads it right.
    /// </summary>
    internal async Task<List<string>> ReadSizesAsync(Bitmap src, Rectangle local, int textHeight, params double[] heights)
    {
        var reads = new List<Task<List<OcrLine>>>();
        local = Rectangle.Intersect(local, new Rectangle(0, 0, src.Width, src.Height));
        if (local.Width < 8 || local.Height < 6 || textHeight < 4) return new List<string>();
        foreach (double target in heights)
        {
            double k = target / textHeight;
            // OCR ignores very small pictures: the strip sits on a larger sheet of its own background colour.
            int w = Math.Max(8, (int)(local.Width * k)), h = Math.Max(8, (int)(local.Height * k));
            using var sheet = new Bitmap(w + 80, h + 60, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(src.GetPixel(local.Left + 1, local.Top + 1));
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(40, 30, w, h), local, GraphicsUnit.Pixel);
            }
            reads.Add(ReadAsync(sheet, Point.Empty, 1.0));
        }
        return (await Task.WhenAll(reads)).Select(Joined).ToList();
    }

    /// <summary>A small white figure in the plain font, alone in its picture. Read the way the lime one is.</summary>
    public async Task<long?> ReadWhiteAmountAsync(Bitmap crop)
    {
        // Light becomes lime, which the reader below looks for.
        using var lime = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(lime))
        using (var a = new ImageAttributes())
        {
            const float t = 1f / 3;
            a.SetColorMatrix(new ColorMatrix(new[] { new[] { t, t, 0, 0, 0 }, new[] { t, t, 0, 0, 0 }, new[] { t, t, 0, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { 0, 0, 0, 0, 1 } }));
            g.DrawImage(crop, new Rectangle(0, 0, crop.Width, crop.Height), 0, 0, crop.Width, crop.Height, GraphicsUnit.Pixel, a);
        }
        int pad = Math.Min(crop.Height / 4, 12);
        return await ReadLimeAmountAsync(lime, new Rectangle(0, pad, crop.Width, crop.Height - pad * 2), widest: 0.72);
    }

    /// <summary>
    /// The laundry table's lime figure. The text reader takes this font's $ for a 5, so the letters are taken apart first:
    /// the $ is the one that sticks out above and below the digits. It is left out, the rest is read with more room between.
    /// How many digits there are is known then, so a reading with another number of them is thrown away.
    /// </summary>
    public async Task<long?> ReadLimeAmountAsync(Bitmap src, Rectangle local, double widest = 0.54)
    {
        local.Inflate(local.Height * 2, (int)(local.Height * 0.45));
        local.Intersect(new Rectangle(0, 0, src.Width, src.Height));
        if (local.Width < 8 || local.Height < 6) return null;
        const int scale = 4;
        int w = local.Width * scale, h = local.Height * scale;
        using var big = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, new Rectangle(0, 0, w, h), local, GraphicsUnit.Pixel);
        }
        var lime = new int[w * h];
        var px = Pixels(big);
        for (int i = 0; i < lime.Length; i++) lime[i] = Math.Min((px[i] >> 16) & 255, (px[i] >> 8) & 255) - (px[i] & 255);
        System.Buffers.ArrayPool<int>.Shared.Return(px);
        // Small figures run into each other at their soft edges: then only the brighter middle of them is looked at.
        if ((Digits(75) ?? Digits(105) ?? Digits(135) ?? Digits(160)) is not { } digits) return null;
        int tall = digits.Max(p => p.Height);

        List<Rectangle>? Digits(int min)
        {
            var parts = new List<Rectangle>();
            for (int x = 0, from = -1, top = h, bottom = 0; x <= w; x++)
            {
                bool any = false;
                if (x < w) for (int y = 0; y < h; y++) if (lime[y * w + x] > min) { any = true; top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1); }
                if (any) { if (from < 0) from = x; continue; }
                if (from >= 0 && bottom - top >= scale) parts.Add(new Rectangle(from, top, x - from, bottom - top));
                from = -1; top = h; bottom = 0;
            }
            if (parts.Count < 2) return null;
            var sign = parts[0]; parts.RemoveAt(0);
            int tall = parts.Max(p => p.Height);
            if (sign.Height < tall * 1.08 || sign.Height > tall * 1.6 || sign.Top <= 0 || sign.Bottom >= h) return null;
            if (sign.Width > tall * (widest + 0.08) || parts.Any(p => p.Width > tall * widest)) return null;     // two in one
            var found = parts.Where(p => p.Height > tall * 0.8).ToList();
            // Dots only where a figure has them: before every third digit from the end.
            int after = 0;
            foreach (var p in Enumerable.Reverse(parts))
            {
                if (p.Height > tall * 0.8) after++;
                else if (p.Height > tall * 0.4 || after == 0 || after % 3 != 0) return null;
            }
            return parts.Count - found.Count == (found.Count - 1) / 3 ? found : null;
        }

        // Short figures are often skipped by the text reader, so they are written several times in a row.
        int times = digits.Count >= 6 ? 1 : (int)Math.Ceiling(7.0 / digits.Count), count = digits.Count;
        var row = Enumerable.Repeat(digits, times).SelectMany(d => d).ToList();
        var votes = new Dictionary<long, int>();
        foreach (var (size, gap) in new[] { (44, 0.16), (60, 0.16), (52, 0.3), (36, 0.22), (72, 0.1) })
        {
            double z = size / (double)tall;
            int space = (int)(size * gap) + 1, pad = size / 2;
            using var line = new Bitmap(row.Sum(p => (int)(p.Width * z) + space) + pad * 2, size + pad * 2, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(line))
            using (var dark = new ImageAttributes())
            {
                // Lime on dark becomes black on white: blue hardly changes, red and green do.
                dark.SetColorMatrix(new ColorMatrix(new[] { new[] { -0.7f, -0.7f, -0.7f, 0, 0 }, new[] { -0.7f, -0.7f, -0.7f, 0, 0 }, new[] { 0.4f, 0.4f, 0.4f, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new[] { 1.2f, 1.2f, 1.2f, 0, 1 } }));
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                int x = pad;
                foreach (var p in row)
                {
                    var to = new Rectangle(x, pad - (int)((digits[0].Top - p.Top) * z), (int)(p.Width * z), (int)(p.Height * z));
                    g.DrawImage(big, to, p.X, p.Y, p.Width, p.Height, GraphicsUnit.Pixel, dark);
                    x += to.Width + space;
                }
            }
            string text = string.Concat((await ReadAsync(line, Point.Empty, 1.0)).Select(l => l.Text));
            if (ScreenReader.PlainDigits(text) is not { } t || t.Length != row.Count) continue;
            for (int i = 0; i < times; i++)
                if (long.TryParse(t.AsSpan(i * count, count), out long v) && v.ToString().Length == count) votes[v] = votes.GetValueOrDefault(v) + 1;
            if (votes.Any(x => x.Value >= times * 2 + 1)) break;
        }
        var best = votes.OrderByDescending(v => v.Value).FirstOrDefault();
        return best.Value >= Math.Max(2, times) && votes.Count(v => v.Value == best.Value) == 1 ? best.Key : null;
    }

    /// <summary>Re-reads a big dollar figure in the display font: the same clean-up as headings, scored as money.</summary>
    public async Task<long?> ReadAmountAsync(Bitmap src, Rectangle local, bool widen = true)
    {
        // Widen the box: OCR often drops the $ from the line it reports.
        if (widen) local.Inflate((int)(local.Height * 0.9), (int)(local.Height * 0.3));
        var votes = new Dictionary<long, int>();
        foreach (var text in await ReadVariantsAsync(src, local))
            if (ScreenReader.ParseDisplayAmount(text) is long v) votes[v] = votes.GetValueOrDefault(v) + 1;
        return votes.Count == 0 ? null : votes.OrderByDescending(kv => kv.Value).First().Key;
    }

    private static int HeadingScore(string t)
    {
        if (t.Length == 0) return int.MinValue;
        int s = 0;
        foreach (char c in t)
            s += char.IsUpper(c) || char.IsDigit(c) ? 3 : c == ' ' || c == '-' || c == '#' || c == '.' || c == '\'' ? 1 : char.IsLower(c) ? -4 : -3;
        return s;
    }

    private static int Lum(int argb) => ((argb >> 16) & 255) * 3 + ((argb >> 8) & 255) * 6 + (argb & 255);
    private static int ColorDist(int a, int b)
    {
        int dr = ((a >> 16) & 255) - ((b >> 16) & 255), dg = ((a >> 8) & 255) - ((b >> 8) & 255), db = (a & 255) - (b & 255);
        return dr * dr + dg * dg + db * db;
    }

    private static int[] Pixels(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        // Rented: the caller returns it to the pool. It can be longer than Width * Height.
        var a = System.Buffers.ArrayPool<int>.Shared.Rent(b.Width * b.Height);
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, a, 0, b.Width * b.Height);
        b.UnlockBits(d);
        return a;
    }

    private static Bitmap FromPixels(int[] px, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        System.Runtime.InteropServices.Marshal.Copy(px, 0, d.Scan0, w * h);
        b.UnlockBits(d);
        return b;
    }

    [ThreadStatic] private static byte[]? _pixelBuf;

    private static SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int bytes = data.Stride * bmp.Height;
            // One buffer, grown as needed and kept: a new 9 MB array per full-screen read piles up far faster
            // than the garbage collector frees it. CreateCopyFromBuffer copies, so reuse is safe; reads run one at a time.
            var buf = _pixelBuf;
            if (buf == null || buf.Length < bytes) _pixelBuf = buf = new byte[bytes];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, bytes);
            // Opaque alpha: CopyFromScreen leaves alpha at 255 already; files may not.
            for (int i = 3; i < bytes; i += 4) buf[i] = 255;
            return SoftwareBitmap.CreateCopyFromBuffer(buf.AsBuffer(0, bytes), BitmapPixelFormat.Bgra8, bmp.Width, bmp.Height, BitmapAlphaMode.Premultiplied);
        }
        finally { bmp.UnlockBits(data); }
    }
}
