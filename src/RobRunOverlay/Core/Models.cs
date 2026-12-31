using System;
using System.Collections.Generic;
using System.Linq;

namespace RobRunOverlay.Core;

public enum Rarity { Unknown = 0, Common = 1, Uncommon = 2, Rare = 3, Epic = 4, Legendary = 5, Exotic = 6 }

public sealed class Settings
{
    /// <summary>File name (in data\sessions) of the session put away when the overlay last started, so it can be resumed after a crash.</summary>
    public string? LastSessionFile { get; set; }
    /// <summary>Fence sale bonus in percent (read from the fence screen when seen, e.g. "Bonus +10%").</summary>
    public int FenceBonusPercent { get; set; } = 0;
    /// <summary>Weekly wipe ("Federal Raid"), local time. Null until the user sets it.</summary>
    public DayOfWeek? WipeDay { get; set; }
    public string WipeTime { get; set; } = "18:00";
    /// <summary>Hide the overlay from screen capture (OBS/Medal). Must stay on for clean OCR.</summary>
    public bool HideFromCapture { get; set; } = true;
    public bool ShowSessionPill { get; set; } = true;
    public bool ShowHarvestTimer { get; set; } = true;
    public bool AutoHoverCard { get; set; } = true;
    /// <summary>The collection shopping list on the HUD (Ctrl+Shift+L), and which tiers it shows. Off by default in 0.3.0 under its old name, which is not read any more.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("CollectionList")]
    public bool ShowCollections { get; set; } = true;
    /// <summary>The plain key that shows and hides that list in game, as a Windows key code. 0 = none.</summary>
    public int ListKey { get; set; } = 0x4E;
    public bool ShowTierUnique { get; set; } = true;
    public bool ShowTierSpecial { get; set; } = true;
    public bool ShowTierUncommon { get; set; } = true;
    public bool ShowTierBasic { get; set; } = true;
    /// <summary>Is this tier switched on for the HUD list? Tiers the game doesn't have (your own sets) always show.</summary>
    public bool TierOn(string tier) => tier switch { "Unique" => ShowTierUnique, "Special" => ShowTierSpecial, "Uncommon" => ShowTierUncommon, "Basic" => ShowTierBasic, _ => true };
    /// <summary>Look for new versions and download them in the background (installed copies only).</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>Shows the detailed controls (grow minutes, bag prices, boost percents, per-table timings, screen words).</summary>
    public bool AdvancedMode { get; set; }
    public double CardScale { get; set; } = 1.0;
    public string ProcessName { get; set; } = "ROB RUN";
}

public sealed class ItemInfo
{
    public string Name { get; set; } = "";
    public Rarity Rarity { get; set; }
    public long Price { get; set; }
    public string Description { get; set; } = "";
    public int W { get; set; }
    public int H { get; set; }
    public int Seen { get; set; }
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    /// <summary>Container header -> times seen in it (e.g. "SMALL STORAGE").</summary>
    public Dictionary<string, int> FoundIn { get; set; } = new();
    public string Note { get; set; } = "";

    public int Slots => W > 0 && H > 0 ? W * H : 0;
    public long PerSlot => Slots > 0 ? Price / Slots : 0;
    public string SizeText => Slots > 0 ? $"{W}×{H}" : "?";
    public string TopSource => FoundIn.Count == 0 ? "" : FoundIn.OrderByDescending(k => k.Value).First().Key;
}

