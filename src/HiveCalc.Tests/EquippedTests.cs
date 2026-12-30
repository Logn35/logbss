using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.Tests;

public class EquippedTests
{
    private static readonly GameData Data = EngineTests.Data;
    private static HiveLayout Hive() => HoneyTests.Template("Recommended - Blue");
    private static HiveLayout Calibrated() => LayoutStore.Load(Path.Combine(HoneyTests.Real, PrivateFiles.Dec27));
    private static double Honey(HiveLayout h) => HoneyAnalysis.Value(Calculator.Calculate(h, Data), "honeyIndex");
    private static readonly Lazy<List<UpgradeStep>> Steps = new(() => UpgradePlanner.Rank(Hive(), Hive(), Data, []));

    [PrivateFact(PrivateFiles.Dec27)]
    public void DarkScytheIsNoGainOverTidePopper()
    {
        var hive = Calibrated();
        double before = Honey(hive);
        var lost = Equipped.Swap(hive, Data, () => hive.Gear["collector"] = "dark-scythe");
        Assert.Contains(lost, b => b.Id == "tide_blessing");
        Assert.DoesNotContain(hive.Buffs, b => b.Value.On && b.Key is "tide_blessing" or "tide_power" or "tidal_surge");
        Assert.False(hive.Buffs.GetValueOrDefault("dark_heat")?.On ?? false);
        Assert.True(Honey(hive) < before);
        Assert.DoesNotContain(UpgradePlanner.Rank(Calibrated(), Calibrated(), Data, []), s => s.Name.Contains("Dark Scythe"));
    }

    [Fact]
    public void TryingGearLeavesTheOriginalAsItWas()
    {
        var hive = Hive();
        string before = JsonSerializer.Serialize(hive);
        UpgradePlanner.Rank(hive, hive, Data, []);
        Assert.Equal(before, JsonSerializer.Serialize(hive));
        // Also when a trial shares the buff entries.
        var trial = LayoutStore.Clone(hive);
        trial.Buffs = new(hive.Buffs);
        Equipped.Swap(trial, Data, () => trial.Gear["collector"] = "dark-scythe");
        Assert.Equal(before, JsonSerializer.Serialize(hive));
    }

