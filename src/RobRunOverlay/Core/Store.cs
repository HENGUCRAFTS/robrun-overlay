using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RobRunOverlay.Core;

/// <summary>Everything the overlay knows, saved as JSON in the data folder (see AppInfo.DataDir).</summary>
public sealed class Store
{
    private static readonly JsonSerializerOptions J = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Dir { get; }
    public Settings Settings { get; private set; } = new();
    public Dictionary<string, ItemInfo> Items { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LockInfo> Locks { get; private set; } = new();
    public List<CollectionSet> Sets { get; private set; } = new();
    public FarmState Farm { get; private set; } = new();
    public Session Session { get; internal set; } = new();

    public event Action? Changed;
    private readonly object _gate = new();

    public Store(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(Path.Combine(Dir, "sessions"));
        Icons.Init(Path.Combine(Dir, "icons"));
        Settings = Load<Settings>("settings.json") ?? new Settings();
        var items = Load<List<ItemInfo>>("items.json") ?? new();
        foreach (var i in items.Where(i => i.Name.Count(char.IsLetter) >= 3)) Items[i.Name] = i;
        Locks = MergeSeed(Load<List<LockInfo>>("locks.json") ?? new(), LoadSeedLocks());
        Sets = MergeSets(Load<List<CollectionSet>>("collections.json") ?? new(), LoadSeedSets());
        Farm = Load<FarmState>("farm.json") ?? new FarmState { Version = 4 };
        if (Farm.Version < 2)
        {
            // v1 could split one table into several when OCR missed TAKE buttons: start the tables over, keep the measured speed.
            Farm.Tables.Clear(); Farm.LastHarvest = null; Farm.Version = 2;
        }
        // v3: per-slot planted times instead of growth rates.
        if (Farm.Version < 3) FarmTimer.Migrate(Farm);
        FarmTimer.Tidy(Farm);
        foreach (var t in Farm.Tables) FarmTimer.Normalize(t);
        Session = LoadSession("session-current.json") ?? new Session();
    }

    private Session? LoadSession(string name)
    {
        var s = Load<Session>(name);
        if (s != null && CashTracker.Upgrade(s)) Log.Write($"session {name}: cash starts from the next balance seen");
        if (s != null && CashTracker.RepairZeroDrops(s) is > 0 and int n) Log.Write($"session {name}: {n} false $0 balance{(n == 1 ? "" : "s")} taken out, net {s.Net}");
        return s;
    }

    private List<LockInfo> LoadSeedLocks()
    {
        string seed = Path.Combine(AppContext.BaseDirectory, "seed", "locks.json");
        if (!File.Exists(seed)) return new();
        return JsonSerializer.Deserialize<List<LockInfo>>(File.ReadAllText(seed), J) ?? new();
    }

    /// <summary>
    /// New seed facts reach existing installs by Id: location, key, and the room facts (safes, drills, USB, loot, warnings).
    /// The player's own fields are never touched: notes, the noted contents, the opened count and the key text learned in game.
    /// </summary>
    public static List<LockInfo> MergeSeed(List<LockInfo> saved, List<LockInfo> seed)
    {
        foreach (var s in seed)
        {
            var have = saved.FirstOrDefault(l => l.Id == s.Id);
            if (have == null) { saved.Add(s); continue; }
            have.Kind = s.Kind; have.Building = s.Building; have.District = s.District; have.Words = s.Words;
            have.KeyType = s.KeyType; have.Rarity = s.Rarity; have.Known = s.Known; have.Requires = s.Requires;
            have.Safes = s.Safes; have.MiniDrills = s.MiniDrills; have.UsbTools = s.UsbTools; have.Bring = s.Bring;
            have.KeyCost = s.KeyCost; have.Loot = s.Loot; have.Watch = s.Watch; have.NoDecoder = s.NoDecoder;
            have.Disputed = s.Disputed; have.Unconfirmed = s.Unconfirmed;
        }
        return saved;
    }

    private T? Load<T>(string name) where T : class
    {
        string p = Path.Combine(Dir, name);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(p), J); }
        catch (Exception ex)
        {
            File.Copy(p, p + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
            Log.Write($"Could not read {name}: {ex.Message}. Kept a copy and started fresh.");
            return null;
        }
    }