/// <summary>A safe or locked room a key opens. Location facts are seeded; contents are the player's own notes.</summary>
public sealed class LockInfo
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "safe";        // safe | room | vault | armory | warehouse
    public string Building { get; set; } = "";
    public string District { get; set; } = "";
    public List<string> Words { get; set; } = new();   // extra match words from the tooltip text
    public string KeyType { get; set; } = "";          // safe key | room key | keycard | id card
    public Rarity Rarity { get; set; }                 // the key's rarity, used to split look-alike locks
    public string Requires { get; set; } = "";         // how to get in, for barter-only and special locks
    public List<string> Known { get; set; } = new();   // seeded facts, kept apart from the player's notes
    public string TooltipText { get; set; } = "";      // last exact "Opens the ..." line seen

    // Room facts from community guides (seeded; refreshed from the seed on every start). Null / empty = not known.
    public int? Safes { get; set; }                    // heavy safes inside, each needs a Mini Drill
    public int? MiniDrills { get; set; }               // Mini Drills to bring
    public int? UsbTools { get; set; }                 // USB Hacking Tools the room's computer takes
    public List<string> Bring { get; set; } = new();   // anything else to bring, e.g. "Drill (bank)"
    public string KeyCost { get; set; } = "";          // what the key itself is bartered for, e.g. "20 Evidence"
    public List<string> Loot { get; set; } = new();    // short loot words: "cash stack", "6 drug crates"
    public List<string> Watch { get; set; } = new();   // short warnings: cameras, electrical or alarm panels
    public bool NoDecoder { get; set; }                // no decoder needed (decoders are for player bases)
    public string Disputed { get; set; } = "";         // short note when the guides disagree
    public List<string> Unconfirmed { get; set; } = new();   // facts from one weak source: safes, drills, usb, loot

    // Player notes ("what's inside"). Null = not noted yet.
    public int? Drills { get; set; }
    public bool? UsbStation { get; set; }
    public bool? WeedPlants { get; set; }
    public bool? Medical { get; set; }
    public bool? Jewelry { get; set; }
    public bool? Electronics { get; set; }
    public bool? Weapons { get; set; }
    public bool? Cash { get; set; }
    public bool? Art { get; set; }
    public int? Cameras { get; set; }
    public string Notes { get; set; } = "";
    public int Opened { get; set; }

    public string Title => $"{Building}{(string.IsNullOrEmpty(District) ? "" : " · " + District)}";
    public bool HasNotes => Drills != null || UsbStation != null || WeedPlants != null || Medical != null || Jewelry != null
                            || Electronics != null || Weapons != null || Cash != null || Art != null || Cameras != null || Notes.Length > 0;

    // ---- what the hover card and the Keys tab say (methods, so they are not saved to locks.json) ----

    /// <summary>Green safe keys open one small safe with the key alone.</summary>
    public bool IsSmallSafe() => Kind == "safe";

    public string KeyName() => KeyType switch { "room key" => "Room Key", "keycard" => "Keycard", "id card" => "ID Card", "safe key" => "Safe Key", _ => "Key" };

    /// <summary>The key's own chip, with what it is bartered for when that is the only way to get it.</summary>
    public string KeyChip() => KeyName() + (KeyCost.Length > 0 ? $" ({KeyCost})" : "");

    /// <summary>Things to bring besides the key: Mini Drills, USB Hacking Tools, special tools.</summary>
    public List<string> BringList()
    {
        var b = new List<string>();
        if (IsSmallSafe()) return b;
        if (MiniDrills is int d && d > 0) b.Add(Count(d, "Mini Drill") + Q("drills"));
        if (UsbTools is int u && u > 0) b.Add(Count(u, "USB Hacking Tool") + Q("usb"));
        b.AddRange(Bring);
        return b;
    }

    /// <summary>What is inside: safes, a computer, loot. A "?" marks facts only one guide reports.</summary>
    public List<string> InsideList()
    {
        var i = new List<string>();
        if (IsSmallSafe()) { i.Add("1 small safe"); return i; }
        if (Safes is int s && s > 0) i.Add(Count(s, "heavy safe") + Q("safes"));
        else if (MiniDrills is int d && d > 0) i.Add(Count(d, "safe") + " to drill" + Q("drills"));
        if (UsbTools is int u && u > 0) i.Add("computer");
        i.AddRange(Loot.Select(l => l + Q("loot")));
        return i;
    }

    /// <summary>Small grey print: where the guides disagree, and which facts only one guide reports.</summary>
    public List<string> FactNotes()
    {
        var n = new List<string>();
        if (Disputed.Length > 0) n.Add(Disputed);
        var words = Unconfirmed.Select(u => u switch { "safes" => "safe count", "drills" => "drill count", "usb" => "USB count", _ => u }).ToList();
        if (words.Count > 0) n.Add($"? = one guide only ({string.Join(", ", words)})");
        return n;
    }

    /// <summary>
    /// The whole kit on one line, for candidate lists and the Keys tab list. Compact: "1 USB" for the tool,
    /// no "computer" (the USB implies it) and at most two loot words.
    /// </summary>
    public string KitLine(bool compact = false)
    {
        if (IsSmallSafe()) return "1 small safe, nothing to bring";
        var b = BringList();
        var i = InsideList();
        if (compact)
        {
            b = b.Select(x => x.Replace("USB Hacking Tools", "USB").Replace("USB Hacking Tool", "USB")).ToList();
            int loot = 0;
            i = i.Where(x => x != "computer").Where(x => x.Contains("safe") || ++loot <= 2).ToList();
            if (Loot.Count > 2) i.Add("more");
        }
        string bring = b.Count > 0 ? "Bring " + string.Join(", ", b) : "Nothing known to bring";
        return i.Count > 0 ? $"{bring}  ·  {string.Join(", ", i)}" : bring;
    }

    /// <summary>Drill time, when the room has safes to drill.</summary>
    public string DrillTime() => MiniDrills is int d && d > 0 ? "~1 min per safe" : "";

    private string Q(string fact) => Unconfirmed.Contains(fact) ? "?" : "";
    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}

