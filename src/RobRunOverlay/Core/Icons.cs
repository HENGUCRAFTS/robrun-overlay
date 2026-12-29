using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;

namespace RobRunOverlay.Core;

/// <summary>
/// Icons for the farm editor: plants and boosts, cropped from the player's own screen when the grow table and
/// Modify screens are read, saved under data\icons. Nothing is taken from the game's files.
/// Keys: "plant-Uncommon", "plant-Epic", "plant-Legendary", "boost-0" (UV lamp), "boost-1" (pump), "boost-2" (fan).
/// </summary>
public static class Icons
{
    private static readonly object Gate = new();
    private static string _dir = "";
    /// <summary>Last write time of each icon file as far as we know (MinValue = none on disk).</summary>
    private static readonly Dictionary<string, DateTime> Saved = new();
    private static readonly HashSet<string> Pending = new();
    private static readonly Dictionary<string, (System.Windows.Media.ImageSource? Img, DateTime Stamp, DateTime Checked)> Cache = new();

    /// <summary>Re-capture an icon once it is this old (the game may restyle them in a patch).</summary>
    public static TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(7);
    /// <summary>Tests: save on the calling thread instead of in the background.</summary>
    internal static bool SaveInline { get; set; }
    /// <summary>Raised (on a worker thread) after an icon file was written.</summary>
    public static event Action<string>? Captured;

    public static string Dir
    {
        get { lock (Gate) return _dir.Length > 0 ? _dir : (_dir = Path.Combine(AppContext.BaseDirectory, "data", "icons")); }
        private set { lock (Gate) _dir = value; }
    }

    public static void Init(string dir)
    {
        lock (Gate) { _dir = dir; Saved.Clear(); Pending.Clear(); Cache.Clear(); }
    }

    public static string PathOf(string key) => Path.Combine(Dir, key + ".png");

    public static readonly string[] Keys = { "plant-Uncommon", "plant-Epic", "plant-Legendary", "boost-0", "boost-1", "boost-2" };

    // ---------------------------------------------------------------- where the pictures are

    /// <summary>
    /// The plant picture of a grow table slot, in shot coordinates. Measured on a 1080p-scaled grow table: the slot
    /// starts 116 px above the top of the TAKE text and the growth bar sits 16 px above it; the plant is centred on
    /// the button. Narrow enough to leave out the small transfer badge in the slot's top-right corner.
    /// </summary>
    public static Rectangle PlantRect(GrowPlant p, Point origin, double ui)
    {
        int cx = p.Box.Left + p.Box.Width / 2 - origin.X, top = p.Box.Top - origin.Y;
        int w = (int)Math.Round(88 * ui), h = (int)Math.Round(96 * ui);
        return new Rectangle(cx - w / 2, top - (int)Math.Round(116 * ui), w, h);
    }

    /// <summary>A Modify screen boost tile in shot coordinates, trimmed of its 2 px edge.</summary>
    public static Rectangle BoostRect(BoostTile t, Point origin, double ui)
    {
        int inset = Math.Max(1, (int)Math.Round(2 * ui));
        return new Rectangle(t.Box.X - origin.X + inset, t.Box.Y - origin.Y + inset, t.Box.Width - 2 * inset, t.Box.Height - 2 * inset);
    }

    // ---------------------------------------------------------------- capture

    /// <summary>Called by the engine after a grow table screen read. <paramref name="origin"/> = shot's top-left on screen.</summary>
    public static void OnGrowScreen(Bitmap shot, Point origin, IReadOnlyList<GrowPlant> plants, double ui)
    {
        try
        {
            foreach (var p in plants)
            {
                if (p.Rarity is not (Rarity.Uncommon or Rarity.Epic or Rarity.Legendary)) continue;
                Capture("plant-" + p.Rarity, shot, PlantRect(p, origin, ui));
            }
        }
        catch (Exception ex) { Log.Write("icons grow: " + ex.Message); }
    }

    /// <summary>Called by the engine after a Modify screen read.</summary>
    public static void OnModifyScreen(Bitmap shot, Point origin, IReadOnlyList<BoostTile> tiles, double ui)
    {
        try
        {
            for (int k = 0; k < Math.Min(3, tiles.Count); k++)
                if (tiles[k].Installed) Capture("boost-" + k, shot, BoostRect(tiles[k], origin, ui));
        }
        catch (Exception ex) { Log.Write("icons modify: " + ex.Message); }
    }

    /// <summary>True when the icon is missing or stale and no save is under way. Touches the disk once per key.</summary>
    private static bool Wanted(string key)
    {
        lock (Gate)
        {
            if (Pending.Contains(key)) return false;
            if (!Saved.TryGetValue(key, out var at))
            {
                var path = PathOf(key);
                at = File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MinValue;
                Saved[key] = at;
            }
            if (DateTime.Now - at < MaxAge) return false;
            Pending.Add(key);
            return true;
        }
    }