    private void SaveFile(string name, object o)
    {
        string p = Path.Combine(Dir, name);
        string tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(o, J));
        File.Move(tmp, p, true);
    }

    public void Save()
    {
        lock (_gate)
        {
            SaveFile("settings.json", Settings);
            SaveFile("items.json", Items.Values.OrderBy(i => i.Name).ToList());
            SaveFile("locks.json", Locks);
            SaveFile("collections.json", Sets);
            SaveFile("farm.json", Farm);
            Session.LastSeen = DateTime.Now;
            SaveFile("session-current.json", Session);
        }
    }

    public void NotifyChanged() { Save(); Changed?.Invoke(); }

    public void NewSession()
    {
        lock (_gate)
        {
            if (Session.Events.Count > 0) Settings.LastSessionFile = Archive(Session);
            Session = new Session();
        }
        NotifyChanged();
    }

    /// <summary>
    /// Every launch starts a new session. The one that was open (after a normal quit or a crash) goes to
    /// data\sessions and can be brought back with <see cref="ResumeLast"/>. True if one was put away.
    /// </summary>
    public bool StartNewOnLaunch()
    {
        bool archived;
        lock (_gate)
        {
            archived = Session.Events.Count > 0;
            if (archived) Settings.LastSessionFile = Archive(Session);
            Session = new Session();
        }
        Save();
        return archived;
    }

    private string Archive(Session s)
    {
        string name = s.Start.ToString("yyyy-MM-dd_HHmmss") + ".json";
        SaveFile(Path.Combine("sessions", name), s);
        return name;
    }

    /// <summary>The session that can be resumed, or null.</summary>
    public Session? PeekLast() => Settings.LastSessionFile is { } n && File.Exists(Path.Combine(Dir, "sessions", n)) ? LoadSession(Path.Combine("sessions", n)) : null;

    /// <summary>
    /// Brings the last session back as the current one. Money logged since this launch is added to it, and the
    /// time the overlay was not running is left out of its clock.
    /// </summary>
    public bool ResumeLast()
    {
        lock (_gate)
        {
            var old = PeekLast();
            if (old == null) { Settings.LastSessionFile = null; return false; }
            var cur = Session;
            var lastSeen = old.LastSeen ?? (old.Events.Count > 0 ? old.Events.Max(e => e.Time) : old.Start);
            old.PausedMinutes += Math.Max(0, (cur.Start - lastSeen).TotalMinutes);
            old.Events.AddRange(cur.Events);
            if (cur.LastCash != null) { old.LastCash = cur.LastCash; old.LastCashAt = cur.LastCashAt; }
            if (cur.LastDesk != null) old.LastDesk = cur.LastDesk;
            if (cur.LastBagValue > 0) old.LastBagValue = cur.LastBagValue;
            old.CashAtDesk = cur.CashAtDesk ?? old.CashAtDesk;
            old.LoggedSince = cur.LastCash != null ? cur.LoggedSince : old.LoggedSince + cur.LoggedSince;
            old.CashAdjusted |= cur.CashAdjusted;
            old.Unsecured += cur.Unsecured; old.CashToPickUp = cur.CashToPickUp; old.LastStash = cur.LastStash ?? old.LastStash; old.StashApart = cur.StashApart ?? old.StashApart;
            try { File.Delete(Path.Combine(Dir, "sessions", Settings.LastSessionFile!)); } catch { }
            Settings.LastSessionFile = null;
            Session = old;
        }
        NotifyChanged();
        return true;
    }

    // ---------- matching ----------

    public static string Norm(string s) => Regex.Replace(s.ToUpperInvariant().Replace("É", "E"), @"[^A-Z0-9#]+", " ").Trim();

    /// <summary>Known item for an OCR'd title, tolerating a couple of misread letters.</summary>
    public ItemInfo? FindItem(string title)
    {
        if (Items.TryGetValue(title, out var exact)) return exact;
        string n = Norm(title);
        ItemInfo? best = null; int bestD = int.MaxValue;
        foreach (var i in Items.Values)
        {
            int d = Levenshtein(Norm(i.Name), n);
            if (d < bestD) { bestD = d; best = i; }
        }
        int allowed = n.Length >= 12 ? 2 : n.Length >= 6 ? 1 : 0;
        return bestD <= allowed ? best : null;
    }

    /// <summary>
    /// The lock a key's "Opens the ..." line refers to. Some keys only name an area ("one of the hotels in Sunny Beach"):
    /// then <see cref="LockMatch.Candidates"/> holds every lock it could be, after narrowing by key type and rarity.
    /// A line that fits nothing known becomes a new lock.
    /// </summary>
    public LockMatch FindOrAddLock(string opensLine, string keyTitle = "", Rarity rarity = Rarity.Unknown)
    {
        string n = Norm(opensLine);
        var words = Words(n);
        string kind = KindOf(n);
        string keyType = KeyTypeOf(keyTitle);

        var exact = Locks.FirstOrDefault(l => l.TooltipText.Length > 0 && Norm(l.TooltipText) == n && (keyType == "" || l.KeyType == "" || l.KeyType == keyType)
                                                && (rarity == Rarity.Unknown || l.Rarity == Rarity.Unknown || l.Rarity == rarity));
        if (exact != null) return new LockMatch(exact, new());

        // Containment: share of the tooltip's place words this lock explains. Dice breaks ties toward tighter fits.
        var scored = new List<(LockInfo L, double Score, double Dice)>();
        foreach (var l in Locks)
        {
            if (l.Kind != kind) continue;
            var lw = Words(Norm($"{l.Building} {l.District} {string.Join(' ', l.Words)}"));
            if (lw.Count == 0 || words.Count == 0) continue;
            double inter = words.Intersect(lw).Count();
            scored.Add((l, inter / words.Count, 2 * inter / (lw.Count + words.Count)));
        }
        double best = scored.Count == 0 ? 0 : scored.Max(x => x.Score);
        if (best >= 0.5)
        {
            var top = scored.Where(x => x.Score >= best - 0.001).Select(x => x.L).ToList();
            if (keyType != "" && top.Any(l => l.KeyType == keyType)) top = top.Where(l => l.KeyType == keyType).ToList();
            // Look-alikes told apart by rarity alone ("the hidden room" at the Gas Station): the line itself does not
            // name the lock, so it is not remembered as that lock's text (a later read with no rarity would take it).
            bool byRarity = false;
            if (rarity != Rarity.Unknown && top.Count > 1 && top.Any(l => l.Rarity == rarity)) { int was = top.Count; top = top.Where(l => l.Rarity == rarity).ToList(); byRarity = top.Count < was; }
            if (top.Count > 1)
            {
                // Everything the area could be: if one fits the tooltip far more tightly, take it; otherwise show them all.
                var ranked = top.OrderByDescending(l => scored.First(x => x.L == l).Dice).ToList();
                double d0 = scored.First(x => x.L == ranked[0]).Dice, d1 = scored.First(x => x.L == ranked[1]).Dice;
                if (d0 - d1 < 0.15 || IsAreaOnly(n)) return new LockMatch(ranked[0], ranked);
                top = new() { ranked[0] };
            }
            var hit = top[0];
            if (!IsAreaOnly(n) && !byRarity && hit.TooltipText != opensLine) hit.TooltipText = opensLine;
            return new LockMatch(hit, new());
        }
        var created = new LockInfo { Id = "seen_" + Locks.Count, Kind = kind, KeyType = keyType, Rarity = rarity, Building = opensLine.Trim().TrimEnd('.'), TooltipText = opensLine };
        Locks.Add(created);
        return new LockMatch(created, new());
    }

    private static bool IsAreaOnly(string norm) => norm.Contains("ONE OF");

    private static HashSet<string> Words(string norm) =>
        new(norm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Length > 4 && w.EndsWith('S') && !w.EndsWith("SS") ? w[..^1] : w)   // COTTAGES -> COTTAGE
                .Where(w => w.Length > 2 && !Stop.Contains(w)));

    // Kind words are left out: the kind is checked on its own, and "vault" or "warehouse" would only dilute the place match.
    private static readonly HashSet<string> Stop = new() { "OPENS", "OPEN", "THE", "AND", "SAFE", "ROOM", "LOCKED", "WITH", "FOR", "ONE", "VAULT", "ARMORY", "ARMOURY", "WAREHOUSE", "INSIDE" };

    private static string KindOf(string n) =>
        n.Contains("SAFE") ? "safe" : n.Contains("VAULT") ? "vault" : n.Contains("ARMORY") || n.Contains("ARMOURY") ? "armory"
        : n.Contains("WAREHOUSE") ? "warehouse" : "room";

    /// <summary>Key tier from the tooltip title. Tolerant of OCR slips: only the telling word is needed.</summary>
    public static string KeyTypeOf(string title)
    {
        string t = Norm(title);
        if (t.Length == 0) return "";
        if (t.Contains("ID CARD") || (t.Contains("CARD") && Regex.IsMatch(t, @"\bID\b"))) return "id card";
        if (t.Contains("CARD")) return "keycard";
        if (t.Contains("ROOM")) return "room key";
        if (t.Contains("SAFE")) return "safe key";
        return "";
    }

    /// <summary>Every collection set in the game, as listed on metaforge.app/rob-run/collections (set lists only).</summary>
    private static List<CollectionSet> LoadSeedSets()
    {
        string seed = Path.Combine(AppContext.BaseDirectory, "seed", "collections.txt");
        return File.Exists(seed) ? ParseSets(File.ReadAllText(seed), Array.Empty<CollectionSet>()) : new();
    }

    /// <summary>Seed sets are added or refreshed by name; your own sets, your active ticks and your item counts stay.</summary>
    public static List<CollectionSet> MergeSets(List<CollectionSet> saved, List<CollectionSet> seed)
    {
        var outList = saved.ToList();
        foreach (var sd in seed)
        {
            var mine = outList.FirstOrDefault(x => string.Equals(x.Name, sd.Name, StringComparison.OrdinalIgnoreCase));
            // Before 0.3.0 the tiers were called Basic and Rare: same set, new name.
            if (mine == null && sd.Name.IndexOf(" · ") is > 0 and var cut
                && outList.FirstOrDefault(x => (x.Name.StartsWith("Rare · ") || x.Name.StartsWith("Basic · ")) && x.Name.EndsWith(sd.Name[cut..], StringComparison.OrdinalIgnoreCase)) is { } old)
            { old.Name = sd.Name; mine = old; }
            if (mine == null) outList.Add(sd);
            else
            {
                var fresh = new CollectionSet { Items = sd.Items.Select(i => new SetItem { Name = i.Name, Qty = i.Qty }).ToList() };
                fresh.KeepCounts(mine);
                mine.Items = fresh.Items; mine.Payout = sd.Payout; mine.Tier = sd.Tier;
            }
        }
        foreach (var it in outList.SelectMany(x => x.Items)) it.Count(it.Have);   // a hand-edited file can hold anything
        return outList;
    }

    public IEnumerable<(CollectionSet Set, SetItem Need)> SetsContaining(string itemName)
    {
        string n = Norm(itemName);
        foreach (var s in Sets)
            foreach (var it in s.Items)
            {
                string m = Norm(it.Name);
                if (m == n || (m.Length > 5 && Levenshtein(m, n) <= 1)) yield return (s, it);
            }
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0]; d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return d[b.Length];
    }

    // ---------- collections text format ----------

    /// <summary>
    /// Parses the editor text. Format:
    ///   [Basic 1] 50000 *        (name, optional payout, * = active)
    ///   Black Pirate Bottle
    ///   Alcohol x10
    /// Counts are not in the text: they are taken over from the previous sets, by set name and item name.
    /// </summary>
    public static List<CollectionSet> ParseSets(string text, IEnumerable<CollectionSet> previous)
    {
        var prev = previous.ToList();
        var prevActive = prev.Where(p => p.Active).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<CollectionSet>();
        CollectionSet? cur = null;
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var h = Regex.Match(line, @"^\[(.+?)\]\s*([\d.,\s]*)\s*(\*)?\s*$");
            if (h.Success)
            {
                cur = new CollectionSet { Name = h.Groups[1].Value.Trim() };
                string digits = Regex.Replace(h.Groups[2].Value, @"\D", "");
                if (digits.Length > 0) cur.Payout = long.Parse(digits);
                cur.Active = h.Groups[3].Success || prevActive.Contains(cur.Name);
                cur.Tier = cur.Name.Split(' ')[0];
                list.Add(cur);
                continue;
            }
            if (cur == null) continue;
            var q = Regex.Match(line, @"^(.*?)\s*[x×]\s*(\d+)$", RegexOptions.IgnoreCase);
            cur.Items.Add(q.Success ? new SetItem { Name = q.Groups[1].Value.Trim(), Qty = int.Parse(q.Groups[2].Value) } : new SetItem { Name = line });
        }
        foreach (var s in list)
        {
            var old = prev.FirstOrDefault(p => string.Equals(p.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (old != null) prev.Remove(old);   // two sets with one name each keep their own counts
            s.KeepCounts(old);
        }
        return list;
    }

    public static string FormatSets(IEnumerable<CollectionSet> sets) =>
        string.Join("\n\n", sets.Select(s =>
            $"[{s.Name}]{(s.Payout > 0 ? " " + s.Payout : "")}{(s.Active ? " *" : "")}\n" +
            string.Join("\n", s.Items.Select(i => i.Qty > 1 ? $"{i.Name} x{i.Qty}" : i.Name))));
}

public static class Log
{
    private static string? _path;
    public static void Init(string dir) => _path = Path.Combine(dir, "overlay.log");
    public static void Write(string msg)
    {
        try { if (_path != null) File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}\n"); } catch { }
    }
}
