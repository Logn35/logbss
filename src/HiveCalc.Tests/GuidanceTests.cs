using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

/// <summary>What the program tells the player: why a combo does not work, what to get next, which beequips are owned.</summary>
public class GuidanceTests
{
    private const string Hustle = "HC463", Pop = "HC391";
    private static string Mutation(string group) => Data.Mutations.Values.First(m => m.Group == group).Id;
    private static double Honey(HiveLayout h) => HoneyAnalysis.Value(Calculator.Calculate(h, Data), "honeyIndex");

    /// <summary>A hive with only this combo in it, complete.</summary>
    private static (HiveLayout Hive, int[] Position) With(string code)
    {
        var hive = new HiveLayout();
        var combo = Data.Combos[code];
        int[] position = ComboFinder.Placements(combo, hive.SlotCount).First().ToArray();
        for (int j = 0; j < position.Length; j++)
            hive.Slots[position[j]] = new() { Bee = combo.Slots[j].Bee, Gifted = combo.Slots[j].Gifted, Level = 20,
                Mutation = combo.Mutation == null ? null : Mutation(combo.Mutation) };
        return (hive, position);
    }
    private static HiveSlot Slot(HiveLayout h, string bee) => h.Slots.First(s => s.Bee == bee);

    [Fact]
    public void WorkingCombosGiveNoReason()
    {
        foreach (string code in new[] { Hustle, Pop })
        {
            var hive = With(code).Hive;
            Assert.Contains(ComboFinder.Active(hive, Data), c => c.Code == code);
            Assert.Empty(ComboReasons.Inactive(hive, Data));
        }
    }

    [Fact]
    public void WrongAndMissingMutationsAreNamed()
    {
        var hive = With(Hustle).Hive;
        Slot(hive, "Festive").Mutation = Mutation("Gather Amount");
        Assert.Equal("Hive Hustle: Festive needs a Convert Rate mutation (has Gather Amount).", ComboReasons.Inactive(hive, Data).Single().ToString());
        Slot(hive, "Festive").Mutation = null;
        Assert.Equal("Festive needs a Convert Rate mutation (has none)", ComboReasons.Inactive(hive, Data).Single().Reason);
        hive = With(Pop).Hive;
        Slot(hive, "Music").Mutation = null;
        Assert.StartsWith("Music needs an Energy mutation", ComboReasons.Inactive(hive, Data).Single().Reason);
    }

    [Fact]
    public void MissingGiftIsNamed()
    {
        var hive = With(Pop).Hive;
        Slot(hive, "Stubborn").Gifted = false;
        Assert.Equal("Stubborn must be gifted", ComboReasons.Inactive(hive, Data).Single().Reason);
    }

    [Fact]
    public void ForbiddenCombosAreNotReported()
    {
        var hive = With(Hustle).Hive;
        Slot(hive, "Festive").Mutation = null;
        hive.AllowedCombos = [Pop];
        Assert.Empty(ComboReasons.Inactive(hive, Data));
    }

    [Fact]
    public void EveryShippedLayoutHasReasonsForItsBrokenCombos()
    {
        foreach (string path in Hives())
        {
            var hive = LayoutStore.Load(path);
            var active = ComboFinder.Active(hive, Data).Select(c => c.Code).ToHashSet();
            foreach (var combo in ComboReasons.Inactive(hive, Data))
            {
                Assert.DoesNotContain(combo.Code, active);
                Assert.NotEmpty(combo.Problems);
                Assert.DoesNotContain("HC", combo.ToString());
            }
        }
    }

