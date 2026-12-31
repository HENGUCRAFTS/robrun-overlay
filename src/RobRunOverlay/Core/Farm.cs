using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;

namespace RobRunOverlay.Core;

public sealed record GrowPlant(Rarity Rarity, double Progress, Rectangle Box);
public sealed record BoostTile(bool Installed, Rarity Rarity, Rectangle Box);

/// <summary>
/// Weed farm: reads the grow table and Modify screens from pixels, recognises the farm room by its purple
/// grow lights, and turns the plants it reads into slot reads for <see cref="FarmTimer"/>.
/// Pure logic, testable on screenshots.
/// </summary>
public static class FarmLogic
{
    // ---------------------------------------------------------------- the room

    /// <summary>Share of the scene lit by the farm's purple grow lights. The farm room scores about 0.29, the stairs and the rest of the hideout under 0.01.</summary>
    public static double PurpleShare(Bitmap b) => PurpleShare(b, 0, b.Height);

    /// <summary>
    /// The grow lights colour the whole room: ceiling, walls and floor. A purple evening sky, a neon sign or a painted
    /// wall fills only a part of the view. Top, middle and bottom each need some.
    /// </summary>
    public static bool GrowLight(Bitmap b, out string shares)
    {
        double all = PurpleShare(b), least = 1;
        shares = $"{all:0.00}";
        for (int i = 0; i < 3; i++) { double part = PurpleShare(b, b.Height * i / 3, b.Height * (i + 1) / 3); shares += $" {part:0.00}"; least = Math.Min(least, part); }
        return all >= PurpleThreshold && least >= PurpleThreshold / 2;
    }

    private static double PurpleShare(Bitmap b, int top, int bottom)
    {
        int n = 0, p = 0;
        for (int y = top; y < bottom; y += 12)
            for (int x = 0; x < b.Width; x += 12)
            {
                var c = b.GetPixel(x, y);
                n++;
                float max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255f, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255f;
                if (max < 0.18f || max - min < 0.22f * max) continue;
                float h = c.GetHue();
                if (h >= 260 && h <= 330) p++;
            }
        return n == 0 ? 0 : (double)p / n;
    }

    public const double PurpleThreshold = 0.14;   // farm room 0.28, close to a table 0.19, other places up to 0.08

    // ---------------------------------------------------------------- grow table screen

    /// <summary>The TAKE buttons under each plant; text may come from the raw read or the heading re-read.</summary>
    public static List<Rectangle> TakeButtons(IEnumerable<OcrLine> lines, IEnumerable<(string Header, Rectangle Box)> headers)
    {
        var boxes = lines.Where(l => Regex.IsMatch(l.Upper.Trim(), @"^TAK[EF]$")).Select(l => l.Box)
                         .Concat(headers.Where(h => h.Header.Trim().ToUpperInvariant() == "TAKE").Select(h => h.Box)).ToList();
        var outList = new List<Rectangle>();
        foreach (var b in boxes) if (!outList.Any(o => o.IntersectsWith(b))) outList.Add(b);
        return outList.OrderBy(b => b.Top / 40).ThenBy(b => b.Left).ToList();
    }

    public static bool IsGrowScreen(IEnumerable<OcrLine> lines, IEnumerable<(string Header, Rectangle Box)> headers) =>
        headers.Any(h => Regex.IsMatch(h.Header.ToUpperInvariant(), @"GROW\s*TABLE")) || lines.Any(l => Regex.IsMatch(l.Upper, @"GROW\s*TABLE"));

