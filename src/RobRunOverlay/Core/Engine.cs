using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RobRunOverlay.Core;

public sealed record HoverInfo(Tooltip Tip, ItemInfo Item, LockMatch? Match, List<(CollectionSet Set, SetItem Need)> Sets, int Rank, int RankOf)
{
    public LockInfo? Lock => Match?.Lock;
}

/// <summary>
/// The read loop. It only looks at the screen: foreground window, cursor, key state and pixels.
/// No handle to the game process is opened, so EasyAntiCheat has nothing to object to.
/// </summary>
public sealed class Engine
{
    private readonly Store _s;
    private readonly Ocr _ocr;

    public event Action<Rectangle?>? GameRect;            // null = hide overlay
    public event Action<HoverInfo?>? Hover;
    public event Action<bool>? FarmVisible;
    public event Action<bool>? ListAside;                 // a game screen is open where the collection list goes
    public event Action? ListKey;                         // the list's own key was pressed
    public event Action<string>? Toast;
    private readonly QuickKey _quick = new();
    public event Action? SessionChanged;

    public volatile bool Paused;
    public volatile bool FarmPinned;

    private IntPtr _game;
    private DateTime _gameLookup = DateTime.MinValue;
    private Native.POINT _lastPos;
    private bool _menu;                  // a menu with a mouse pointer is open: check often
    private DateTime _rectAt = DateTime.MinValue;
    internal Func<Rectangle, Bitmap> GrabScreen = Ocr.Grab;   // tests put their own pictures here
    private (Rectangle Area, PixelGrid Look, string? Print, Tooltip Tip)? _open;   // the item box the card belongs to
    private readonly Dictionary<string, Tooltip> _readBefore = new();              // boxes read earlier, by their exact looks
    private string? _unreadable;         // a box that gave no item: not read again and again
    private readonly Ocr _ocrBack = new();
    private (Task<FullRead> Read, DateTime Started)? _full;
    private readonly HoverSchedule _hoverPlan = new();
    private string _hoverKey = "";      // what the card shows, so a second look that agrees changes nothing
    private string? _hoverLearned;      // an item first seen by this hover: dropped again if the next look reads another name
    private DateTime _lastFarm = DateTime.MinValue, _lastSave = DateTime.Now;
    private ScreenFacts? _facts;
    private bool _dirty;
    private string _lastTitle = ""; private DateTime _lastTitleAt;
    private bool _eWas, _lbWas;
    private long _lastDeal; private DateTime _dealPress = DateTime.MinValue;
    private (long Amount, DateTime At)? _pendingSale;
    private (long Amount, string What, DateTime At)? _pendingBuy;
    private DateTime _farmUntil = DateTime.MinValue, _farmScreenAt = DateTime.MinValue;
    private readonly object _farmGate = new();
    private FarmTable? _boostTable;
    private bool _farmShown;
    private bool _hoverShown;
    private readonly CashTracker _cash = new();
    private readonly CollectionWatch _table;
    private readonly ReadPlan _plan = new(); private bool _rbWas, _menuWas;
    private DateTime _stashAt = DateTime.MinValue, _deskAt = DateTime.MinValue, _tookAt = DateTime.MinValue; private Rectangle _takeButton;
    private DateTime _tipAt = DateTime.MinValue;         // an item box was last open
    private bool _aside; private DateTime _menuFlip = DateTime.MinValue;
    private Session? _cashSession;
    private DateTime _atmAt = DateTime.MinValue, _fenceAt = DateTime.MinValue;
    private bool _cashOnScreen;
    private string _farmLight = "";
    private int _farmHits;
    private readonly HarvestWatch _harvest = new(); private readonly HarvestRound _harvestRound = new();
    private DateTime _harvestLook = DateTime.MinValue; private bool _harvestTell;
    private List<SlotRead> _growRead = new();
    private FarmTable? _heldTable; private DateTime _heldAt = DateTime.MinValue;   // the grow table whose screen is open
    private FarmTable? _lastTable; private DateTime _growAt = DateTime.MinValue; private string _growKey = "";
    private List<BoostTile> _boosts = new(); private DateTime _boostAt = DateTime.MinValue;
    private string _growPending = "", _boostPending = "", _boostDone = "";
    private (List<BoostTile> Tiles, DateTime At)? _unassignedBoosts;

    public Engine(Store s, Ocr ocr) { _s = s; _ocr = ocr; _table = new CollectionWatch(s); }
    internal void SetFactsForTest(ScreenFacts f) => _facts = f;

    /// <summary>One round of every scan on a given screen area, for the memory test.</summary>
    internal Task ReadAllForTest(Rectangle game) => ScanFull(game, game.Height / 1080.0);
    internal void PressForTest(bool e, Point? click = null) => OnPress(e, click != null, click ?? Point.Empty);
    internal bool FarmOpenForTest => DateTime.Now < _farmUntil;
    internal void TakeClickedForTest() => _tookAt = DateTime.Now;

    internal async Task DebugCycle(Rectangle game, Point cursor)
    {
        double ui = game.Height / 1080.0;
        await HoverTick(game, cursor, ui, DateTime.Now);
        await ScanTooltip(game, cursor, ui);
        await ScanFull(game, ui);
        await ScanFarm(game);
    }