    private static void Capture(string key, Bitmap shot, Rectangle r)
    {
        r = Rectangle.Intersect(r, new Rectangle(0, 0, shot.Width, shot.Height));
        if (r.Width < 16 || r.Height < 16 || !Wanted(key)) return;
        Bitmap crop;
        try { crop = shot.Clone(r, PixelFormat.Format32bppArgb); }
        catch { lock (Gate) Pending.Remove(key); throw; }
        if (SaveInline) Save(key, crop);
        else Task.Run(() => Save(key, crop));
    }

    private static void Save(string key, Bitmap crop)
    {
        try
        {
            string path = PathOf(key), tmp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var cut = Cutout(crop)) cut.Save(tmp, ImageFormat.Png);
            File.Move(tmp, path, true);
            lock (Gate) { Saved[key] = DateTime.Now; Cache.Remove(key); }
            Log.Write($"icon captured: {key} {crop.Width}x{crop.Height}");
            Captured?.Invoke(key);
        }
        catch (Exception ex) { Log.Write($"icon save {key}: {ex.Message}"); }
        finally
        {
            crop.Dispose();
            lock (Gate) Pending.Remove(key);
        }
    }

    /// <summary>
    /// Makes the slot's own background see-through, so the picture sits on any rarity colour in the editor.
    /// The game's slots are a vertical gradient: the background of each row is read off the crop's left and right
    /// edges (median, smoothed over neighbouring rows so a leaf touching the edge does not count). Colours stay as
    /// they are; only alpha is set.
    /// </summary>
    internal static Bitmap Cutout(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        var rect = new Rectangle(0, 0, w, h);
        var bmp = src.Clone(rect, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            var px = new byte[stride * h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            int edge = Math.Max(2, w / 24);
            var rows = new int[h, 3];
            var tmp = new List<int>[] { new(), new(), new() };
            for (int y = 0; y < h; y++)
            {
                foreach (var l in tmp) l.Clear();
                for (int x = 0; x < w; x++)
                {
                    if (x >= edge && x < w - edge) continue;
                    int o = y * stride + x * 4;
                    for (int c = 0; c < 3; c++) tmp[c].Add(px[o + c]);
                }
                for (int c = 0; c < 3; c++) { tmp[c].Sort(); rows[y, c] = tmp[c][tmp[c].Count / 2]; }
            }
            int win = Math.Max(3, h / 7);
            var bg = new int[h, 3];
            for (int y = 0; y < h; y++)
                for (int c = 0; c < 3; c++)
                {
                    tmp[c].Clear();
                    for (int yy = Math.Max(0, y - win); yy <= Math.Min(h - 1, y + win); yy++) tmp[c].Add(rows[yy, c]);
                    tmp[c].Sort(); bg[y, c] = tmp[c][tmp[c].Count / 2];
                }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = y * stride + x * 4;
                    int db = px[o] - bg[y, 0], dg = px[o + 1] - bg[y, 1], dr = px[o + 2] - bg[y, 2];
                    double d = Math.Sqrt(db * db + dg * dg + dr * dr);
                    px[o + 3] = (byte)(Math.Clamp((d - 14) / 26, 0, 1) * 255);
                }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }

    // ---------------------------------------------------------------- use

    /// <summary>The icon for a key, or null (the editor then draws its own). Loaded once; re-read when the file changes.</summary>
    public static System.Windows.Media.ImageSource? Get(string key)
    {
        var now = DateTime.Now;
        lock (Gate)
            if (Cache.TryGetValue(key, out var c) && now - c.Checked < TimeSpan.FromSeconds(5)) return c.Img;
        System.Windows.Media.ImageSource? img = null;
        DateTime stamp = DateTime.MinValue;
        try
        {
            var path = PathOf(key);
            if (File.Exists(path))
            {
                stamp = File.GetLastWriteTimeUtc(path);
                lock (Gate)
                    if (Cache.TryGetValue(key, out var c) && c.Stamp == stamp) { Cache[key] = (c.Img, stamp, now); return c.Img; }
                var bi = new System.Windows.Media.Imaging.BitmapImage();
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bi.BeginInit();
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.StreamSource = fs;
                    bi.EndInit();
                }
                bi.Freeze();
                img = bi;
            }
        }
        catch (Exception ex) { Log.Write($"icon load {key}: {ex.Message}"); img = null; }
        lock (Gate) Cache[key] = (img, stamp, now);
        return img;
    }

    /// <summary>Forget loaded images so the next Get re-reads the files (after a capture).</summary>
    public static void Invalidate(string key) { lock (Gate) Cache.Remove(key); }
}
