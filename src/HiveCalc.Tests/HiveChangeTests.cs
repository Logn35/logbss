using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class HiveChangeTests
{
    private const string Mine = "Recommended - your gear";
    private static HiveLayout Example() => Template(File.Exists(Path.Combine(Real, PrivateFiles.Gear)) ? Mine : "Recommended - Blue");

    [Fact]
    public void AnEditOfManyBeesIsOneUndoStep()
    {
        var hive = Example();
        var history = new HiveHistory();
        history.Reset(hive);
        string start = history.Current;
        int[] many = [0, 3, 7, 12, 20, 21, 22, 40, 48, 49];
        void Do(string name, Action action) { action(); Assert.True(history.Commit(hive, _ => name)); }

        Do("gift", () => { foreach (int i in many) HiveEdits.Gift(hive, [i], false); });
        Do("level", () => HiveEdits.Level(hive, Data, many, 14));
        Do("mutation", () => HiveEdits.Mutate(hive, Data, many, "AttackMul"));
        Do("place", () => HiveEdits.Place(hive, Data, many, "Bumble", true, 15));
        Do("remove", () => HiveEdits.Remove(hive, many));
        Assert.All(many, i => Assert.Null(hive.Slots[i].Bee));
        Assert.False(history.Commit(hive, _ => "nothing"));

        string end = history.Current;
        Assert.Equal("remove", history.UndoName);
        hive = history.Undo()!;
        Assert.All(many, i => Assert.True(hive.Slots[i] is { Bee: "Bumble", Gifted: true, Level: 15 }));
        Assert.Equal("remove", history.RedoName);
        hive = history.Undo()!;
        Assert.All(many, i => Assert.Equal(("AttackMul", 14, false), (hive.Slots[i].Mutation, hive.Slots[i].Level, hive.Slots[i].Gifted)));
        for (int k = 0; k < 3; k++) hive = history.Undo()!;
        Assert.Equal(start, HiveHistory.Write(hive));
        Assert.Null(history.Undo());
        for (int k = 0; k < 5; k++) hive = history.Redo()!;
        Assert.Equal(end, HiveHistory.Write(hive));
        Assert.Null(history.Redo());
        history.Undo();
        HiveEdits.Gift(hive, [1], !hive.Slots[1].Gifted);
        history.Commit(hive, _ => "other");
        Assert.Null(history.RedoName);
    }

    [Fact]
    public void AMutationWithoutAValueGetsTheAverageRoll()
    {
        var hive = Example();
        HiveEdits.Level(hive, Data, [0, 1], 20);
        HiveEdits.Mutate(hive, Data, [0, 1], "AttackMul");
        var (low, high) = Data.Mutations["AttackMul"].Range(20);
        Assert.InRange(hive.Slots[1].MutationValue, low + (high - low) * .4, low + (high - low) * .6);
        HiveEdits.Mutate(hive, Data, [0, 1], null);
        Assert.Equal((null, 0d), (hive.Slots[0].Mutation, hive.Slots[0].MutationValue));
    }

    [Fact]
    public void AnySubsetOfChangesGivesItsOwnHiveAndHoney()
    {
        var before = Example();
        var after = LayoutStore.Clone(before);
        int[] slots = [0, 5, 10];
        HiveEdits.Place(after, Data, slots, "Bumble", true, 20);
        slots = HiveChanges.Slots(before, after);
        string untouched = HiveHistory.Write(before);
        for (int mask = 0; mask < 1 << slots.Length; mask++)
        {
            var ticked = slots.Where((_, k) => (mask >> k & 1) == 1).ToArray();
            var mix = HiveChanges.Mix(before, after, ticked);
            Assert.Equal(ticked, HiveChanges.Slots(before, mix));
            var full = Calculator.Calculate(mix, Data);
            Assert.Equal(full.Metrics.First(m => m.Id == "honeyIndex").Value, HoneyAnalysis.Honey(mix, Data));
        }
        Assert.Equal(untouched, HiveHistory.Write(before));
        Assert.Equal(HiveHistory.Write(after), HiveHistory.Write(HiveChanges.Mix(before, after, slots)));
    }

    [Fact]
    public void ASwapIsOneGroupAndAnUnrelatedChangeIsItsOwn()
    {
        var before = Example();
        var after = LayoutStore.Clone(before);
        int a = Array.FindIndex(before.Slots, s => s.Bee == "Tabby"), b = Array.FindIndex(before.Slots, s => s.Bee == "Buoyant");
        int c = Array.FindLastIndex(before.Slots, s => s.Bee == "Buoyant");
        after.AllowedCombos = before.AllowedCombos = [];
        (after.Slots[a], after.Slots[b]) = (after.Slots[b], after.Slots[a]);
        after.Slots[c].Bee = "Looker";
        var groups = HiveChanges.Groups(before, after, Data);
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.Slots.Order().SequenceEqual(new[] { a, b }.Order()));
        Assert.Contains(groups, g => g.Slots.SequenceEqual([c]));
        // No subset can hold the only Tabby twice.
        foreach (var g in groups) Assert.Equal(1, HiveChanges.Mix(before, after, g.Slots).Slots.Count(s => s.Bee == "Tabby"));
    }

    [PrivateFact(PrivateFiles.Gear)]
    public void BeesOfANewComboAreOneGroup()
    {
        var before = Template(Mine);
        var combo = Data.Combos.Values.First(c => c.Name == "Walk On The Wild Side");
        var best = ComboPlaces.Best(before, Data, combo, true, 20)!;
        Assert.Contains(ComboFinder.Active(best.Hive, Data), c => c.Code == combo.Code);
        Assert.Equal(HoneyAnalysis.Honey(best.Hive, Data), best.Honey);
        var groups = HiveChanges.Groups(before, best.Hive, Data);
        var one = Assert.Single(groups, g => g.Combos.Contains(combo.Code));
        Assert.All(HiveChanges.Slots(before, best.Hive).Intersect(best.Slots), i => Assert.Contains(i, one.Slots));
        // One bee of each kind that may be there only once.
        Assert.All(best.Hive.Slots.Where(s => s.Bee != null && Data.Bees[s.Bee].Rarity == "Event").CountBy(s => s.Bee!), g => Assert.Equal(1, g.Value));
        var adds = HiveChanges.Adds(before, best.Hive, groups, [.. groups.Select(_ => true)], Data);
        if (groups.Count == 1) Assert.Equal(best.Honey / HoneyAnalysis.Honey(before, Data) - 1, adds[0], 9);
    }

    [PrivateFact(PrivateFiles.Gear)]
    public void ChangesThatAddNothingAreTakenBackUnlessThePlayerAskedForThem()
    {
        var before = Template(Mine);
        before.AllowedCombos = [];
        var after = LayoutStore.Clone(before);
        int free = Array.FindIndex(before.Slots, s => s.Bee == "Buoyant");
        after.Slots[free].Bee = "Looker";
        double Score(HiveLayout h) => HoneyAnalysis.Honey(h, Data);
        Assert.Empty(HiveChanges.Slots(before, HiveChanges.Prune(before, after, Data, Score)));
        var kept = HiveChanges.Prune(before, after, Data, Score, h => h.Slots.Any(s => s.Bee == "Looker"));
        Assert.Equal([free], HiveChanges.Slots(before, kept));
    }

    [PrivateFact(PrivateFiles.Gear)]
    public void BeesThatKeepTheirPlaceCostOneNewBeePerSlot()
    {
        var before = Template(Mine);
        var best = HiveOptimizer.Optimize(before, Data, new() { ChangeMutations = false, ReassignBeequips = false, Rearrange = false, KeepPlaces = true,
            MaxNewBees = 3, Restarts = 4, Iterations = 600, Metric = "honeyIndex" });
        Assert.InRange(HiveChanges.Slots(before, best.Layout).Length, 1, 3);
        Assert.True(best.Score > best.StartScore);
    }
}