/// <summary>Result of matching a key's tooltip. Candidates is non-empty when the key only names an area.</summary>
public sealed record LockMatch(LockInfo Lock, List<LockInfo> Candidates)
{
    public bool Ambiguous => Candidates.Count > 1;
}

public sealed class SetItem
{
    public string Name { get; set; } = "";
    public int Qty { get; set; } = 1;
    /// <summary>How many the player has handed in or put aside for this set.</summary>
    public int Have { get; set; }
    /// <summary>Where the item lies in the game's Collection Table (0 to 17, row by row), once the player pointed at it there. -1 = not known.</summary>
    public int Cell { get; set; } = -1;

    // Methods, so they are not saved to collections.json.
    public int Need() => Math.Max(1, Qty);
    public bool Done() => Have >= Need();
    /// <summary>Sets the count, kept between 0 and what the set asks for. True when it changed.</summary>
    public bool Count(int have)
    {
        have = Math.Clamp(have, 0, Need());
        if (have == Have) return false;
        Have = have;
        return true;
    }
}

public sealed class CollectionSet
{
    public string Name { get; set; } = "";
    public string Tier { get; set; } = "";
    public long Payout { get; set; }
    public bool Active { get; set; }
    public List<SetItem> Items { get; set; } = new();
    /// <summary>What this set looks like in the game's Collection Table, to know it again without pointing.</summary>
    public TableLook? Look { get; set; }
    public string Display => $"{(Active ? "★ " : "")}{Name}";

    public int Have() => Items.Sum(i => Math.Clamp(i.Have, 0, i.Need()));
    public int Need() => Items.Sum(i => i.Need());
    public bool Complete() => Items.Count > 0 && Items.All(i => i.Done());
    /// <summary>The tier for the game's own sets, the full name for sets the player typed in.</summary>
    public string Label() => Tiers.Contains(Tier) ? Tier : Name;
    /// <summary>The game's four tiers, best first.</summary>
    public static readonly string[] Tiers = { "Unique", "Special", "Uncommon", "Basic" };
    /// <summary>Sort key: Unique, Special, Uncommon, Basic, then the player's own sets.</summary>
    public int TierOrder() => Array.IndexOf(Tiers, Tier) is var i && i >= 0 ? i : Tiers.Length;

