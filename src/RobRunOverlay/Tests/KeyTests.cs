using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RobRunOverlay.Core;
using RobRunOverlay.Ui;

namespace RobRunOverlay.Tests;

internal static class KeyTests
{
    private delegate void Check(string name, bool ok, string got = "");

    /// <summary>Self-test checks for this area. check(name, ok, got).</summary>
    public static void Run(Store shared, Action<string, bool, string> checkAction)
    {
        Check check = (n, ok, got) => checkAction(n, ok, got);
        // A store of our own: matching writes learned key text into the locks, which must not leak into other tests.
        string dir = Path.Combine(Path.GetTempPath(), "rro-keytest-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var s = new Store(dir);
            Seed(s, check);
            Phrasings(s, check);
            Merge(s, check);
            Colours(check);
            CardsText(s, check);
            if (Environment.GetEnvironmentVariable("ROBRUN_RENDER_KEYS") == "1") Render(s);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void Seed(Store s, Check check)
    {
        LockInfo L(string id) => s.Locks.First(l => l.Id == id);
        var rooms = s.Locks.Where(l => l.Kind != "safe").ToList();
        check("keys: 14 safe locks and 19 rooms", s.Locks.Count(l => l.Kind == "safe") == 14 && rooms.Count == 19, $"{s.Locks.Count(l => l.Kind == "safe")} {rooms.Count}");
        check("keys: every room says no decoder", rooms.All(l => l.NoDecoder), string.Join(",", rooms.Where(l => !l.NoDecoder).Select(l => l.Id)));
        check("keys: every room has a kit", rooms.All(l => l.BringList().Count > 0), string.Join(",", rooms.Where(l => l.BringList().Count == 0).Select(l => l.Id)));
        check("keys: gold rooms are Legendary", L("room_gas_right").Rarity == Rarity.Legendary && L("room_strip_vip").Rarity == Rarity.Legendary);
        check("keys: ID card locks are Exotic", L("armory_police").Rarity == Rarity.Exotic && L("vault_bank_gold").Rarity == Rarity.Exotic);
        check("keys: gas right kit", L("room_gas_right").BringList().SequenceEqual(new[] { "2 Mini Drills", "1 USB Hacking Tool" }), string.Join("|", L("room_gas_right").BringList()));
        check("keys: police room drills marked unconfirmed", L("room_police").BringList().SequenceEqual(new[] { "3 Mini Drills?" }), string.Join("|", L("room_police").BringList()));
        check("keys: safe key kit is empty", L("safe_cafe_dt").BringList().Count == 0 && L("safe_cafe_dt").KitLine() == "1 small safe, nothing to bring");
    }

    /// <summary>The live path: the description's "Opens" line (ScreenReader.OpensLine), then Store.FindOrAddLock, as Engine.Learn does.</summary>
    private static void Phrasings(Store s, Check check)
    {
        var cases = new (string Desc, string Title, Rarity R, string[] Ids)[]
        {
            // Room keys (purple, gold)
            ("Opens the locked room in the Gun Shop in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_gunshop_sb" }),
            ("Opens the locked room in the Gun Shop in Downtown.", "Room Key", Rarity.Epic, new[] { "room_gunshop_dt" }),
            ("Opens the locked room in the Equipment Store in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_equipment_sb" }),
            ("Opens the locked room in the Equipment Store in Downtown.", "Room Key", Rarity.Epic, new[] { "room_equipment_dt" }),   // seen live 2026-12-17
            ("Opens the locked room in the Equipment Store in Downtown", "Room Key", Rarity.Epic, new[] { "room_equipment_dt" }),    // full stop dropped by OCR
            ("Opens the left hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Epic, new[] { "room_gas_left" }),
            ("Opens the right hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Legendary, new[] { "room_gas_right" }),
            ("Opens the hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Legendary, new[] { "room_gas_right" }),
            ("Opens the hidden room in the Gas Station in Downtown.", "Room Key", Rarity.Unknown, new[] { "room_gas_left", "room_gas_right" }),
            ("Opens the locked room in Cottage No. 5 in Loraine Hills.", "Room Key", Rarity.Epic, new[] { "room_cottage_5" }),
            ("Opens the locked room in one of the Cottages in Loraine Hills.", "Room Key", Rarity.Epic, new[] { "room_cottage_5" }),
            ("Opens the locked room in one of the Cottages in Loraine Hills.", "", Rarity.Unknown, new[] { "room_cottage_3", "room_cottage_5" }),
            ("Opens the locked room in the Pharmacy in Downtown.", "Room Key", Rarity.Epic, new[] { "room_pharmacy_dt" }),
            ("OEms the locked room in the Pharmacy in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_pharmacy_sb" }),
            ("Opens the locked room in the Convenience Store in Northern Downtown.", "Room Key", Rarity.Epic, new[] { "room_conv_north_dt" }),
            ("Opens the locked room in the Convenience Store in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_conv_sb" }),
            ("Opens the locked room in the Reef Hotel in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_reef_hotel" }),
            ("Opens the locked room in one of the hotels in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_reef_hotel" }),
            ("Opens the VIP room in the Strip Club.", "Room Key", Rarity.Legendary, new[] { "room_strip_vip" }),
            ("Opens the VIP room in the Strip Club in Sunny Beach.", "Room Key", Rarity.Epic, new[] { "room_strip_vip" }),
            // Keycards (gold)
            ("Opens the secret warehouse in the Grand Hotel in Sunny Beach.", "Keycard", Rarity.Legendary, new[] { "warehouse_grand_hotel" }),
            ("Opens the locked room in the Police Station in Palmside.", "Keycard", Rarity.Legendary, new[] { "room_police" }),
            ("Opens the locked room in the basement of one of the Cottages in Loraine Hills.", "Keycard", Rarity.Legendary, new[] { "room_cottage_3" }),
            ("Opens the vault in the Art Gallery in Palmside.", "Keycard", Rarity.Legendary, new[] { "vault_art_gallery" }),
            // ID cards (red)
            ("Opens the armory in the Police Station.", "ID Card", Rarity.Exotic, new[] { "armory_police" }),
            ("Opens the police armory.", "ID Card", Rarity.Unknown, new[] { "armory_police" }),
            ("Opens the gold vault in the Looty Bay Bank.", "ID Card", Rarity.Exotic, new[] { "vault_bank_gold" }),
            ("Opens the main vault in the Bank.", "ID Card", Rarity.Unknown, new[] { "vault_bank_gold" }),
            // Safe keys (green) not covered by the main self-test
            ("Opens the safe in the Reef Hotel in Sunny Beach.", "Safe Key", Rarity.Uncommon, new[] { "safe_reef_hotel" }),
            ("Opens the safe in the Strip Club.", "Safe Key", Rarity.Uncommon, new[] { "safe_strip_club" }),
            ("Opens the safe in the Convenience Store in Sunny Beach.", "Safe Key", Rarity.Uncommon, new[] { "safe_conv_sb" }),
            ("Opens the safe in the Pharmacy in Downtown.", "Safe Key", Rarity.Uncommon, new[] { "safe_pharmacy_dt" }),
            ("Opens the safe in the Gas Station in Downtown.", "Safe Key", Rarity.Uncommon, new[] { "safe_gas_station" }),
            ("Opens the safe in the Electronics Store in Sunny Beach.", "Safe Key", Rarity.Uncommon, new[] { "safe_electronics_sb" }),
            ("Opens the safe in one of the Cottages in Loraine Hills.", "Safe Key", Rarity.Uncommon, new[] { "safe_cottage_4" }),
            ("Opens the safe in the Convenience Store in Central Downtown.", "Safe Key", Rarity.Uncommon, new[] { "safe_conv_central_dt" }),   // seen live
        };
        int before = s.Locks.Count;
        foreach (var (desc, title, r, ids) in cases)
        {
            string? line = ScreenReader.OpensLine(desc, title);
            if (line == null) { check($"keys path [{title}/{r}]: {desc}", false, "no Opens line"); continue; }
            var mm = s.FindOrAddLock(line, title, r);
            var got = mm.Ambiguous ? mm.Candidates.Select(c => c.Id).OrderBy(x => x).ToArray() : new[] { mm.Lock.Id };
            check($"keys path [{title}/{r}]: {desc}", got.SequenceEqual(ids.OrderBy(x => x)), string.Join("+", got) + " from " + line);
        }
        check("keys path: no stray locks created", s.Locks.Count == before, (s.Locks.Count - before).ToString());
        var everyRoom = s.Locks.Where(l => l.Kind != "safe").Select(l => l.Id).ToHashSet();
        everyRoom.ExceptWith(cases.SelectMany(c => c.Ids));
        check("keys path: every room and card has a phrasing", everyRoom.Count == 0, string.Join(",", everyRoom));

