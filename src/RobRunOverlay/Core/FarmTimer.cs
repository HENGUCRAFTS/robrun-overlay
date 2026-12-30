using System;
using System.Collections.Generic;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>One planted slot as read off the grow table screen: slot 0..5 (left to right, then top to bottom), colour and bar.</summary>
public sealed record SlotRead(int Slot, Rarity Rarity, double Progress);

/// <summary>What a grow table read did. What = "new", "matched", "restarted" or "none" (could not tell which table).</summary>
public sealed record ReadResult(FarmTable? Table, string What, double? LearnedMinutes);

/// <summary>
/// The weed farm clock. Every slot has its own planted time; a slot is ready GrowMinutes / (1 + speed bonus) later.
/// "Harvested" (all tables, or one) restarts the slots. Screen reads only correct the planted times.
/// </summary>
public static class FarmTimer
{
    public const int SlotCount = 6;

    /// <summary>Minutes a plant takes with no boosts: a typed-in value wins, else the learned / default GrowMinutes.</summary>
    public static double BaseMinutes(FarmState f) =>
        f.BaseCycleMinutes.TryGetValue(Rarity.Unknown, out var b) && b > 0 ? b : f.GrowMinutes;

    public static TimeSpan Cycle(FarmState f, FarmTable t) => TimeSpan.FromMinutes(Math.Max(1, BaseMinutes(f)) / (1 + t.SpeedBonus));

    public static void Normalize(FarmTable t)
    {
        while (t.Slots.Count < SlotCount) t.Slots.Add(Rarity.Unknown);
        while (t.PlantedAt.Count < t.Slots.Count) t.PlantedAt.Add(null);
        while (t.LastRead.Count < t.Slots.Count) t.LastRead.Add(null);
        while (t.BoostRarity.Count < 3) t.BoostRarity.Add(Rarity.Unknown);
        while (t.BoostPercent.Count < 3) t.BoostPercent.Add(null);
        // A boost switched on the old way (bool only) counts as an Uncommon one.
        bool[] on = { t.UvLamp, t.Pump, t.Fan };
        for (int b = 0; b < 3; b++) if (on[b] && t.BoostRarity[b] == Rarity.Unknown) t.BoostRarity[b] = Rarity.Uncommon;
    }

    public static DateTime? SlotReadyAt(FarmState f, FarmTable t, int i)
    {
        Normalize(t);
        if (t.Slots[i] == Rarity.Unknown || t.PlantedAt[i] is not DateTime at) return null;
        return at + Cycle(f, t);
    }

    /// <summary>0..1 growth of one slot now; null when empty or never timed.</summary>
    public static double? SlotProgress(FarmState f, FarmTable t, int i, DateTime now)
    {
        Normalize(t);
        if (t.Slots[i] == Rarity.Unknown || t.PlantedAt[i] is not DateTime at) return null;
        return Math.Clamp((now - at) / Cycle(f, t), 0, 1);
    }

    /// <summary>When every planted slot on the table is ready (you harvest a table in one go).</summary>
    public static DateTime? ReadyAt(FarmState f, FarmTable t)
    {
        Normalize(t);
        var times = Enumerable.Range(0, t.Slots.Count).Select(i => SlotReadyAt(f, t, i)).Where(x => x != null).Select(x => x!.Value).ToList();
        return times.Count == 0 ? null : times.Max();
    }