    /// <summary>
    /// For each TAKE button: the plant's rarity from the slot's background colour and its growth from the thin bar
    /// just above the button (white fill on a grey track).
    /// </summary>
    /// <summary>The grow table panel: right of its header's left edge, below the header, left of the BAG panel.</summary>
    public static Rectangle GrowBounds(IEnumerable<(string Header, Rectangle Box)> headers, int screenRight, int screenBottom)
    {
        var hs = headers.ToList();
        var grow = hs.Where(h => Regex.IsMatch(h.Header.ToUpperInvariant(), @"GROW\s*TABLE")).Select(h => h.Box).FirstOrDefault();
        if (grow == Rectangle.Empty) return Rectangle.Empty;
        int bag = hs.Where(h => h.Header.Trim().ToUpperInvariant() == "BAG" && h.Box.Left > grow.Left).Select(h => h.Box.Left).DefaultIfEmpty(screenRight).Min();
        return Rectangle.FromLTRB(grow.Left - grow.Height, grow.Bottom, bag, screenBottom);
    }

    /// <summary>The six holes: 3 x 2 cells of 152 px at 1080p, just under the heading.</summary>
    public static Rectangle PlantArea(Rectangle bounds, double ui) => new(bounds.Left, bounds.Top, (int)(490 * ui), (int)(325 * ui));

    public static List<GrowPlant> ReadPlants(List<Rectangle> takes, Bitmap shot, Point origin, double ui, Rectangle bounds = default)
    {
        var list = new List<GrowPlant>();
        if (takes.Count == 0) return list;
        // OCR does not always catch every TAKE button, so probe the whole 3 x 2 grid of plant slots
        // (152 px apart at 1080p) from the buttons it did catch; a slot is planted if it has a growth bar.
        int pitch = (int)Math.Round(152 * ui);
        int cx0 = takes.Min(b => b.Left + b.Width / 2), top0 = takes.Min(b => b.Top);
        int w = takes[0].Width, h = takes[0].Height;
        var cells = new List<Rectangle>();
        // With the panel known, look on every side of the buttons found (the top-left one may be the missing one).
        bool bounded = bounds != Rectangle.Empty;
        for (int row = bounded ? -1 : 0; row < 2; row++)
            for (int col = bounded ? -2 : 0; col < 3; col++)
            {
                int cx = cx0 + col * pitch, top = top0 + row * pitch;
                if (bounded && (cx - pitch / 2 < bounds.Left || cx + pitch / 2 > bounds.Right || top - pitch * 3 / 4 < bounds.Top || top > bounds.Bottom)) continue;
                var real = takes.FirstOrDefault(b => Math.Abs(b.Left + b.Width / 2 - cx) < pitch / 3 && Math.Abs(b.Top - top) < pitch / 3);
                cells.Add(real != Rectangle.Empty ? real : new Rectangle(cx - w / 2, top, w, h));
            }
        foreach (var t in cells)
        {
            int cx = t.Left + t.Width / 2 - origin.X, top = t.Top - origin.Y;
            double? best = null; int bestRun = 0;
            // The bar is a thin line. Under the mouse the button turns as grey as the bar's track and is just as wide, so
            // whatever is tall, or still part of the button the search starts in, is not the bar.
            int tall = 0; double? inRun = null; int inLen = 0; bool button = true;
            void Close() { if (inRun != null && !button && tall <= 9 * ui && inLen > bestRun) { best = inRun; bestRun = inLen; } tall = 0; inRun = null; inLen = 0; button = false; }
            int half = (int)(80 * ui);
            for (int y = top - 2; y > top - 45 * ui && y > 0; y--)
            {
                if (y >= shot.Height) continue;
                // Longest run of bar pixels (fill or track) along this row. The anti-aliased edge between fill and
                // track can be a pixel or two of neither, so short gaps do not end a run.
                int runStart = -1, lastBar = -10, bestStart = 0, bestLen = 0;
                int x0 = Math.Max(0, cx - half), x1 = Math.Min(shot.Width - 1, cx + half);
                var kinds = new int[x1 - x0 + 1];
                for (int x = x0; x <= x1; x++) kinds[x - x0] = Kind(shot.GetPixel(x, y));
                for (int x = x0; x <= x1 + 4; x++)
                {
                    bool bar = x <= x1 && kinds[x - x0] != 0;
                    if (bar) { if (runStart < 0) runStart = x; lastBar = x; }
                    else if (runStart >= 0 && x - lastBar > 3)
                    {
                        if (lastBar - runStart + 1 > bestLen) { bestLen = lastBar - runStart + 1; bestStart = runStart; }
                        runStart = -1;
                    }
                }
                // Less than the full width: something covers part of it, and the share would be wrong.
                if (bestLen < 124 * ui) { Close(); continue; }
                tall++;
                if (bestLen <= inLen) continue;
                int fill = 0;
                for (int x = bestStart; x < bestStart + bestLen; x++) if (kinds[x - x0] == 2) fill++;
                inLen = bestLen; inRun = Math.Round((double)fill / bestLen, 3);
            }
            Close();
            if (best is not double prog) continue;
            // The slot colour fades in towards the bottom: sample just above the bar, left of the plant.
            var bgAt = new Point(Math.Clamp(cx - (int)(66 * ui), 0, shot.Width - 1), Math.Clamp(top - (int)(32 * ui), 0, shot.Height - 1));
            var rarity = ScreenReader.ClassifyRarity(ScreenReader.Average(shot, bgAt, 2));
            if (rarity == Rarity.Common || rarity == Rarity.Unknown) rarity = Rarity.Uncommon;   // dark green reads as grey on some screens
            list.Add(new GrowPlant(rarity, prog >= 0.985 ? 1.0 : prog, t));
        }
        return list.OrderBy(p => p.Box.Top / Math.Max(1, pitch / 2)).ThenBy(p => p.Box.Left).Take(6).ToList();
    }