        check("opens line: ordinary items are not keys", ScreenReader.OpensLine("A device for air circulation in a room. Can be placed on a Grow Table.", "Fan") == null
                                                         && ScreenReader.OpensLine("An exotic plant. Grown in a Grow Room.", "Growing Bush") == null);
        check("opens line: \"No. 5\" is not the end", ScreenReader.OpensLine("Opens the locked room in Cottage No. 5 in Loraine Hills.") == "Opens the locked room in Cottage No. 5 in Loraine Hills.",
              ScreenReader.OpensLine("Opens the locked room in Cottage No. 5 in Loraine Hills.") ?? "null");
    }

    private static void Merge(Store s, Check check)
    {
        var old = new LockInfo { Id = "room_gas_right", Kind = "room", Building = "old", Rarity = Rarity.Epic, Notes = "mine", Opened = 3, Drills = 1,
                                 TooltipText = "Opens the right hidden room in the Gas Station in Downtown." };
        var merged = Store.MergeSeed(new List<LockInfo> { old }, s.Locks.Select(Clone).ToList());
        var g = merged.First(x => x.Id == "room_gas_right");
        check("keys merge: seed facts reach old installs", g.MiniDrills == 2 && g.UsbTools == 1 && g.Safes == 2 && g.Loot.Count == 3 && g.Watch.Count == 1 && g.NoDecoder && g.Rarity == Rarity.Legendary && g.Building.StartsWith("Gas Station"),
              $"{g.MiniDrills} {g.UsbTools} {g.Safes} {g.Loot.Count} {g.Rarity}");
        check("keys merge: your notes, opened count and key text stay", g.Notes == "mine" && g.Opened == 3 && g.Drills == 1 && g.TooltipText.StartsWith("Opens the right"));
        check("keys merge: one lock per Id", merged.Count == s.Locks.Count, merged.Count.ToString());
    }

    private static LockInfo Clone(LockInfo l) => System.Text.Json.JsonSerializer.Deserialize<LockInfo>(System.Text.Json.JsonSerializer.Serialize(l))!;

    private static void Colours(Check check)
    {
        var red = System.Drawing.Color.FromArgb(0xC8, 0x2A, 0x2A);
        check("keys: red header reads as Exotic on tooltips only", ScreenReader.ClassifyRarity(red, allowExotic: true) == Rarity.Exotic && ScreenReader.ClassifyRarity(red) == Rarity.Unknown);
        check("keys: gold header still Legendary", ScreenReader.ClassifyRarity(System.Drawing.Color.FromArgb(0xF7, 0xB2, 0x2E), allowExotic: true) == Rarity.Legendary);
    }

    // ---------------------------------------------------------------- card text

    private static HoverInfo Hover(Store s, string title, Rarity r, long price, LockMatch m)
    {
        var item = new ItemInfo { Name = title, Rarity = r, Price = price, Seen = 1 };
        var tip = new Tooltip(title, m.Lock.TooltipText, price, r, System.Drawing.Rectangle.Empty, m.Lock.TooltipText, System.Drawing.Rectangle.Empty);
        return new HoverInfo(tip, item, m, new(), 0, 0);
    }

    private static HoverInfo HoverFor(Store s, LockInfo l)
    {
        string title = l.KeyName(); var r = l.Rarity;
        long price = l.Kind == "safe" ? 500 : r == Rarity.Epic ? 2250 : 5820;
        return Hover(s, title, r, price, new LockMatch(l, new()));
    }

    /// <summary>Every bit of text on a built card, chips included, in order.</summary>
    public static List<string> Texts(DependencyObject root)
    {
        var outList = new List<string>();
        void Walk(DependencyObject d)
        {
            if (d is System.Windows.Controls.TextBlock tb) outList.Add(tb.Text);
            foreach (var c in LogicalTreeHelper.GetChildren(d)) if (c is DependencyObject cd) Walk(cd);
        }
        Walk(root);
        return outList;
    }

    private static void CardsText(Store s, Check check)
    {
        LockInfo L(string id) => s.Locks.First(l => l.Id == id);
        List<string> Card(LockInfo l) => Texts(Cards.HoverCard(HoverFor(s, l), s));

        var gas = Card(L("room_gas_right"));
        check("card gas right: 2 Mini Drills, 1 USB, no decoder", gas.Contains("2 Mini Drills") && gas.Contains("1 USB Hacking Tool") && gas.Any(t => t.Contains("No decoder needed")) && gas.Contains("Room Key"), string.Join(" | ", gas));
        check("card gas right: inside and watch", gas.Any(t => t.StartsWith("2 heavy safes")) && gas.Any(t => t.StartsWith("8 car-part crates")) && gas.Any(t => t.StartsWith("Security panel")), string.Join(" | ", gas));

        var safe = Card(L("safe_cafe_dt"));
        check("card safe key: nothing to bring", safe.Contains("Opens 1 small safe. Nothing to bring.") && !safe.Any(t => t.Contains("Mini Drill") || t == "BRING"), string.Join(" | ", safe));

        var art = Card(L("vault_art_gallery"));
        check("card art gallery: kit and cameras", art.Contains("Keycard") && art.Contains("2 Mini Drills") && art.Contains("2 USB Hacking Tools") && art.Contains("4 cameras on the way in"), string.Join(" | ", art));
        var armory = Card(L("armory_police"));
        check("card armory: ID card and its barter", armory.Contains("ID Card (20 Evidence)") && armory.Contains("2 USB Hacking Tools"), string.Join(" | ", armory));
        var bank = Card(L("vault_bank_gold"));
        check("card bank vault: the bank Drill", bank.Contains("Drill (bank)") && !bank.Any(t => t.Contains("Mini Drills")), string.Join(" | ", bank));
        var police = Card(L("room_police"));
        check("card police room: unconfirmed marked", police.Contains("3 Mini Drills?") && police.Any(t => t.Contains("one guide only")), string.Join(" | ", police));

        var hotels = new LockMatch(L("safe_seasons_hotel"), new() { L("safe_seasons_hotel"), L("safe_reef_hotel") });
        var ht = Texts(Cards.HoverCard(Hover(s, "Safe Key", Rarity.Uncommon, 500, hotels), s));
        check("card area-only safe key: one line for both", ht.Count(t => t == "Opens 1 small safe. Nothing to bring.") == 1 && ht.Contains("Seasons Hotel or Reef Hotel · Sunny Beach"), string.Join(" | ", ht));
        var cottages = new LockMatch(L("room_cottage_3"), new() { L("room_cottage_3"), L("room_cottage_5") });
        var ct = Texts(Cards.HoverCard(Hover(s, "Room Key", Rarity.Unknown, 2250, cottages), s));
        check("card area-only room key: each candidate's kit", ct.Contains("Cottage No. 3 · Loraine Hills") && ct.Contains("Cottage No. 5 · Loraine Hills") && ct.Count(t => t.StartsWith("Bring ")) == 2, string.Join(" | ", ct));

        var broken = new List<string>();
        foreach (var l in s.Locks)
        {
            try
            {
                var t = Card(l);
                if (!(t.Contains("Opens 1 small safe. Nothing to bring.") || t.Contains("BRING"))) broken.Add(l.Id);
            }
            catch (Exception ex) { broken.Add(l.Id + ": " + ex.Message); }
        }
        check("card: every lock gets a kit or the safe line", broken.Count == 0, string.Join(", ", broken));
    }

    // ---------------------------------------------------------------- renders (ROBRUN_RENDER_KEYS=1)

    /// <summary>Writes keycard_&lt;id&gt;.png next to the exe for a few locks, on a game-like brown backdrop.</summary>
    private static void Render(Store s)
    {
        s.Settings.WipeDay = DayOfWeek.Thursday;
        string[] ids = { "safe_cafe_dt", "room_gas_right", "vault_art_gallery", "room_equipment_dt", "room_strip_vip", "armory_police", "vault_bank_gold", "room_police" };
        foreach (var id in ids)
        {
            var l = s.Locks.First(x => x.Id == id);
            Save(Cards.HoverCard(HoverFor(s, l), s), Path.Combine(AppContext.BaseDirectory, $"keycard_{id}.png"));
        }
        LockInfo L(string id) => s.Locks.First(l => l.Id == id);
        Save(Cards.HoverCard(Hover(s, "Safe Key", Rarity.Uncommon, 500, new LockMatch(L("safe_seasons_hotel"), new() { L("safe_seasons_hotel"), L("safe_reef_hotel") })), s),
             Path.Combine(AppContext.BaseDirectory, "keycard_area_hotels.png"));
        Save(Cards.HoverCard(Hover(s, "Room Key", Rarity.Unknown, 2250, new LockMatch(L("room_gas_left"), new() { L("room_gas_left"), L("room_gas_right") })), s),
             Path.Combine(AppContext.BaseDirectory, "keycard_area_gas.png"));
        // The Keys tab draws the same facts block on the window's dark background.
        var facts = new System.Windows.Controls.Border { Background = Ui.Theme.Panel, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9, 12, 10), Width = 460, Child = Cards.KeyFacts(L("room_strip_vip")) };
        Save(facts, Path.Combine(AppContext.BaseDirectory, "keystab_facts_room_strip_vip.png"));
    }

    private static void Save(FrameworkElement card, string path)
    {
        var host = new System.Windows.Controls.Border { Background = new SolidColorBrush(Color.FromRgb(0x3a, 0x34, 0x2c)), Padding = new Thickness(16), Child = card };
        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(host.DesiredSize.Width), (int)Math.Ceiling(host.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }
}
