using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RobRunOverlay.Core;
using RobRunOverlay.Ui;
using WinForms = System.Windows.Forms;

namespace RobRunOverlay;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First thing: finishes an install, update or uninstall, and puts in a version downloaded last time.
        // Not while another copy runs (a second click on the icon): installing would close that one mid-game.
        string? test = Environment.GetEnvironmentVariable("ROBRUN_TEST");   // release tests: own lock, no window
        string lockName = "RobRunOverlay.single" + test;
        bool running = Mutex.TryOpenExisting(lockName, out var other);
        other?.Dispose();
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(!running).Run();
        if (args.Length >= 1 && args[0] == "--update-now") return UpdateNow(args);
        if (args.Length >= 2 && args[0] == "--test") return TestMode(args);
        if (args.Length >= 1 && args[0] == "--selftest") return SelfTest();
        if (args.Length >= 2 && args[0] == "--rendereditor") return Ui.FarmEditorRender.Run(args);
        if (args.Length >= 2 && args[0] == "--renderui") return Ui.UiRender.Run(args);
        if (args.Length >= 1 && args[0] == "--captest") return CaptureTest();
        if (args.Length >= 1 && args[0] == "--grabtest") return GrabTest();
        if (args.Length >= 2 && args[0] == "--memtest") return MemTest(args);
        if (args.Length >= 2 && args[0] == "--memlive") return MemLive(args);
        if (test != null) return 0;
        using var single = new Mutex(true, lockName, out bool first);
        if (!first) { System.Windows.MessageBox.Show("ROB RUN Overlay is already running (see the tray).", "ROB RUN Overlay"); return 0; }

        var updater = new Updater();
        string dataDir = AppInfo.DataDir(updater.Installed);
        Directory.CreateDirectory(dataDir);
        Log.Init(dataDir);
        Log.Write($"start v{AppInfo.Version}{(updater.Installed ? "" : " (not installed)")}");

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write("ui error: " + e.Exception); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("fatal: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("task: " + e.Exception); e.SetObserved(); };
        var store = new Store(dataDir);
        bool archived = store.StartNewOnLaunch();
        if (archived) Log.Write($"session: started new, last one saved as {store.Settings.LastSessionFile}");
        // Restarted by "Restart and update": carry on with the same session.
        if (args.Contains("--resume") && store.ResumeLast()) { archived = false; Log.Write("session: carried on after update"); }
        Ocr ocr;
        try { ocr = new Ocr(); }
        catch (Exception ex)
        {
            Log.Write("ocr: " + ex.Message);
            if (System.Windows.MessageBox.Show("Windows has no text reading installed, and the overlay needs it.\n\nOpen the language settings now? Add English (United States), then start the overlay again.",
                    "ROB RUN Overlay", MessageBoxButton.YesNo) == MessageBoxResult.Yes) Ui.ControlWindow.OpenUrl("ms-settings:regionlanguage");
            return 1;
        }

        var engine = new Engine(store, ocr);
        var overlay = new OverlayWindow(store);
        ControlWindow? control = null;
        void Quit() { ControlWindow.Quitting = true; app.Shutdown(); }
        app.SessionEnding += (_, _) => ControlWindow.Quitting = true;   // Windows is shutting off
        // Only on the user's click: save, quit, let the updater swap the files, start again on the same session.
        void RestartAndUpdate() { store.Save(); if (updater.InstallAfterExit(true, "--resume", "--open")) Quit(); }
        void OpenControl(int tab = 0)
        {
            control ??= new ControlWindow(store, engine, ocr, () => { overlay.ApplyCaptureSetting(); overlay.RefreshPanels(); }, updater, RestartAndUpdate, Quit);
            control.ShowTab(tab);
            control.Bring();
        }

        var d = overlay.Dispatcher;
        engine.GameRect += r => d.BeginInvoke(() => overlay.SetGame(r));
        engine.Hover += h => d.BeginInvoke(() => overlay.ShowHover(h));
        engine.FarmVisible += v => d.BeginInvoke(() => overlay.SetFarmVisible(v));
        engine.ListAside += v => d.BeginInvoke(() => overlay.SetListAside(v));
        engine.ListKey += () => d.BeginInvoke(() => overlay.ToggleList(quick: true));
        engine.Toast += t => d.BeginInvoke(() => overlay.Toast(t));
        engine.SessionChanged += () => d.BeginInvoke(() => overlay.RefreshPanels());
        overlay.HotKey += id =>
        {
            switch (id)
            {
                case 1: OpenControl(); break;
                case 4: engine.FarmPinned = !engine.FarmPinned; break;
                case 5: engine.RegisterHarvest(); break;
                case 6: store.NewSession(); overlay.Toast("New session started"); break;
            }
        };

        using var tray = new WinForms.NotifyIcon { Icon = AppIcon(), Text = "ROB RUN Overlay", Visible = true };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open  (Ctrl+Shift+O)", null, (_, _) => d.BeginInvoke(() => OpenControl()));
        menu.Items.Add("Pause / resume reading", null, (_, _) => { engine.Paused = !engine.Paused; tray.Text = engine.Paused ? "ROB RUN Overlay (paused)" : "ROB RUN Overlay"; });
        menu.Items.Add("Resume last session", null, (_, _) => d.BeginInvoke(() =>
        {
            if (store.ResumeLast()) { overlay.RefreshPanels(); overlay.Toast("Last session resumed"); Log.Write("session: resumed last"); }
            else overlay.Toast("No earlier session to resume");
        }));
        menu.Items.Add("Open data folder", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", dataDir));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => d.BeginInvoke(Quit));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => d.BeginInvoke(() => OpenControl());

        overlay.Show();
        var cts = new CancellationTokenSource();
        engine.Run(cts.Token);
        OpenControl();
        string? told = null;
        updater.Changed += () => d.BeginInvoke(() =>
        {
            if (updater.State != UpdateState.Ready || told == updater.NewVersion) return;
            told = updater.NewVersion;
            overlay.Toast($"Version {told} is ready. It installs next time you start the overlay");
        });
        _ = updater.RunAsync(() => store.Settings.AutoUpdate, cts.Token);
        if (archived) tray.ShowBalloonTip(2500, "ROB RUN Overlay", "New session started. Crashed? Right-click the tray icon → Resume last session.", WinForms.ToolTipIcon.None);

        app.Exit += (_, _) => { cts.Cancel(); store.Save(); tray.Visible = false; Log.Write("exit"); };
        app.Run();
        return 0;
    }

    // --update-now [releaseFolder]: check, download and install without any window (used to test releases). Exit code 0 = update going in, 2 = nothing new.
    private static int UpdateNow(string[] args)
    {
        string outFile = Path.Combine(Path.GetTempPath(), "robrun-update.txt");
        var u = new Updater(args.Length >= 2 ? args[1] : null);
        bool ready = u.CheckAsync().GetAwaiter().GetResult();
        File.WriteAllText(outFile, $"version {AppInfo.Version}, installed {u.Installed}, data {AppInfo.DataDir(u.Installed)}, state {u.State}, new {u.NewVersion}, notes {u.Notes}");
        return ready && u.InstallAfterExit(false) ? 0 : u.State == UpdateState.UpToDate ? 2 : 1;
    }

    private static Icon AppIcon()
    {
        using var f = typeof(Program).Assembly.GetManifestResourceStream("app.ico")!;
        return new Icon(f, WinForms.SystemInformation.SmallIconSize);
    }

    // ------------------------------------------------------------------ test mode
    // RobRunOverlay.exe --test shot.png [cursorX cursorY] [outDir]
    // Runs the same reader the live overlay uses on a screenshot and renders the card next to the found tooltip.

    private static int TestMode(string[] args)
    {
        string img = args[1];
        string outDir = args.Length >= 5 ? args[4] : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(img))!, "out");
        Directory.CreateDirectory(outDir);
        string dataDir = Path.Combine(outDir, "data");
        Directory.CreateDirectory(dataDir);
        Log.Init(dataDir);
        var store = new Store(dataDir);
        var ocr = new Ocr();
        var engine = new Engine(store, ocr);
        using var shot = new Bitmap(img);
        // mask=x,y,w,h: black out an area (the overlay's own pill caught in a screenshot), as the live grab does.
        foreach (var a in args.Where(a => a.StartsWith("mask=")))
        {
            var n = a[5..].Split(',').Select(int.Parse).ToArray();
            Mask.Rects = new[] { new Rectangle(n[0], n[1], n[2], n[3]) };
            Mask.Apply(shot, System.Drawing.Point.Empty);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var report = new System.Text.StringBuilder();
        report.AppendLine($"image {shot.Width}x{shot.Height}, OCR {ocr.LanguageTag}");

        double ui = shot.Height / 1080.0;
        var full = ocr.ReadAsync(shot, System.Drawing.Point.Empty, ui < 0.9 ? 1.3 : 1.0).GetAwaiter().GetResult();
        report.AppendLine($"full read: {full.Count} lines in {sw.ElapsedMilliseconds} ms");
        foreach (var l in full) report.AppendLine("  " + l);
        var facts = ScreenReader.ReadScreen(full);
        sw.Restart();
        facts = facts with { Headers = Engine.RefineHeaders(ocr, shot, System.Drawing.Point.Empty, facts.Headers, new()).GetAwaiter().GetResult() };
        report.AppendLine($"headers re-read in {sw.ElapsedMilliseconds} ms");
        {
            var whole = new Rectangle(0, 0, shot.Width, shot.Height);
            var strip = ScreenReader.CashStrip(whole);
            using var sc = shot.Clone(strip, shot.PixelFormat);
            var sl = ocr.ReadAsync(sc, strip.Location, 2.0).GetAwaiter().GetResult();
            report.AppendLine($"cash strip: [{string.Join(" | ", sl.Select(x => x.Text))}]  cash={ScreenReader.FindCash(sl, whole)}");
        }
        engine.GrabScreen = r => shot.Clone(r, shot.PixelFormat);
        report.AppendLine($"stash: {engine.ReadStash(ocr, shot, new Rectangle(0, 0, shot.Width, shot.Height), full, ui).GetAwaiter().GetResult()}");
        {
            var deskLine = ScreenReader.DeskAmountLine(full);
            if (deskLine != null)
            {
                var dl = deskLine.Box;
                report.AppendLine($"desk: raw '{deskLine.Text}' re-read={ocr.ReadAmountAsync(shot, dl).GetAwaiter().GetResult()}");
            }
            if (FarmLogic.IsGrowScreen(full, facts.Headers))
            {
                if (FarmLogic.BoostCaption(full) is { } cap)
                    report.AppendLine("boosts: " + string.Join(" | ", FarmLogic.ReadBoosts(cap, shot, System.Drawing.Point.Empty, ui).Select(b => $"{(b.Installed ? "installed" : "empty")} {b.Rarity}")));
                else
                {
                    var plants = FarmLogic.ReadPlants(FarmLogic.TakeButtons(full, facts.Headers), shot, System.Drawing.Point.Empty, ui, FarmLogic.GrowBounds(facts.Headers, shot.Width, shot.Height));
                    report.AppendLine($"grow: {plants.Count} plants: " + string.Join(" ", plants.Select(p => $"{p.Rarity}:{p.Progress:0.000}")));
                    var takes = FarmLogic.TakeButtons(full, facts.Headers);
                    var gb = FarmLogic.GrowBounds(facts.Headers, shot.Width, shot.Height);
                    var one = FarmLogic.ReadPlants(takes.Take(1).ToList(), shot, System.Drawing.Point.Empty, ui, gb);
                    var two = FarmLogic.ReadPlants(takes.Skip(4).ToList(), shot, System.Drawing.Point.Empty, ui, gb);
                    var last = FarmLogic.ReadPlants(takes.Skip(5).ToList(), shot, System.Drawing.Point.Empty, ui, gb);
                    report.AppendLine($"grow from 1 TAKE: {one.Count} plants; from the last 2: {two.Count}; from the last 1: {last.Count}; bounds {gb}");
                }
            }
            var mid = new Rectangle(shot.Width * 15 / 100, shot.Height * 15 / 100, shot.Width * 70 / 100, shot.Height * 70 / 100);
            using var midBmp = shot.Clone(mid, shot.PixelFormat);
            report.AppendLine($"purple: {FarmLogic.PurpleShare(midBmp):0.000}");
        }
        {
            // The game's height can be given (table=1364) for a picture that is only a part of the screen.
            double tui = args.FirstOrDefault(a => a.StartsWith("table=")) is { } th ? int.Parse(th[6..]) / 1080.0 : ui;
            var tv = CollectionTable.Read(ocr, shot, System.Drawing.Point.Empty, full, tui).GetAwaiter().GetResult();
            report.AppendLine(tv == null ? "collection table: no" : $"collection table: {tv.Tier}, grid {tv.Grid}, ticks [{string.Join(" ", tv.Ticks.Select(t => string.Join("+", t)))}], counts [{string.Join(" ", tv.Counts.Select(c => $"{c.Cell}:{c.Have}/{c.Need}"))}], pack ready {tv.PackReady}");
        }
        report.AppendLine($"facts: deal={facts.DealTotal} bonus={facts.FenceBonus} bag={facts.BagValue} fence={facts.FencePanel} headers=[{string.Join(", ", facts.Headers.Select(h => h.Header))}]");

        System.Drawing.Point cursor = args.Length >= 4 ? new(int.Parse(args[2]), int.Parse(args[3])) : new(shot.Width / 2, shot.Height / 2);
        var region = Rectangle.Intersect(new Rectangle(0, 0, shot.Width, shot.Height), Rectangle.FromLTRB(
            cursor.X - (int)(560 * ui), cursor.Y - (int)(460 * ui), cursor.X + (int)(640 * ui), cursor.Y + (int)(460 * ui)));
        using var crop = shot.Clone(region, shot.PixelFormat);
        sw.Restart();
        var lines = ocr.ReadAsync(crop, region.Location, ui < 1.15 ? 1.5 : 1.15).GetAwaiter().GetResult();
        report.AppendLine($"tooltip read: {lines.Count} lines in {sw.ElapsedMilliseconds} ms (region {region})");
        foreach (var tl in lines) report.AppendLine($"    tip-line [{tl.Box.X},{tl.Box.Y} {tl.Box.Width}x{tl.Box.Height} h{tl.WordHeight:0}] {tl.Text}");
        {
            var pl = lines.FirstOrDefault(l => l.Upper.Contains("PRICE"));
            if (pl != null) report.AppendLine($"    panel: {(ScreenReader.MeasurePanel(crop, region.Location, pl.Box, ui) is { } mp ? mp.Panel + " headerBottom=" + mp.HeaderBottom + " header=" + mp.Header : "none")}");
        }
        sw.Restart();
        var tip = Engine.ReadTip(ocr, crop, region.Location, cursor, ui).GetAwaiter().GetResult();
        report.AppendLine($"tooltip fully read in {sw.ElapsedMilliseconds} ms");
        report.AppendLine(tip == null ? "tooltip: NOT FOUND" : $"tooltip: '{tip.Title}' rarity={tip.Rarity} price={tip.Price} box={tip.Box}\n  desc: {tip.Description}\n  opens: {tip.OpensLine}");
        (int W, int H)? size = null;

        if (tip != null)
        {
            // Pretend we have a set with this item so the collection block renders too.
            if (store.Sets.Count == 0) store.Sets.Add(new CollectionSet { Name = "Demo set", Payout = 50000, Active = true, Items = { new SetItem { Name = tip.Title } } });
            engine.SetFactsForTest(facts);
            var info = engine.Learn(tip, size, cursor, ui);
            report.AppendLine($"found in: {string.Join(", ", info.Item.FoundIn.Keys)}");
            if (info.Lock is { } lk && !lk.HasNotes) { lk.Drills = 1; lk.UsbStation = true; lk.Medical = true; lk.Cameras = 1; lk.Notes = "Demo notes: safe behind the reception desk."; }
            report.AppendLine($"lock: {info.Lock?.Id} {info.Lock?.Title}");
            RenderComposite(shot, tip, info, store, Path.Combine(outDir, Path.GetFileNameWithoutExtension(img) + "_card.png"));
        }
        // Demo farm: table 1 as in the grow table screenshot (5 green, 1 purple, 38%, pump + fan), measured;
        // table 2 not modified yet, so the setup steps show.
        store.Farm.Tables.Clear();
        store.Farm.Tables.Add(new FarmTable { Name = "Table 1", Slots = new() { Rarity.Uncommon, Rarity.Uncommon, Rarity.Uncommon, Rarity.Uncommon, Rarity.Epic, Rarity.Uncommon },
            Progress = Enumerable.Repeat(0.38, 6).ToList(), SeenAt = DateTime.Now.AddMinutes(-10), RatePerHour = 0.5, Pump = true, Fan = true, ModsRead = true });
        store.Farm.Tables.Add(new FarmTable { Name = "Table 2", Slots = new() { Rarity.Legendary, Rarity.Legendary, Rarity.Epic, Rarity.Unknown, Rarity.Unknown, Rarity.Unknown },
            Progress = new() { 0.7, 0.7, 0.7 }, SeenAt = DateTime.Now.AddMinutes(-3) });
        store.Farm.Version = 2; FarmTimer.Migrate(store.Farm);   // the demo tables above are v2-shaped: turn them into timers
        store.Session.Events.Add(new MoneyEvent { Kind = MoneyKind.Income, Amount = 273638, Source = "Fence sale", Time = DateTime.Now.AddMinutes(-30) });
        store.Session.Events.Add(new MoneyEvent { Kind = MoneyKind.Expense, Amount = 25000, Source = "BUY Mini Drill", Time = DateTime.Now.AddMinutes(-20) });
        store.Session.Start = DateTime.Now.AddMinutes(-72);
        store.Session.LastBagValue = facts.BagValue ?? 0;
        store.Settings.WipeDay = DayOfWeek.Thursday;
        if (Environment.GetEnvironmentVariable("ROBRUN_NUDGE") is { Length: > 0 } nudge)
        {
            var nv = nudge.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            (Ui.Cards.PillLabelNudge, Ui.Cards.PillValueNudge, Ui.Cards.PillPadTop, Ui.Cards.PillPadBottom) = (nv[0], nv[1], nv[2], nv[3]);
        }
        RenderPanels(store, Path.Combine(outDir, "panels.png"));

        File.WriteAllText(Path.Combine(outDir, Path.GetFileNameWithoutExtension(img) + "_report.txt"), report.ToString());
        Console.WriteLine(report.ToString());
        return 0;
    }

    private static void RenderComposite(Bitmap shot, Tooltip tip, HoverInfo info, Store store, string path)
    {
        var card = Cards.HoverCard(info, store);
        double ui = shot.Height / 1080.0;
        card.LayoutTransform = new ScaleTransform(ui, ui);
        card.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        card.Arrange(new Rect(card.DesiredSize));
        card.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(card.DesiredSize.Width), (int)Math.Ceiling(card.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(card);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        string cardPng = path + ".tmp.png";
        using (var fs = File.Create(cardPng)) enc.Save(fs);

        using var comp = new Bitmap(shot);
        using (var g = Graphics.FromImage(comp))
        using (var cardBmp = new Bitmap(cardPng))
        {
            int x = tip.Box.Right + (int)(8 * ui);
            if (x + cardBmp.Width > comp.Width) x = tip.Box.Left - (int)(8 * ui) - cardBmp.Width;
            int y = Math.Clamp(tip.Box.Top, 0, Math.Max(0, comp.Height - cardBmp.Height));
            using var pen = new System.Drawing.Pen(System.Drawing.Color.Magenta, 2);
            g.DrawRectangle(pen, tip.Box);
            g.DrawImage(cardBmp, x, y);
        }
        comp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        File.Delete(cardPng);
    }

    private static void RenderPanels(Store store, string path)
    {
        var sp = new System.Windows.Controls.StackPanel { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3a, 0x34, 0x2c)) };
        // Collection card demo: one item of a Unique set hovered, another of the set already found.
        var perfume = new ItemInfo { Name = "Duchee Perfume", Rarity = Rarity.Epic, Price = 21000, Seen = 1 };
        store.Items["Nightfall Collectible Knife"] = new ItemInfo { Name = "Nightfall Collectible Knife", Seen = 2 };
        store.Items[perfume.Name] = perfume;
        var demoTip = new Tooltip("Duchee Perfume", "A bottle of expensive perfume.", 21000, Rarity.Epic, System.Drawing.Rectangle.Empty, null, System.Drawing.Rectangle.Empty);
        var collCard = Cards.HoverCard(new HoverInfo(demoTip, perfume, null, store.SetsContaining(perfume.Name).ToList(), 0, 0), store);
        var chip = Cards.HarvestChip(store) ?? (FrameworkElement)new System.Windows.Controls.TextBlock { Text = "no harvest chip" };
        foreach (var e in new FrameworkElement[] { Cards.SessionPill(store, false), chip, Cards.SessionPill(store, true), Cards.FarmPanel(store), collCard })
        {
            e.Margin = new Thickness(16); e.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            sp.Children.Add(e);
        }
        sp.Measure(new System.Windows.Size(900, double.PositiveInfinity));
        sp.Arrange(new Rect(new System.Windows.Size(900, sp.DesiredSize.Height)));
        sp.UpdateLayout();
        var rtb = new RenderTargetBitmap(900, (int)Math.Ceiling(sp.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(sp);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    private static int SelfTest()
    {
        int fails = 0; var sb = new System.Text.StringBuilder();
        void Check(string name, bool ok, string got = "") { sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok ? "" : "   got: " + got)}"); if (!ok) fails++; }
        string dir = Path.Combine(Path.GetTempPath(), "rro-selftest-" + Guid.NewGuid().ToString("N")[..6]);
        var s = new Store(dir);
        Check("seed locks loaded", s.Locks.Count == 33, s.Locks.Count.ToString());
        var cases = new (string Text, string Id)[]
        {
            ("Opens the safe in the Café on the pier in Sunny Beach.", "safe_cafe_pier"),
            ("Opens the safe in the Seasons Hotel in Sunny Beach.", "safe_seasons_hotel"),
            ("Opens the safe in the café in Downtown.", "safe_cafe_dt"),
            ("Opens the safe in the Convenience Store in Northern Downtown.", "safe_conv_north_dt"),
            ("Opens the locked room in the Gun Shop in Sunny Beach.", "room_gunshop_sb"),
            ("Opens the VIP room in the Strip Club.", "room_strip_vip"),
            ("Opens the safe in Noble's Mansion in Loraine Hills.", "safe_nobles_mansion"),
            ("Opens the gold vault in the Bank.", "vault_bank_gold"),
            ("Opens the safe in the Pharmacy in Sunny Beach.", "safe_pharmacy_sb"),
            ("Opens the locked room in the Pharmacy in Sunny Beach.", "room_pharmacy_sb"),
        };
        foreach (var (t, id) in cases) { var l = s.FindOrAddLock(t).Lock; Check($"lock: {t}", l.Id == id, l.Id); }
        // Wording quoted in community guides, plus the area-only keys and look-alikes.
        var titled = new (string Text, string Title, Rarity R, string[] Ids)[]
        {
            ("Opens the vault in the Gallery.", "Keycard", Rarity.Legendary, new[] { "vault_art_gallery" }),
            ("Opens the locked room in the Police Station.", "Keycard", Rarity.Legendary, new[] { "room_police" }),
            ("Opens the armory in the Police Station.", "ID Card", Rarity.Unknown, new[] { "armory_police" }),
            ("Opens the secret warehouse in the Grand Hotel.", "Keycard", Rarity.Legendary, new[] { "warehouse_grand_hotel" }),
            ("Opens the locked room in one of the Cottages in Loraine Hills.", "Keycard", Rarity.Legendary, new[] { "room_cottage_3" }),
            ("Opens the locked room in one of the Cottages in Loraine Hills.", "Room Key", Rarity.Epic, new[] { "room_cottage_5" }),
            ("Opens the safe in one of the hotels in Sunny Beach.", "Safe Key", Rarity.Uncommon, new[] { "safe_seasons_hotel", "safe_reef_hotel" }),
            ("Opens the safe in the Convenience Store in Downtown.", "Safe Key", Rarity.Uncommon, new[] { "safe_conv_north_dt", "safe_conv_central_dt" }),
            ("Opens the safe in Aristocrat's Mansion in Loraine Hills.", "Safe Key", Rarity.Uncommon, new[] { "safe_nobles_mansion" }),
            ("Opens the hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Legendary, new[] { "room_gas_right" }),
            ("Opens the hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Epic, new[] { "room_gas_left" }),
            ("Opens the left hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Unknown, new[] { "room_gas_left" }),
        };
        int before = s.Locks.Count;
        foreach (var (t, title, r, ids) in titled)
        {
            var mm = s.FindOrAddLock(t, title, r);
            var got = mm.Ambiguous ? mm.Candidates.Select(c => c.Id).OrderBy(x => x).ToArray() : new[] { mm.Lock.Id };
            Check($"lock [{title}/{r}]: {t}", got.SequenceEqual(ids.OrderBy(x => x)), string.Join("+", got));
        }
        Check("no duplicate locks created", s.Locks.Count == before, (s.Locks.Count - before).ToString());
        var saved = new List<LockInfo> { new() { Id = "safe_cafe_pier", Building = "old", Drills = 2, Notes = "mine" } };
        var merged = Store.MergeSeed(saved, s.Locks.Select(x => new LockInfo { Id = x.Id, Building = x.Building, KeyType = x.KeyType }).ToList());
        var cafe = merged.First(x => x.Id == "safe_cafe_pier");
        Check("seed merge keeps notes", merged.Count == s.Locks.Count && cafe.Drills == 2 && cafe.Notes == "mine" && cafe.Building == "Ocean Breeze Café" && cafe.KeyType == "safe key");
        {
            var ct = new CashTracker(); var cs = new Session(); var t0 = DateTime.Now;
            CashTracker.Result? Obs(long v, int sec, bool atm = false) { ct.Observe(cs, v, t0.AddSeconds(sec), atm, false, "BLACK MARKET"); return ct.Observe(cs, v, t0.AddSeconds(sec + 1), atm, false, "BLACK MARKET"); }
            var r1 = Obs(100_000, 0);
            Check("cash: first reading is the baseline", r1 is { Kind: null } && cs.LastCash == 100_000);
            var once = ct.Observe(cs, 95_000, t0.AddSeconds(10), false, false, "BLACK MARKET");
            Check("cash: one odd read is ignored", once == null && cs.LastCash == 100_000);
            var r2 = ct.Observe(cs, 95_000, t0.AddSeconds(11), false, false, "BLACK MARKET");
            Check("cash: drop logged as spending", r2 is { Kind: MoneyKind.Expense, Amount: 5_000, Note: "Black Market" }, r2?.ToString() ?? "null");
            CashTracker.NoteLogged(cs, MoneyKind.Income, 20_000);
            Check("cash: fence sale not counted twice", Obs(115_000, 20) == null);
            var r3 = Obs(130_000, 30);
            Check("cash: rise logged as income", r3 is { Kind: MoneyKind.Income, Amount: 15_000 }, r3?.ToString() ?? "null");
            var r4 = Obs(30_000, 40, atm: true);
            Check("cash: ATM transfer ignored", r4 is { Kind: null } && cs.LastCash == 30_000);
            var r5 = Obs(50_000, 40 + 4 * 3600);
            Check("cash: long gap restarts", r5 is { Kind: null });
            int day = 40 + 4 * 3600;
            var z1 = Obs(0, day + 10); var z2 = Obs(0, day + 20);
            Check("cash: a civilian's $0 is not spending", z1 is null or { Kind: null } && z2 == null && cs.LastCash == 50_000, $"{z1} {z2} {cs.LastCash}");
            Check("cash: the same balance after $0 is not income", Obs(50_000, day + 30) == null);
            Obs(0, day + 40); var z3 = Obs(42_000, day + 50);
            Check("cash: real spending around $0 is still counted", z3 is { Kind: MoneyKind.Expense, Amount: 8_000 }, z3?.ToString() ?? "null");
            var fresh = new Session(); var ft = new CashTracker(); ft.Observe(fresh, 0, t0, false, false, null); ft.Observe(fresh, 0, t0, false, false, null);
            Check("cash: $0 is no starting point", fresh.LastCash == null);

            // A session from 0.2.3: 100k, spend 10k, civilian (-90k), back with 97k (+97k), laundered 5k, spend 7k, civilian (-90k).
            Session Old(params (MoneyKind K, long A, string S)[] ev) { var o = new Session { LastCash = 0, LastCashAt = t0 }; foreach (var (k, a, w) in ev) o.Events.Add(new MoneyEvent { Kind = k, Amount = a, Source = w }); return o; }
            var os = Old((MoneyKind.Expense, 10_000, "Black Market"), (MoneyKind.Expense, 90_000, "Selection"), (MoneyKind.Income, 97_000, "Cash in"),
                         (MoneyKind.Income, 5_000, "Laundered cash"), (MoneyKind.Expense, 7_000, "Black Market"), (MoneyKind.Expense, 90_000, "Selection"));
            int fixedN = CashTracker.RepairZeroDrops(os);
            Check("cash repair: false drops taken out", fixedN == 2 && os.Net == -10_000 + 7_000 + 5_000 - 7_000 && os.LastCash == 90_000 && os.Events.Count == 4, $"{fixedN} net {os.Net} last {os.LastCash} n {os.Events.Count}");
            Check("cash repair: running it again changes nothing", CashTracker.RepairZeroDrops(os) == 0 && os.Events.Count == 4);
            var ol = Old((MoneyKind.Expense, 50_000, "Selection"), (MoneyKind.Income, 30_000, "Cash in"), (MoneyKind.Expense, 30_000, "Selection"));
            Check("cash repair: less money back becomes spending", CashTracker.RepairZeroDrops(ol) == 2 && ol.Net == -20_000 && ol.Events is [{ Kind: MoneyKind.Expense, Amount: 20_000 }], $"net {ol.Net}");
            var ok = Old((MoneyKind.Income, 40_000, "Cash in"), (MoneyKind.Expense, 15_000, "Black Market")); ok.LastCash = 60_000;
            Check("cash repair: a healthy session is left alone", CashTracker.RepairZeroDrops(ok) == 0 && ok.Net == 25_000 && ok.LastCash == 60_000);
            var g = new Rectangle(0, 0, 2000, 1125);
            OcrLine Ln(string t, int x) => new(t, new Rectangle(x, 50, 80, 14), 14);
            Check("cash format: grouped balance read", ScreenReader.FindCash(new() { Ln("$297.150", 1880) }, g) == 297_150);
            Check("cash format: broken grouping refused", ScreenReader.FindCash(new() { Ln("$297.15", 1880) }, g) == null && ScreenReader.FindCash(new() { Ln("$2971.50", 1880) }, g) == null);
            Check("cash format: away from the edge refused", ScreenReader.FindCash(new() { Ln("$4.000", 1500) }, g) == null);
            Mask.Rects = new[] { new Rectangle(1900, 40, 100, 30) };
            Check("cash: overlay next to it refuses the read", ScreenReader.FindCash(new() { Ln("$297", 1880) }, g) == null);
            Mask.Rects = Array.Empty<Rectangle>();
        }
        {
            var ct = new CashTracker(); var cs = new Session(); var t0 = DateTime.Now; int sec = 0;
            CashTracker.Result? Desk(long v, int wait = 1, bool taken = false) => ct.ObserveDesk(cs, v, t0.AddSeconds(sec += wait), taken, sure: true);
            CashTracker.Result? Wallet(long v, int wait = 1) => ct.Observe(cs, v, t0.AddSeconds(sec += wait), false, false, null, sure: true);
            long net = 0; long Net(CashTracker.Result? r) => net += r?.Kind == MoneyKind.Income ? r.Amount : r?.Kind == MoneyKind.Expense ? -r.Amount : 0;
            Check("table: a figure read once does not count", ct.ObserveDesk(cs, 11_462, t0) == null && cs.LastDesk == null);
            Check("table: the first figure is where it starts", Desk(11_462) is { Kind: null } && cs.LastDesk == 11_462);
            Check("table: no balance seen yet, money put there is income", Desk(31_462) is { Kind: MoneyKind.Income, Amount: 20_000 });
            Check("table: the shop balance after it is the start", Wallet(300_000) is { Kind: null });
            Check("table: money the balance already had is no income", Desk(131_462) is { Kind: null } a && a.Note.Contains("already in your net") && Wallet(300_000) == null);
            Check("table: more than the balance is income at once", Desk(350_000) is { Kind: MoneyKind.Income, Amount: 50_000 } && Wallet(350_000) == null, $"{cs.LastCash}");
            Check("table: and the rest of it in the next shop", Wallet(380_000) is { Kind: MoneyKind.Income, Amount: 30_000 });
            Check("table: laundering while you watch is not spending", Desk(349_100) == null && Desk(348_200) == null && Wallet(378_200) == null, $"{cs.LastCash}");
            Check("table: laundering while you are away neither", Desk(300_000, wait: 3600) == null && Wallet(330_000) == null, $"{cs.LastCash}");
            Check("table: taking cash out changes nothing", Desk(100_000, taken: true) is { Kind: null } && Wallet(330_000) == null, $"{cs.LastCash}");
            Check("table: a shop in town that shows carried cash alone", Wallet(230_000, 60) == null && Wallet(200_000) is { Kind: MoneyKind.Expense, Amount: 30_000 } && Wallet(300_000, 60) == null, $"{cs.LastCash}");
            Check("table: paid with table money, less on it is no surprise", Wallet(250_000) is { Kind: MoneyKind.Expense, Amount: 50_000 } && Desk(50_000, wait: 60) == null && Wallet(250_000) == null, $"{cs.LastCash}");
            CashTracker.NoteLogged(cs, MoneyKind.Income, 30_000);
            Check("table: a fence sale put on it counts once", Desk(280_000, 60) is { Kind: null } && Wallet(280_000) == null, $"{cs.LastCash}");
            var fs = new Session { LastDesk = 1_000 }; CashTracker.NoteLogged(fs, MoneyKind.Income, 30_000);
            Check("table: a fence sale put there before any balance was seen", ct.ObserveDesk(fs, 31_000, t0, sure: true) is { Kind: null } && ct.ObserveDesk(fs, 36_000, t0.AddSeconds(1), sure: true) is { Kind: MoneyKind.Income, Amount: 5_000 });

            // The night of 31 December as it was on screen. The sale at the end was missed; the table has to show it.
            ct = new CashTracker(); cs = new Session();
            Wallet(139_011); Desk(97_874); net = 0;
            Net(Desk(318_011, 1800)); Net(Wallet(578_173)); Net(Wallet(438_173)); Net(Desk(413_173, 100));
            Check("replay: 31 December, nothing counted twice", net == 299_162, $"{net}");
            var late = Desk(589_173, 3200); Net(late);
            Check("replay: the 176k put on the table shows at once", late is { Kind: MoneyKind.Income, Amount: 151_000 } && net == 589_173 - 139_011, $"{late} net {net}");
            {
                // At risk until it is on the table. Entries go in the list the way the engine puts them there.
                var tr = new CashTracker(); var rs = new Session { LastBagValue = 8_000 }; int at = 0;
                CashTracker.Result? Do(CashTracker.Result? r) { if (r?.Kind is { } k) rs.Events.Add(new MoneyEvent { Kind = k, Amount = r.Amount, Source = r.Note }); return r; }
                CashTracker.Result? D(long v, bool take = false) => Do(tr.ObserveDesk(rs, v, t0.AddSeconds(at += 60), take, sure: true));
                CashTracker.Result? W(long v) => Do(tr.Observe(rs, v, t0.AddSeconds(at += 60), false, false, "SHOP", sure: true));
                void Sell(long v) { CashTracker.NoteSale(rs, v); CashTracker.NoteLogged(rs, MoneyKind.Income, v); rs.Events.Add(new MoneyEvent { Kind = MoneyKind.Income, Amount = v, Source = "Fence sale" }); }
                string Now() => $"net {rs.Net} risk {rs.AtRisk} carried {rs.Unsecured} cash {rs.LastCash} table {rs.LastDesk}";
                W(400_000); D(400_000); Sell(176_000);
                Check("risk: a fence sale is at risk, not profit", rs.Net == 0 && rs.AtRisk == 184_000 && rs.Earned == 0, Now());
                rs.LastBagValue = 184_000; rs.CashToPickUp = 0;
                Check("risk: picked up, the bag's value has it, once", rs.AtRisk == 184_000, Now());
                var put = D(576_000); rs.LastBagValue = 8_000;
                Check("risk: on the table it is profit", put!.Note.StartsWith("Secured $176,000") && rs.Net == 176_000 && rs.AtRisk == 8_000, Now() + " " + put);
                Check("risk: the shop agrees", W(576_000) == null && rs.Net == 176_000, Now());
                W(526_000); Check("risk: buying with table money lowers the net", rs.Net == 126_000 && rs.LastDesk == 526_000, Now());
                Sell(100_000); D(566_000);
                Check("risk: half of it on the table, half still at risk", rs.Net == 166_000 && rs.Unsecured == 60_000, Now());
                W(596_000); Check("risk: buying with carried cash takes it from what is at risk", rs.Net == 166_000 && rs.Unsecured == 30_000 && rs.Spent == 80_000, Now());
                W(566_000); Check("risk: lost on the way home, the net never had it", rs.Net == 166_000 && rs.Unsecured == 0, Now());
                W(666_000); Check("risk: cash the shop shows but the table does not have", rs.Net == 166_000 && rs.Unsecured == 100_000, Now());
                D(666_000); Check("risk: until it is there", rs.Net == 266_000 && rs.Unsecured == 0, Now());
                D(466_000, take: true); Check("risk: taking money out does not undo the profit", rs.Net == 266_000, Now());

                // Lenny's stash, for players without a table. Whether shops count it is not known, so both ways must come out right.
                CashTracker.Result? Lenny(long v, long bag, int wait = 60) { rs.LastBagValue = bag; rs.CashToPickUp = 0; return Do(tr.ObserveStash(rs, v, t0.AddSeconds(at += wait), sure: true)); }
                foreach (bool counted in new[] { false, true })
                {
                    string how = counted ? "shops count it" : "shops leave it out"; long In(long carried, long stash) => counted ? carried + stash : carried;
                    rs = new Session(); tr = new CashTracker();
                    W(In(30_000, 80_000)); Sell(50_000);
                    Check($"stash, {how}: a sale is at risk", rs.Net == 0 && rs.AtRisk >= 50_000, Now());
                    Lenny(80_000, 80_500);
                    Check($"stash, {how}: what was in it is no income", rs.Net == 0 && rs.StashApart == !counted, Now() + $" apart {rs.StashApart}");
                    var st = Lenny(140_000, 20_500, 1);
                    Check($"stash, {how}: put there, it counts", rs.Net == 50_000 && rs.Unsecured == 0 && st!.Note == "Secured $50,000 in Lenny's stash", Now() + " " + st);
                    Check($"stash, {how}: the shop agrees", W(In(20_000, 140_000)) == null && rs.Net == 50_000, Now());
                    W(In(5_000, 140_000)); Check($"stash, {how}: buying lowers the net", rs.Net == 35_000, Now());
                    Lenny(100_000, 45_500); Lenny(140_000, 5_500, 1);
                    Check($"stash, {how}: out and in again changes nothing", rs.Net == 35_000 && W(In(5_000, 140_000)) == null, Now());
                    Lenny(140_000, 40_500); Lenny(150_000, 30_500, 1);
                    Check($"stash, {how}: more than you had is income", rs.Net == 40_000 && W(In(0, 150_000) + 3_000) is { Amount: 3_000 }, Now());
                    Check($"stash, {how}: a table later on works beside it", Math.Abs(rs.Net - 40_000) == 0 && D(3_000) != null && rs.Net == 43_000 && rs.LastCash == 153_000, Now());
                }
                rs = new Session(); tr = new CashTracker(); Lenny(10_000, 0); Sell(40_000); var lone = Lenny(50_000, 0);
                Check("stash: no shop seen yet", rs.Net == 40_000 && rs.Unsecured == 0 && lone!.Note.StartsWith("Secured $40,000"), Now() + lone);
                var json = System.Text.Json.JsonSerializer.Serialize(new Session { Unsecured = 5, CashToPickUp = 6, LoggedSince = 7 });
                Check("risk: survives a restart", System.Text.Json.JsonSerializer.Deserialize<Session>(json) is { Unsecured: 5, CashToPickUp: 6, LoggedSince: 7 });
            }
            var up = new Session { LastCash = 262_173, LastCashAt = t0, LastDesk = 589_173, DeskMoves = true };
            Check("table: a balance kept by 0.3.2 starts over", CashTracker.Upgrade(up) && up.LastCash == null && !CashTracker.Upgrade(up));
        }
        {
            var plan = new ReadPlan(); var t = new DateTime(2026, 12, 31, 12, 0, 0);
            List<int> Reads(int ms, Action<int>? at = null) { var l = new List<int>(); for (int i = 0; i < ms; i += 10) { at?.Invoke(i); if (plan.Due(t.AddMilliseconds(i))) { plan.Started(t.AddMilliseconds(i)); l.Add(i); } } t = t.AddMilliseconds(ms); return l; }
            var quiet = Reads(5000);
            Check("plan: nothing happens, a read now and then", quiet.Count == 4, string.Join(" ", quiet));
            plan.Started(t); t = t.AddMilliseconds(300); plan.Poke(t, true); var r = Reads(1400);
            Check("plan: a click is read within 50 ms, then followed", r.Count == 5 && r[0] <= 50 && r[1] <= 250, string.Join(" ", r));
            var m = Reads(3000, i => { if (i % 60 == 0) plan.Poke(t.AddMilliseconds(i), true); });
            Check("plan: wild clicking stays bounded", m.Count <= 3000 / ReadPlan.Gap + 1 && m.Count > 8, $"{m.Count}");
            Reads(3000); plan.Again(t); r = Reads(400);
            Check("plan: a new figure is checked right away", r.Count >= 1 && r[0] <= ReadPlan.Gap, string.Join(" ", r));
            m = Reads(3000, i => plan.Again(t.AddMilliseconds(i)));
            Check("plan: something that flickers does not keep it busy", m.Count <= 10, $"{m.Count}");
        }
        Check("display amount: $ read as S, I as 1", ScreenReader.ParseDisplayAmount("SII.462") == 11_462 && ScreenReader.ParseDisplayAmount("$11.462") == 11_462);
        Check("display amount: a leading 5 is not trusted", ScreenReader.ParseDisplayAmount("51.462") == null && ScreenReader.ParseDisplayAmount("$1.46") == null);
        {
            var fs = new FarmState(); var t0 = DateTime.Now;
            GrowPlant G(Rarity r, double p) => new(r, p, Rectangle.Empty);
            var a = new List<GrowPlant> { G(Rarity.Uncommon, 0.38), G(Rarity.Uncommon, 0.38), G(Rarity.Epic, 0.35) };
            var b = new List<GrowPlant> { G(Rarity.Legendary, 0.10), G(Rarity.Uncommon, 0.10) };
            var ta = FarmLogic.Observe(fs, a, t0, out var w1); var tb = FarmLogic.Observe(fs, b, t0.AddMinutes(1), out var w2);
            Check("farm: two different tables", w1 == "new" && w2 == "new" && fs.Tables.Count == 2);
            var a2 = a.Select(p => p with { Progress = p.Progress + 0.10 }).ToList();
            var ta2 = FarmLogic.Observe(fs, a2, t0.AddMinutes(30), out var w3);
            Check("farm: same table timed from its bars", ta2 == ta && w3 == "timed" && Math.Abs(ta.RatePerHour - 0.2) < 0.001, $"{w3} {ta.RatePerHour}");
            var ready = FarmLogic.ReadyAt(fs, ta)!.Value;
            Check("farm: ready time from the measured rate", Math.Abs((ready - t0.AddMinutes(30)).TotalHours - (1 - 0.48) / 0.2) < 0.01);
            var a3 = a.Select(p => p with { Progress = 0.02 }).ToList();
            FarmLogic.Observe(fs, a3, t0.AddHours(4), out var w4);
            Check("farm: a harvest starts a new cycle", w4 == "harvested" && fs.Tables.Count == 2 && fs.LastHarvest != null);
            Check("farm: other table estimated from the measured one", FarmLogic.Rate(fs, tb) > 0);
            var (ph, pc) = FarmLogic.Income(fs, 1.0);
            Check("farm: income", pc == 3 * (4000 * 2 + 6000) + 3 * (8000 + 4000) && ph > 0, $"{pc} {ph:0}");
        }
        {
            var seeded = Store.ParseSets(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "seed", "collections.txt")), Array.Empty<CollectionSet>());
            Check("collections: 34 seeded sets", seeded.Count == 34 && seeded.Count(x => x.Tier == "Unique") == 10 && seeded.Count(x => x.Tier == "Special") == 10 && seeded.Count(x => x.Tier == "Uncommon") == 7 && seeded.Count(x => x.Tier == "Basic") == 7 && seeded.All(x => x.Payout > 0), seeded.Count.ToString());
            var mergedSets = Store.MergeSets(new() { new CollectionSet { Name = seeded[0].Name, Active = true }, new CollectionSet { Name = "Mine" } }, seeded);
            var renamed = Store.MergeSets(new() { new CollectionSet { Name = "Rare · Old Pocket Bottle + Premium Multitool", Active = true, Items = { new SetItem { Name = "Old Pocket Bottle", Qty = 4, Have = 2 } } }, new CollectionSet { Name = "Basic · Gyroscope + Modern Compass", Active = true } }, seeded);
            Check("collections: sets saved under the old tier names are kept", renamed.Count == 34 && renamed.Count(x => x.Active) == 2 && renamed.Single(x => x.Name.Contains("Old Pocket")) is { Tier: "Special" } rn && rn.Items[0].Have == 2 && renamed.Single(x => x.Name.Contains("Gyroscope")).Tier == "Uncommon", renamed.Count.ToString());
            Check("collections: merge keeps your ticks and sets", mergedSets.Count == 35 && mergedSets.First(x => x.Name == seeded[0].Name).Active && mergedSets.First(x => x.Name == seeded[0].Name).Items.Count == 3);
        }
        Check("key type from OCR'd title", Store.KeyTypeOf("Keycard") == "keycard" && Store.KeyTypeOf("ID Card") == "id card" && Store.KeyTypeOf("Room Key") == "room key" && Store.KeyTypeOf("Safe Key") == "safe key");

        var sets = Store.ParseSets("[Basic 1] 50000 *\nBlack Pirate Bottle\nSeverka Bottle\nAlcohol x10\n\n[Unique 9] 500.000\nDental Loupes\nSynthetic Gun Grease", new List<CollectionSet>());
        Check("sets parsed", sets.Count == 2 && sets[0].Active && sets[0].Payout == 50000 && sets[0].Items[2].Qty == 10 && sets[1].Payout == 500000, Store.FormatSets(sets));
        s.Sets.AddRange(sets);
        Check("item in set (fuzzy)", s.SetsContaining("Severka Bottie").Any());
        Check("round trip", Store.ParseSets(Store.FormatSets(sets), sets).Count == 2);

        OcrLine L(string t, int x, int y, int h = 15) => new(t, new Rectangle(x, y, t.Length * 8, h), h);
        var fence = new List<OcrLine> { L("FENCE", 610, 160, 26), L("Bonus +10%", 900, 160), L("Goods value", 625, 768), L("$248.762", 985, 768), L("Sales bonus +10%", 625, 792), L("$24.876", 990, 792), L("DEAL TOTAL", 625, 828, 22), L("$273.638", 975, 828, 22), L("COMPLETE DEAL", 768, 895, 18), L("BAG", 1115, 160, 26), L("$132.140", 1485, 160) };
        var f = ScreenReader.ReadScreen(fence);
        Check("fence total", f.FencePanel && f.DealTotal == 273638, $"{f.FencePanel} {f.DealTotal}");
        {
            // The English deal screen: two plain rows, and a total the text reader gets wrong.
            List<OcrLine> Deal(string cost, string extra, string total) => new() { L("Bonus", 900, 160), L("+35%", 1005, 160), L("Item Cost", 625, 768), L(cost, 993, 768), L("Sale bonus +35%", 625, 792), L(extra, 1002, 792), L("OEM AMOUNT", 625, 828, 22), L(total, 988, 828, 22), L("COMPIEH DW", 785, 897, 18) };
            var d = ScreenReader.ReadScreen(Deal("$10.056", "$3.520", "513.576"));
            Check("deal: cost and bonus add up to the sale", d.FencePanel && d.DealTotal == 13_576 && d.FenceBonus == 35, $"{d.FencePanel} {d.DealTotal} {d.FenceBonus}");
            Check("deal: a misread row is not used", ScreenReader.ReadScreen(Deal("$10.056", "$8.520", "513.576")).DealTotal == null);
            var box = new Rectangle(608, 745, 462, 105);
            List<OcrLine> Big(string cost, string extra, string label) => new() { L("ttem Coct", 625, 760), L(cost, 992, 760), L(label, 625, 784), L(extra, 1001, 784), L("513.576", 988, 815, 22) };
            Check("deal: the reading whose sum fits wins", ScreenReader.DealFromBox(new[] { Big("$10.054", "$3.520", "Sale bonus"), Big("$10.056", "$3.520", "Sale bonus +35%") }, box, null) == (13_576, 35) && ScreenReader.DealFromBox(new[] { Big("$10.054", "$3.520", "Sale +35%") }, box, null).Deal == null);
            Check("deal: nothing in it", ScreenReader.ReadScreen(Deal("$0", "$0", "$0")) is { FencePanel: true, DealTotal: null or 0 });
        }
        Check("fence bonus", f.FenceBonus == 10, f.FenceBonus?.ToString() ?? "null");
        Check("deal button", f.DealButton != null);
        Check("bag value", f.BagValue == 132140, f.BagValue?.ToString() ?? "null");
        Check("money parse", ScreenReader.ParseMoney("1.417.838") == 1417838 && ScreenReader.FindMoney("PRICE ~ $3,300") == 3300);

        var ss = new Session { Start = DateTime.Now.AddHours(-1) };
        ss.Events.Add(new MoneyEvent { Kind = MoneyKind.Expense, Amount = 10000, Time = DateTime.Now.AddMinutes(-50) });
        ss.Events.Add(new MoneyEvent { Kind = MoneyKind.Income, Amount = 100000, Time = DateTime.Now.AddMinutes(-40) });
        ss.Events.Add(new MoneyEvent { Kind = MoneyKind.Income, Amount = 50000, Time = DateTime.Now.AddMinutes(-10) });
        var runs = ss.Runs();
        foreach (int tall in new[] { 1080, 1440 })
        {
            float u = tall / 1080f; using var pic = new Bitmap(tall * 16 / 9, tall);
            void Draw(string total)
            {
                using var g = System.Drawing.Graphics.FromImage(pic); g.Clear(System.Drawing.Color.FromArgb(58, 54, 50)); g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                using var big = new System.Drawing.Font("Arial Narrow", 30 * u, System.Drawing.FontStyle.Bold | System.Drawing.FontStyle.Italic, System.Drawing.GraphicsUnit.Pixel);
                using var small = new System.Drawing.Font("Arial", 19 * u, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
                g.DrawString("CASH STASH", big, System.Drawing.Brushes.White, 168 * u, 24 * u); g.DrawString("BAG", big, System.Drawing.Brushes.White, 840 * u, 24 * u);
                using var right = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Far };
                g.DrawString(total, small, System.Drawing.Brushes.LightGray, 780 * u, 30 * u, right); g.DrawString("$39.346", small, System.Drawing.Brushes.LightGray, 1422 * u, 30 * u, right);
            }
            var home = Path.Combine(Path.GetTempPath(), "rro-stash-" + Guid.NewGuid().ToString("N")[..6]);
            var st = new Store(home); var en = new Engine(st, new Ocr()) { GrabScreen = r => pic.Clone(r, pic.PixelFormat) };
            void Look() => en.ReadAllForTest(new Rectangle(0, 0, pic.Width, pic.Height)).GetAwaiter().GetResult();
            Draw("$92.258"); Look(); CashTracker.NoteSale(st.Session, 50_000); CashTracker.NoteLogged(st.Session, MoneyKind.Income, 50_000);
            st.Session.Events.Add(new MoneyEvent { Kind = MoneyKind.Income, Amount = 50_000, Source = "Fence sale" });
            long netBefore = st.Session.Net; Draw("$142.258"); Look();
            Check($"stash screen at {tall}p: counts after one look", netBefore == 0 && st.Session.LastStash == 142_258 && st.Session.Net == 50_000 && st.Session.LastBagValue == 39_346, $"{st.Session.LastStash} net {netBefore} > {st.Session.Net} bag {st.Session.LastBagValue}");
            try { Directory.Delete(home, true); } catch { }
        }
        {
            var q = new QuickKey(); var tq = DateTime.Now; int hits = 0;
            void Tick(bool n = false, bool free = true, bool enter = false, bool esc = false, double wait = 0.05) { tq = tq.AddSeconds(wait); if (q.Press(n, free, enter, esc, tq)) hits++; }
            void Tap(bool free = true) { Tick(n: true, free: free); Tick(n: true, free: true); Tick(); }
            Tap(); Check("key: one press counts once, also when held", hits == 1); Tap(); Check("key: and again", hits == 2);
            Tap(free: false); Check("key: not in a menu or with Ctrl, Shift or Alt", hits == 2);
            Tick(enter: true); Tick(); Tap(); Tap(); Check("key: an n in the chat is not for the overlay", hits == 2);
            Tick(enter: true); Tick(); Tap(); Check("key: sent, it works again", hits == 3);
            Tick(enter: true); Tick(); Tick(esc: true); Tick(); Tap(); Check("key: chat closed with Esc", hits == 4);
            Tick(enter: true); Tick(wait: 40); Tap(); Check("key: never dead for long", hits == 5);
            q.Skip(true, false); Tick(n: true); Tick(); Check("key: pressed in another window", hits == 5);
            Check("key: names", QuickKey.Name(0x4E) == "N" && QuickKey.Name(0x74) == "F5" && QuickKey.Name(0x62) == "Num 2" && QuickKey.Name(0) == "Off" && !QuickKey.Fits(0x1B) && new Settings().ListKey == 0x4E);
        }
        Check("runs", runs.Count == 2 && runs[0].Spent == 10000 && runs[0].Income == 100000 && ss.Net == 140000);

        var farm = new FarmState { BaseCycleMinutes = { [Rarity.Unknown] = 100 } };
        var table = new FarmTable { Fan = true, Pump = true, UvLamp = true };
        Check("farm speed", Math.Abs(table.SpeedBonus - 0.50) < 1e-9 && Math.Abs((Cards.CycleMinutes(farm, table) ?? 0) - 66.67) < 0.1);
        try { Directory.Delete(dir, true); } catch { }
        Tests.FarmTests.Run(s, Check);
        Check("patch notes: this version has some, newest first, short",
            PatchNotes.All[0].Version == AppInfo.Version
            && PatchNotes.All.Zip(PatchNotes.All.Skip(1)).All(p => Version.Parse(p.First.Version) > Version.Parse(p.Second.Version))
            && PatchNotes.All.All(n => n.Lines.Length is > 0 and <= 4 && n.Lines.All(l => l.Length <= 80 && !l.Contains('\u2014'))), PatchNotes.All[0].Version + " / " + AppInfo.Version);
        Tests.KeyTests.Run(s, Check);
        Tests.HoverTests.Run(s, Check);
        using (var ic = AppIcon()) Check("app icon loads for the tray", ic.Width >= 16, $"{ic.Width}x{ic.Height}");
        Tests.EditorTests.Run(s, Check);
        Tests.IconTests.Run(s, Check);
        Tests.SessionTests.Run(Check);
        Tests.HudTests.Run(Check);
        Tests.CollectionTests.Run(Check);
        Tests.TableTests.Run(Check);
        Tests.ReactTests.Run(Check);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), sb.ToString() + $"\n{fails} failed\n");
        return fails;
    }

    /// <summary>Shows a tiny magenta box set up exactly like the overlay, then checks whether a screen grab sees it.</summary>
    /// <summary>Runs the engine's real scans on the live screen for N seconds and prints memory.</summary>
    /// <summary>--grabtest: how long the small screen grabs of the hover loop take on this PC.</summary>
    private static int GrabTest()
    {
        var scr = System.Windows.Forms.Screen.PrimaryScreen!.Bounds; double ui = scr.Height / 1080.0;
        var c = new System.Drawing.Point(scr.Width / 2, scr.Height / 2);
        void Time(string n, Rectangle r)
        {
            var t = new List<double>();
            for (int i = 0; i < 60; i++) { var w = System.Diagnostics.Stopwatch.StartNew(); using (Ocr.Grab(r)) { } t.Add(w.Elapsed.TotalMilliseconds); System.Threading.Thread.Sleep(15); }
            t.Sort(); Console.WriteLine($"{n,-10} {r.Width}x{r.Height}: median {t[30]:0.0} ms, slowest {t[59]:0.0} ms");
        }
        Time("strip", TipFinder.Strip(scr, c, ui)); Time("column", TipFinder.Column(scr, c.X, c, ui)); Time("item box", new Rectangle(c.X, c.Y, (int)(352 * ui), (int)(178 * ui)));
        Time("old area", new Rectangle(c.X - (int)(560 * ui), 0, (int)(1200 * ui), (int)(920 * ui))); Time("full", scr);
        var dir = Path.Combine(Path.GetTempPath(), "robrun-grabtest");
        Directory.CreateDirectory(dir);
        var eng = new Engine(new Store(dir), new Ocr());
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        foreach (int wait in new[] { 15, 25, 40 })
        {
            proc.Refresh(); var cpu = proc.TotalProcessorTime; var w = System.Diagnostics.Stopwatch.StartNew(); int n = 0;
            for (; w.Elapsed.TotalSeconds < 5; n++) { if (TipFinder.Find(Ocr.Grab, scr, c, ui) != null) { } System.Threading.Thread.Sleep(wait); }
            proc.Refresh();
            Console.WriteLine($"watching every {wait} ms: {n / 5} looks a second, {(proc.TotalProcessorTime - cpu).TotalSeconds / 5 * 100:0.0}% of one core");
        }
        Directory.Delete(dir, true);
        return 0;
    }

    private static int MemLive(string[] args)
    {
        int secs = int.Parse(args[1]);
        var dir = Path.Combine(Path.GetTempPath(), "robrun-memlive");
        Directory.CreateDirectory(dir);
        var store = new Store(dir);
        var eng = new Engine(store, new Ocr());
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var sb = new System.Text.StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int n = 0; double next = 0;
        while (sw.Elapsed.TotalSeconds < secs)
        {
            eng.DebugCycle(screen, new System.Drawing.Point(screen.Width / 2, screen.Height / 2)).GetAwaiter().GetResult();
            eng.TrimMemory();
            n++;
            if (sw.Elapsed.TotalSeconds >= next)
            {
                next += 15; proc.Refresh();
                sb.AppendLine($"{sw.Elapsed.TotalSeconds,5:0}s  cycles {n,4}  private {proc.PrivateMemorySize64 / 1048576,5} MB  ws {proc.WorkingSet64 / 1048576,5} MB  managed {GC.GetTotalMemory(false) / 1048576,4} MB  gc2 {GC.CollectionCount(2)}  handles {proc.HandleCount}");
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "memlive.txt"), sb.ToString());
            }
        }
        return 0;
    }

    /// <summary>Runs the read path in a loop on a screenshot and prints memory, to catch leaks.</summary>
    private static int MemTest(string[] args)
    {
        var file = args[1]; int n = args.Length > 2 ? int.Parse(args[2]) : 300;
        var ocr = new Ocr();
        using var src = new Bitmap(file);
        double ui = src.Height / 1080.0;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var sb = new System.Text.StringBuilder();
        void Report(int i)
        {
            proc.Refresh();
            sb.AppendLine($"{i,4}  private {proc.PrivateMemorySize64 / 1048576,5} MB  ws {proc.WorkingSet64 / 1048576,5} MB  managed {GC.GetTotalMemory(false) / 1048576,4} MB  gc0/1/2 {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            Console.Out.Flush();
        }
        for (int i = 0; i <= n; i++)
        {
            if (i % 25 == 0) Report(i);
            using var shot = (Bitmap)src.Clone();
            var lines = ocr.ReadAsync(shot, System.Drawing.Point.Empty, 1.0).GetAwaiter().GetResult();
            var facts = ScreenReader.ReadScreen(lines);
            foreach (var h in facts.Headers.Take(3)) ocr.ReadHeadingAsync(shot, h.Box).GetAwaiter().GetResult();
            using var part = shot.Clone(new Rectangle(src.Width / 4, src.Height / 4, src.Width / 2, src.Height / 2), shot.PixelFormat);
            ocr.ReadAsync(part, System.Drawing.Point.Empty, 1.5).GetAwaiter().GetResult();
            FarmLogic.PurpleShare(part);
        }
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "memtest.txt"), sb.ToString());
        return 0;
    }

    private static int CaptureTest()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var area = WinForms.Screen.PrimaryScreen!.Bounds;
        var r = new Rectangle(area.Right - 60, area.Bottom - 60, 40, 40);
        var w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                             Content = new System.Windows.Controls.Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 0, 255)) } };
        string result = "";
        w.SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            Native.MakeClickThrough(h);
            bool ok = Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
            int err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            Native.SetWindowPos(h, Native.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            result = $"affinity call ok={ok} err={err}";
        };
        w.Show();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            var h2 = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            bool ok2 = Native.SetWindowDisplayAffinity(h2, Native.WDA_EXCLUDEFROMCAPTURE);
            int err2 = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            bool ok3 = Native.SetWindowDisplayAffinity(h2, 1); // WDA_MONITOR, the older flag
            int err3 = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            result += $"  after show: exclude ok={ok2} err={err2}, monitor ok={ok3} err={err3}";
            System.Threading.Thread.Sleep(150);
            using var b = Ocr.Grab(new Rectangle(r.X + 10, r.Y + 10, 20, 20));
            int magenta = 0;
            for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) { var c = b.GetPixel(x, y); if (c.R > 230 && c.G < 30 && c.B > 230) magenta++; }
            result += $"  magenta pixels seen by capture: {magenta}/400";
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "captest.txt"), result);
            w.Close(); app.Shutdown();
        };
        t.Start();
        app.Run();
        return 0;
    }
}