    [Fact]
    public void PlannerAsksForTheMutationsOfAnUnfinishedCombo()
    {
        // The wanted hive as it is, but without the mutations of Hive Hustle and Hyper Pop.
        var target = Template("Recommended - Blue");
        var hive = LayoutStore.Clone(target);
        var parts = ComboFinder.Active(hive, Data).Where(c => c.Code is Hustle or Pop).ToArray();
        Assert.Equal(2, parts.Length);
        foreach (int i in parts.SelectMany(c => c.SlotIndexes)) (hive.Slots[i].Mutation, hive.Slots[i].MutationValue) = (null, 0);
        string before = JsonSerializer.Serialize(hive);
        var steps = UpgradePlanner.Rank(hive, target, Data, []);

        Assert.Equal(before, JsonSerializer.Serialize(hive));
        foreach (var combo in parts)
        {
            string name = Data.Combos[combo.Code].Name, group = Data.Combos[combo.Code].Mutation!;
            foreach (int i in combo.SlotIndexes)
                Assert.Contains(steps, s => s.Kind == "Mutation" && s.Slot == i && s.RequiredBy == name && s.ComboFraction > 0 &&
                    ComboReasons.Group(s.Layout.Slots[i].Mutation, Data) == group);
        }
        double now = Honey(hive);
        foreach (var step in steps)
        {
            Assert.Equal(now, step.Before, 0);
            Assert.False(string.IsNullOrWhiteSpace(step.Name));
            // Only something that a combo needs may cost honey by itself.
            Assert.True(step.Gain > 0 || step.RequiredBy != null, step.Name);
        }
        foreach (var step in steps.Take(5)) Assert.Equal(step.After, Honey(step.Layout), 0);
        Assert.Equal(steps.Count, steps.Select(s => s.Name).Distinct().Count());
    }

    [Fact]
    public void PlannerAsksForNothingForAComboThatAlreadyWorks()
    {
        var target = Template("Recommended - Blue");
        var hive = LayoutStore.Clone(target);
        var active = ComboFinder.Active(hive, Data);
        var used = active.SelectMany(c => c.SlotIndexes).ToHashSet();
        // A bee of a working combo that the target has once more elsewhere, where the hive has another bee.
        var member = active.SelectMany(c => c.SlotIndexes).Select(i => hive.Slots[i].Bee!).First(b => !Data.Bees[b].EventUnique && Data.Bees[b].Rarity != "Event");
        int free = Enumerable.Range(0, hive.SlotCount).First(i => !used.Contains(i) && hive.Slots[i].Bee != member);
        target.Slots[free] = hive.Slots[free].Copy();
        target.Slots[free].Bee = member;
        target.Slots[free].Beequip = null;
        var works = ComboFinder.Active(hive, Data).Select(c => Data.Combos[c.Code].Name).ToHashSet();
        var steps = UpgradePlanner.Rank(hive, target, Data, []);
        Assert.DoesNotContain(steps, s => s.RequiredBy != null && works.Contains(s.RequiredBy));
        Assert.DoesNotContain(steps, s => s.Kind == "Bee" && s.RequiredBy == null && s.Gain <= 0);
    }