    [Fact]
    public void EveryDependentBuffGoesOffWithItsItemAndNoOtherDoes()
    {
        foreach (var buff in Data.Buffs.Values.Where(b => b.RequiresGear.Length > 0 || b.RequiresPassive != null))
        {
            var hive = Hive();
            hive.Gear.Clear();
            hive.Amulets.Clear();
            string? slot = buff.RequiresGear.Length > 0 ? Data.Gear[buff.RequiresGear[0]].Slot : null;
            if (slot != null) hive.Gear[slot] = buff.RequiresGear[0];
            else hive.Amulets["star"] = new() { Id = "star_supreme", Passives = [buff.RequiresPassive!] };
            hive.Buffs = new() { [buff.Id] = new() { Amount = 3, Uptime = .5 }, ["badge_honey"] = new() { Amount = 5 } };
            // A second item with the same buff keeps it on.
            if (buff.RequiresGear.Length > 1) Assert.Empty(Equipped.Swap(hive, Data, () => hive.Gear[slot!] = buff.RequiresGear[1]));
            Assert.Equal([buff.Id], Equipped.Swap(hive, Data, () => { if (slot != null) hive.Gear.Remove(slot); else hive.Amulets["star"].Passives = []; }).Select(b => b.Id));
            Assert.False(hive.Buffs[buff.Id].On);
            Assert.Equal(3, hive.Buffs[buff.Id].Amount);
            Assert.True(hive.Buffs["badge_honey"].On);
            // Wearing it again does not switch the buff on unasked.
            Assert.Empty(Equipped.Swap(hive, Data, () => { if (slot != null) hive.Gear[slot] = buff.RequiresGear[0]; else hive.Amulets["star"].Passives = [buff.RequiresPassive!]; }));
            Assert.False(hive.Buffs[buff.Id].On);
        }
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void UncertainRowsComeLastAndSayWhy()
    {
        var steps = UpgradePlanner.Rank(Calibrated(), Calibrated(), Data, []);
        Assert.Equal(steps.OrderBy(s => s.Uncertain).Select(s => s.Name), steps.Select(s => s.Name));
        Assert.All(steps.Where(s => s.Uncertain), s => Assert.NotEmpty(s.Note));
        Assert.DoesNotContain(steps, s => s.Kind == "Amulet" && s.Name.Contains("Max Blue Boost Stacks"));
        // From a weak tool the Dark Scythe may be better, but its colours are assumed and its flames are missing.
        var hive = Calibrated();
        Equipped.Swap(hive, Data, () => hive.Gear["collector"] = "scooper");
        foreach (string id in new[] { "dark-scythe", "tide-popper" }) Assert.NotEmpty(Equipped.LeftOut(hive, Data.Gear[id], Data));
        hive.Gear["collector"] = "scooper";
        var tools = UpgradePlanner.Rank(hive, hive, Data, []).Where(s => s.Kind == "Gear" && Data.Gear.Values.Any(g => g.Slot == "collector" && s.Name.StartsWith(g.Name))).ToArray();
        Assert.All(tools.Where(s => s.Name.StartsWith("Dark Scythe")), s => { Assert.True(s.Uncertain); Assert.Contains("Assumed", s.Note); Assert.Contains("Dark Heat", s.Note); });
        Assert.DoesNotContain(steps, s => Data.Gear.Values.Any(g => g.Unobtainable && s.Name.StartsWith(g.Name)));
    }

    [Fact]
    public void ABuffWithoutItsItemGivesAWarning()
    {
        var hive = Hive();
        Assert.DoesNotContain(Calculator.Calculate(hive, Data).Warnings, w => w.Contains("Tide Blessing"));
        hive.Gear["collector"] = "dark-scythe";
        Assert.Contains("Tide Blessing is on but requires Tide Popper.", Calculator.Calculate(hive, Data).Warnings);
    }

    [Fact]
    public void TidePopperIsSuggestedWithTheBlessingItKeepsUp()
    {
        var hive = HoneyTests.Template("Recommended - Blue");
        Equipped.Swap(hive, Data, () => hive.Gear["collector"] = "petal-wand");
        var step = UpgradePlanner.Rank(hive, hive, Data, []).Single(s => s.Kind == "Gear" && s.Name.StartsWith("Tide Popper"));
        Assert.Contains("Assumes full Tide Blessing", step.Note);
        Assert.DoesNotContain("also gives Tide Blessing", step.Note);
        Assert.True(step.Layout.Buffs["tide_blessing"] is { On: true, Amount: 4 });
        Assert.False(hive.Buffs["tide_blessing"].On);

        // The gear list shows the same gain and leaves a blessing the player has set alone.
        double before = Honey(hive);
        var worn = LayoutStore.Clone(hive);
        Assert.Equal(["tide_blessing"], Equipped.Wear(worn, Data, "collector", "tide-popper").Kept.Select(b => b.Id));
        Assert.Equal(step.After, Honey(worn), 1.0);
        Assert.True(Honey(worn) > before);
        worn.Buffs["tide_blessing"].On = false;
        Assert.Empty(Equipped.Wear(worn, Data, "collector", "tide-popper").Kept);
        Assert.False(worn.Buffs["tide_blessing"].On);
    }

    [Fact]
    public void AmuletRowsAreRollsTheGameCanGive()
    {
        var hive = Hive();
        var rows = Steps.Value.Where(s => s.Kind == "Amulet").ToArray();
        Assert.NotEmpty(rows);
        foreach (var layout in rows.Select(s => s.Layout).Append(hive))
            foreach (var amulet in layout.Amulets.Values)
            {
                var def = Data.Amulets[amulet.Id];
                foreach (var group in def.Groups)
                    Assert.True(amulet.Stats.Count(s => def.Pool.Any(p => p.Group == group.Group && p.Stat == s.Stat && p.Op == s.Op)) <= group.Select, def.Name);
            }
        Assert.DoesNotContain("\"Group\"", JsonSerializer.Serialize(rows[0].Layout), StringComparison.OrdinalIgnoreCase);
    }
}
