using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RobRunOverlay.Core;
using RobRunOverlay.Ui;

namespace RobRunOverlay.Tests;

internal static class CollectionTests
{
    /// <summary>The collection list: counts per set that survive restarts and edits, the tier switches, and what fits on the HUD.</summary>
    public static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-coll-" + Guid.NewGuid().ToString("N")[..6]);
        string iconDir = Icons.Dir;
        try
        {
            var s = new Store(dir);
            var st = s.Settings;
            check("list: on by default, all tiers on", st.ShowCollections && st.ShowTierUnique && st.ShowTierSpecial && st.ShowTierUncommon && st.ShowTierBasic, "");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"ShowCollections\": false}");
            check("list: on after updating from 0.3.0, where it was off by default", new Store(dir).Settings.ShowCollections, "off");
            check("list: nothing collected, nothing shown", CollectionCard.View(s) == null, "a card");

            CollectionSet First(string tier) => s.Sets.First(x => x.Tier == tier);
            foreach (var t in CollectionSet.Tiers) First(t).Active = true;
            check("list: one set per tier, best paid first", string.Join(",", CollectionCard.Layout(s).Blocks.Select(b => b.Set.Tier)) == "Unique,Special,Uncommon,Basic", string.Join(",", CollectionCard.Layout(s).Blocks.Select(b => b.Set.Tier)));
            check("list: the four sets the game gives you all fit", CollectionCard.Layout(s) is { More: 0, Tight: true } four && four.Blocks.Sum(b => b.Missing.Count) == 14, CollectionCard.Layout(s).More.ToString());
            st.ShowTierUnique = false;
            check("list: a tier switched off is left out", string.Join(",", CollectionCard.Layout(s).Blocks.Select(b => b.Set.Tier)) == "Special,Uncommon,Basic", "");
            st.ShowTierSpecial = st.ShowTierUncommon = st.ShowTierBasic = false;
            check("list: every tier off, nothing shown", CollectionCard.View(s) == null, "a card");
            st.ShowTierUnique = st.ShowTierSpecial = st.ShowTierUncommon = st.ShowTierBasic = true;
            st.ShowCollections = false;
            check("list: switched off, nothing shown", CollectionCard.View(s) == null, "a card");
            st.ShowCollections = true;

            // Counting.
            var basic = First("Basic");
            var meds = basic.Items.First(i => i.Qty == 10);
            check("count: stops at what is needed", meds.Count(99) && meds.Have == 10 && meds.Done() && !meds.Count(11), meds.Have.ToString());
            check("count: never below zero", meds.Count(-3) && meds.Have == 0 && !meds.Count(-1), meds.Have.ToString());
            var statues = s.Sets.SelectMany(x => x.Items.Where(i => i.Name == "Deity Statue")).ToList();
            statues[0].Count(1);
            check("count: the same item in two sets counts apart", statues.Count == 2 && statues[0].Have == 1 && statues[1].Have == 0, statues.Count.ToString());
            s.Items["Deity Statue"] = new ItemInfo { Name = "Deity Statue", Seen = 5 };
            check("count: seeing an item in game is not having it", statues[1].Have == 0 && !statues[1].Done(), "");
            meds.Count(4);

            // Kept through a restart (save, load, seed merge) and through the text editor.
            s.Save();
            var s2 = new Store(dir);
            SetItem Meds(Store x) => x.Sets.First(y => y.Name == basic.Name).Items.First(i => i.Qty == 10);
            var st2 = s2.Sets.SelectMany(x => x.Items.Where(i => i.Name == "Deity Statue")).Select(i => i.Have).ToList();
            check("count: kept after a restart", Meds(s2).Have == 4 && st2.SequenceEqual(new[] { 1, 0 }) && s2.Settings.ShowCollections, $"{Meds(s2).Have} {string.Join("/", st2)}");
            var round = Store.ParseSets(Store.FormatSets(s2.Sets), s2.Sets);
            check("count: kept through the text editor", round.Count == s2.Sets.Count && round.Zip(s2.Sets).All(p => p.First.Active == p.Second.Active && p.First.Items.Select(i => i.Have).SequenceEqual(p.Second.Items.Select(i => i.Have))) && round.Sum(x => x.Have()) == 5, round.Sum(x => x.Have()).ToString());
            var less = Store.ParseSets($"[{basic.Name}] 50000\nmedications x3\nSomething New", s2.Sets)[0];
            check("count: an edited amount caps the count", less.Items[0].Have == 3 && less.Items[1].Have == 0, $"{less.Items[0].Have} {less.Items[1].Have}");