    [Fact]
    public void PlannerSurvivesAnEmptyHiveAndCanBeStopped()
    {
        var target = Template("Recommended - Blue");
        UpgradePlanner.Rank(new() { Scenario = new() { TimeAveraged = true } }, target, Data, []);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => UpgradePlanner.Rank(target, target, Data, [], stop.Token));
    }

    [Fact]
    public void PlannerKeepsToOwnedBeequipsAndTheLimit()
    {
        var target = Template("Recommended - Blue");
        var hive = LayoutStore.Clone(target);
        foreach (var slot in hive.Slots) slot.Beequip = null;
        // Items of the wanted hive that the player lacks count as something to get.
        Assert.Contains(UpgradePlanner.Rank(hive, target, Data, []), s => s.Kind == "Beequip" && s.Note == "Used in the target hive");
        target = LayoutStore.Clone(hive);
        Assert.DoesNotContain(UpgradePlanner.Rank(hive, target, Data, []), s => s.Kind == "Beequip");
        var drum = OwnedBeequip.New(Data.Beequips["Toy Drum"]);
        var steps = UpgradePlanner.Rank(hive, target, Data, [drum]).Where(s => s.Kind == "Beequip").ToArray();
        Assert.NotEmpty(steps);
        Assert.All(steps, s => Assert.Equal(drum.Item.OwnedId, s.Layout.Slots.Single(x => x.Beequip != null).Beequip!.OwnedId));
        hive.BeequipLimit = 0;
        Assert.DoesNotContain(UpgradePlanner.Rank(hive, target, Data, [drum]), s => s.Kind == "Beequip");
    }

    [Fact]
    public void PlannerNamesTheBetterStatsOfAnotherCopy()
    {
        var hive = Template("Recommended - Blue");
        int slot = Array.FindIndex(hive.Slots, s => s.Beequip?.Id == "Pinecone");
        const string capacity = "hive:Pine Tree Forest Capacity:Pct";
        OwnedBeequip Copy(double value, string roll)
        {
            var item = OwnedBeequip.New(Data.Beequips["Pinecone"], roll == "Real" ? "Average" : roll);
            foreach (var s in hive.Slots.Where(s => s.Beequip?.Id == "Pinecone")) item.Item.Values = new(s.Beequip!.Values);
            item.Item.Values[capacity] = value;
            return item with { Roll = roll };
        }
        double worn = hive.Slots[slot].Beequip!.Values[capacity];
        UpgradeStep[] Pinecones(OwnedBeequip item) => [.. UpgradePlanner.Rank(hive, hive, Data, [item]).Where(s => s.Kind == "Beequip" && s.Name.Contains("Pinecone"))];

        var step = Assert.Single(Pinecones(Copy(worn + .15, "Real")));
        Assert.StartsWith("Different Pinecone on ", step.Name);
        Assert.DoesNotContain("replacing", step.Name);
        Assert.Equal($"Pine Tree Forest Capacity {worn:0.#%} → {worn + .15:0.#%}. Owned", step.Note);
        // A guess is no reason to swap it with a copy of the same beequip.
        Assert.DoesNotContain(Pinecones(Copy(worn + .15, "Average")), s => s.Name.StartsWith("Different") || s.Name.EndsWith("replacing Pinecone"));
    }

    [Fact]
    public void OwnedBeequipsAreKeptSeparateAndCheckedOnLoading()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            Assert.Empty(OwnedBeequip.Load(path, Data)); // a new player owns nothing yet
            var start = SomeBeequips();
            Assert.Equal(36, start.Count);
            Assert.Equal(3, start.Count(x => x.Item.Id == "Toy Drum"));
            OwnedBeequip.Save(path, start, Data);
            var again = OwnedBeequip.Load(path, Data);
            Assert.Equal(JsonSerializer.Serialize(start), JsonSerializer.Serialize(again));

            // Two equal copies on two bees use two items, a third bee finds the last one, a fourth finds none.
            var drums = again.Where(x => x.Item.Id == "Toy Drum").ToArray();
            var hive = new HiveLayout();
            for (int i = 0; i < 4; i++)
            {
                hive.Slots[i] = new() { Bee = "Basic", Beequip = JsonSerializer.Deserialize<BeequipChoice>(JsonSerializer.Serialize(drums[0].Item)) };
                hive.Slots[i].Beequip!.OwnedId = i == 1 ? drums[1].Item.OwnedId : null;
            }
            var worn = OwnedBeequip.Worn(hive, again);
            Assert.Equal([0, 1, 2], worn.Keys.Order());
            Assert.Equal(3, worn.Values.Select(w => w.Item.OwnedId).Distinct().Count());
            Assert.Equal(drums[1].Item.OwnedId, worn[1].Item.OwnedId);

            again[1].Item.OwnedId = again[0].Item.OwnedId;
            Assert.Throws<InvalidDataException>(() => OwnedBeequip.Save(path, again, Data));
            Assert.Equal(36, OwnedBeequip.Load(path, Data).Count);
        }
        finally { File.Delete(path); File.Delete(SafeFile.BackupOf(path)); }
    }

    [Fact]
    public void OptimizerUsesEachOwnedCopyOnce()
    {
        var hive = Template("Recommended - Blue");
        var owned = SomeBeequips();
        foreach (var slot in hive.Slots) slot.Beequip = null;
        var win = HiveOptimizer.Optimize(hive, Data, new() { Iterations = 60, Restarts = 1, Threads = 2, ReassignBeequips = true, OwnedBeequips = owned });
        var used = win.Layout.Slots.Where(s => s.Beequip != null).Select(s => s.Beequip!).ToArray();
        Assert.InRange(used.Length, 1, hive.BeequipLimit);
        Assert.Equal(used.Length, used.Select(q => q.OwnedId).Distinct().Count());
        Assert.All(used, q => Assert.Contains(owned, o => o.Item.OwnedId == q.OwnedId));
    }

    [Theory]
    [InlineData(1.25, HoneydayBonus.Week)]
    [InlineData(2, HoneydayBonus.Weekend)]
    public void HandMadeHoneydayEffectsBecomeTheHoneydayChoice(double value, HoneydayBonus bonus)
    {
        var hive = new HiveLayout();
        foreach (string stat in new[] { "Pollen", "Convert Rate" })
            hive.Custom.Add(new() { On = true, Source = "Honeyday", Stat = stat, Op = EffectOp.Mul, Value = value });
        hive.Custom.Add(new() { On = true, Source = "Mine", Stat = "Pollen", Op = EffectOp.Pct, Value = .1 });
        Honeyday.ConvertCustom(hive);
        Assert.Equal(bonus, Honeyday.Get(hive));
        Assert.Equal("Mine", hive.Custom.Single().Source);
        // One effect that is not the Honeyday pair stays as it is.
        var other = new HiveLayout();
        other.Custom.Add(new() { On = true, Source = "Honeyday", Stat = "Pollen", Op = EffectOp.Mul, Value = 3 });
        Honeyday.ConvertCustom(other);
        Assert.Single(other.Custom);
        Assert.Equal(HoneydayBonus.Off, Honeyday.Get(other));
    }

    [Fact]
    public void PresetsAndEstimatedCopiesHaveNoRareTokens()
    {
        foreach (var def in Data.Beequips.Values)
            foreach (string preset in new[] { "Low", "Average", "Good roll", "Theoretical maximum" })
                foreach (var stat in def.Stats.Where(s => s.Token && BeequipBudget.Preset(def, preset).Values.ContainsKey(s.Key)))
                    Assert.True(stat.BaseChance >= .5, $"{def.Name} {preset}: {stat.Stat}");
        Assert.DoesNotContain("bee:Melody:Add", BeequipBudget.Average(Data.Beequips["Charm Bracelet"]).Values);
        Assert.Contains("bee:Haste:Add", BeequipBudget.Average(Data.Beequips["Whistle"]).Values);

        // A file from before this rule: the estimated copy loses its Melody, the one with real stats keeps it.
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var whistle = Data.Beequips["Whistle"];
            List<OwnedBeequip> items = [OwnedBeequip.New(whistle), OwnedBeequip.New(whistle) with { Roll = "Real" }];
            foreach (var x in items) x.Item.Values["bee:Melody:Add"] = 1;
            OwnedBeequip.Save(path, items, Data);
            var loaded = OwnedBeequip.Load(path, Data);
            Assert.DoesNotContain("bee:Melody:Add", loaded[0].Item.Values);
            Assert.Contains("bee:Melody:Add", loaded[1].Item.Values);
        }
        finally { File.Delete(path); File.Delete(SafeFile.BackupOf(path)); }
    }

    [Fact]
    public void PlannerLeavesOutUnreleasedBeequips()
    {
        Assert.All(["Pan Lid", "Charity Bracelet", "Beekeeper's Medal", "Shell Necklace"], id => Assert.False(Data.Beequips[id].Released));
        Assert.All(SomeBeequips(), x => Assert.True(Data.Beequips[x.Item.Id].Released));
        var target = Template("Recommended - Blue");
        foreach (var slot in target.Slots) slot.Beequip = null;
        var hive = LayoutStore.Clone(target);
        foreach (var slot in target.Slots) slot.Beequip = BeequipBudget.TheoreticalMaximum(Data.Beequips["Shell Necklace"]);
        bool Offered(bool unreleased) => UpgradePlanner.Rank(hive, target, Data, [], unreleased: unreleased).Any(s => s.Kind == "Beequip");
        Assert.False(Offered(false));
        Assert.True(Offered(true));
    }

    [PrivateFact(PrivateFiles.Gear)]
    public void RecommendedHiveKeepsToTheOwnedItems()
    {
        var hive = LayoutStore.Load(HiveFile("Recommended - your gear"));
        Assert.Equal(hive.Slots[36].Beequip!.Values, hive.Slots[16].Beequip!.Values);
        Assert.Equal("Elf Cap", hive.Slots[16].Beequip!.Id);
        foreach (var group in hive.Slots.Select(s => s.Beequip).OfType<BeequipChoice>().GroupBy(q => q.Id))
        {
            Assert.InRange(group.Count(), 1, SomeBeequips().Count(x => x.Item.Id == group.Key));
            Assert.InRange(group.Count(), 1, Data.Beequips[group.Key].Limit ?? 50);
        }
        for (int i = 0; i < 50; i++)
            if (hive.Slots[i].Beequip is { } q)
                Assert.Empty(Data.Beequips[q.Id].Requires.Unmet(Data.Bees[hive.Slots[i].Bee!], hive.Slots[i], Data));
        Assert.Equal(5, ComboFinder.Active(hive, Data).Count);
    }
}
