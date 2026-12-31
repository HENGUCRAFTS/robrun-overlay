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

    /// <summary>Not even with every boost can a plant be ready sooner than this share of the grow time without boosts.</summary>
    private const double Soonest = 0.6;

    /// <summary>Has this slot grown long enough that it could be ready by now, whatever boosts the table has? Never timed: could be.</summary>
    private static bool CouldBeReady(FarmState f, FarmTable t, int i, DateTime now) =>
        t.Slots[i] != Rarity.Unknown && (t.PlantedAt[i] is not DateTime at || now - at >= TimeSpan.FromMinutes(Math.Min(Soonest * BaseMinutes(f), Due * Cycle(f, t).TotalMinutes)));

    /// <summary>Time grown as a share of the table's cycle, over 1 when overdue. Null when nothing on it is timed.</summary>
    private static double? Grown(FarmState f, FarmTable t, DateTime now) =>
        Enumerable.Range(0, SlotCount).Where(i => t.Slots[i] != Rarity.Unknown && t.PlantedAt[i] != null).Select(i => (double?)((now - t.PlantedAt[i]!.Value) / Cycle(f, t))).DefaultIfEmpty(null).Max();

    /// <summary>
    /// A harvest was seen on screen, but not at which table. One bar is one table, so exactly one starts over: the one
    /// just looked at when it is ready (<paramref name="near"/>), else the most overdue, else the one that could be ready
    /// soonest. A guess can be put right later, see <see cref="CheckRound"/>. Null when no table can have been ready:
    /// it was one the overlay does not know. <paramref name="first"/> is true for the first harvest of a visit.
    /// </summary>
    public static FarmTable? HarvestSeen(FarmState f, HarvestRound round, DateTime now, out bool first, FarmTable? near = null)
    {
        first = now - round.Last > Round;
        if (first) { round.Guesses.Clear(); round.NotThese.Clear(); round.Count = 0; }
        round.Last = now; round.Count++;
        f.MostHarvests = Math.Min(f.MaxTables, Math.Max(f.MostHarvests, round.Count));
        round.Guesses.RemoveAll(g => !f.Tables.Contains(g.Table));
        var hit = Pick(f, round, now, near, round.Guesses.Count == 0);
        if (hit != null) Start(f, round, hit, now);
        if (first && hit != null)
        {
            f.LastHarvest = now; f.HarvestLog.Add(now);
            if (f.HarvestLog.Count > 200) f.HarvestLog.RemoveRange(0, f.HarvestLog.Count - 200);
        }
        return hit;
    }

    private static FarmTable? Pick(FarmState f, HarvestRound round, DateTime now, FarmTable? near, bool any)
    {
        foreach (var t in f.Tables) Normalize(t);
        var rest = f.Tables.Where(t => t.Planted > 0 && round.Guesses.All(g => g.Table != t)).Select(t => (Table: t, Grown: Grown(f, t, now))).ToList();
        var can = rest.Where(x => Enumerable.Range(0, SlotCount).Any(i => CouldBeReady(f, x.Table, i, now))).ToList();
        if (near != null && can.Any(x => x.Table == near && x.Grown is null or >= 0.97)) return near;
        var due = can.Where(x => x.Grown >= Due).OrderByDescending(x => x.Grown).ToList();
        if (due.Count > 0) return due[0].Table;
        if (can.Count > 0) return can.OrderByDescending(x => x.Grown ?? 9).First().Table;
        // Nothing can be ready, but something was harvested: the timer was far off. The most grown table it is.
        return any ? rest.OrderByDescending(x => x.Grown).Select(x => x.Table).FirstOrDefault() : null;
    }

    /// <summary>Starts a table over. Plants put in too recently to be ready stay as they are: a harvest leaves them.</summary>
    private static void Start(FarmState f, HarvestRound round, FarmTable t, DateTime at, bool sure = false)
    {
        round.Guesses.Add(new HarvestGuess(t, t.PlantedAt.ToList(), at) { Sure = sure });
        var ripe = Enumerable.Range(0, SlotCount).Where(i => CouldBeReady(f, t, i, at)).ToList();
        if (ripe.Count == 0) { HarvestTable(f, t, at); return; }
        foreach (int i in ripe) t.PlantedAt[i] = at;
        for (int i = 0; i < t.LastRead.Count; i++) t.LastRead[i] = null;
        t.LastReadAt = null;
    }

    /// <summary>
    /// A grow table opened during a visit shows whether the right table was started. Still nearly grown: it was not this
    /// one, so the harvest goes to the next best. Started over although another was picked: that one gets its time back.
    /// Returns what was put right, for the log.
    /// </summary>
    public static string? CheckRound(FarmState f, HarvestRound round, ReadResult res, IReadOnlyList<SlotRead> read, DateTime now)
    {
        if (res.Table is not { } t || read.Count == 0 || now - round.Last > Round || round.Guesses.Count == 0) return null;
        if (round.Guesses.FirstOrDefault(g => g.Table == t) is { } mine)
        {
            double since = (now - mine.At) / Cycle(f, t);
            if (read.Any(r => r.Progress <= since + 0.08)) { mine.Sure = true; return null; }
            if (read.Any(r => r.Progress <= since + 0.15)) return null;
            round.Guesses.Remove(mine); round.NotThese.Add(t);
            var next = f.Tables.Where(x => !round.NotThese.Contains(x)).ToList() is { Count: > 0 } left ? PickFrom(f, round, left, mine.At) : null;
            if (next != null) Start(f, round, next, mine.At);
            return $"{t.Name} was not harvested" + (next != null ? $", {next.Name} was" : "");
        }
        if (res.What != "restarted") return null;
        // Harvested, but another table was picked for it.
        var wrong = round.Guesses.Count >= round.Count ? round.Guesses.LastOrDefault(g => !g.Sure) : null;
        if (wrong != null)
        {
            for (int i = 0; i < SlotCount; i++) if (wrong.Table.Slots[i] != Rarity.Unknown) wrong.Table.PlantedAt[i] = wrong.Before[i];
            round.Guesses.Remove(wrong);
        }
        round.Guesses.Add(new HarvestGuess(t, t.PlantedAt.ToList(), round.Last) { Sure = true });
        return wrong == null ? null : $"{t.Name} was harvested, not {wrong.Table.Name}";
    }

    private static FarmTable? PickFrom(FarmState f, HarvestRound round, List<FarmTable> tables, DateTime at) =>
        Pick(new FarmState { Tables = tables, GrowMinutes = f.GrowMinutes, BaseCycleMinutes = f.BaseCycleMinutes }, round, at, null, false);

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

    /// <summary>A table read this recently, with nothing covered, still looks the same: plants only change while its screen is open.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Applies a grow table read: finds the table it belongs to, takes over its plants and corrects its planted times
    /// from the bars. <paramref name="whole"/> is false when something (an item box, the mouse) may hide plants: then
    /// only what was seen counts, and nothing is added or removed. <paramref name="held"/> is the table whose screen has
    /// been open since the last read: it is that one, whatever was planted or taken. Only a whole read that fits no
    /// table adds one. What = "none" when it could not be told.
    /// </summary>
    public static ReadResult ApplyRead(FarmState f, IReadOnlyList<SlotRead> read, DateTime now, bool whole = true, FarmTable? held = null)
    {
        var obs = new Rarity[SlotCount]; var bar = new double?[SlotCount];
        foreach (var r in read)
            if (r.Slot >= 0 && r.Slot < SlotCount && r.Rarity != Rarity.Unknown && bar[r.Slot] == null) { obs[r.Slot] = r.Rarity; bar[r.Slot] = Math.Clamp(r.Progress, 0, 1); }
        if (bar.All(b => b == null)) return new ReadResult(null, "none", null);
        foreach (var t in f.Tables) Normalize(t);

        FarmTable? best; Likeness? like;
        if (held != null && f.Tables.Contains(held)) { best = held; like = Compare(f, held, obs, bar, whole, now); }
        else
        {
            var fits = f.Tables.Select(t => (Table: t, Like: Compare(f, t, obs, bar, whole, now))).Where(x => Fits(f, x.Table, x.Like, whole, now)).OrderBy(x => x.Like.Score).ToList();
            // Half a look that suits two tables equally well says nothing.
            if (!whole && fits.Count > 1 && fits[1].Like.Score - fits[0].Like.Score < 0.05) fits.Clear();
            best = fits.Count > 0 ? fits[0].Table : null; like = fits.Count > 0 ? fits[0].Like : null;
        }

        var straight = Enumerable.Range(0, SlotCount).Select(i => bar[i] != null ? i : -1).ToArray();
        if (best == null || like == null)
        {
            if (!whole || f.Tables.Count >= f.MaxTables) return new ReadResult(null, "none", null);
            int no = 1;
            while (f.Tables.Any(x => x.Name == $"Table {no}")) no++;
            var nt = new FarmTable { Name = $"Table {no}" };
            Normalize(nt);
            for (int i = 0; i < SlotCount; i++) nt.Slots[i] = obs[i];
            int at = f.Tables.FindIndex(x => NameNumber(x.Name) > no);
            f.Tables.Insert(at < 0 ? f.Tables.Count : at, nt);
            SetFromBars(f, nt, straight, bar, now);
            Anchor(nt, straight, bar, now);
            nt.SettledAt = now;
            return new ReadResult(nt, "new", null);
        }

        var map = like.Map;
        if (whole)
        {
            // The game's own screen is right: take the plants over as read. Each plant's timer and last bar move with it.
            var oldAt = best.PlantedAt.ToList(); var oldLast = best.LastRead.ToList();
            var newAt = new DateTime?[SlotCount]; var newLast = new double?[SlotCount];
            for (int ts = 0; ts < SlotCount; ts++) if (map[ts] >= 0) { newAt[map[ts]] = oldAt[ts]; newLast[map[ts]] = oldLast[ts]; }
            for (int i = 0; i < SlotCount; i++) { best.Slots[i] = obs[i]; best.PlantedAt[i] = newAt[i]; best.LastRead[i] = newLast[i]; }
            best.Manual = false;
            map = straight;
        }
        best.SettledAt = whole ? now : null;

        double? learned = null;
        if (like.Restart) Anchor(best, map, bar, now);
        else learned = Learn(f, best, map, bar, now);
        SetFromBars(f, best, map, bar, now);
        return new ReadResult(best, like.Restart ? "restarted" : "matched", learned);
    }

    /// <summary>Map[tableSlot] = read slot (or -1). Differ = holes that do not agree. Error = how far the bars are from the timer (null: not timed).</summary>
    private sealed record Likeness(int[] Map, int Paired, int Differ, double? Error, bool Restart)
    {
        public double Score => Differ * 0.35 + (Restart ? 0.1 : Math.Min(Error ?? 0.3, 0.5));
        public bool OnTime => Restart || Error <= 0.12;
    }

    private static Likeness Compare(FarmState f, FarmTable t, Rarity[] obs, double?[] bar, bool whole, DateTime now)
    {
        var map = Enumerable.Range(0, SlotCount).Select(i => t.Slots[i] != Rarity.Unknown && t.Slots[i] == obs[i] ? i : -1).ToArray();
        int differ = Enumerable.Range(0, SlotCount).Count(i => t.Slots[i] != obs[i] && (whole || obs[i] != Rarity.Unknown));
        if (differ > 0 && whole)
        {
            // The same plants in other holes. A table laid out by hand does not have to match hole by hole.
            var loose = map.ToArray();
            for (int ts = 0; ts < SlotCount; ts++)
                if (loose[ts] < 0 && t.Slots[ts] != Rarity.Unknown)
                    loose[ts] = Enumerable.Range(0, SlotCount).Where(rs => obs[rs] == t.Slots[ts] && !loose.Contains(rs)).DefaultIfEmpty(-1).First();
            int mix = Math.Max(t.Planted, obs.Count(o => o != Rarity.Unknown)) - loose.Count(m => m >= 0);
            if (t.Manual && mix < differ || mix == 0) { map = loose; differ = t.Manual ? mix : 1; }
        }

        var errs = new List<double>(); bool couldBe = true, low = true;
        for (int ts = 0; ts < SlotCount; ts++)
        {
            if (map[ts] < 0) continue;
            double o = bar[map[ts]]!.Value;
            if (o >= 0.15) low = false;
            if (SlotProgress(f, t, ts, now) is not double p) { couldBe = false; continue; }
            if (!CouldBeReady(f, t, ts, now)) couldBe = false;
            errs.Add(o >= Full ? (p >= 0.9 ? 0 : 1 - p) : Math.Abs(p - o));
        }
        double? error = errs.Count > 0 ? errs.Average() : null;
        // Long enough since the start to have been ready, and the bars are back near 0: harvested.
        bool restart = errs.Count > 0 && couldBe && low && error > 0.12;
        return new Likeness(map, map.Count(m => m >= 0), differ, error, restart);
    }

    /// <summary>
    /// Can this read be that table? One seen in full a moment ago has the same plants, and bars where they should be. For
    /// the rest, a plant or two may have been swapped unseen; more only when no further table is expected.
    /// </summary>
    private static bool Fits(FarmState f, FarmTable t, Likeness like, bool whole, DateTime now)
    {
        if (like.Paired == 0) return false;
        if (!whole) return like.Differ == 0 && (like.OnTime || like.Error == null && f.Tables.Count == 1);
        bool all = f.MostHarvests > 0 && f.Tables.Count >= f.MostHarvests;     // as many as were ever harvested in one visit
        if (t.SettledAt is DateTime s && now - s < Fresh) return like.Differ <= (all ? 1 : 0) && (like.OnTime || like.Error == null);
        return like.Differ <= 1 || like.OnTime && like.Differ <= (all ? 3 : 2) && like.Paired >= 2;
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
        // Boosts never read: a table that grows faster than expected has some, which says nothing about the grow time itself.
        if (f.GrowMinutesLearned && !t.ModsRead && Math.Abs(measured / f.GrowMinutes - 1) > 0.08) return null;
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

    /// <summary>
    /// Version 3 to 4: version 3 could make a table out of one or two plants when an item box covered the rest. Those
    /// left-overs go; a real one comes back the next time it is opened. What stays is taken as all the tables there are.
    /// </summary>
    public static void Tidy(FarmState f)
    {
        if (f.Version >= 4) return;
        var keep = f.Tables.Where(t => t.Manual || t.Planted > 2).ToList();
        if (keep.Count > 0) f.Tables = keep;
        f.Tables = f.Tables.OrderBy(t => NameNumber(t.Name)).ToList();
        f.MostHarvests = f.Tables.Count;
        f.Version = 4;
    }

    private static int NameNumber(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"\d+");
        return m.Success && int.TryParse(m.Value, out var v) ? v : int.MaxValue;
    }
}

/// <summary>One harvest and the table it was given to. Before = its planted times, to give back when it was another one.</summary>
public sealed record HarvestGuess(FarmTable Table, List<DateTime?> Before, DateTime At) { public bool Sure { get; set; } }

/// <summary>The harvests of one visit to the farm.</summary>
public sealed class HarvestRound
{
    public List<HarvestGuess> Guesses { get; } = new();
    public HashSet<FarmTable> NotThese { get; } = new();
    public DateTime Last { get; set; } = DateTime.MinValue;
    public int Count { get; set; }
}