            var seed = new List<CollectionSet> { new() { Name = "A", Tier = "Rare", Items = { new SetItem { Name = "Lighter", Qty = 2 }, new SetItem { Name = "New item" } } } };
            var mine = new List<CollectionSet> { new() { Name = "a", Active = true, Items = { new SetItem { Name = "Old item", Have = 1 }, new SetItem { Name = "LIGHTER", Qty = 5, Have = 4 } } }, new() { Name = "Own", Items = { new SetItem { Name = "X", Qty = 2, Have = 9 } } } };
            var merged = Store.MergeSets(mine, seed);
            check("count: a seed update keeps counts by name, clamped", merged.Count == 2 && merged[0].Active && merged[0].Items.Count == 2 && merged[0].Items[0].Have == 2 && merged[0].Items[1].Have == 0 && merged[1].Items[0].Have == 2, string.Join(",", merged.SelectMany(x => x.Items).Select(i => i.Have)));
            check("count: the seed itself is not changed", seed[0].Items.All(i => i.Have == 0), "");

            File.WriteAllText(Path.Combine(dir, "collections.json"), "[{\"Name\":\"Old file\",\"Tier\":\"Old\",\"Active\":true,\"Items\":[{\"Name\":\"Thing\",\"Qty\":3}]}]");
            var old = new Store(dir).Sets.First(x => x.Name == "Old file");
            check("count: a file from an older version starts at 0", old.Active && old.Items[0] is { Qty: 3, Have: 0 }, old.Items[0].Have.ToString());

            // Finished items and sets.
            var rare = First("Special");
            foreach (var i in rare.Items) i.Count(i.Need());
            var pl = CollectionCard.Layout(s);
            check("list: a finished set is one line", pl.Blocks.All(b => b.Set != rare) && pl.Complete.SequenceEqual(new[] { ("Special", 1) }) && Texts(CollectionCard.View(s)!).Contains("Special set complete"), string.Join(" | ", pl.Complete));
            meds.Count(10);
            pl = CollectionCard.Layout(s);
            check("list: a finished item moves under the missing ones", pl.Blocks.Last() is var bb && bb.Set == basic && !bb.Missing.Contains(meds) && bb.Done.SequenceEqual(new[] { meds }), "");
            check("list: shows have/need", Texts(CollectionCard.View(s)!).Contains("0/1"), string.Join(" | ", Texts(CollectionCard.View(s)!)));

            // Everything on: the list stays the size it is allowed, and says how much is left out.
            foreach (var x in s.Sets) x.Active = true;
            pl = CollectionCard.Layout(s);
            int missing = s.Sets.Where(x => !x.Complete()).Sum(x => x.Items.Count(i => !i.Done())), shown = pl.Blocks.Sum(b => b.Missing.Count);
            var full = CollectionCard.View(s)!;
            check("list: capped, with the rest as +N more", pl.More > 0 && shown + pl.More == missing && shown >= 8 && Texts(full).Contains($"+{pl.More} more"), $"{shown}+{pl.More} of {missing}");
            for (int n = 0; n <= s.Sets.Count; n++)
            {
                for (int i = 0; i < s.Sets.Count; i++) s.Sets[i].Active = i < n;
                if (CollectionCard.View(s) is not { } v) continue;
                v.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (v.DesiredSize.Height > CollectionCard.MaxHeight || v.DesiredSize.Width != CollectionCard.Width) { check($"list: size with {n} sets", false, v.DesiredSize.ToString()); break; }
                if (n == s.Sets.Count) check("list: never taller than its limit", true, "");
            }
            foreach (var x in s.Sets) foreach (var i in x.Items) i.Count(i.Need());
            check("list: all done is one line per tier", CollectionCard.Layout(s) is { Blocks.Count: 0, More: 0, Complete.Count: 4 } && Texts(CollectionCard.View(s)!).Contains("10 Unique sets complete"), string.Join(" | ", Texts(CollectionCard.View(s)!)));

            check("list: no rounded corners", All(full).OfType<Border>().All(b => b.CornerRadius == new CornerRadius(0)) && !All(full).Any(e => e is System.Windows.Shapes.Shape), "");
        }
        finally { Icons.Init(iconDir); try { Directory.Delete(dir, true); } catch { } }
    }

    private static List<string> Texts(DependencyObject root) => All(root).OfType<TextBlock>().Select(t => t.Text).ToList();

    private static IEnumerable<DependencyObject> All(DependencyObject o)
    {
        yield return o;
        foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>())
            foreach (var x in All(c)) yield return x;
    }
}