    /// <summary>Takes over the counts another version of this set had, item by item (by name), never more than is needed.</summary>
    public void KeepCounts(CollectionSet? old)
    {
        var left = old?.Items.ToList() ?? new();
        Look ??= old?.Look;
        foreach (var it in Items)
        {
            var was = left.FirstOrDefault(o => string.Equals(o.Name.Trim(), it.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (was != null) left.Remove(was);
            it.Count(was?.Have ?? it.Have);
            if (was != null) it.Cell = was.Cell;
        }
    }
}

public sealed class FarmTable
{
    public string Name { get; set; } = "Table";
    /// <summary>6 slots, each Unknown (empty) or a bush rarity: Uncommon / Epic / Legendary.</summary>
    public List<Rarity> Slots { get; set; } = Enumerable.Repeat(Rarity.Unknown, 6).ToList();
    public bool Fan { get; set; }
    public bool Pump { get; set; }
    public bool UvLamp { get; set; }

    /// <summary>Legacy (data version 2): bars as of <see cref="SeenAt"/>, in planted order. Only read by the v3 migration.</summary>
    public List<double> Progress { get; set; } = new();
    /// <summary>Legacy (data version 2). Only read by the v3 migration.</summary>
    public DateTime? SeenAt { get; set; }
    /// <summary>Legacy (data version 2): measured progress per hour. Unused since v3.</summary>
    public double RatePerHour { get; set; }
    /// <summary>The Modify screen has been read for this table.</summary>
    public bool ModsRead { get; set; }
    /// <summary>Speed boost per Modify slot in percent, read from its tooltip; null = default for that slot.</summary>
    public List<int?> BoostPercent { get; set; } = new() { null, null, null };

    /// <summary>Growth speed bonus. Wiki values: UV lamp +24%, pump +14%, fan +12%; assumed additive.</summary>
    public double SpeedBonus => ((UvLamp ? BoostPercent.ElementAtOrDefault(0) ?? 24 : 0) + (Pump ? BoostPercent.ElementAtOrDefault(1) ?? 14 : 0) + (Fan ? BoostPercent.ElementAtOrDefault(2) ?? 12 : 0)) / 100.0;
    public int Planted => Slots.Count(s => s != Rarity.Unknown);

    /// <summary>When each slot's plant started growing (index = slot 0..5, left to right then top to bottom). Null = unknown.</summary>
    public List<DateTime?> PlantedAt { get; set; } = Enumerable.Repeat<DateTime?>(null, 6).ToList();
    /// <summary>Rarity of each installed boost: [0] UV lamp, [1] water pump, [2] fan. Unknown = not installed.</summary>
    public List<Rarity> BoostRarity { get; set; } = Enumerable.Repeat(Rarity.Unknown, 3).ToList();
    /// <summary>Changed in the farm editor since the game's own screen was last read: its plants may sit in other holes there.</summary>
    public bool Manual { get; set; }
    /// <summary>Bars per slot at the last grow table read used to measure growth speed (null = no bar). See <see cref="LastReadAt"/>.</summary>
    public List<double?> LastRead { get; set; } = Enumerable.Repeat<double?>(null, 6).ToList();
    public DateTime? LastReadAt { get; set; }
    /// <summary>When the whole table was last read with nothing covering it (null: something may have changed since).</summary>
    public DateTime? SettledAt { get; set; }
}

public sealed class FarmState
{
    public List<FarmTable> Tables { get; set; } = new();
    public int SlotsPerTable { get; set; } = 6;
    public int MaxTables { get; set; } = 6;
    /// <summary>Typed-in base cycle: [Unknown] = minutes with no boosts. When set it overrides <see cref="GrowMinutes"/>.</summary>
    public Dictionary<Rarity, double> BaseCycleMinutes { get; set; } = new();
    public Dictionary<Rarity, long> BagPrice { get; set; } = new() { [Rarity.Uncommon] = 4000, [Rarity.Epic] = 6000, [Rarity.Legendary] = 8000 };
    public double BagsPerHarvest { get; set; } = 3.0;   // wiki: 2-4 bags per mature bush
    public DateTime? LastHarvest { get; set; }
    /// <summary>Legacy: the old "ready prompt" harvest guess. Unused since v3.</summary>
    public DateTime? ReadySeenAfterHarvest { get; set; }
    public List<DateTime> HarvestLog { get; set; } = new();
    /// <summary>Legacy (data version 2): growth per hour with no boosts. Unused since v3.</summary>
    public double BaseRatePerHour { get; set; }
    /// <summary>The most tables harvested in one visit: how many there are at least.</summary>
    public int MostHarvests { get; set; }
    /// <summary>Data version: 2 = tables read from the grow table screen with full-grid probing; 3 = per-slot timers; 4 = no tables from half-covered screens.</summary>
    public int Version { get; set; }
    /// <summary>Minutes a plant takes to grow with no boosts. Measured 2026-12-17: about 45 min at +26%, so about 56 at +0%.</summary>
    public double GrowMinutes { get; set; } = 56;
    /// <summary>GrowMinutes was measured from the bars (true) or is the default / typed in (false).</summary>
    public bool GrowMinutesLearned { get; set; }
}

public enum MoneyKind { Income, Expense }

public sealed class MoneyEvent
{
    public DateTime Time { get; set; } = DateTime.Now;
    public MoneyKind Kind { get; set; }
    public long Amount { get; set; }
    public string Source { get; set; } = "";
    public bool Auto { get; set; } = true;
    public string Display => $"{Time:HH:mm}  {(Kind == MoneyKind.Income ? "+" : "−")}{Fmt.Money(Amount)}  {Source}";
}

public sealed class Session
{
    public DateTime Start { get; set; } = DateTime.Now;
    public List<MoneyEvent> Events { get; set; } = new();
    public long LastBagValue { get; set; }
    /// <summary>All cash, carried and on the laundry table: the balance the Black Market shows top right.</summary>
    public long? LastCash { get; set; }
    public DateTime? LastCashAt { get; set; }
    /// <summary>What lies on the laundry table. It is part of LastCash.</summary>
    public long? LastDesk { get; set; }
    /// <summary>What <see cref="LastCash"/> was when the laundry table was last read.</summary>
    public long? CashAtDesk { get; set; }
    /// <summary>Income minus expenses logged some other way since the balance was last read.</summary>
    public long LoggedSince { get; set; }
    /// <summary>Laundering lowered the balance without an entry.</summary>
    public bool CashAdjusted { get; set; }
    /// <summary>LastCash includes the laundry table (since 0.3.3).</summary>
    public bool CashCountsTable { get; set; }
    /// <summary>Earned this session and still carried: anyone can take it, so it is no profit yet. Putting it on the laundry table or in Lenny's stash, or spending it, settles it.</summary>
    public long Unsecured { get; set; }
    /// <summary>From a fence deal, not seen in the bag yet.</summary>
    public long CashToPickUp { get; set; }
    /// <summary>What lies in Lenny's Cash Stash. It is part of LastCash.</summary>
    public long? LastStash { get; set; }
    /// <summary>Shops leave the stash out of the balance they show. Null: not found out yet.</summary>
    public bool? StashApart { get; set; }
    /// <summary>What is lost on death: the bag (its value counts the cash in it) and cash not picked up yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long AtRisk => Math.Max(LastBagValue + CashToPickUp, Unsecured);
    /// <summary>Only written by 0.3.2.</summary>
    public bool DeskMoves { get; set; }
    /// <summary>Last time the overlay saved this session (on a crash, the session ended around here).</summary>
    public DateTime? LastSeen { get; set; }
    /// <summary>Time the overlay was not running inside this session (a resumed session skips the gap).</summary>
    public double PausedMinutes { get; set; }

    private long Income => Events.Where(e => e.Kind == MoneyKind.Income).Sum(e => e.Amount);
    /// <summary>Income that is safe or was spent.</summary>
    public long Earned => Income - Math.Clamp(Unsecured, 0, Income);
    public long Spent => Events.Where(e => e.Kind == MoneyKind.Expense).Sum(e => e.Amount);
    public long Net => Earned - Spent;
    public TimeSpan Elapsed => DateTime.Now - Start - TimeSpan.FromMinutes(PausedMinutes);
    public double PerHour => Elapsed.TotalMinutes < 5 ? 0 : Net / Elapsed.TotalHours;

    /// <summary>A run is everything up to and including one sale.</summary>
    public List<(int No, DateTime From, DateTime To, long Income, long Spent)> Runs()
    {
        var runs = new List<(int, DateTime, DateTime, long, long)>();
        DateTime from = Start; long spent = 0; int no = 1;
        foreach (var e in Events.OrderBy(e => e.Time))
        {
            if (e.Kind == MoneyKind.Expense) { spent += e.Amount; continue; }
            runs.Add((no++, from, e.Time, e.Amount, spent));
            from = e.Time; spent = 0;
        }
        return runs;
    }
}

public static class Fmt
{
    public static string Money(long v)
    {
        string s = Math.Abs(v) >= 1_000_000 ? $"{Math.Abs(v) / 1_000_000.0:0.##}M"
                 : Math.Abs(v) >= 10_000 ? $"{Math.Abs(v) / 1000.0:0.#}k"
                 : Math.Abs(v).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        return (v < 0 ? "−$" : "$") + s;
    }
    public static string Full(long v) => (v < 0 ? "−$" : "$") + Math.Abs(v).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
    public static string Span(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m {t.Seconds:00}s";
    public static string RarityName(Rarity r) => r == Rarity.Unknown ? "?" : r.ToString();
}
