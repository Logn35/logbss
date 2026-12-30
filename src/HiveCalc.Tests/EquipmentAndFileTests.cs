using HiveCalc.Core;

namespace HiveCalc.Tests;

public class EquipmentAndFileTests
{
    private static GameData Data => EngineTests.Data;

    [Fact]
    public void PresetsForEveryBeequipStayWithinBudget()
    {
        var issues = new List<string>();
        foreach (var def in Data.Beequips.Values)
        foreach (var choice in new[] { BeequipBudget.Low(def), BeequipBudget.Average(def), BeequipBudget.Preset(def), BeequipBudget.TheoreticalMaximum(def) })
        {
            var cost = BeequipBudget.Calculate(choice, def);
            if (!cost.Valid) issues.Add($"{choice.Id}: {string.Join(", ", cost.Problems)}");
        }
        Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues));
    }

    [Fact]
    public void PineconeBestPrioritisesHiveBonusesAndRespectsWaxLimit()
    {
        var def = Data.Beequips["Pinecone"];
        string Key(string name) => def.Stats.Single(s => s.Stat == name).Key;
        var choice = BeequipBudget.Best(def, ["Pine Tree Forest Capacity", "Pine Tree Forest Pollen"]);
        Assert.Equal(0.25, choice.Values[Key("Pine Tree Forest Capacity")]);
        Assert.Equal(0.20, choice.Values[Key("Pine Tree Forest Pollen")]);
        Assert.Equal(0.30, choice.Values[Key("Convert Amount")]);
        var cost = BeequipBudget.Calculate(choice, def);
        Assert.Equal(20, cost.Points);
        Assert.Equal(5, cost.MinimumWaxes);
        Assert.Equal(0, cost.MinimumStars);
        choice.Values[Key("Convert Amount")] = 0.31;
        cost = Calculator.BeequipBudget(choice, def);
        Assert.False(cost.Valid);
        Assert.Equal(21, cost.Points);
    }

    [Fact]
    public void PerItemBonusesAndWarnings()
    {
        var hive = new HiveLayout { SlotCount = 25 };
        for (int i = 0; i < 14; i++)
            hive.Slots[i] = new() { Bee = "Basic", Beequip = BeequipBudget.Low(Data.Beequips["Pinecone"]) };
        hive.Slots[14] = new() { Bee = "Bear", Level = 26 };
        hive.Slots[15].Bee = "Bear";
        hive.Slots[25].Bee = "Basic";
        hive.Amulets["star"] = new() { Id = "star_supreme", Stats = [new() { Stat = "Capacity", Value = 1e9 }] };
        var r = Calculator.Calculate(hive, Data);
        Assert.Equal(2.12, r.Stats["Pine Tree Forest Capacity"].Total, 8);
        Assert.Equal(96, r.Bees[0].Stats["Convert"]);
        Assert.Equal(16, r.Bees.Count);
        foreach (string text in new[] { "requires level", "requires bee type", "limit exceeded", "Total beequips", "Duplicate event", "level 26", "locked", "out of range" })
            Assert.Contains(r.Warnings, w => w.Contains(text));
    }

    [Fact]
    public void LayoutRoundTripAndFailures()
    {
        var hive = new HiveLayout { Name = "Round trip", BeequipLimit = 15, Stickers = ["Flying Rad Bee"] };
        hive.Slots[11] = new() { Bee = "Bumble", Level = 17, Gifted = true, Beequip = BeequipBudget.Best(Data.Beequips["Pinecone"]) };
        hive.Slots[11].Beequip!.Potential = 3.5;
        hive.Scenario.MatchingColorGather = 1.5;
        hive.Buffs["blue_boost"] = new() { Amount = 7, Uptime = 0.75 };
        string path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".hive.json");
        try
        {
            LayoutStore.Save(path, hive);
            var saved = LayoutStore.Load(path);
            Assert.Equal(hive.Name, saved.Name);
            Assert.Equal(3.5, saved.Slots[11].Beequip!.Potential);
            Assert.Equal(hive.Slots[11].Beequip!.Values, saved.Slots[11].Beequip!.Values);
            Assert.Equal(1.5, saved.Scenario.MatchingColorGather);
            Assert.Equal(15, saved.BeequipLimit);
            Assert.Equal(0.75, saved.Buffs["blue_boost"].Uptime);
            Assert.Equal(hive.Stickers, saved.Stickers);
            saved.Name = "Second";
            LayoutStore.Save(path, saved);
            Assert.Equal("Second", LayoutStore.Load(path).Name);
            File.WriteAllText(path, """{"formatVersion":2}""");
            Assert.Contains("newer", Assert.Throws<InvalidDataException>(() => LayoutStore.Load(path)).Message);
            foreach (string bad in new[] { "{", "{}", "null", """{"slots":[null]}""" })
            {
                File.WriteAllText(path, bad);
                Assert.Throws<InvalidDataException>(() => LayoutStore.Load(path));
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TolerantLoadAndValidationReportErrors()
    {
        var data = GameData.Load(Path.Combine(AppContext.BaseDirectory, "no-such-directory"));
        Assert.Equal(12, data.LoadProblems.Count); // one per file
        data.Combos["broken"] = new() { Code = "broken", Slots = [new(1, 1, "Foo")],
            Effects = [new() { Stat = "TestUnknown", Min = 5, Max = 1 }] };
        var problems = DataChecks.Validate(data);
        Assert.Contains(problems, p => p.Contains("unknown stat"));
        Assert.Contains(problems, p => p.Contains("unknown bee"));
        Assert.Contains(problems, p => p.Contains("exceeds maximum"));
    }

    [Fact]
    public void SensitivityAndSwapsPreserveInputAndGiveDeltas()
    {
        var hive = new HiveLayout();
        hive.Slots[0].Bee = "Basic";
        hive.Gear["bag"] = "coconut-canister";
        hive.Custom.Add(new() { Source = "Extra honey", Stat = "Honey Per Pollen", Op = EffectOp.Pct, Value = 0.2 });
        hive.Buffs["blue_boost"] = new() { On = false, Amount = 5 };
        var sensitivity = Sensitivity.Analyze(hive, Data, "bluePollen");
        Assert.Equal(0.1, sensitivity.Single(x => x.Name == "Pollen").MetricDelta, 8);
        Assert.Equal(1, sensitivity.Single(x => x.Name == "Blue Boost").MetricDelta, 8);
        Assert.True(sensitivity.Single(x => x.Name == "Extra honey").HoneyDelta < 0);
        var swaps = SwapAnalysis.Analyze(hive, Data, 0, "attack");
        Assert.Equal(45, swaps.Count);
        Assert.Equal(5, swaps.Single(s => s.Name == "Brave Bee").MetricDelta);
        Assert.Equal("Basic", hive.Slots[0].Bee);
        Assert.False(hive.Buffs["blue_boost"].On);
        var before = Calculator.Calculate(hive, Data);
        hive.Custom.Clear();
        var after = Calculator.Calculate(hive, Data);
        Assert.Equal(-0.2, LayoutComparer.Compare(before, after).Single(t => t.Stat == "Honey Per Pollen").Delta, 8);
    }
}
