using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class OptimizerTests
{
    private sealed class Tracker(Action<OptimizerProgress> report) : IProgress<OptimizerProgress>
    {
        public void Report(OptimizerProgress progress) => report(progress);
    }

    [Fact]
    public void FullComboInsertionAddsThreeMissingBeesAndChargesLevelMutations()
    {
        var hive = new HiveLayout { SlotCount = 25 };
        hive.Gear["bag"] = "coconut-canister";
        foreach (var s in hive.Slots.Take(25)) (s.Bee, s.Gifted, s.Level) = ("Basic", true, 17);
        var options = new OptimizerOptions
        {
            Minimum = [], AllowedCombos = ["HC366"], AllowedBees = ["Basic", "Buoyant", "Shy", "Shocked"],
            Metric = "capacity", Restarts = 2, Iterations = 20, MaxNewBees = 3, Pinned = [0]
        };
        var win = HiveOptimizer.Optimize(hive, Data, options);
        Assert.Equal(3, win.NewBees);
        Assert.Equal("Basic", win.Layout.Slots[0].Bee);
        var combo = Assert.Single(win.Result.Combos);
        Assert.Equal("HC366", combo.Code);
        foreach (int i in combo.SlotIndexes)
        {
            var slot = win.Layout.Slots[i];
            Assert.Equal("CriticalChance", slot.Mutation);
            Assert.Equal(Data.Mutations["CriticalChance"].Range(17).Max, slot.MutationValue);
        }
        Assert.Empty(win.Result.Warnings);
        Assert.All(hive.Slots.Take(25), s => Assert.Equal("Basic", s.Bee));
    }

    [Fact]
    public void RetainsActiveStartAndPinnedSlotsIncludingPotential()
    {
        var hive = Template("Recommended - Blue");
        hive.Slots[17].Beequip!.Potential = 4.5;
        var options = new OptimizerOptions { Pinned = [.. Enumerable.Range(0, 50)], Iterations = 5, Restarts = 2 };
        var win = HiveOptimizer.Optimize(hive, Data, options);
        Assert.Equal("robust", options.Metric);
        Assert.Empty(options.Minimum);
        Assert.Empty(options.Maximum);
        Assert.Equal(win.StartScore, win.Score);
        Assert.Equal(5, win.Result.Combos.Count);
        Assert.Equal(4.5, win.Layout.Slots[17].Beequip!.Potential);
        Assert.Equal(0, win.NewBees);
    }

    [Fact]
    public void DeterministicAcrossThreadsWithPinsBoundsInventoryAndEditedRules()
    {
        var hive = Template("Recommended - Blue");
        var before = hive.Slots[10];
        before.Beequip!.Potential = 4;
        OptimizerOptions Options(int threads) => new()
        {
            Threads = threads, Restarts = 3, Iterations = 100, Seed = 42, Pinned = [10],
            Minimum = new() { ["Tadpole"] = 8, ["Music"] = 4 }, Maximum = new() { ["Diamond"] = 4 },
            AllowedBees = hive.Slots.Select(s => s.Bee!).ToHashSet(), AllowedCombos = ["HC388"], MaxNewBees = 1
        };
        List<OptimizerProgress> updates = [];
        var win = HiveOptimizer.Optimize(hive, Data, Options(3), progress: new Tracker(updates.Add));
        var again = HiveOptimizer.Optimize(hive, Data, Options(1));
        Assert.Equal(win.Score, again.Score);
        Assert.Equal(win.Layout.Slots.Select(s => s.Bee), again.Layout.Slots.Select(s => s.Bee));
        Assert.True(updates.Select(p => p.Fraction).SequenceEqual(updates.Select(p => p.Fraction).Order()));
        Assert.Equal(1, updates.Last().Fraction);
        Assert.Equal(win.Score, updates.Last().BestScore);
        Assert.Equal(1, win.NewBees);
        Assert.Equal(before.Bee, win.Layout.Slots[10].Bee);
        Assert.Equal(4, win.Layout.Slots[10].Beequip!.Potential);
        Assert.All(win.Result.Combos, m => Assert.Equal("HC388", m.Code));
        Assert.InRange(win.Result.Bees.Count(b => b.Bee == "Diamond"), 0, 4);
        Assert.Equal(4, win.Result.Bees.Count(b => b.Bee == "Music"));
        Assert.All(win.Result.Bees, b => Assert.Contains(b.Bee, Options(1).AllowedBees!));
        Assert.Empty(win.Result.Warnings);
        static string[] Inventory(HiveLayout h) => h.Slots.Select(s => System.Text.Json.JsonSerializer.Serialize(s.Beequip)).Order().ToArray();
        Assert.Equal(Inventory(hive), Inventory(win.Layout));
        Assert.Equal(win.Score, Metric(Calculator.Calculate(win.Layout, Data), "robust"));
    }

    [Fact]
    public void ImpossiblePinsAndDuplicateEventsFailCleanly()
    {
        var hive = Template("Recommended - Blue");
        var options = new OptimizerOptions { Pinned = [10], Maximum = new() { ["Bumble"] = 0 } };
        Assert.Throws<ArgumentException>(() => HiveOptimizer.Optimize(hive, Data, options));
        options.Minimum["Bear"] = 2;
        options.Pinned.Clear();
        Assert.Throws<ArgumentException>(() => HiveOptimizer.Optimize(hive, Data, options));
    }

    [Fact]
    public void DisableChangesWithoutFreezingUnrelatedMoves()
    {
        var hive = Template("Recommended - Blue");
        hive.Slots[17].Beequip!.Potential = 4.5;
        var before = Calculator.Calculate(hive, Data);
        var win = HiveOptimizer.Optimize(hive, Data, new()
        {
            ChangeBees = false, ChangeMutations = false, ReassignBeequips = false, ChangeCombos = false,
            Restarts = 2, Iterations = 100
        });
        static string[] Inventory(HiveLayout layout) => layout.Slots
            .Select(s => System.Text.Json.JsonSerializer.Serialize(s)).Order().ToArray();
        Assert.Equal(Inventory(hive), Inventory(win.Layout));
        Assert.Equal(before.Combos.Select(c => c.Code).Order(), win.Result.Combos.Select(c => c.Code).Order());
        Assert.Equal(0, win.NewBees);
        Assert.True(win.Score >= win.StartScore);
    }

    [Fact]
    public void FixedArrangementKeepsLevelsGiftedAndLockedRollsInTheirSlots()
    {
        var hive = Template("Recommended - Blue");
        hive.Slots[0].Level = 21;
        hive.Slots[10].Beequip!.Potential = 4;
        var win = HiveOptimizer.Optimize(hive, Data, new()
        {
            Rearrange = false, ChangeMutations = false, ReassignBeequips = false,
            Maximum = new() { ["Buoyant"] = 13 }, MaxNewBees = 1, Restarts = 2, Iterations = 100
        });
        Assert.Equal(1, win.NewBees);
        foreach (var (a, b) in hive.Slots.Zip(win.Layout.Slots))
        {
            Assert.Equal((a.Level, a.Gifted, a.Mutation, a.MutationValue), (b.Level, b.Gifted, b.Mutation, b.MutationValue));
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(a.Beequip), System.Text.Json.JsonSerializer.Serialize(b.Beequip));
        }
    }

    [Fact]
    public void CancellationStopsRunningWorkers()
    {
        using var cancel = new CancellationTokenSource();
        var options = new OptimizerOptions { Iterations = 200, Restarts = 2 };
        Assert.ThrowsAny<OperationCanceledException>(() => HiveOptimizer.Optimize(Template("Recommended - Blue"), Data,
            options, cancel.Token, new Tracker(_ => cancel.Cancel())));
    }

    [Fact]
    public void NeverDropsAnItemWhenItsOnlyLegalHolderIsExcluded()
    {
        var hive = Template("Recommended - Blue");
        hive.Slots[1].Bee = "Puppy";
        hive.Slots[1].Beequip = BeequipBudget.GoodRoll(Data.Beequips["Reindeer Antlers"]);
        hive.BeequipLimit++;
        var options = new OptimizerOptions { Maximum = new() { ["Puppy"] = 0 }, Iterations = 4, Restarts = 1 };
        Assert.Throws<ArgumentException>(() => HiveOptimizer.Optimize(hive, Data, options));
        Assert.Equal("Reindeer Antlers", hive.Slots[1].Beequip!.Id);
    }
}
