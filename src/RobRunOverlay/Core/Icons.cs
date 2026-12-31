using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RobRunOverlay.Core;

/// <summary>
/// Pictures for the farm editor and the collection list. Best are named ones in a "pictures" folder next to data\icons or
/// in seed: one PNG per item, called as in the game ("Fan.png", "eclipse-bottle.png"). Else those in seed\icons, which
/// ship with the app, and those cut from the player's own screen, saved under data\icons.
/// Farm keys: "plant-Uncommon", "plant-Epic", "plant-Legendary", "boost-0" (UV lamp), "boost-1" (pump), "boost-2" (fan).
/// Items: "item-" and the name, see <see cref="ItemKey"/>.
/// </summary>
public static class Icons
{
    private static readonly object Gate = new();
    private static string _dir = "";
    /// <summary>Last write time of each icon file as far as we know (MinValue = none on disk).</summary>
    private static readonly Dictionary<string, DateTime> Saved = new();
    private static readonly HashSet<string> Pending = new();
    private static readonly HashSet<string> Refused = new();   // logged once each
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
        lock (Gate) { _dir = dir; Saved.Clear(); Pending.Clear(); Refused.Clear(); Cache.Clear(); Arts.Clear(); _named = null; }
    }

    /// <summary>Farm pictures go by the names the game has for them.</summary>
    private static readonly Dictionary<string, string[]> FarmNames = new()
    {
        ["item-growing-bush"] = new[] { "plant-Uncommon", "plant-Epic", "plant-Legendary" }, ["item-mature-bush"] = new[] { Ripe },
        ["item-uv-lamp"] = new[] { "boost-0" }, ["item-water-pump"] = new[] { "boost-1" }, ["item-fan"] = new[] { "boost-2" },
    };
    /// <summary>A plant that is ready to harvest. Only there with a "Mature Bush" picture.</summary>
    public const string Ripe = "plant-ripe";
    private static Dictionary<string, string>? _named;
    private static readonly Dictionary<string, ItemArt?> Arts = new();

    /// <summary>The named pictures that come with the app. Tests of the other ways turn this off.</summary>
    internal static string ShippedPictures = Path.Combine(AppContext.BaseDirectory, "seed", "pictures");

    /// <summary>The player's folder for named pictures.</summary>
    public static string PicturesDir => Path.Combine(Path.GetDirectoryName(Dir.TrimEnd('\\', '/')) ?? Dir, "pictures");

    /// <summary>The named picture for a key, or null. The folders are looked through once.</summary>
    private static string? Named(string key)
    {
        lock (Gate)
        {
            if (_named == null)
            {
                _named = new();
                foreach (var folder in new[] { PicturesDir, ShippedPictures })
                    try
                    {
                        if (!Directory.Exists(folder)) continue;
                        foreach (var f in Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories))
                        {
                            string k = ItemKey(Path.GetFileNameWithoutExtension(f));
                            foreach (var to in FarmNames.GetValueOrDefault(k) ?? new[] { k }) _named.TryAdd(to, f);
                        }
                    }
                    catch (Exception ex) { Log.Write("pictures: " + ex.Message); }
            }
            return _named.GetValueOrDefault(key);
        }
    }

    /// <summary>An item's named picture prepared for finding it on screen, or null. Pictures cut from the screen are too rough for that.</summary>
    public static ItemArt? Art(string name)
    {
        string key = ItemKey(name);
        lock (Gate) if (Arts.TryGetValue(key, out var had)) return had;
        ItemArt? art = null;
        try { if (Named(key) is { } f) { using var b = new Bitmap(f); art = new ItemArt(b); } }
        catch (Exception ex) { Log.Write($"picture {key}: {ex.Message}"); }
        lock (Gate) return Arts[key] = art;
    }

    public static string PathOf(string key) => Path.Combine(Dir, key + ".png");

    /// <summary>The picture that ships with the app, when there is one.</summary>
    public static string SeedOf(string key) => Path.Combine(AppContext.BaseDirectory, "seed", "icons", key + ".png");

    /// <summary>
    /// Which file to show. The shipped plants, pump and fan are the clean ones. The shipped UV lamp is only the grey shape
    /// of its empty slot, so the player's own picture of it wins, as it does for items.
    /// </summary>
    private static string FileFor(string key)
    {
        if (Named(key) is { } named) return named;
        string own = PathOf(key), seed = SeedOf(key);
        bool seedFirst = key != Lamp && Keys.Contains(key);
        return seedFirst ? (File.Exists(seed) ? seed : own) : (File.Exists(own) ? own : seed);
    }

    private const string Lamp = "boost-0";
    public static readonly string[] Keys = { "plant-Uncommon", "plant-Epic", "plant-Legendary", "boost-0", "boost-1", "boost-2" };

    // ---------------------------------------------------------------- where the pictures are

    /// <summary>A Modify screen boost tile in shot coordinates, trimmed of its 2 px edge.</summary>
    public static Rectangle BoostRect(BoostTile t, Point origin, double ui)
    {
        int inset = Math.Max(1, (int)Math.Round(2 * ui));
        return new Rectangle(t.Box.X - origin.X + inset, t.Box.Y - origin.Y + inset, t.Box.Width - 2 * inset, t.Box.Height - 2 * inset);
    }

    // ---------------------------------------------------------------- capture

    /// <summary>Called by the engine after a Modify screen read. Only the UV lamp still needs a picture from the game.</summary>
    public static void OnModifyScreen(Bitmap shot, Point origin, IReadOnlyList<BoostTile> tiles, double ui)
    {
        if (tiles.Count == 0 || !tiles[0].Installed) return;
        var r = Rectangle.Intersect(BoostRect(tiles[0], origin, ui), new Rectangle(0, 0, shot.Width, shot.Height));
        if (r.Width < 16 || r.Height < 16) return;
        Capture(Lamp, shot, r, crop => (ItemPicture.Cut(crop, ui, out var why), why));
    }

    /// <summary>
    /// Called by the engine after the card for an item is up. Keeps the hovered slot's picture when the item belongs to a
    /// collection and there is none yet, or an old one. <paramref name="shot"/> is the grab the item box was read from, and
    /// <paramref name="covered"/> where the overlay itself was drawn at that moment.
    /// </summary>
    public static void OnItem(Store store, Tooltip tip, Bitmap shot, Point origin, Point cursor, Rectangle[] covered)
    {
        if (CollectionName(store, tip.Title) is not { } name) return;
        Capture(ItemKey(name), shot, new Rectangle(0, 0, shot.Width, shot.Height),
            crop => (ItemPicture.Take(crop, origin, tip.Box, cursor, covered, out var why), why));
    }

    /// <summary>
    /// The item's name as the collection lists spell it, or null when it is in none. A misread letter is fine, but not a
    /// different number (figure #1 is not figure #3) or a title that fits two items.
    /// </summary>
    internal static string? CollectionName(Store store, string title)
    {
        static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());
        var names = store.SetsContaining(title).Select(x => x.Need.Name).DistinctBy(Store.Norm).ToList();
        return names.FirstOrDefault(n => Store.Norm(n) == Store.Norm(title)) ?? (names.Count == 1 && Digits(names[0]) == Digits(title) ? names[0] : null);
    }

    /// <summary>True when the icon is missing or stale and no save is under way. Touches the disk once per key.</summary>
    private static bool Wanted(string key)
    {
        if (Named(key) != null) return false;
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

    /// <summary>Copies the area and does the rest on a worker thread, only when the picture is wanted.</summary>
    private static void Capture(string key, Bitmap shot, Rectangle area, Func<Bitmap, (Bitmap? Picture, string Why)> cut)
    {
        Bitmap? crop = null;
        try
        {
            if (!Wanted(key)) return;
            crop = shot.Clone(area, PixelFormat.Format32bppArgb);
        }
        catch (Exception ex) { Log.Write($"icon {key}: {ex.Message}"); lock (Gate) Pending.Remove(key); return; }
        if (SaveInline) Save(key, crop, cut);
        else Task.Run(() => Save(key, crop, cut));
    }

    private static void Save(string key, Bitmap crop, Func<Bitmap, (Bitmap? Picture, string Why)> cut)
    {
        try
        {
            var (made, why) = cut(crop);
            using var pic = made;
            if (pic == null)
            {
                bool first; lock (Gate) first = Refused.Add(key + why);
                if (first) Log.Write($"icon {key} not taken: {why}");
                return;
            }
            string path = PathOf(key), tmp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            pic.Save(tmp, ImageFormat.Png);
            File.Move(tmp, path, true);
            lock (Gate) { Saved[key] = DateTime.Now; Cache.Remove(key); }
            Log.Write($"icon captured: {key} {pic.Width}x{pic.Height}");
            Captured?.Invoke(key);
        }
        catch (Exception ex) { Log.Write($"icon save {key}: {ex.Message}"); }
        finally
        {
            crop.Dispose();
            lock (Gate) Pending.Remove(key);
        }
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
            var path = FileFor(key);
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
                img = Named(key) == null ? bi : Trim(bi);
            }
        }
        catch (Exception ex) { Log.Write($"icon load {key}: {ex.Message}"); img = null; }
        lock (Gate) Cache[key] = (img, stamp, now);
        return img;
    }

    /// <summary>Without the soft shadow around the item, which only makes it smaller on its tile.</summary>
    private static System.Windows.Media.Imaging.BitmapSource Trim(System.Windows.Media.Imaging.BitmapSource b)
    {
        var c = new System.Windows.Media.Imaging.FormatConvertedBitmap(b, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int w = c.PixelWidth, h = c.PixelHeight, l = w, t = h, r = -1, d = -1;
        var px = new byte[w * h * 4]; c.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < w * h; i++)
            if (px[i * 4 + 3] > 90) { int x = i % w, y = i / w; l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); d = Math.Max(d, y); }
        if (r < 0) return b;
        var cut = new System.Windows.Media.Imaging.CroppedBitmap(b, new System.Windows.Int32Rect(l, t, r - l + 1, d - t + 1));
        cut.Freeze();
        return cut;
    }

    /// <summary>File key of a loot item's picture: "DIGITAL SOUL Comic Book" -> "item-digital-soul-comic-book".</summary>
    public static string ItemKey(string name) => "item-" + System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

    /// <summary>A loot item's picture, or null when none ships with the app and the player has not hovered it yet.</summary>
    public static System.Windows.Media.ImageSource? Item(string name) => Get(ItemKey(name));

    /// <summary>Forget loaded images so the next Get re-reads the files (after a capture).</summary>
    public static void Invalidate(string key) { lock (Gate) Cache.Remove(key); }
}
