using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

internal static class FarmTests
{
    private const Rarity G = Rarity.Uncommon, P = Rarity.Epic, Y = Rarity.Legendary, E = Rarity.Unknown;

    private static FarmTable Table(string name, params Rarity[] slots)
    {
        var t = new FarmTable { Name = name, Slots = slots.Concat(Enumerable.Repeat(E, 6 - slots.Length)).ToList() };
        FarmTimer.Normalize(t);
        return t;
    }

    private static List<SlotRead> Read(FarmTable layout, double bar) =>
        Enumerable.Range(0, 6).Where(i => layout.Slots[i] != E).Select(i => new SlotRead(i, layout.Slots[i], bar)).ToList();

    private static bool Near(DateTime? a, DateTime b, double seconds = 2) => a is DateTime x && Math.Abs((x - b).TotalSeconds) <= seconds;

    /// <summary>Self-test checks for this area. check(name, ok, got).</summary>
    public static void Run(Store s, Action<string, bool, string> check)
    {
        var t0 = new DateTime(2026, 12, 28, 18, 0, 0);

        // Harvest: every planted slot starts now, empty ones stay empty.
        {
            var f = new FarmState { Version = 3 };
            var a = Table("Table 1", G, G, P); var b = Table("Table 2", Y, E, G);
            f.Tables.AddRange(new[] { a, b });
            FarmTimer.HarvestAll(f, t0);
            bool ok = f.Tables.All(t => Enumerable.Range(0, 6).All(i => t.Slots[i] == E ? t.PlantedAt[i] == null : t.PlantedAt[i] == t0));
            check("farm timer: harvest all starts every planted slot", ok && f.LastHarvest == t0, string.Join(" | ", b.PlantedAt));
        }

        // A harvest noticed on screen: a bar that fills up and goes away. Looks are 0.4 s apart.
        {
            int Count(params double?[] looks) { var w = new HarvestWatch(); int n = 0; for (int i = 0; i < looks.Length; i++) if (w.Feed(looks[i])) n++; return n; }
            double?[] full = { 0.05, 0.13, 0.21, 0.29, 0.37, 0.45, 0.53, 0.61, 0.69, 0.77, 0.85, 0.93 };
            double?[] none = { null, null, null, null };
            check("harvest seen: a full bar counts once", Count(none.Concat(full).Concat(none).ToArray()) == 1, "");
            check("harvest seen: letting go halfway does not count", Count(full.Take(7).Concat(none).ToArray()) == 0, "");
            check("harvest seen: a missed look in the middle is fine", Count(full.Take(5).Append(null).Append(null).Concat(full.Skip(7)).Concat(none).ToArray()) == 1, "");
            check("harvest seen: two tables without a pause are two", Count(full.Concat(full).Concat(none).ToArray()) == 2, Count(full.Concat(full).Concat(none).ToArray()).ToString());
            check("harvest seen: the word without a bar does not count", Count(Enumerable.Repeat<double?>(0, 20).Concat(none).ToArray()) == 0, "");

            check("harvest seen: the word is told from the menu choice", HarvestWatch.IsHarvest(new[] { "HARVEST HARVBST" })
                && !HarvestWatch.IsHarvest(new[] { "Harvest Harvest" }) && !HarvestWatch.IsHarvest(new[] { "SHIPMENTS" }) && !HarvestWatch.IsHarvest(new[] { "NOT READY TO HARV" }), "");

            // The real layout, drawn: small word, bar under it, the table's menu still up.
            var ocr = new Ocr();
            foreach (int h in new[] { 1080, 1440 })
            {
                double u = h / 1080.0;
                var game = new Rectangle(0, 0, h * 16 / 9, h);
                double? See(string word, double bar, bool active)
                {
                    using var scene = new Bitmap(game.Width, game.Height);
                    using (var g = Graphics.FromImage(scene))
                    {
                        g.Clear(Color.FromArgb(46, 34, 52));
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                        using var f = new Font("Arial", (float)(20.5 * u), FontStyle.Bold, GraphicsUnit.Pixel);
                        using var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.ScaleTransform(0.75f, 1);
                        g.DrawString(word, f, Brushes.WhiteSmoke, (float)(game.Width / 2.0 / 0.75), (float)(878.5 * u), mid);
                        g.ResetTransform();
                        g.DrawString("GROW TABLE\nHarvest\nOpen\nModification", f, Brushes.WhiteSmoke, (float)(1090 * u), (float)(620 * u));
                        g.FillRectangle(Brushes.WhiteSmoke, (float)(game.Width / 2.0 - 99 * u), (float)(896 * u), (float)(197 * u * bar), (float)(5 * u));
                    }
                    var r = HarvestWatch.Region(game);
                    using var shot = scene.Clone(r, scene.PixelFormat);
                    return HarvestWatch.Look(ocr, shot, r.Location, game, active).GetAwaiter().GetResult();
                }
                var got = new[] { See("HARVEST", 0.3, false), See("HARVEST", 0.9, true), See("", 0.6, true), See("", 0.6, false), See("Harvest", 0, false), See("", 0, true) };
                check($"harvest seen: read off a {h}p screen", got[0] is > 0.24 and < 0.36 && got[1] is > 0.84 and < 0.96 && got[2] is > 0.54 and < 0.66 && got[3] == null && got[4] == null && got[5] == null,
                    string.Join(" ", got.Select(x => x?.ToString("0.00") ?? "-")));
            }
            using var bmp = new Bitmap(800, 300);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(70, 45, 85));
                g.FillRectangle(new SolidBrush(Color.FromArgb(110, 95, 120)), 231, 145, 338, 8);
                g.FillRectangle(Brushes.White, 231, 145, 203, 8);
            }
            double fill = HarvestWatch.Fill(bmp, new Point(500, 600), new Rectangle(840, 700, 120, 30));
            check("harvest seen: bar read", Math.Abs(fill - 0.6) < 0.04, fill.ToString("0.00"));
        }

        // One message for a visit, 8 seconds after its last harvest, with the count.
        {
            var before = s.Farm.Tables.ToList();
            s.Farm.Tables.Clear(); s.Farm.Tables.Add(Table("Table 1", G)); s.Farm.Tables.Add(Table("Table 2", P));
            var e = new Engine(s, new Ocr());
            var said = new List<string>(); e.Toast += said.Add;
            e.OnHarvestSeen(t0); e.TellHarvest(t0.AddSeconds(6)); int early = said.Count;
            e.OnHarvestSeen(t0.AddSeconds(7)); e.TellHarvest(t0.AddSeconds(9)); e.TellHarvest(t0.AddSeconds(14.5)); int waiting = said.Count;
            e.TellHarvest(t0.AddSeconds(15.1)); e.TellHarvest(t0.AddSeconds(16)); e.TellHarvest(t0.AddSeconds(60));
            check("harvest seen: one message, 8 s after the last harvest, with the count", early == 0 && waiting == 0 && said.Count == 1 && said[0].StartsWith("2 tables harvested, timer started · next ready in "), string.Join(" | ", said));
            e.OnHarvestSeen(t0.AddMinutes(70)); e.TellHarvest(t0.AddMinutes(70).AddSeconds(9));
            check("harvest seen: the next visit counts from one again", said.Count == 2 && said[1].StartsWith("1 table harvested, "), string.Join(" | ", said));
            s.Farm.Tables.Clear(); s.Farm.Tables.AddRange(before);
        }

        // Which tables a noticed harvest restarts: the due ones, not the ones still growing.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 60 };
            var a = Table("Table 1", G, G); var b = Table("Table 2", P); var c = Table("Table 3", G);
            f.Tables.AddRange(new[] { a, b, c });
            FarmTimer.HarvestTable(f, a, t0.AddMinutes(-61)); FarmTimer.HarvestTable(f, b, t0.AddMinutes(-55)); FarmTimer.HarvestTable(f, c, t0.AddMinutes(-20));
            var round = new HashSet<FarmTable>(); var last = DateTime.MinValue;
            var h1 = FarmTimer.HarvestSeen(f, round, last, t0, out bool first1);
            check("harvest seen: due tables start, a growing one is left alone", first1 && h1.Count == 2 && Near(a.PlantedAt[0], t0) && Near(b.PlantedAt[0], t0) && Near(c.PlantedAt[0], t0.AddMinutes(-20)), string.Join(",", h1.Select(x => x.Name)));
            FarmTimer.HarvestSeen(f, round, t0, t0.AddMinutes(1), out bool first2);
            check("harvest seen: same visit moves them to the last harvest", !first2 && Near(a.PlantedAt[1], t0.AddMinutes(1)) && Near(c.PlantedAt[0], t0.AddMinutes(-20)) && f.HarvestLog.Count == 1, f.HarvestLog.Count.ToString());
            var h3 = FarmTimer.HarvestSeen(f, round, t0.AddMinutes(1), t0.AddMinutes(42), out bool first3);
            check("harvest seen: the next visit takes the table that is due then", first3 && h3.Count == 1 && h3[0] == c && Near(a.PlantedAt[0], t0.AddMinutes(1)), string.Join(",", h3.Select(x => x.Name)));

            var g2 = new FarmState { Version = 3, GrowMinutes = 60 };
            var d = Table("Table 1", G); var e2 = Table("Table 2", G); g2.Tables.AddRange(new[] { d, e2 });
            FarmTimer.HarvestTable(g2, d, t0.AddMinutes(-40)); FarmTimer.HarvestTable(g2, e2, t0.AddMinutes(-10));
            var h4 = FarmTimer.HarvestSeen(g2, new(), DateTime.MinValue, t0, out _);
            check("harvest seen: nothing due, the most grown table it is", h4.Count == 1 && h4[0] == d && Near(e2.PlantedAt[0], t0.AddMinutes(-10)), "");
            var u = new FarmState { Version = 3 }; u.Tables.Add(Table("Table 1", G, P));
            check("harvest seen: a table never timed starts", FarmTimer.HarvestSeen(u, new(), DateTime.MinValue, t0, out _).Count == 1 && Near(u.Tables[0].PlantedAt[1], t0), "");
            check("harvest seen: no tables, no crash", FarmTimer.HarvestSeen(new FarmState { Version = 3 }, new(), DateTime.MinValue, t0, out _).Count == 0, "");
        }

        // Ready time with +26% (pump 14 + fan 12): 56 / 1.26 = 44.44 min.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 56 };
            var t = Table("Table 1", G, G, G, G, P, G);
            FarmTimer.SetBoost(t, 1, G); FarmTimer.SetBoost(t, 2, P);
            f.Tables.Add(t);
            FarmTimer.HarvestAll(f, t0);
            var ready = FarmTimer.ReadyAt(f, t);
            check("farm timer: ready time with +26% boosts", Math.Abs(t.SpeedBonus - 0.26) < 1e-9 && Near(ready, t0.AddMinutes(56 / 1.26)), $"{t.SpeedBonus} {ready}");
            check("farm timer: boost rarity and flags kept in step", t.Pump && t.Fan && !t.UvLamp && t.BoostRarity[2] == P && t.BoostRarity[0] == E, string.Join(",", t.BoostRarity));
        }

        // Next ready picks the soonest table, and reads READY (zero) once one is.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 60 };
            var a = Table("Table 1", G, G); var b = Table("Table 2", P);
            f.Tables.AddRange(new[] { a, b });
            FarmTimer.HarvestTable(f, a, t0);
            FarmTimer.HarvestTable(f, b, t0.AddMinutes(-40));
            var left = FarmTimer.NextReady(f, t0);
            var later = FarmTimer.NextReady(f, t0.AddMinutes(30));
            check("farm timer: next ready is the soonest table", left is { } l && Math.Abs(l.TotalMinutes - 20) < 0.05 && later == TimeSpan.Zero, $"{left} {later}");
            check("farm timer: nothing timed means no countdown", FarmTimer.NextReady(new FarmState { Tables = { Table("Table 1", G) } }, t0) == null, "");
        }

        // A read corrects the planted times: bars at 30% on a table thought to be at 10%.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 50 };
            var t = Table("Table 1", G, G, P);
            f.Tables.Add(t);
            FarmTimer.HarvestAll(f, t0.AddMinutes(-5));
            var res = FarmTimer.ApplyRead(f, Read(t, 0.30), t0);
            check("farm read: bars correct the planted times", res.Table == t && res.What == "matched" && Near(t.PlantedAt[0], t0.AddMinutes(-15)) && Near(t.PlantedAt[2], t0.AddMinutes(-15)),
                  $"{res.What} {t.PlantedAt[0]}");
            // A full bar on a slot the timer already calls ready keeps its time.
            var early = t0.AddMinutes(-80); t.PlantedAt[1] = early;
            FarmTimer.ApplyRead(f, new List<SlotRead> { new(0, G, 0.30), new(1, G, 1.0), new(2, P, 0.30) }, t0);
            check("farm read: a full bar keeps a timer that is already ready", t.PlantedAt[1] == early, $"{t.PlantedAt[1]}");
        }

        // Matching by plant per hole: the read goes to the table with the same layout, not the one with the same count.
        {
            var f = new FarmState { Version = 3 };
            var a = Table("Table 1", G, G, G, G, G, G); var b = Table("Table 2", G, G, G, G, P, G);
            f.Tables.AddRange(new[] { a, b });
            FarmTimer.HarvestAll(f, t0.AddMinutes(-10));
            var res = FarmTimer.ApplyRead(f, Read(b, 0.2), t0);
            var res2 = FarmTimer.ApplyRead(f, new List<SlotRead> { new(0, Y, 0.5) }, t0);
            check("farm read: matched by plant per hole", res.Table == b && res2.What == "new" && res2.Table?.Name == "Table 3" && f.Tables.Count == 3,
                  $"{res.Table?.Name} {res2.What} {res2.Table?.Name}");
            // Two tables with the same layout: the timer decides.
            var c = Table("Table 4", Y, Y); var d = Table("Table 5", Y, Y);
            f.Tables.AddRange(new[] { c, d });
            FarmTimer.HarvestTable(f, c, t0.AddMinutes(-40)); FarmTimer.HarvestTable(f, d, t0.AddMinutes(-5));
            double share = 5 / FarmTimer.Cycle(f, d).TotalMinutes;
            var res3 = FarmTimer.ApplyRead(f, Read(d, share + 0.01), t0);
            check("farm read: same layout told apart by the timer", res3.Table == d, res3.Table?.Name ?? "none");
            // Full: no new table, nothing changed.
            var full = new FarmState { Version = 3 };
            for (int i = 1; i <= 6; i++) full.Tables.Add(Table($"Table {i}", G));
            var res4 = FarmTimer.ApplyRead(full, new List<SlotRead> { new(0, Y, 0.5), new(1, Y, 0.5), new(2, P, 0.5) }, t0);
            check("farm read: no match with 6 tables changes nothing", res4.What == "none" && full.Tables.Count == 6 && full.Tables.All(x => x.PlantedAt.All(p => p == null)), res4.What);
        }

        // A table predicted ready that reads near 0 was harvested: that one table restarts.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 40 };
            var t = Table("Table 1", G, G); var other = Table("Table 2", P);
            f.Tables.AddRange(new[] { t, other });
            FarmTimer.HarvestAll(f, t0.AddHours(-2));
            var res = FarmTimer.ApplyRead(f, Read(t, 0.02), t0);
            check("farm read: bars back at 0 restart just that table", res.What == "restarted" && Near(t.PlantedAt[0], t0.AddMinutes(-0.8)) && other.PlantedAt[0] == t0.AddHours(-2),
                  $"{res.What} {t.PlantedAt[0]}");
        }

        // Manual table: a read never changes its plants or boosts, only the times of slots whose plant matches.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 50 };
            var t = Table("Table 1", G, P, G);
            t.Manual = true;
            FarmTimer.SetBoost(t, 0, Y);
            f.Tables.Add(t);
            // Same plants, other holes (the editor layout is not exact): matched by colour, layout kept.
            var res = FarmTimer.ApplyRead(f, new List<SlotRead> { new(0, P, 0.4), new(3, G, 0.4), new(4, G, 0.4) }, t0);
            var cyc = FarmTimer.Cycle(f, t);
            check("farm read: manual table keeps its layout", res.Table == t && t.Slots.Take(3).SequenceEqual(new[] { G, P, G }) && t.Slots.Skip(3).All(x => x == E)
                  && Near(t.PlantedAt[1], t0 - 0.4 * cyc) && Near(t.PlantedAt[0], t0 - 0.4 * cyc), $"{res.What} {string.Join(",", t.Slots)}");
            check("farm read: manual table boosts untouched by a read", t.BoostRarity[0] == Y && t.UvLamp, string.Join(",", t.BoostRarity));
            // The Modify screen read goes through ApplyBoosts only for tables not set by hand (the engine checks Manual);
            // on a normal table it installs the tiles with their rarity.
            var n = Table("Table 2", G);
            FarmLogic.ApplyBoosts(n, new List<BoostTile> { new(false, Rarity.Common, Rectangle.Empty), new(true, P, Rectangle.Empty), new(true, G, Rectangle.Empty) });
            check("farm boosts: modify tiles set rarity per slot", n.BoostRarity.SequenceEqual(new[] { E, P, G }) && !n.UvLamp && n.Pump && n.Fan, string.Join(",", n.BoostRarity));
        }

        // Learning the base grow time from two reads.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 56 };
            var t = Table("Table 1", G, G, G);
            FarmTimer.SetBoost(t, 1, G); FarmTimer.SetBoost(t, 2, G);  // +26%
            f.Tables.Add(t);
            FarmTimer.ApplyRead(f, Read(t, 0.20), t0);
            // 10 minutes later the bars rose by 0.25: 40 min a cycle at +26%, so 50.4 min with no boosts.
            var r1 = FarmTimer.ApplyRead(f, Read(t, 0.45), t0.AddMinutes(10));
            check("farm learn: first measurement taken as it is", r1.LearnedMinutes is double m && Math.Abs(m - 50.4) < 0.01 && Math.Abs(f.GrowMinutes - 50.4) < 0.01 && f.GrowMinutesLearned,
                  $"{r1.LearnedMinutes} {f.GrowMinutes}");
            // Next one measures 60.48 base: blended 70/30.
            var r2 = FarmTimer.ApplyRead(f, Read(t, 0.45 + 10 / (60.48 / 1.26)), t0.AddMinutes(20));
            check("farm learn: later measurements blended 70/30", Math.Abs(f.GrowMinutes - (0.7 * 50.4 + 0.3 * 60.48)) < 0.05, $"{r2.LearnedMinutes} {f.GrowMinutes}");
            // Too soon (under 3 min) and wild values change nothing.
            double before = f.GrowMinutes;
            FarmTimer.ApplyRead(f, Read(t, 0.80), t0.AddMinutes(21));
            var wild = new FarmState { Version = 3, GrowMinutes = 56 };
            var w = Table("Table 1", G); wild.Tables.Add(w);
            FarmTimer.ApplyRead(wild, Read(w, 0.10), t0);
            var rw = FarmTimer.ApplyRead(wild, Read(w, 0.90), t0.AddMinutes(4));   // 80% in 4 min: 5 min a cycle
            check("farm learn: too-soon and wild reads ignored", Math.Abs(f.GrowMinutes - before) < 1e-9 && rw.LearnedMinutes == null && wild.GrowMinutes == 56 && !wild.GrowMinutesLearned,
                  $"{f.GrowMinutes} {rw.LearnedMinutes} {wild.GrowMinutes}");
        }

        // Migration from a version 2 farm.
        {
            var seen = t0.AddMinutes(-10);
            var f = new FarmState { Version = 2, BaseRatePerHour = 1.2 };
            f.Tables.Add(new FarmTable { Name = "Table 3", Slots = new() { G, G, G, E, E, E }, Pump = true, Fan = true, ModsRead = true, Progress = new() { 1, 0.5, 0.25 }, SeenAt = seen });
            f.Tables.Add(new FarmTable { Name = "Table 1", Slots = new() { G, P, E, E, E, E }, Progress = new() { 0.5, 0.5 }, SeenAt = seen.AddMinutes(-1) });
            f.Tables.Add(new FarmTable { Name = "Table 2", Slots = new() { E, E, E, E, E, E }, Progress = new(), SeenAt = seen });
            for (int i = 4; i <= 9; i++) f.Tables.Add(new FarmTable { Name = $"Table {i}", Slots = new() { Y, E, E, E, E, E }, Progress = new() { 0.1 }, SeenAt = seen.AddHours(-i) });
            FarmTimer.Migrate(f);
            var a = f.Tables.FirstOrDefault(x => x.Slots[1] == P); var b = f.Tables.FirstOrDefault(x => x.Pump);
            double cb = 56 / 1.26;
            bool ok = f.Version == 3 && f.Tables.Count == 6 && f.Tables.Select(x => x.Name).SequenceEqual(Enumerable.Range(1, 6).Select(i => $"Table {i}"))
                      && a?.Name == "Table 1" && b?.Name == "Table 2"
                      && b.BoostRarity.SequenceEqual(new[] { E, G, G }) && Near(b.PlantedAt[1], seen.AddMinutes(-0.5 * cb)) && Near(b.PlantedAt[0], seen.AddMinutes(-cb)) && b.PlantedAt[3] == null
                      && f.Tables.All(x => x.Planted > 0) && f.Tables.All(x => x.Progress.Count == 0 && x.SeenAt == null) && f.BaseRatePerHour == 0;
            check("farm migrate: v2 bars become planted times", ok, string.Join(" | ", f.Tables.Select(x => $"{x.Name}:{string.Join(",", x.Slots)}")));
        }

        // Income: 6 green, no boosts, 56 min, 3 bags at $4,000.
        {
            var f = new FarmState { Version = 3, GrowMinutes = 56 };
            f.Tables.Add(Table("Table 1", G, G, G, G, G, G));
            var (ph, pc) = FarmTimer.Income(f, 1.0);
            check("farm income per hour", pc == 72000 && Math.Abs(ph - 72000 / (56 / 60.0)) < 1, $"{pc} {ph:0}");
        }

        // Slot holes from button positions (2000x1125 grow table screenshot: buttons 158 px apart, panel at 613,183).
        {
            double ui = 1125 / 1080.0;
            var bounds = new Rectangle(613, 183, 546, 942);
            var boxes = new List<Rectangle>();
            foreach (var top in new[] { 324, 483 }) foreach (var left in new[] { 696, 854, 1012 }) boxes.Add(new Rectangle(left, top, 40, 22));
            var withBounds = boxes.Select(b => FarmLogic.SlotIndex(b, bounds, boxes, ui)).ToList();
            var lone = FarmLogic.SlotIndex(boxes[5], bounds, new List<Rectangle> { boxes[5] }, ui);
            var noBounds = boxes.Select(b => FarmLogic.SlotIndex(b, Rectangle.Empty, boxes, ui)).ToList();
            check("farm slots: hole index from the grid", withBounds.SequenceEqual(Enumerable.Range(0, 6)) && lone == 5 && noBounds.SequenceEqual(Enumerable.Range(0, 6)),
                  $"{string.Join(",", withBounds)} lone={lone}");
        }

        check("farm short time", FarmTimer.Short(TimeSpan.FromMinutes(11.2)) == "12m" && FarmTimer.Short(TimeSpan.FromMinutes(65)) == "1h 05m", FarmTimer.Short(TimeSpan.FromMinutes(11.2)));
    }
}