    /// <summary>0 = not part of a bar, 1 = grey track, 2 = white fill.</summary>
    private static int Kind(Color c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), avg = (c.R + c.G + c.B) / 3;
        if (max - min > 0.16 * max + 6) return 0;
        if (avg > 185) return 2;
        if (avg >= 95 && avg <= 128) return 1;
        return 0;
    }

    // ---------------------------------------------------------------- Modify screen

    public static OcrLine? BoostCaption(IEnumerable<OcrLine> lines) => lines.FirstOrDefault(l => Regex.IsMatch(l.Upper, @"SPEED\s*BOOST"));

    /// <summary>On the Modify screen that caption stands right under the GROW TABLE title. An item box about a fan or lamp can have both words too.</summary>
    public static bool UnderTitle(OcrLine caption, IEnumerable<OcrLine> lines, IEnumerable<(string Header, Rectangle Box)> headers, double ui) =>
        headers.Concat(lines.Select(l => (Header: l.Text, l.Box))).Any(h => Regex.IsMatch(h.Header.ToUpperInvariant(), @"^\W*GROW\s*TABLE\W*$")
            && Math.Abs(caption.Box.Left - h.Box.Left) < 30 * ui && caption.Box.Top - h.Box.Top is var d && d > 25 * ui && d < 65 * ui);

    /// <summary>The three boost slots under "Process speed boost": UV lamp, water pump, fan (the order the game draws them).</summary>
    public static List<BoostTile> ReadBoosts(OcrLine caption, Bitmap shot, Point origin, double ui)
    {
        var tiles = new List<BoostTile>();
        int size = (int)(145 * ui), pitch = (int)(152 * ui);
        for (int k = 0; k < 3; k++)
        {
            var r = new Rectangle(caption.Box.Left + k * pitch, caption.Box.Bottom + (int)(12 * ui), size, size);
            var local = new Rectangle(r.X - origin.X, r.Y - origin.Y, r.Width, r.Height);
            if (local.Right > shot.Width || local.Bottom > shot.Height || local.X < 0 || local.Y < 0) break;
            // Tiles fade to their rarity colour at the bottom. A grey tile is an empty slot showing a greyed-out
            // picture of what goes there; an installed boost sits on its rarity colour.
            var bg = ScreenReader.Average(shot, new Point(local.X + (int)(10 * ui), local.Bottom - (int)(12 * ui)), 3);
            var rar = ScreenReader.ClassifyRarity(bg);
            bool installed = rar is Rarity.Uncommon or Rarity.Rare or Rarity.Epic or Rarity.Legendary;
            tiles.Add(new BoostTile(installed, rar, r));
        }
        return tiles;
    }

    /// <summary>Puts the Modify screen's three tiles on a table: installed tiles with their rarity, empty ones removed.</summary>
    public static void ApplyBoosts(FarmTable t, List<BoostTile> tiles)
    {
        if (tiles.Count < 3) return;
        for (int k = 0; k < 3; k++) FarmTimer.SetBoost(t, k, tiles[k].Installed ? tiles[k].Rarity : Rarity.Unknown);
    }

    /// <summary>A boost's tooltip names its percentage; remember it for the slot under the cursor.</summary>
    public static int? PercentIn(string description)
    {
        var m = Regex.Match(description, @"(\d{1,3})\s*%");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    // ---------------------------------------------------------------- slots

    /// <summary>
    /// Which hole (0..5: left to right, then top to bottom) a plant's TAKE button belongs to, from its place in the 3 x 2
    /// grid (152 px apart at 1080p). With the panel known, the grid starts about 98 px right of its left edge and 135 px
    /// below its top (the GROW TABLE heading); without it, at the top-left button found.
    /// </summary>
    public static int SlotIndex(Rectangle take, Rectangle bounds, IReadOnlyList<Rectangle> all, double ui)
    {
        double pitch = 152 * ui;
        double cx = take.Left + take.Width / 2.0, top = take.Top;
        double cx0, top0;
        if (bounds != Rectangle.Empty) { cx0 = bounds.Left + 98 * ui; top0 = bounds.Top + 135 * ui; }
        else if (all.Count > 0) { cx0 = all.Min(b => b.Left + b.Width / 2.0); top0 = all.Min(b => (double)b.Top); }
        else { cx0 = cx; top0 = top; }
        int col = Math.Clamp((int)Math.Round((cx - cx0) / pitch), 0, 2), row = Math.Clamp((int)Math.Round((top - top0) / pitch), 0, 1);
        return row * 3 + col;
    }

    /// <summary>The plants read off a grow table screen as slot reads for <see cref="FarmTimer.ApplyRead"/>.</summary>
    public static List<SlotRead> SlotReads(IReadOnlyList<GrowPlant> plants, Rectangle bounds, double ui)
    {
        var boxes = plants.Select(p => p.Box).ToList();
        var outList = new List<SlotRead>();
        foreach (var p in plants)
        {
            int i = SlotIndex(p.Box, bounds, boxes, ui);
            if (outList.All(r => r.Slot != i)) outList.Add(new SlotRead(i, p.Rarity, p.Progress));
        }
        return outList;
    }

    // ---------------------------------------------------------------- legacy (data version 2)
    // The old rate-based timer. The app no longer uses it (FarmTimer does the timing); it stays only because the old
    // farm checks in Program.SelfTest still call it. Delete this block together with those checks.

    /// <summary>
    /// Finds which remembered table this read belongs to (same plant colours, progress where it should be by now),
    /// or starts a new one, then updates its growth rate from how far the bars moved.
    /// </summary>
    public static FarmTable Observe(FarmState f, List<GrowPlant> plants, DateTime now, out string what)
    {
        var pattern = plants.Select(p => p.Rarity).ToList();
        var obs = plants.Select(p => p.Progress).ToList();
        FarmTable? best = null; double bestErr = double.MaxValue; bool bestReset = false;
        foreach (var t in f.Tables)
        {
            var tp = t.Slots.Where(s => s != Rarity.Unknown).ToList();
            if (!tp.SequenceEqual(pattern) || t.Progress.Count != obs.Count || t.SeenAt is not DateTime seen) continue;
            double rate = Rate(f, t);
            double hours = (now - seen).TotalHours;
            var pred = t.Progress.Select(p => Math.Min(1, p + rate * hours)).ToList();
            // Bars far lower than last time: harvested and replanted, but only if this table could have been ready by now.
            bool reset = obs.Zip(t.Progress).Count(z => z.First < z.Second - 0.15) > obs.Count / 2;
            double err = reset ? (rate == 0 || pred.Max() >= 0.85 ? 0.2 : 9) : obs.Zip(pred).Average(z => Math.Abs(z.First - z.Second));
            if (rate == 0 && !reset && err < 9) err = obs.Zip(t.Progress).Any(z => z.First < z.Second - 0.03) ? 9 : 0.1;  // unmeasured: must not shrink
            if (err < bestErr) { bestErr = err; best = t; bestReset = reset; }
        }
        if (best == null || bestErr > 0.25)
        {
            int no = 1;
            while (f.Tables.Any(x => x.Name == $"Table {no}")) no++;
            var t = new FarmTable { Name = $"Table {no}", Slots = pattern.Concat(Enumerable.Repeat(Rarity.Unknown, Math.Max(0, f.SlotsPerTable - pattern.Count))).ToList(), Progress = obs, SeenAt = now };
            f.Tables.Add(t);
            while (f.Tables.Count > f.MaxTables) f.Tables.Remove(f.Tables.Where(x => x != t).OrderBy(x => x.SeenAt ?? DateTime.MinValue).First());
            what = "new";
            return t;
        }
        var bt = best;
        if (bestReset)
        {
            f.LastHarvest = now; f.HarvestLog.Add(now);
            bt.Progress = obs; bt.SeenAt = now;
            what = "harvested";
            return bt;
        }
        double h = (now - bt.SeenAt!.Value).TotalHours;
        double dp = obs.Zip(bt.Progress).Average(z => z.First - z.Second);
        bool anyFull = obs.Any(o => o >= 1.0) || bt.Progress.Any(p => p >= 1.0);
        if (dp >= 0.03 && h > 1 / 60.0 && !anyFull)
        {
            double r = dp / h;
            bt.RatePerHour = bt.RatePerHour > 0 ? 0.6 * bt.RatePerHour + 0.4 * r : r;
            f.BaseRatePerHour = bt.RatePerHour / (1 + bt.SpeedBonus);
            bt.Progress = obs; bt.SeenAt = now;
            what = "timed";
        }
        else if (anyFull) { bt.Progress = obs; bt.SeenAt = now; what = "ready"; }
        else what = "same";   // bars barely moved: keep the older reading as the anchor, so the next one measures a longer stretch
        return bt;
    }

    /// <summary>Progress per hour: measured on this table, else worked out from another table and the boosts.</summary>
    public static double Rate(FarmState f, FarmTable t)
    {
        if (t.RatePerHour > 0) return t.RatePerHour;
        if (f.BaseRatePerHour > 0) return f.BaseRatePerHour * (1 + t.SpeedBonus);
        if (f.BaseCycleMinutes.TryGetValue(Rarity.Unknown, out var b) && b > 0) return 60.0 / b * (1 + t.SpeedBonus);
        return 0;
    }

    /// <summary>When the most grown plant on this table is ready.</summary>
    public static DateTime? ReadyAt(FarmState f, FarmTable t)
    {
        if (t.Progress.Count == 0 || t.SeenAt is not DateTime seen) return null;
        double max = t.Progress.Max();
        if (max >= 1) return seen;
        double rate = Rate(f, t);
        return rate > 0 ? seen.AddHours((1 - max) / rate) : null;
    }

    public static (double PerHour, double PerCycle) Income(FarmState f, double fenceMult)
    {
        double perHour = 0, perCycle = 0;
        foreach (var t in f.Tables)
        {
            double value = t.Slots.Where(r => r != Rarity.Unknown).Sum(r => f.BagPrice.GetValueOrDefault(r, 0) * f.BagsPerHarvest * fenceMult);
            perCycle += value;
            perHour += value * Rate(f, t);
        }
        return (perHour, perCycle);
    }
}