    /// <summary>Time until the next table is fully ready (zero if one already is); null when nothing is timed.</summary>
    public static TimeSpan? NextReady(FarmState f, DateTime now)
    {
        var times = f.Tables.Where(t => t.Planted > 0).Select(t => ReadyAt(f, t)).Where(x => x != null).Select(x => x!.Value).ToList();
        if (times.Count == 0) return null;
        var left = times.Min() - now;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    /// <summary>Some slot on this table has a planted time.</summary>
    public static bool IsTimed(FarmTable t)
    {
        Normalize(t);
        return Enumerable.Range(0, t.Slots.Count).Any(i => t.Slots[i] != Rarity.Unknown && t.PlantedAt[i] != null);
    }

    /// <summary>A planted slot somewhere has no planted time yet (never harvested with Ctrl+Shift+F nor read).</summary>
    public static bool AnyUntimed(FarmState f) => f.Tables.Any(t =>
    {
        Normalize(t);
        return Enumerable.Range(0, t.Slots.Count).Any(i => t.Slots[i] != Rarity.Unknown && t.PlantedAt[i] == null);
    });

    public static void HarvestTable(FarmState f, FarmTable t, DateTime now)
    {
        Normalize(t);
        for (int i = 0; i < t.Slots.Count; i++) t.PlantedAt[i] = t.Slots[i] == Rarity.Unknown ? null : now;
        // The bars start over, so an older reading can no longer be used to measure the speed.
        for (int i = 0; i < t.LastRead.Count; i++) t.LastRead[i] = null;
        t.LastReadAt = null;
    }

    public static void HarvestAll(FarmState f, DateTime now)
    {
        foreach (var t in f.Tables) HarvestTable(f, t, now);
        f.LastHarvest = now; f.HarvestLog.Add(now);
        if (f.HarvestLog.Count > 200) f.HarvestLog.RemoveRange(0, f.HarvestLog.Count - 200);
    }

    /// <summary>Harvests closer together than this belong to the same visit.</summary>
    public static readonly TimeSpan Round = TimeSpan.FromMinutes(6);
    /// <summary>A table this far along counts as due when a harvest is seen: the timer can be a few minutes off.</summary>
    public const double Due = 0.85;

    /// <summary>
    /// A harvest was seen on screen, but not at which table. It was one that was due, so every due table starts over now;
    /// tables still growing are left alone. More harvests in the same visit move the tables already started to the
    /// latest one, so "ready" is never shown too early. Nothing due (the timer was off): the most grown table it is.
    /// Returns the tables whose timer changed; <paramref name="first"/> is true for the first harvest of a visit.
    /// </summary>
    public static List<FarmTable> HarvestSeen(FarmState f, HashSet<FarmTable> round, DateTime last, DateTime now, out bool first)
    {
        first = now - last > Round;
        if (first) round.Clear();
        round.IntersectWith(f.Tables);
        double? Grown(FarmTable t) => Enumerable.Range(0, SlotCount).Select(i => SlotProgress(f, t, i, now)).Where(p => p != null).DefaultIfEmpty(null).Max();
        var rest = f.Tables.Where(t => !round.Contains(t) && t.Slots.Any(s => s != Rarity.Unknown)).Select(t => (Table: t, P: Grown(t))).ToList();
        // A table that was never timed starts with the first harvest seen.
        var hit = rest.Where(x => x.P is null or >= Due).Select(x => x.Table).ToList();
        if (hit.Count == 0 && round.Count == 0 && rest.Count > 0)
        {
            double top = rest.Max(x => x.P!.Value);
            hit = rest.Where(x => x.P >= top - 0.03).Select(x => x.Table).ToList();
        }
        foreach (var t in hit) round.Add(t);
        foreach (var t in round) HarvestTable(f, t, now);
        if (first && round.Count > 0)
        {
            f.LastHarvest = now; f.HarvestLog.Add(now);
            if (f.HarvestLog.Count > 200) f.HarvestLog.RemoveRange(0, f.HarvestLog.Count - 200);
        }
        return round.ToList();
    }

    /// <summary>Put a plant in a slot (or clear it with Unknown). A new plant starts growing now.</summary>
    public static void SetSlot(FarmTable t, int i, Rarity r, DateTime now)
    {
        Normalize(t);
        if (t.Slots[i] == r) return;
        t.Slots[i] = r;
        t.PlantedAt[i] = r == Rarity.Unknown ? null : now;
        t.LastRead[i] = null;
    }

    /// <summary>Install (rarity) or remove (Unknown) a boost: 0 UV lamp, 1 pump, 2 fan.</summary>
    public static void SetBoost(FarmTable t, int b, Rarity r)
    {
        Normalize(t);
        t.BoostRarity[b] = r;
        bool on = r != Rarity.Unknown;
        if (b == 0) t.UvLamp = on; else if (b == 1) t.Pump = on; else t.Fan = on;
        t.ModsRead = true;
    }

    public static (double PerHour, double PerCycle) Income(FarmState f, double fenceMult)
    {
        double perHour = 0, perCycle = 0;
        foreach (var t in f.Tables)
        {
            double value = t.Slots.Where(r => r != Rarity.Unknown).Sum(r => f.BagPrice.GetValueOrDefault(r, 0) * f.BagsPerHarvest * fenceMult);
            perCycle += value;
            perHour += value / Cycle(f, t).TotalHours;
        }
        return (perHour, perCycle);
    }

    /// <summary>"12m", "1h 05m", "&lt;1m": a countdown rounded up to the minute.</summary>
    public static string Short(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "0m";
        int min = (int)Math.Ceiling(t.TotalMinutes);
        return min >= 60 ? $"{min / 60}h {min % 60:00}m" : $"{min}m";
    }

    // ------------------------------------------------------------ screen reads

    /// <summary>Bars at or above this count as full: a full bar only says the plant is at least ready.</summary>
    public const double Full = 0.98;
    /// <summary>Learned base grow times outside this range are treated as misreads.</summary>
    public const double MinGrow = 10, MaxGrow = 240;

    /// <summary>
    /// Applies a grow table read: finds the table it belongs to (same plants in the same holes, bars where the timer
    /// says they should be), corrects that table's planted times from the bars and learns the base grow time.
    /// No match: adds a table while there is room, else changes nothing (What = "none").
    /// </summary>
    public static ReadResult ApplyRead(FarmState f, IReadOnlyList<SlotRead> read, DateTime now)
    {
        var obs = new Rarity[SlotCount]; var bar = new double?[SlotCount];
        foreach (var r in read)
            if (r.Slot >= 0 && r.Slot < SlotCount && r.Rarity != Rarity.Unknown && bar[r.Slot] == null) { obs[r.Slot] = r.Rarity; bar[r.Slot] = Math.Clamp(r.Progress, 0, 1); }
        if (bar.All(b => b == null)) return new ReadResult(null, "none", null);

        FarmTable? best = null; int[]? bestMap = null; double bestScore = double.MaxValue; bool bestRestart = false;
        foreach (var t in f.Tables)
        {
            Normalize(t);
            if (Match(f, t, obs, bar, now) is not { } m) continue;
            if (m.Score < bestScore) { best = t; bestMap = m.Map; bestScore = m.Score; bestRestart = m.Restart; }
        }

        if (best == null)
        {
            if (f.Tables.Count >= f.MaxTables) return new ReadResult(null, "none", null);
            int no = 1;
            while (f.Tables.Any(x => x.Name == $"Table {no}")) no++;
            var nt = new FarmTable { Name = $"Table {no}" };
            Normalize(nt);
            for (int i = 0; i < SlotCount; i++) nt.Slots[i] = obs[i];
            f.Tables.Add(nt);
            SetFromBars(f, nt, Enumerable.Range(0, SlotCount).Select(i => bar[i] != null ? i : -1).ToArray(), bar, now);
            Anchor(nt, Enumerable.Range(0, SlotCount).Select(i => bar[i] != null ? i : -1).ToArray(), bar, now);
            return new ReadResult(nt, "new", null);
        }

        var t2 = best; var map = bestMap!;
        if (!t2.Manual)
        {
            // Re-lay the table out as read: each slot's timer and last bar move with its plant.
            var oldAt = t2.PlantedAt.ToList(); var oldLast = t2.LastRead.ToList();
            var newAt = new DateTime?[SlotCount]; var newLast = new double?[SlotCount];
            for (int ts = 0; ts < SlotCount; ts++) if (map[ts] >= 0) { newAt[map[ts]] = oldAt[ts]; newLast[map[ts]] = oldLast[ts]; }
            for (int i = 0; i < SlotCount; i++) { t2.Slots[i] = obs[i]; t2.PlantedAt[i] = obs[i] == Rarity.Unknown ? null : newAt[i]; t2.LastRead[i] = newLast[i]; }
            map = Enumerable.Range(0, SlotCount).Select(i => bar[i] != null ? i : -1).ToArray();
        }

        double? learned = null;
        if (bestRestart) Anchor(t2, map, bar, now);
        else learned = Learn(f, t2, map, bar, now);
        SetFromBars(f, t2, map, bar, now);
        return new ReadResult(t2, bestRestart ? "restarted" : "matched", learned);
    }

    private sealed record MatchInfo(int[] Map, double Score, bool Restart);

    /// <summary>
    /// How well a read fits a table. Map[tableSlot] = read slot (or -1). Same plants in the same holes scores 0, the same
    /// plants in other holes 0.5 (a hand-made layout, or one from before slots were known), one plant different 1.0
    /// (tables not set by hand only, and only when the timer agrees). The timer's error is added on top.
    /// </summary>
    private static MatchInfo? Match(FarmState f, FarmTable t, Rarity[] obs, double?[] bar, DateTime now)
    {
        var map = Enumerable.Repeat(-1, SlotCount).ToArray();
        var usedRead = new bool[SlotCount];
        for (int i = 0; i < SlotCount; i++)
            if (t.Slots[i] != Rarity.Unknown && t.Slots[i] == obs[i]) { map[i] = i; usedRead[i] = true; }
        for (int ts = 0; ts < SlotCount; ts++)
        {
            if (map[ts] >= 0 || t.Slots[ts] == Rarity.Unknown) continue;
            for (int rs = 0; rs < SlotCount; rs++)
                if (!usedRead[rs] && obs[rs] == t.Slots[ts]) { map[ts] = rs; usedRead[rs] = true; break; }
        }
        int tablePlanted = t.Slots.Count(s => s != Rarity.Unknown), readPlanted = obs.Count(s => s != Rarity.Unknown);
        int paired = map.Count(m => m >= 0);
        bool exact = Enumerable.Range(0, SlotCount).All(i => t.Slots[i] == obs[i]);
        bool sameMix = paired == tablePlanted && paired == readPlanted;
        int differ = Math.Max(tablePlanted, readPlanted) - paired;
        double baseScore;
        if (exact) baseScore = 0;
        else if (sameMix) baseScore = 0.5;
        else if (!t.Manual && differ == 1 && Math.Abs(tablePlanted - readPlanted) <= 1) baseScore = 1.0;
        else return null;

        // Timer check over the paired slots.
        var errs = new List<double>(); bool allReady = true, allLow = true;
        for (int ts = 0; ts < SlotCount; ts++)
        {
            if (map[ts] < 0) continue;
            double o = bar[map[ts]]!.Value;
            if (o >= 0.15) allLow = false;
            if (SlotProgress(f, t, ts, now) is not double p) { allReady = false; continue; }
            if (p < Full) allReady = false;
            errs.Add(o >= Full ? (p >= 0.9 ? 0 : 1 - p) : Math.Abs(p - o));
        }
        bool restart = errs.Count > 0 && allReady && allLow;   // was predicted ready, bars back near 0: harvested and replanted
        double err = restart ? 0.1 : errs.Count > 0 ? errs.Average() : 0.3;
        if (baseScore >= 1.0 && (errs.Count == 0 || err > 0.2)) return null;
        return new MatchInfo(map, baseScore + err, restart);
    }

    /// <summary>Planted times from the bars: now minus the grown share of a cycle. A full bar keeps a timer that already says ready.</summary>
    private static void SetFromBars(FarmState f, FarmTable t, int[] map, double?[] bar, DateTime now)
    {
        var cycle = Cycle(f, t);
        for (int ts = 0; ts < SlotCount; ts++)
        {
            if (map[ts] < 0 || bar[map[ts]] is not double p) continue;
            if (p < Full) t.PlantedAt[ts] = now - p * cycle;
            else if (!(t.PlantedAt[ts] is DateTime at && at + cycle <= now)) t.PlantedAt[ts] = now - cycle;
        }
    }

    private static void Anchor(FarmTable t, int[] map, double?[] bar, DateTime now)
    {
        for (int ts = 0; ts < SlotCount; ts++) t.LastRead[ts] = map[ts] >= 0 ? bar[map[ts]] : null;
        t.LastReadAt = now;
    }

    /// <summary>
    /// Base grow time from two reads of the same table at least 3 minutes apart: minutes passed / share of a cycle grown,
    /// times (1 + speed bonus). Blended 70/30 into GrowMinutes (the first measurement is taken as it is).
    /// Returns the measured base minutes, or null when this read could not measure anything.
    /// </summary>
    private static double? Learn(FarmState f, FarmTable t, int[] map, double?[] bar, DateTime now)
    {
        if (t.LastReadAt is not DateTime t0) { Anchor(t, map, bar, now); return null; }
        double minutes = (now - t0).TotalMinutes;
        if (minutes < 3) return null;                                   // too close: keep the older reading to measure a longer stretch
        var gains = new List<double>(); bool reset = false;
        for (int ts = 0; ts < SlotCount; ts++)
        {
            if (map[ts] < 0 || bar[map[ts]] is not double p1 || t.LastRead[ts] is not double p0) continue;
            if (p1 < p0 - 0.03) reset = true;
            if (p0 < Full && p1 < Full) gains.Add(p1 - p0);
        }
        // Bars that went down, nothing comparable, or more than a cycle between reads (both below full): start over from here.
        if (reset || gains.Count == 0 || minutes > Cycle(f, t).TotalMinutes * 1.25) { Anchor(t, map, bar, now); return null; }
        double gain = gains.Average();
        if (gain < 0.05) return null;                                   // barely moved: wait for a longer stretch
        Anchor(t, map, bar, now);
        double measured = minutes / gain * (1 + t.SpeedBonus);
        if (measured < MinGrow || measured > MaxGrow) return null;
        f.GrowMinutes = f.GrowMinutesLearned ? 0.7 * f.GrowMinutes + 0.3 * measured : measured;
        f.GrowMinutesLearned = true;
        return measured;
    }

    // ------------------------------------------------------------ data version 3

    /// <summary>
    /// Version 2 to 3: planted times from the old bars (SeenAt minus grown share of a cycle), boost rarities from the
    /// old on/off flags (Uncommon when unknown), empty tables dropped, at most MaxTables kept (most recently seen),
    /// renamed Table 1..N in their old number order. A typed or learned BaseCycleMinutes becomes GrowMinutes.
    /// </summary>
    public static void Migrate(FarmState f)
    {
        if (f.Version >= 3) return;
        if (f.BaseCycleMinutes.TryGetValue(Rarity.Unknown, out var b) && b >= MinGrow && b <= MaxGrow) f.GrowMinutes = b;
        f.BaseCycleMinutes.Remove(Rarity.Unknown);
        if (f.MaxTables <= 0) f.MaxTables = 6;
        var keep = f.Tables.Where(t => t.Slots.Any(s => s != Rarity.Unknown))
                           .OrderByDescending(t => t.SeenAt ?? DateTime.MinValue).Take(f.MaxTables)
                           .OrderBy(t => NameNumber(t.Name)).ToList();
        int n = 1;
        foreach (var t in keep)
        {
            Normalize(t);
            bool[] on = { t.UvLamp, t.Pump, t.Fan }; bool modsRead = t.ModsRead;
            for (int k = 0; k < 3; k++) SetBoost(t, k, on[k] ? (t.BoostRarity[k] == Rarity.Unknown ? Rarity.Uncommon : t.BoostRarity[k]) : Rarity.Unknown);
            if (t.SeenAt is DateTime seen && t.Progress.Count > 0)
            {
                var cycle = Cycle(f, t);
                // v2 kept one bar per planted slot, in slot order.
                int k = 0;
                for (int i = 0; i < t.Slots.Count && k < t.Progress.Count; i++)
                    if (t.Slots[i] != Rarity.Unknown) t.PlantedAt[i] = seen - Math.Clamp(t.Progress[k++], 0, 1) * cycle;
            }
            t.ModsRead = modsRead;
            t.Name = $"Table {n++}";
            t.Progress = new(); t.SeenAt = null; t.RatePerHour = 0;
        }
        f.Tables = keep;
        f.BaseRatePerHour = 0; f.ReadySeenAfterHarvest = null;
        f.Version = 3;
    }

    private static int NameNumber(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"\d+");
        return m.Success && int.TryParse(m.Value, out var v) ? v : int.MaxValue;
    }
}