    public Task Run(CancellationToken ct) => Task.Run(async () =>
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        _ = Task.Run(() => { foreach (var i in _s.Sets.SelectMany(x => x.Items).ToList()) Icons.Art(i.Name); });   // ready before the table is opened
        while (!ct.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception ex) { Log.Write("tick: " + ex); await Task.Delay(1000, ct); }
            TrimMemory();
            await Task.Delay(_menu ? 15 : 50, ct).ContinueWith(_ => { });
        }
    }, ct);

    private DateTime _trimAt = DateTime.MinValue;

    /// <summary>
    /// Safety net: screen reads make a lot of short-lived garbage, and the collector can let it pile up to gigabytes
    /// on a PC with plenty of RAM. Past 200 MB, collect now.
    /// </summary>
    internal void TrimMemory()
    {
        if (DateTime.Now - _trimAt < TimeSpan.FromSeconds(5)) return;
        _trimAt = DateTime.Now;
        if (GC.GetTotalMemory(false) < 200L * 1024 * 1024) return;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private IntPtr FindGame()
    {
        if (_game != IntPtr.Zero && Native.IsWindow(_game) && DateTime.Now - _gameLookup < TimeSpan.FromSeconds(5)) return _game;
        _gameLookup = DateTime.Now;
        _game = IntPtr.Zero;
        foreach (var p in Process.GetProcessesByName(_s.Settings.ProcessName))
        {
            using (p) if (p.MainWindowHandle != IntPtr.Zero) { _game = p.MainWindowHandle; break; }
        }
        return _game;
    }

    private async Task Tick()
    {
        var hwnd = FindGame();
        if (hwnd == IntPtr.Zero || Paused || Native.GetForegroundWindow() != hwnd)
        {
            GameRect?.Invoke(null); HideHover(); _menu = false;
            _quick.Skip(Native.KeyHit(_s.Settings.ListKey), Native.KeyHit(0x0D));
            await Task.Delay(400);
            return;
        }
        Native.GetClientRect(hwnd, out var cr);
        var tl = new Native.POINT(); Native.ClientToScreen(hwnd, ref tl);
        var game = new Rectangle(tl.X, tl.Y, cr.Width, cr.Height);
        if (game.Width < 200 || game.Height < 200) { GameRect?.Invoke(null); return; }
        if (DateTime.Now - _rectAt > TimeSpan.FromMilliseconds(50)) { _rectAt = DateTime.Now; GameRect?.Invoke(game); }
        double ui = game.Height / 1080.0;

        bool shown = Native.CursorVisible(out var pos);
        var center = new Point(game.Left + game.Width / 2, game.Top + game.Height / 2);
        bool nearCenter = Math.Abs(pos.X - center.X) < 4 && Math.Abs(pos.Y - center.Y) < 4;
        bool menu = _menu = shown || !nearCenter;

        bool plain = !Native.KeyDown(0x10) && !Native.KeyDown(0x11) && !Native.KeyDown(0x12);
        if (_quick.Press(Native.KeyHit(_s.Settings.ListKey), plain && !menu, Native.KeyHit(0x0D), Native.KeyHit(0x1B), DateTime.Now)) ListKey?.Invoke();

        bool e = Native.KeyDown(0x45), lb = Native.KeyDown(0x01);
        bool rb = Native.KeyDown(0x02);
        bool ePressed = e && !_eWas, clicked = lb && !_lbWas;
        // A drag ends when the button is let go, and the menus act on that too.
        bool acted = ePressed || lb != _lbWas || rb != _rbWas;
        _eWas = e; _lbWas = lb; _rbWas = rb;
        var now = DateTime.Now;
        if (menu && !_menuWas) { _plan.Poke(now, busy: true); _lastDeal = 0; _dealPress = DateTime.MinValue; }
        else if (menu && acted) _plan.Poke(now, _cashOnScreen || _facts?.FencePanel == true || now - _deskAt < TimeSpan.FromSeconds(3) || now - _stashAt < TimeSpan.FromSeconds(3) || now - _farmScreenAt < TimeSpan.FromSeconds(3));
        _menuWas = menu;

        // The corner the list is in belongs to the game while a screen is open, except at the Collection Table itself.
        if (menu) PeekTable(game, ui, now);
        bool aside = menu && !_table.Open(now);
        if (aside == _aside) _menuFlip = now;
        else if (now - _menuFlip > TimeSpan.FromMilliseconds(aside ? 120 : menu ? 0 : 250)) { _aside = aside; ListAside?.Invoke(aside); }

        if (menu)
        {
            if (Math.Abs(pos.X - _lastPos.X) > 5 || Math.Abs(pos.Y - _lastPos.Y) > 5)
            {
                _lastPos = pos; _hoverPlan.Restart(now);
            }
            if (_s.Settings.AutoHoverCard || _table.Open(now)) await HoverTick(game, new Point(pos.X, pos.Y), ui, now); else HideHover();

            if (ePressed || clicked)
            {
                OnPress(ePressed, clicked, new Point(pos.X, pos.Y));
                _hoverPlan.Restart(now);   // the item under a still mouse can change: a stash opened, an item moved
            }
            int idle = _pendingSale != null || _pendingBuy != null ? 350 : _table.Open(now) && !_table.Known(now) ? 400 : ReadPlan.Idle;
            if (_full == null && _plan.Due(now, idle))
            {
                StartFull(game, ui, now);
            }
        }
        else
        {
            HideHover();
            if (_pendingSale != null || _pendingBuy != null) StartFull(game, ui, now);
            // Walking up to the farm: look often. Once there, now and then is enough.
            if (now - _lastFarm > TimeSpan.FromMilliseconds(_farmHits < FarmLooks ? 220 : 900))
            {
                _lastFarm = now;
                await ScanFarm(game);
            }
        }
        // In your own grow room: watch for the HARVEST bar, so the timer starts without a key press.
        if ((now < _farmUntil || _farmHits > 0 || _harvest.Active) && now - _harvestLook > TimeSpan.FromMilliseconds(_harvest.Active ? 130 : 300))
        {
            _harvestLook = now;
            await WatchHarvest(game);
        }
        TellHarvest(DateTime.Now);
        FinishFull();

        bool farm = FarmPinned || now < _farmUntil;
        if (farm != _farmShown) { _farmShown = farm; FarmVisible?.Invoke(farm); }

        // Save on changes, and at least once a minute so a crash loses little and the session's end time is known.
        if ((_dirty && now - _lastSave > TimeSpan.FromSeconds(8)) || now - _lastSave > TimeSpan.FromSeconds(60)) { _lastSave = now; _dirty = false; _s.Save(); }
    }

    /// <summary>
    /// Follows the game's own item box, not the mouse. While that box looks the same, the card stays, wherever the
    /// mouse goes; the moment it changes or closes, so does the card.
    /// </summary>
    internal async Task HoverTick(Rectangle game, Point cursor, double ui, DateTime now)
    {
        if (_open is { } o)
        {
            _tipAt = now;
            using var b = GrabScreen(o.Area);
            if (new PixelGrid(b, o.Area.Location).Same(o.Look))
            {
                // Unchanged on a second look, so it was not mid-animation: safe to remember.
                if (o.Print != null && !_readBefore.ContainsKey(o.Print)) { if (_readBefore.Count > 400) _readBefore.Clear(); _readBefore[o.Print] = o.Tip; }
                return;
            }
        }

        if (TipFinder.Find(GrabScreen, game, cursor, ui) is { } box)
        {
            var around = box; around.Inflate((int)(10 * ui), (int)(10 * ui)); around.Intersect(game);
            // One grab for the item box and the slot beside it: the card may cover that slot a moment later.
            var slot = ItemPicture.Area(box, cursor, game, ui);
            var wide = slot.IsEmpty ? around : Rectangle.Union(around, slot);
            var covered = Mask.Rects;
            using var both = GrabScreen(wide);
            using var shot = both.Clone(new Rectangle(around.X - wide.X, around.Y - wide.Y, around.Width, around.Height), both.PixelFormat);
            var inner = box; inner.Inflate(-(int)(4 * ui), -(int)(4 * ui));
            PixelGrid look;
            using (var cut = shot.Clone(new Rectangle(inner.X - around.X, inner.Y - around.Y, inner.Width, inner.Height), shot.PixelFormat)) look = new PixelGrid(cut, inner.Location);
            string? print = look.Fingerprint();
            if (print == null || print != _unreadable)
            {
                if (print == null || !_readBefore.TryGetValue(print, out var tip)) tip = await ReadTip(_ocr, shot, around.Location, cursor, ui);
                if (tip == null && _table.Over(cursor, now)) tip = await ReadNameOnly(_ocr, shot, around.Location, box, ui);
                if (tip != null)
                {
                    _tipAt = now;
                    if (_open == null || _open.Value.Tip.Title != tip.Title) _hoverLearned = null;
                    // Remembered boxes may have been somewhere else on screen.
                    tip = tip with { Box = box };
                    _open = (inner, look, print, tip); _unreadable = null;
                    ShowTip(tip, cursor, ui);
                    Icons.OnItem(_s, tip, both, wide.Location, cursor, covered);
                    return;
                }
                _unreadable = print;
            }
        }

        // No box of the usual shape. An unusual one is still found the slow way, by reading the area around a still mouse.
        if (_hoverPlan.Due(now))
        {
            bool found = await ScanTooltip(game, cursor, ui);
            _hoverPlan.Looked(DateTime.Now, found);
            if (!found) HideHover();
        }
        else if (_open != null) HideHover();
    }

    private void HideHover() { _open = null; _hoverKey = ""; if (_hoverShown) { _hoverShown = false; Hover?.Invoke(null); } }

    // ---------------- tooltip ----------------

    /// <summary>
    /// The tooltip near the cursor, fully read: name, rarity and price. Null when there is none, or it is still too
    /// faint to read. The live overlay and --test both use this.
    /// </summary>
    public static async Task<Tooltip?> ReadTip(Ocr ocr, Bitmap shot, Point origin, Point cursor, double ui)
    {
        var lines = await ocr.ReadAsync(shot, origin, ui < 1.15 ? 1.5 : 1.15);
        var tip = ScreenReader.FindTooltip(lines, shot, origin, cursor, ui);
        if (tip == null) return null;
        var title = RefineTitle(ocr, shot, origin, tip, ui);
        var amount = ReadTipPrice(ocr, shot, origin, tip, ui);
        var (price, votes) = await amount;
        tip = await title;
        if (tip.Title.Count(char.IsLetter) < 3) return null;   // no title, or a price read as one ("925.000")
        // The first read often turns "$2" into one digit ("0.570"), so the amount is read again on its own.
        // One reading with the $ is enough when it only corrects the front of the first one.
        if (price > 0 && (votes >= 2 || tip.Price == 0 || price % 1000 == tip.Price % 1000)) tip = tip with { Price = price };
        return tip;
    }

    /// <summary>
    /// The item box at the Collection Table has no price line, so only its header is read. Kept only when it is the name
    /// of a collection item, as nothing else confirms the reading.
    /// </summary>
    internal async Task<Tooltip?> ReadNameOnly(Ocr ocr, Bitmap shot, Point origin, Rectangle box, double ui)
    {
        var head = Rectangle.FromLTRB(box.Left + (int)(14 * ui), box.Top + (int)(8 * ui), box.Right - (int)(14 * ui), box.Top + (int)(46 * ui));
        var local = head; local.Offset(-origin.X, -origin.Y);
        foreach (var text in (await ocr.ReadVariantsAsync(shot, local)).Prepend(await ocr.ReadHeadingAsync(shot, local) ?? ""))
        {
            string title = ScreenReader.CleanTitle(text);
            if (title.Length < 3 || Icons.CollectionName(_s, title) is not { } name) continue;
            var at = new Point(Math.Clamp(local.Right, 0, shot.Width - 1), Math.Clamp(local.Top + local.Height / 2, 0, shot.Height - 1));
            return new Tooltip(name, "", 0, ScreenReader.ClassifyRarity(ScreenReader.Average(shot, at, 2)), box, null, head);
        }
        return null;
    }

    /// <summary>True when a tooltip was read.</summary>
    private async Task<bool> ScanTooltip(Rectangle game, Point cursor, double ui)
    {
        var region = Rectangle.Intersect(game, Rectangle.FromLTRB(
            cursor.X - (int)(560 * ui), cursor.Y - (int)(460 * ui), cursor.X + (int)(640 * ui), cursor.Y + (int)(460 * ui)));
        if (region.Width < 50 || region.Height < 50) return false;
        var covered = Mask.Rects;
        using var shot = GrabScreen(region);
        var tip = await ReadTip(_ocr, shot, region.Location, cursor, ui);
        if (tip == null) return false;
        // Watch the part with the text; the measured edges of an unusual box may be off.
        var area = Rectangle.Intersect(Rectangle.Union(tip.TitleBox, tip.PriceBox), region);
        if (area.Width > 20 && area.Height > 10)
            using (var cut = shot.Clone(new Rectangle(area.X - region.X, area.Y - region.Y, area.Width, area.Height), shot.PixelFormat)) _open = (area, new PixelGrid(cut, area.Location), null, tip);
        _tipAt = DateTime.Now;
        ShowTip(tip, cursor, ui);
        Icons.OnItem(_s, tip, shot, region.Location, cursor, covered);
        return true;
    }

    private void ShowTip(Tooltip tip, Point cursor, double ui)
    {
        TellTable(_table.Pointed(tip.Title, cursor, DateTime.Now));
        if (!_s.Settings.AutoHoverCard) return;
        // Hovering a boost on the Modify screen: its tooltip names the exact %, kept for the table that screen belongs to.
        if (DateTime.Now - _boostAt < TimeSpan.FromSeconds(4) && (_boostTable ?? (DateTime.Now - _growAt < TimeSpan.FromSeconds(45) ? _lastTable : null)) is { } bt
            && FarmLogic.PercentIn(tip.Description) is int pct)
        {
            int k = _boosts.FindIndex(b => b.Box.Contains(cursor));
            if (k >= 0 && pct is > 0 and < 200) { FarmTimer.Normalize(bt); bt.BoostPercent[k] = pct; _dirty = true; SessionChanged?.Invoke(); }
        }
        bool known = _s.FindItem(tip.Title) != null;
        // A look at a half-faded tooltip can misread the name: forget that one once a later look reads another.
        if (_hoverLearned is { } old && !known) { _s.Items.Remove(old); _hoverLearned = null; }
        var info = Learn(tip, null, cursor, ui);
        if (!known) _hoverLearned = info.Item.Name;
        string key = $"{info.Item.Name}|{tip.Price}|{tip.Rarity}|{info.Lock?.Id}|{tip.Description}|{tip.Box.X / 40},{tip.Box.Y / 40}";   // the place too: the same item in another slot
        if (_hoverShown && key == _hoverKey) return;
        _hoverShown = true; _hoverKey = key;
        Hover?.Invoke(info);
    }

    /// <summary>The amount after "PRICE ~" in the display font, read on its own, and how many of the readings agree.</summary>
    public static async Task<(long Price, int Votes)> ReadTipPrice(Ocr ocr, Bitmap shot, Point origin, Tooltip tip, double ui)
    {
        var pb = tip.PriceBox;
        if (pb.IsEmpty) return (0, 0);
        int end = ScreenReader.TextEnd(shot, origin, pb, ui);
        if (end < 0) return (0, 0);
        // The whole "PRICE ~ $500" row: OCR will not find a lone short word, but reads the row.
        var local = Rectangle.FromLTRB(pb.Left - origin.X - (int)(6 * ui), pb.Top - origin.Y - (int)(6 * ui),
                                       end - origin.X + (int)(6 * ui), pb.Bottom - origin.Y + (int)(6 * ui));
        if (local.Width < 10) return (0, 0);
        return ScreenReader.VotePrice(await ocr.ReadSizesAsync(shot, local, pb.Height, 14, 16, 18, 20, 22, 24, 28, 34, 42), tip.Price);
    }

    /// <summary>The first read of the italic title is unreliable; re-read its strip on its own.</summary>
    public static async Task<Tooltip> RefineTitle(Ocr ocr, Bitmap shot, Point origin, Tooltip tip, double ui)
    {
        var tb = tip.TitleBox;
        var local = Rectangle.FromLTRB(tb.Left - origin.X - (int)(10 * ui), tb.Top - origin.Y - (int)(7 * ui),
                                       tb.Right - origin.X + (int)(70 * ui), tb.Bottom - origin.Y + (int)(7 * ui));
        var better = await ocr.ReadHeadingAsync(shot, local);
        return better == null ? tip : tip with { Title = ScreenReader.CleanTitle(better) };
    }

    private readonly Dictionary<string, string> _headerCache = new();

    /// <summary>Panel headers use the italic display font too. Re-read each once, keyed by raw text and position.</summary>
    public static async Task<List<(string Header, Rectangle Box)>> RefineHeaders(Ocr ocr, Bitmap shot, Point origin, List<(string Header, Rectangle Box)> raw, Dictionary<string, string> cache)
    {
        var outList = new List<(string, Rectangle)>();
        foreach (var (text, box) in raw)
        {
            string key = $"{text}@{box.X / 8},{box.Y / 8}";
            if (!cache.TryGetValue(key, out var clean))
            {
                var local = Rectangle.FromLTRB(box.Left - origin.X - 8, box.Top - origin.Y - 6, box.Right - origin.X + 40, box.Bottom - origin.Y + 6);
                clean = (await ocr.ReadHeadingAsync(shot, local))?.Trim() ?? text;
                if (cache.Count > 200) cache.Clear();
                cache[key] = clean;
            }
            outList.Add((clean, box));
        }
        return outList;
    }

    public HoverInfo Learn(Tooltip tip, (int W, int H)? size, Point cursor, double ui)
    {
        var item = _s.FindItem(tip.Title);
        if (item == null)
        {
            item = new ItemInfo { Name = tip.Title };
            _s.Items[item.Name] = item;
            Log.Write($"learned item: {tip.Title} {tip.Rarity} {tip.Price}");
        }
        bool fresh = _lastTitle != item.Name || DateTime.Now - _lastTitleAt > TimeSpan.FromSeconds(4);
        _lastTitle = item.Name; _lastTitleAt = DateTime.Now;
        if (tip.Price > 0) item.Price = tip.Price;
        if (tip.Rarity != Rarity.Unknown) item.Rarity = tip.Rarity;
        if (tip.Description.Length > 0) item.Description = tip.Description;
        if (size is { } sz && (item.Slots == 0 || sz.W * sz.H <= item.Slots)) { item.W = sz.W; item.H = sz.H; }
        if (fresh)
        {
            item.Seen++; item.LastSeen = DateTime.Now;
            if (_facts != null && ScreenReader.ContainerAt(_facts with { Headers = _facts.Headers.Where(h => !tip.Box.IntersectsWith(h.Box)).ToList() }, cursor, ui) is { } where)
                item.FoundIn[where] = item.FoundIn.GetValueOrDefault(where) + 1;
        }
        LockMatch? lk = tip.OpensLine != null ? _s.FindOrAddLock(tip.OpensLine, tip.Title, tip.Rarity) : null;
        var sets = _s.SetsContaining(item.Name).ToList();
        var ranked = _s.Items.Values.Where(i => i.PerSlot > 0).OrderByDescending(i => i.PerSlot).ToList();
        int rank = item.PerSlot > 0 ? ranked.FindIndex(i => i == item) + 1 : 0;
        _dirty = true;
        return new HoverInfo(tip, item, lk, sets, rank, ranked.Count);
    }

    // ---------------- money ----------------

    private void OnPress(bool e, bool click, Point p)
    {
        if (click && _takeButton.Contains(p) && DateTime.Now - _deskAt < TimeSpan.FromSeconds(4)) _tookAt = DateTime.Now;
        if (_facts == null) return;
        // E closes the deal. Pressed before the last items were read: the picture being read right now has the full amount.
        bool sell = _facts.FencePanel && (e || (click && _facts.DealButton is { } b && Inflate(b, 12).Contains(p)));
        if (sell) _dealPress = DateTime.Now;
        if (sell && _lastDeal > 0)
        {
            _pendingSale = (_lastDeal, DateTime.Now);
            _plan.Again(DateTime.Now);
        }
        // With the cash balance on screen, its change is the exact cost: no need to guess from button clicks.
        if (click && !_cashOnScreen && _buyButtons.FirstOrDefault(bb => Inflate(bb.Box, 8).Contains(p)) is { Amount: > 0 } buy)
        {
            _pendingBuy = (buy.Amount, buy.What, DateTime.Now);
            _plan.Again(DateTime.Now);
        }
    }

    private static Rectangle Inflate(Rectangle r, int by) { r.Inflate(by, by); return r; }

    private List<(Rectangle Box, long Amount, string What)> _buyButtons = new();

    /// <summary>Everything read from one picture of the whole game window.</summary>
    private sealed record FullRead(Bitmap Shot, Rectangle Game, double Ui, List<OcrLine> Lines, ScreenFacts Facts, (long? Value, bool Sure) Cash, (long Value, bool Sure, Rectangle Take)? Desk, (long Value, bool Sure, long? Bag)? Stash, TableView? Table) : IDisposable
    {
        public void Dispose() => Shot.Dispose();
    }

    /// <summary>Reads the whole window beside the main loop, so a card never waits for it.</summary>
    private void StartFull(Rectangle game, double ui, DateTime now)
    {
        if (_full != null) return;
        _plan.Started(now);
        _full = (Task.Run(() => ReadFull(_ocrBack, game, ui)), now);
    }

    /// <summary>Uses a finished read. This part changes the session and farm, so it runs in the main loop.</summary>
    private void FinishFull()
    {
        if (_full is not { } f || !f.Read.IsCompleted) return;
        _full = null;
        if (f.Read.IsFaulted) { Log.Write("full read: " + f.Read.Exception?.GetBaseException()); return; }
        using var r = f.Read.Result;
        // A picture from before a click on a button cannot tell what the click did, but it does show what the deal was.
        if (_dealPress > f.Started && _dealPress - f.Started < TimeSpan.FromSeconds(1.5) && r.Facts.DealTotal is > 0 and long deal) _pendingSale = (deal, _dealPress);
        if (_pendingSale is { } s && s.At > f.Started || _pendingBuy is { } b && b.At > f.Started) { _plan.Again(DateTime.Now); return; }
        if (r.Table is { } t)
        {
            _tableAt = (t.Grid, r.Game);
            if (!_table.Known(DateTime.Now)) SeeTable(t, f.Started);
        }
        ApplyFull(r, f.Started);
    }

    private (Rectangle Grid, Rectangle Game)? _tableAt;    // where the table was read last
    private DateTime _peekAt = DateTime.MinValue;
    private PixelGrid? _peeked, _spare;                    // the table as it was at the last look
    private readonly Dictionary<string, TableCount?> _counts = new();
    private Task<(string Print, TableCount? Count)>? _counting;

    /// <summary>
    /// The fast way to see the Collection Table: a small strip where its tabs are, and only when one of those is lime the
    /// table itself. The pictures tell the set, so no text has to be found first.
    /// </summary>
    internal void PeekTable(Rectangle game, double ui, DateTime now)
    {
        if (now - _peekAt < TimeSpan.FromMilliseconds(_table.Open(now) ? 60 : 90)) return;
        _peekAt = now;
        var grid = _tableAt is { } at && at.Game == game ? at.Grid : CollectionTable.UsualGrid(game);
        var strip = Rectangle.Intersect(CollectionTable.TabStrip(grid, ui), game); var area = Rectangle.Intersect(CollectionTable.Area(grid, ui), game);
        if (strip.Width < grid.Width || area.Bottom < grid.Bottom) return;
        using (var b = GrabScreen(strip)) if (!CollectionTable.TabLit(new PixelGrid(b, strip.Location), grid, ui)) { _peeked = null; _table.Gone(now); return; }
        PixelGrid px;
        using (var b = GrabScreen(area)) px = new PixelGrid(b, area.Location, _spare); _spare = null;
        if (CollectionTable.Glance(px, grid, ui) is not { } v) { _table.Gone(now); return; }

        if (_counting is { IsCompleted: true } done)
        {
            _counting = null;
            if (done.IsCompletedSuccessfully) { if (_counts.Count > 100) _counts.Clear(); _counts[done.Result.Print] = done.Result.Count; }
        }
        TellTable(_table.Glance(v, px, cell =>
        {
            string print = CollectionTable.CountPrint(px, grid, cell);
            if (_counts.TryGetValue(print, out var c)) return c;
            // Read beside the main loop. Still the same a look later, so it is not half faded in.
            if (_counting == null && _peeked is { } was && was.W == px.W && CollectionTable.CountPrint(was, grid, cell) == print)
                _counting = Task.Run(async () => (print, await CollectionTable.ReadCount(_ocrBack, px, grid, cell, ui)));
            return null;
        }, now));
        if (_counting == null) _spare = _peeked;   // else it may still be read from
        _peeked = px;
    }

    private void SeeTable(TableView t, DateTime taken)
    {
        var now = DateTime.Now;
        if (!_table.Open(now)) _unreadable = null;   // an item box that gave nothing may have a name after all
        TellTable(_table.Seen(t, _tipAt < taken.AddMilliseconds(-150) && _open == null && !Mask.Hits(t.Grid), now));
        // Pointed at an item before the table was recognised: its box is still open, so it is not read again.
        if (_open is { } o) TellTable(_table.Pointed(o.Tip.Title, new Point(_lastPos.X, _lastPos.Y), now));
    }

    private void TellTable(string? say)
    {
        if (say != null) { Log.Write("table: " + say); Toast?.Invoke(say); }
        if (!_table.Changed) return;
        _table.Changed = false; _dirty = true;
        SessionChanged?.Invoke();
    }

    private async Task ScanFull(Rectangle game, double ui)
    {
        var started = DateTime.Now;
        using var r = await ReadFull(_ocrBack, game, ui);
        ApplyFull(r, started);
    }

    private async Task<FullRead> ReadFull(Ocr ocr, Rectangle game, double ui)
    {
        var shot = GrabScreen(game);
        try
        {
            var lines = await ocr.ReadAsync(shot, game.Location, ui < 0.9 ? 1.3 : 1.0);
            var f = ScreenReader.ReadScreen(lines);
            f = f with { Headers = await RefineHeaders(ocr, shot, game.Location, f.Headers, _headerCache) };
            if (await ReadDeal(ocr, shot, game, lines, ui, f.FenceBonus ?? _s.Settings.FenceBonusPercent) is { } deal) f = f with { FencePanel = true, DealTotal = deal.Deal, FenceBonus = deal.Bonus ?? f.FenceBonus, DealButton = ScreenReader.DealButtonAt(ScreenReader.DealBox(lines, game, ui), ui) };
            return new FullRead(shot, game, ui, lines, f, await ReadCash(ocr, shot, game), await ReadDesk(ocr, shot, game, lines, ui), await ReadStash(ocr, shot, game, lines, ui),
                                await CollectionTable.Read(ocr, shot, game.Location, lines, ui));
        }
        catch { shot.Dispose(); throw; }
    }

    private void ApplyFull(FullRead r, DateTime taken)
    {
        var (shot, game, ui, lines, f, _, _, _, _) = r;
        _facts = f;

        if (f.FenceBonus is { } bonus && bonus != _s.Settings.FenceBonusPercent) { _s.Settings.FenceBonusPercent = bonus; _dirty = true; }
        if ((r.Stash?.Bag ?? f.BagValue) is { } bag)
        {
            var ss = _s.Session; long was = ss.AtRisk;
            ss.LastBagValue = bag;
            if (!f.FencePanel) ss.CashToPickUp = 0;      // away from the fence the bag's value has that cash in it, if it was picked up
            if (ss.AtRisk != was) { _dirty = true; SessionChanged?.Invoke(); }
        }
        if (f.FencePanel) _fenceAt = DateTime.Now;
        if (lines.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l.Upper, @"^\s*(WITHDRAW|DEPOSIT)(\s+ALL)?\s*$"))) _atmAt = DateTime.Now;

        // Shop buttons such as "BUY $25.000": remembered so a click on one can be logged as spending.
        _buyButtons = lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.Upper, @"^\s*(BUY|PURCHASE|PAY|RENT|UNLOCK|RESEARCH)\b"))
                           .Select(l => (l.Box, ScreenReader.FindMoney(l.Text) ?? 0, l.Text.Trim())).ToList();

        long current = f.DealTotal ?? 0;
        if (_pendingSale is { } ps)
        {
            if (!f.FencePanel || current == 0)
            {
                SyncCashSession();
                CashTracker.NoteSale(_s.Session, ps.Amount);
                AddMoney(MoneyKind.Income, ps.Amount, "Fence sale", risk: true);
                _pendingSale = null; _lastDeal = 0;
            }
            else if (DateTime.Now - ps.At > TimeSpan.FromSeconds(3)) _pendingSale = null;   // pressed, nothing happened
        }
        if (f.FencePanel) { if (current > 0) _lastDeal = current; }
        else _lastDeal = 0;

        ApplyCash(r.Cash);
        if (r.Desk is { } desk)
        {
            var seen = _deskAt; _deskAt = DateTime.Now; _takeButton = desk.Take;
            SyncCashSession(); _dirty = true;
            if (!desk.Sure && desk.Value != _s.Session.LastDesk) _plan.Again(DateTime.Now);
            Apply(_cash.ObserveDesk(_s.Session, desk.Value, DateTime.Now, _tookAt > seen || DateTime.Now - _tookAt < TimeSpan.FromSeconds(4), desk.Sure));
        }
        if (r.Stash is { } stash)
        {
            _stashAt = DateTime.Now;
            SyncCashSession(); _dirty = true;
            if (!stash.Sure && stash.Value != _s.Session.LastStash) _plan.Again(DateTime.Now);
            Apply(_cash.ObserveStash(_s.Session, stash.Value, DateTime.Now, stash.Sure));
        }
        ReadFarmScreens(shot, game, lines, f, ui, taken);

        if (_pendingBuy is { } pb)
        {
            bool stillThere = _buyButtons.Any(b => b.What == pb.What);
            if (!stillThere || DateTime.Now - pb.At > TimeSpan.FromSeconds(1.5))
            {
                // A buy button that vanished or stayed: either way the click went through once.
                AddMoney(MoneyKind.Expense, pb.Amount, pb.What);
                _pendingBuy = null;
            }
        }
    }

    /// <summary>
    /// The fence's deal, read larger: from its plain rows, and from the yellow total under them. Deal is null when neither
    /// could be read; the result is null when no fence is open.
    /// </summary>
    internal static async Task<(long? Deal, int? Bonus)?> ReadDeal(Ocr ocr, Bitmap shot, Rectangle game, List<OcrLine> lines, double ui, int? knownBonus)
    {
        var at = ScreenReader.DealBox(lines, game, ui);
        if (at.IsEmpty || Mask.Hits(at)) return null;
        at.Offset(-game.X, -game.Y);
        using var crop = shot.Clone(at, shot.PixelFormat);
        var reads = await Task.WhenAll(new[] { 2.0, 2.4, 3.0 }.Select(z => ocr.ReadAsync(crop, at.Location, z)));
        var (deal, bonus) = ScreenReader.DealFromBox(reads, at, knownBonus);
        // The total is right-aligned in the lowest row. Read alone it is good enough too: its digits are counted.
        deal ??= await ocr.ReadLimeAmountAsync(crop, new Rectangle((int)(332 * ui), (int)(71 * ui), (int)(118 * ui), (int)(26 * ui)));
        // Some other screen with a cost in that place.
        if (deal == null && ScreenReader.DealRows(lines) == null) return null;
        return (deal, bonus);
    }

    /// <summary>
    /// The balance in the top-right strip (already in the full grab), read larger. A figure that differs from the last one is
    /// read again from a new picture at another size: the same both times means it is right and stands still.
    /// </summary>
    private async Task<(long? Value, bool Sure)> ReadCash(Ocr ocr, Bitmap shot, Rectangle game)
    {
        var strip = Rectangle.Intersect(ScreenReader.CashStrip(game), game);
        if (strip.IsEmpty) return (null, false);
        long? cash;
        using (var crop = shot.Clone(new Rectangle(strip.X - game.X, strip.Y - game.Y, strip.Width, strip.Height), shot.PixelFormat))
            cash = ScreenReader.FindCash(await ocr.ReadAsync(crop, strip.Location, 2.0), game);
        if (cash == null || cash == _s.Session.LastCash) return (cash, false);
        using var later = GrabScreen(strip);
        return (cash, ScreenReader.FindCash(await ocr.ReadAsync(later, strip.Location, 2.6), game) == cash);
    }

    /// <summary>Logs what changed in the balance.</summary>
    private void ApplyCash((long? Value, bool Sure) cash)
    {
        _cashOnScreen = cash.Value != null;
        if (cash.Value is not long v || _pendingSale != null) return;     // a fence sale is being logged: wait for it
        if (!cash.Sure && v != _s.Session.LastCash) _plan.Again(DateTime.Now);

        SyncCashSession();
        var now = DateTime.Now;
        _dirty = true;
        long risk = _s.Session.Unsecured;
        Apply(_cash.Observe(_s.Session, v, now, now - _atmAt < TimeSpan.FromSeconds(20), now - _fenceAt < TimeSpan.FromSeconds(20), ShopName(), cash.Sure), _s.Session.Unsecured > risk);
        if (_s.Session.Unsecured != risk) SessionChanged?.Invoke();
    }

    private void SyncCashSession()
    {
        if (!ReferenceEquals(_cashSession, _s.Session)) { _cashSession = _s.Session; _cash.Reset(); }
    }

    private void Apply(CashTracker.Result? r, bool risk = false)
    {
        if (r == null) return;
        if (r.Kind is { } k) { AddMoney(k, r.Amount, r.Note, fromCash: true, risk: risk); return; }
        Log.Write("cash: " + r.Note);
        if (r.Note.Contains("tracking") || r.Note.StartsWith("Took") || r.Note.StartsWith("Put") || r.Note.StartsWith("Secured")) Toast?.Invoke(r.Note);
        SessionChanged?.Invoke();
    }

    /// <summary>
    /// The total of Lenny's Cash Stash. Small and white, so its $ can look like a digit: it is cut off by its shape,
    /// and the digits are counted. A new figure is read twice, like the cash.
    /// </summary>
    internal async Task<(long Value, bool Sure, long? Bag)?> ReadStash(Ocr ocr, Bitmap shot, Rectangle game, List<OcrLine> lines, double ui)
    {
        var (at, bagAt) = ScreenReader.StashTotalBox(lines, ui);
        if (at.IsEmpty)
            foreach (var spot in ScreenReader.StashTitleSpots(lines, ui, game.Top))
            {
                if (!game.Contains(spot)) continue;
                var local = spot; local.Offset(-game.X, -game.Y);
                var texts = await ocr.ReadVariantsAsync(shot, local);
                if (Environment.GetEnvironmentVariable("RRO_DBG") != null) Console.WriteLine("title: " + string.Join(" | ", texts));
                if (!texts.Any(ScreenReader.IsStashTitle)) continue;
                (at, bagAt) = ScreenReader.StashStrips(spot, ui); break;
            }
        at.Intersect(game); bagAt.Intersect(game);
        if (at.Width < 20 || at.Height < 10 || Mask.Hits(at)) return null;
        async Task<long?> Amount(Bitmap b, Point origin, Rectangle at)
        {
            if (at.Width < 20 || Mask.Hits(at)) return null;
            using var crop = b.Clone(new Rectangle(at.X - origin.X, at.Y - origin.Y, at.Width, at.Height), b.PixelFormat);
            return await ocr.ReadWhiteAmountAsync(crop);
        }
        if (await Amount(shot, game.Location, at) is not long value) return null;
        long? bag = await Amount(shot, game.Location, bagAt);
        if (value == _s.Session.LastStash) return (value, false, bag);
        using var later = GrabScreen(at);
        return (value, await Amount(later, at.Location, at) == value, bag);
    }

    /// <summary>The laundry table's Storage figure, and where its TAKE button is. A new figure is read twice, like the cash.</summary>
    private async Task<(long Value, bool Sure, Rectangle Take)?> ReadDesk(Ocr ocr, Bitmap shot, Rectangle game, List<OcrLine> lines, double ui)
    {
        var line = ScreenReader.DeskAmountLine(lines);
        if (line == null) return null;
        var wide = line.Box; wide.Inflate(line.Box.Height * 2, line.Box.Height / 2); wide.Intersect(game);
        if (wide.IsEmpty || Mask.Hits(wide)) return null;
        async Task<long?> Amount(Bitmap b, Point origin)
        {
            var box = new Rectangle(line.Box.X - origin.X, line.Box.Y - origin.Y, line.Box.Width, line.Box.Height);
            return await ocr.ReadLimeAmountAsync(b, box) ?? await ocr.ReadAmountAsync(b, box);
        }
        if ((await Amount(shot, game.Location) ?? ScreenReader.ParseDisplayAmount(line.Text)) is not long value) return null;
        var take = ScreenReader.DeskTakeButton(lines, ui);
        if (value == _s.Session.LastDesk) return (value, false, take);
        using var later = GrabScreen(wide);
        return (value, await Amount(later, wide.Location) == value, take);
    }

    /// <summary>Grow table and Modify screens: plants, their growth bars, and the table's speed boosts.</summary>
    internal void ReadFarmScreens(System.Drawing.Bitmap shot, Rectangle game, List<OcrLine> lines, ScreenFacts f, double ui, DateTime taken)
    {
        if (!FarmLogic.IsGrowScreen(lines, f.Headers)) { _growPending = ""; _growKey = ""; _heldTable = null; return; }
        var now = DateTime.Now;
        if (FarmLogic.BoostCaption(lines) is { } cap)
        {
            _heldTable = null; _growKey = _growPending = "";
            var tiles = FarmLogic.ReadBoosts(cap, shot, game.Location, ui);
            if (tiles.Count < 3 || !FarmLogic.UnderTitle(cap, lines, f.Headers, ui)) return;
            _farmScreenAt = now; KeepFarm(now, "Modify screen open");
            _boosts = tiles; _boostAt = now;
            Icons.OnModifyScreen(shot, game.Location, tiles, ui);
            string bkey = string.Join(",", tiles.Select(x => x.Installed ? x.Rarity.ToString() : "-"));
            if (tiles.Count < 3 || bkey != _boostPending) { _boostPending = bkey; _plan.Again(now); return; }   // same read twice: not mid-animation
            if (_boostDone == bkey) return;                                                    // this Modify screen is already handled
            _boostDone = bkey; _boostTable = null;
            // The Modify screen does not say which table it is: it belongs to the table opened just before it,
            // or, failing that, the one opened just after.
            if (_lastTable is { } lt && _s.Farm.Tables.Contains(lt) && now - _growAt < SameTable && !_lastTableHasBoosts) AssignBoosts(lt, tiles);
            else _unassignedBoosts = (tiles, now);
            return;
        }
        _boostDone = ""; _boostPending = ""; _boostTable = null;
        var bag = f.Headers.Where(h => h.Header.Trim().ToUpperInvariant() == "BAG").Select(h => h.Box.Left).DefaultIfEmpty(int.MaxValue).Min();
        var takes = FarmLogic.TakeButtons(lines, f.Headers).Where(b => b.Right < bag).ToList();
        // Which hole a plant is in follows from the panel's place, so without its heading there is nothing to go by.
        var heads = f.Headers.Concat(lines.Select(l => (Header: l.Text, l.Box)));
        var bounds = FarmLogic.GrowBounds(heads, game.Right, game.Bottom);
        if (bounds.IsEmpty) return;
        bounds.Width = Math.Min(bounds.Width, (int)(500 * ui));
        // The mouse on a plant opens its item box, which hides others: then what is not seen may still be there.
        var area = FarmLogic.PlantArea(bounds, ui);
        bool whole = !area.Contains(_lastPos.X, _lastPos.Y) && _open == null && _tipAt < taken.AddMilliseconds(-150) && !Mask.Hits(area);
        var held = now - _heldAt < TimeSpan.FromSeconds(3) ? _heldTable : null;
        if (_heldTable != null) _heldAt = now;
        var plants = FarmLogic.ReadPlants(takes, shot, game.Location, ui, bounds);
        if (plants.Count == 0) return;                                                        // the words alone can be a shop listing
        _farmScreenAt = now; KeepFarm(now, "grow table open");
        var reads = FarmLogic.SlotReads(plants, bounds, ui);
        string key = string.Join(",", reads.Select(r => $"{r.Slot}:{r.Rarity}")) + (whole ? "" : " covered");
        if (key != _growPending) { _growPending = key; _plan.Again(now); return; }                            // same plants twice: screen settled
        // Same screen still open: nothing new, unless a bar dropped (harvested while looking).
        bool dropped = reads.Any(r => _growRead.Any(o => o.Slot == r.Slot && r.Progress < o.Progress - 0.1));
        if (key == _growKey && now - _growAt < TimeSpan.FromSeconds(6) && !dropped) { _growAt = now; return; }
        _growKey = key; _growAt = now; _growRead = reads;

        ReadResult res;
        string? fixedUp;
        lock (_farmGate) { res = FarmTimer.ApplyRead(_s.Farm, reads, now, whole, held); fixedUp = FarmTimer.CheckRound(_s.Farm, _harvestRound, res, reads, now); }
        string bars = string.Join(" ", reads.Select(r => $"{r.Slot}:{r.Rarity}:{r.Progress:0.00}")) + (whole ? "" : " covered");
        if (res.Table is not { } t)
        {
            if (!whole) return;                                                                // the next look may show all of it
            _lastTable = null;
            Log.Write($"farm: no table matches [{bars}]");
            Toast?.Invoke("Could not tell which table this is. Set your tables in Ctrl+Shift+O → Weed farm.");
            return;
        }
        if (_lastTable != t || held == null) _lastTableHasBoosts = false;
        _lastTable = _heldTable = t; _heldAt = now; _dirty = true;
        if (_unassignedBoosts is { } ub && now - ub.At < SameTable) { AssignBoosts(t, ub.Tiles); _unassignedBoosts = null; }
        var ready = FarmTimer.ReadyAt(_s.Farm, t);
        string eta = ready is DateTime r ? (r <= now ? "READY" : "ready in " + FarmTimer.Short(r - now)) : "not timed";
        Log.Write($"farm: {t.Name} {res.What} [{bars}] grow={_s.Farm.GrowMinutes:0.0}min{(res.LearnedMinutes is double lm ? $" measured={lm:0.0}" : "")}");
        if (fixedUp != null) Log.Write("farm: " + fixedUp);
        if (held != null && res.What == "matched") { SessionChanged?.Invoke(); return; }       // still the same screen: said already
        string learned = res.LearnedMinutes != null ? $" · grow time {_s.Farm.GrowMinutes:0} min" : "";
        Toast?.Invoke(res.What switch
        {
            "new" => $"{t.Name} added: {t.Planted} plants · {eta}",
            "restarted" => $"{t.Name} harvested: timer restarted · {eta}",
            _ => $"{t.Name}: {eta}{learned}",
        });
        SessionChanged?.Invoke();
    }

    private bool _lastTableHasBoosts;
    /// <summary>Opening a table and its Modify screen this close together: the same table. The next one is a short walk away.</summary>
    private static readonly TimeSpan SameTable = TimeSpan.FromSeconds(12);

    private void AssignBoosts(FarmTable t, List<BoostTile> tiles)
    {
        _lastTableHasBoosts = true; _boostTable = t;
        lock (_farmGate) FarmLogic.ApplyBoosts(t, tiles);
        _dirty = true;
        var names = new[] { "UV lamp", "pump", "fan" }.Where((_, i) => tiles[i].Installed).ToList();
        Toast?.Invoke($"{t.Name} boosts: {(names.Count == 0 ? "none" : string.Join(", ", names))} (+{t.SpeedBonus * 100:0}% speed)");
        Log.Write($"farm: {t.Name} boosts {string.Join(",", tiles.Select(x => x.Installed ? x.Rarity.ToString() : "-"))}");
        SessionChanged?.Invoke();
    }

    /// <summary>The screen's big title, e.g. BLACK MARKET, to label spending.</summary>
    private string? ShopName() =>
        _facts?.Headers.Where(h => h.Header.Length >= 4).OrderBy(h => h.Box.Top).Select(h => h.Header).FirstOrDefault(h => h.Contains(' ') || h.Length > 6);

    public void AddMoney(MoneyKind kind, long amount, string source, bool auto = true, bool fromCash = false, bool risk = false)
    {
        if (amount <= 0) return;
        if (!fromCash) CashTracker.NoteLogged(_s.Session, kind, amount);
        _s.Session.Events.Add(new MoneyEvent { Kind = kind, Amount = amount, Source = source, Auto = auto });
        _dirty = true;
        Log.Write($"money {kind} {amount} {source}");
        Toast?.Invoke($"{(kind == MoneyKind.Income ? "+" : "−")}{Fmt.Full(amount)}  ·  {source}{(risk ? "  ·  at risk until you stash it" : "")}");
        SessionChanged?.Invoke();
    }

    // ---------------- farm ----------------

    /// <summary>So many looks in a row have to agree, so a flash of purple in passing is not the farm.</summary>
    private const int FarmLooks = 3;

    /// <summary>Shows the farm panel, or keeps it a little longer. The log says why it opened.</summary>
    private void KeepFarm(DateTime now, string why)
    {
        if (now > _farmUntil) Log.Write("farm: " + why);
        _farmUntil = now.AddSeconds(8);
    }

    private async Task ScanFarm(Rectangle game)
    {
        _farmHits = await SeesOwnFarm(game) ? _farmHits + 1 : 0;
        if (_farmHits < FarmLooks) return;
        KeepFarm(DateTime.Now, "in your grow room, light " + _farmLight);
    }

    /// <summary>
    /// Your own farm room: lit purple by the grow lights, and the game shows SHIPMENTS at the bottom, which it only does
    /// in your own base. Plants found while looting have one or the other at most. The text is only read when the light
    /// is right, so walking around the city costs next to nothing.
    /// </summary>
    internal async Task<bool> SeesOwnFarm(Rectangle game)
    {
        var scene = new Rectangle(game.Left + game.Width * 15 / 100, game.Top + game.Height * 15 / 100, game.Width * 70 / 100, game.Height * 70 / 100);
        // First a thin band through the middle: nothing purple there, nothing more to look at.
        using (var band = GrabScreen(new Rectangle(scene.X, scene.Y + scene.Height * 45 / 100, scene.Width, Math.Max(1, scene.Height * 6 / 100))))
            if (FarmLogic.PurpleShare(band) < FarmLogic.PurpleThreshold / 5) return false;
        using (var sc = GrabScreen(scene))
            if (!FarmLogic.GrowLight(sc, out _farmLight)) return false;
        var strip = new Rectangle(game.Left + game.Width * 40 / 100, game.Top + game.Height * 89 / 100, game.Width * 20 / 100, game.Height * 8 / 100);
        using var shot = GrabScreen(strip);
        return ScreenReader.AtHome(await _ocr.ReadAsync(shot, strip.Location, 2.0));
    }

    /// <summary>One look for the HARVEST bar.</summary>
    internal async Task WatchHarvest(Rectangle game)
    {
        double? fill;
        var region = HarvestWatch.Region(game);
        using (var shot = GrabScreen(region)) fill = await HarvestWatch.Look(_ocr, shot, region.Location, game, _harvest.Active);
        var now = DateTime.Now;
        if (fill != null) KeepFarm(now, "harvest bar");
        bool was = _harvest.Active;
        if (_harvest.Feed(fill)) OnHarvestSeen(now);
        else if (was && !_harvest.Active) Log.Write($"farm: harvest bar stopped at {_harvest.Reached * 100:0}%, not counted");
    }

    internal void OnHarvestSeen(DateTime now)
    {
        FarmTable? hit;
        lock (_farmGate) hit = FarmTimer.HarvestSeen(_s.Farm, _harvestRound, now, out _, now - _growAt < TimeSpan.FromSeconds(15) ? _lastTable : null);
        Log.Write($"farm: harvest seen (no. {_harvestRound.Count} this visit), started {hit?.Name ?? "nothing: not a table I know"}");
        if (hit == null && _harvestRound.Guesses.Count == 0) return;
        _dirty = _harvestTell = true;
        SessionChanged?.Invoke();
    }

    /// <summary>
    /// One message for the whole visit: the timer starts at once, the message comes when no harvest followed for
    /// 8 seconds. A bar that is filling right then holds it back.
    /// </summary>
    internal void TellHarvest(DateTime now)
    {
        if (!_harvestTell || _harvest.Active || now - _harvestRound.Last < TimeSpan.FromSeconds(8)) return;
        _harvestTell = false;
        TimeSpan? next;
        lock (_farmGate) next = FarmTimer.NextReady(_s.Farm, now);
        Toast?.Invoke($"{_harvestRound.Count} table{(_harvestRound.Count == 1 ? "" : "s")} harvested, timer started" + (next is { } n ? " · next ready in " + FarmTimer.Short(n) : ""));
    }

    /// <summary>"I just harvested everything" (Ctrl+Shift+F, or the button in the control window): every planted slot starts over now.</summary>
    public void RegisterHarvest()
    {
        var f = _s.Farm; var now = DateTime.Now;
        if (!f.Tables.Any(t => t.Planted > 0))
        {
            Toast?.Invoke("No tables yet. Set them up in Ctrl+Shift+O → Weed farm, or open each grow table.");
            return;
        }
        TimeSpan? next;
        lock (_farmGate)
        {
            FarmTimer.HarvestAll(f, now);
            next = FarmTimer.NextReady(f, now);
        }
        _dirty = true;
        try { _s.Save(); } catch (Exception ex) { Log.Write("save after harvest: " + ex.Message); }
        _harvestTell = false;   // this has its own message
        Log.Write("farm: harvested everything, timers restarted");
        Toast?.Invoke("Harvest timer started" + (next is { } n ? " · next ready in " + FarmTimer.Short(n) : ""));
        SessionChanged?.Invoke();
    }
}
