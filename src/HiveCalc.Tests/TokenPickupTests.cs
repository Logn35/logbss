using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class TokenPickupTests
{
    [Fact]
    public void OldLayoutsDefaultToNoExternalCloudsNoDrivesAndCalibratedFlowers()
    {
        var hive = LayoutStore.Load(Path.Combine(Examples, "Guide - Baseline Blue (bare minimum).hive.json"));
        Assert.Equal(0, hive.Scenario.CloudShare);
        Assert.Equal(0, hive.Scenario.MapCorruptionShare);
        Assert.Equal(0.5, hive.Scenario.DupedCollectShare);
        Assert.Equal(1, hive.Scenario.PollinationFactor);
        Assert.DoesNotContain(hive.Buffs, p => p.Key.EndsWith("_drive_bee") && p.Value.On);
    }

    [Fact]
    public void SpendingHasteLowersStacksAndDirectPickup()
    {
        var hive = Template("Recommended - Blue");
        // Pickup grows with token life, so a zero lifespan can no longer isolate the drain. The drain wins outright now.
        var windy = hive.Slots.Single(s => s.Bee == "Windy");
        windy.Bee = "Diamond";
        var before = Calculator.Calculate(hive, Data);
        windy.Bee = "Windy";
        var after = Calculator.Calculate(hive, Data);
        Assert.True(Metric(after, "tornadoUptime") > 0);
        Assert.True(after.BuffStates["haste"].Amount < before.BuffStates["haste"].Amount);
        Assert.True(Metric(after, "directPickup") < Metric(before, "directPickup"));
    }

    [Fact]
    public void SweepRecoversLinksAndOnlyMissedBalloonsUsingPartialOverlap()
    {
        var hive = Template("Recommended - Blue");
        var data = HoneyTests.WithoutParties(); // party tokens have another lifetime
        hive.Slots.Single(s => s.Bee == "Digital").Bee = "Diamond"; // its copies would change with Haste
        var windy = hive.Slots.Single(s => s.Bee == "Windy");
        windy.Bee = "Diamond";
        var before = Calculator.Calculate(hive, data);
        windy.Bee = "Windy";
        var r = Calculator.Calculate(hive, data);
        // Tornado also clears Haste, so the player walks into fewer Links. The sweep shows once that is divided out.
        static double Walking(CalcResult x) => 1 - Math.Pow(1 - Metric(x, "directPickup"),
            Data.Tokens["Token Link"].Lifespan * x.Stats["Ability Token Lifespan"].Total / HoneyModel.TypicalTokenLife);
        Assert.True(r.BuffStates["haste"].Amount < before.BuffStates["haste"].Amount);
        Assert.True(Metric(r, "tokenLinks") / Walking(r) > Metric(before, "tokenLinks") / Walking(before));
        var storm = HoneyModel.Tornado(20, r.BuffStates["haste"].Amount);
        double mu = -Math.Log(1 - Metric(r, "tornadoUptime")) / storm.Lifetime;
        double t = Data.Tokens["Inflate Balloon"].Lifespan * r.Stats["Ability Token Lifespan"].Total;
        double span = t + storm.Lifetime;
        double overlap = t * storm.Lifetime / span;
        double sweep = (1 - Math.Exp(-mu * span)) * (1 - Math.Exp(-10 * storm.Speed / 4 * overlap / 713));
        Assert.Equal(0.9 + 0.1 * sweep, 0.9 * Metric(r, "balloonsPerSecond") / Metric(before, "balloonsPerSecond"), 9);
    }

    [Fact]
    public void SolverConvergesAndMatchesFinalWalkingSpeed()
    {
        foreach (var path in Hives())
        {
            var hive = LayoutStore.Load(path);
            var r = Calculator.Calculate(hive, Data);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("converge"));
            double speed = r.Stats.GetValueOrDefault("Player Movespeed")?.Total ?? 20;
            Assert.Equal(1 - Math.Exp(-LinkCalibration.For(hive.Scenario).PickupPerSecond * speed / HoneyModel.ReferenceMovespeed * HoneyModel.TypicalTokenLife),
                Metric(r, "directPickup"), 10);
        }
        var both = Template("Recommended - Blue", 98);
        Assert.Contains(both.Slots, s => s.Bee == "Digital");
        both.Scenario.DupedCollectShare = 1;
        both.Scenario.MapCorruptionShare = 0.5;
        var result = Calculator.Calculate(both, Data);
        Assert.Empty(result.Warnings);
        Assert.True(Metric(result, "copiesPerSecond") > 0);
        Assert.Equal(Metric(result, "tokenLinks"), Metric(Calculator.Calculate(both, Data), "tokenLinks"));
    }

    [Fact]
    public void ShorterHasteReducesDirectPickup()
    {
        var hive = Template("Recommended - Blue");
        var baseline = Calculator.Calculate(hive, Data);
        hive.Custom.Add(new() { Stat = "Haste Duration", Op = EffectOp.Mul, Value = 0.5 });
        Assert.True(Metric(Calculator.Calculate(hive, Data), "directPickup") < Metric(baseline, "directPickup"));
    }

    [Theory]
    [InlineData(0, 11, 7)]
    [InlineData(10, 26, 25)]
    public void TornadoAtLevelTwenty(double haste, double seconds, double speed)
    {
        Assert.Equal(new HoneyModel.TornadoStats(seconds, speed, 1.1, 10), HoneyModel.Tornado(20, haste));
    }

    [Fact]
    public void OwnWindyOnlyAmplifiesExternalClouds()
    {
        var layout = new HiveLayout();
        layout.Slots[0] = new() { Bee = "Windy", Gifted = true };
        var dry = Calculator.Calculate(layout, Data);
        Assert.DoesNotContain(dry.BuffStates, b => b.Key.StartsWith("cloud_boost") && b.Value.Active);
        layout.Scenario.CloudShare = 0.3;
        var gifted = Calculator.Calculate(layout, Data);
        layout.Slots[0].Gifted = false;
        var ordinary = Calculator.Calculate(layout, Data);
        Assert.Equal(0.075, ordinary.Stats["Pollen"].Pct, 10);
        Assert.Equal(0.15, gifted.Stats["Pollen"].Pct, 10);
        Assert.Equal(0.03, ordinary.Stats["Unique Instant Conversion"].Total, 10);
        Assert.Equal(0.06, gifted.Stats["Unique Instant Conversion"].Total, 10);
    }

    [Fact]
    public void DriveExpansionAndCopiesIncludeBalloons()
    {
        var hive = new HiveLayout();
        hive.Slots[0] = new() { Bee = "Buoyant", Level = 20 };
        double original = Metric(Calculator.Calculate(hive, Data), "balloonsPerSecond");
        hive.Slots[1] = new() { Bee = "Digital", Level = 20, Gifted = true };
        hive.Scenario.DupedCollectShare = 0;
        var missed = Calculator.Calculate(hive, Data);
        Assert.Equal(original, Metric(missed, "balloonsPerSecond"));
        Assert.Equal(0, Metric(missed, "copiesPerSecond"));
        hive.Scenario.DupedCollectShare = 0.5;
        var empty = Calculator.Calculate(hive, Data);
        Assert.True(Metric(empty, "glitchUptime") > 0);
        Assert.Equal(0.09, Metric(empty, "copyChance"), 10);
        foreach (string color in new[] { "red", "blue", "white", "glitched" })
            hive.Buffs[color + "_drive_bee"] = new() { Amount = 500 };
        var full = Calculator.Calculate(hive, Data);
        Assert.True(Metric(full, "copiesPerSecond") > Metric(empty, "copiesPerSecond"));
        Assert.Equal(0.23, Metric(full, "copyChance"), 10);
        Assert.Equal(1.25, full.Bees[1].Stats["Ability Rate"], 10);
        Assert.Equal(1000, full.Bees[1].Stats["Convert Amount"]);
        Assert.Equal(125, full.Bees[1].Stats["Gather Amount"]);
        foreach (string stat in new[] { "Gather", "Convert", "Attack" })
            Assert.True(full.Bees[1].Stats[stat] > empty.Bees[1].Stats[stat]);
        hive.Scenario.MapCorruptionShare = 1;
        Assert.Equal(original * 1.115, Metric(Calculator.Calculate(hive, Data), "balloonsPerSecond"), 10);
    }

    [Fact]
    public void PollinationScalesFillIncludingTornadoWithoutChangingStorage()
    {
        var hive = Template("Recommended - Blue", 98);
        hive.Scenario.GoHomeWhenFull = false;
        var full = Calculator.Calculate(hive, Data);
        hive.Scenario.PollinationFactor = 0.7;
        var reduced = Calculator.Calculate(hive, Data);
        Assert.Equal(Metric(full, "storageRate"), Metric(reduced, "storageRate"));
        Assert.Equal(0.7, Metric(reduced, "fill") / Metric(full, "fill"), 10);
        Assert.True(Metric(full, "tornadoRate") > 0);
        Assert.Equal(0.7, Metric(reduced, "tornadoRate") / Metric(full, "tornadoRate"), 10);
    }
}
