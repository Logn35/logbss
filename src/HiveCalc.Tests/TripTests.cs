using System.Text.Json;
using System.Text.Json.Nodes;
using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class TripTests
{
    internal static void Drives(HiveLayout hive)
    {
        foreach (var (name, value) in new[] { ("red", 8), ("blue", 72), ("white", 28), ("glitched", 0) })
            hive.Buffs[name + "_drive_bee"] = new() { On = value > 0, Amount = value };
        hive.Scenario.PickupCorrection = 1.01;
    }

    private static HiveLayout User(int blessing = 46, double bloat = 6, bool extract = true, bool calibrated = true)
    {
        var h = calibrated ? LayoutStore.Load(Path.Combine(Real, PrivateFiles.Dec27)) : Template("Recommended - Blue");
        Drives(h);
        Honeyday.Set(h, HoneydayBonus.Week);
        h.Buffs["blue_extract"] = new() { On = extract };
        h.Buffs["balloon_blessing"] = new() { Amount = blessing };
        h.Buffs["bubble_bloat"] = new() { Amount = (bloat - 1) / 2 };
        h.Buffs["tide_blessing"] = new() { Amount = 1.8 };
        h.Buffs["wealth_clock"] = h.Buffs["field_boost"] = new() { On = false };
        foreach (var (name, value) in new[] { ("comforting", 84), ("motivating", 87), ("satisfying", 1), ("refreshing", 66), ("invigorating", 74) })
            h.Buffs[name + "_nectar"] = new() { Amount = value * .24 };
        return h;
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void BloatAccruesAndDecaysAcrossReturns()
    {
        Assert.Equal(134, HoneyModel.AdvanceBloat(0, 1, 1, 2, 1, 1));
        Assert.Equal(9000, HoneyModel.AdvanceBloat(8999, 1, 1));
        Assert.Equal(0, HoneyModel.AdvanceBloat(30, 60));
        var h = User(bloat: 2);
        h.Buffs["pop_star_aura"] = new() { On = false };
        var cycles = ReportComparison.Cycles(h, Data, new() { Trips = [new(), new()] }).ToArray();
        var first = cycles[0].Result;
        Assert.Equal(1800 - 60 * Metric(first, "cycleMinutes"), first.NextBloatSeconds, 6);
        Assert.Equal(first.NextBloatSeconds, cycles[1].Result.BuffStates["bubble_bloat"].Amount * 3600, 6);
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void RestartBuildsUpFromColdAndRespectsExplicitSeed()
    {
        var h = User();
        var report = new HourlyReport { SessionHours = .5, BubbleBloat = 6, Blessing = 46 };
        var cycles = ReportComparison.Cycles(h, Data, report).ToArray();
        Assert.True(cycles.Length > 1);
        Assert.False(cycles[0].Result.BuffStates["bubble_bloat"].Active);
        Assert.True(cycles[1].Result.BuffStates["bubble_bloat"].Amount > 0);
        Assert.True(cycles[1].Result.BuffStates["balloon_blessing"].Amount > 0);
        Assert.Equal(30, cycles.Sum(c => c.Weight * Metric(c.Result, "cycleMinutes")), 6);
        report.Trips = [new(37, 3.76), new(39)];
        var seeded = ReportComparison.Cycles(h, Data, report).ToArray();
        Assert.Equal(1.38, seeded[0].Result.BuffStates["bubble_bloat"].Amount, 6);
        Assert.Equal(seeded[0].Result.NextBloatSeconds, seeded[1].Result.BuffStates["bubble_bloat"].Amount * 3600, 6);
    }

    [Fact]
    public void PassLeavesFieldProductionUnchanged()
    {
        var h = User(calibrated: false);
        h.Buffs["x2_convert_speed"] = new() { On = false };
        var off = Calculator.Calculate(h, Data);
        h.Buffs["x2_convert_speed"].On = true;
        var on = Calculator.Calculate(h, Data);
        foreach (string id in new[] { "bagPollen", "balloonPollen", "instantPollen", "tripMinutes" })
            Assert.Equal(Metric(off, id), Metric(on, id));
        Assert.Equal(Metric(off, "convertMinutes"), Metric(on, "convertMinutes") * 2, 6);
    }

    [Fact]
    public void SunhatAcceptsObservedRollAndFormatsUnknownPercent()
    {
        var choice = new BeequipChoice { Id = "Autumn Sunhat" };
        string key = "bee:Convert Amount:Pct";
        choice.Values[key] = .21;
        Assert.Empty(BeequipBudget.Calculate(choice, Data.Beequips[choice.Id]).Problems);
        choice.Values[key] = .99;
        Assert.Contains("99%", Assert.Single(BeequipBudget.Calculate(choice, Data.Beequips[choice.Id]).Problems));
    }

    [Fact]
    public void CandyRingUpgradesCountInFull()
    {
        double Honey(double convert)
        {
            var h = User(calibrated: false);
            foreach (var slot in h.Slots) slot.Beequip = null;
            h.Slots[11] = new HiveSlot { Bee = "Diamond", Gifted = true, Level = 20, Beequip = new() { Id = "Candy Ring", Values = { ["bee:Convert Amount:Pct"] = convert } } };
            var r = Calculator.Calculate(h, Data);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("recorded range"));
            return Metric(r, "honeyIndex");
        }
        Assert.True(Honey(.49) > Honey(.30));
    }

    [Fact]
    public void LostBagSkipsOnlyBagConversion()
    {
        var h = User(calibrated: false);
        Assert.False(h.Scenario.BagLostOnReturn);
        var kept = Calculator.Calculate(h, Data);
        h.Scenario.BagLostOnReturn = true;
        var lost = Calculator.Calculate(h, Data);
        Assert.Equal(0, Metric(lost, "bagPollen"));
        Assert.Equal(Metric(kept, "balloonHoney"), Metric(lost, "balloonHoney"));
        Assert.True(Metric(kept, "honeyPerCycle") > Metric(lost, "honeyPerCycle"));
        Assert.Equal(Metric(kept, "bagPollen") / Metric(kept, "hiveConvert"),
            60 * (Metric(kept, "convertMinutes") - Metric(lost, "convertMinutes")), 6);
    }

    [Fact]
    public void HighCapLeavesRawBlueBoostAlone()
    {
        var h = User(calibrated: false);
        h.Custom.Add(new() { Stat = "Max Blue Boost Stacks", Op = EffectOp.Add, Value = 2 });
        var report = new HourlyReport { MeanWhileGathering = new() { ["blue_boost"] = 5 } };
        Assert.DoesNotContain(ReportComparison.Compare(h, Data, [report]), r => r.Id == "blue_boost");
        Assert.Empty(ReportComparison.PickupErrors(Calculator.Calculate(h, Data), report));
        Assert.Equal(5, report.MeanWhileGathering["blue_boost"]);
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void RisingBloatHourUsesSessionHoneyAndOneExtract()
    {
        (int Blessing, double Bloat)[] stages = [(37, 3.76), (39, 4.3), (40, 4.8), (42, 5.2), (44, 5.6), (45, 6), (46, 6)];
        var rows = stages.Select((p, i) => Calculator.Calculate(User(p.Blessing, p.Bloat, i < 2), Data)).ToArray();
        double average(string id) => rows.Sum(r => Metric(r, id) * Metric(r, "cycleMinutes")) / rows.Sum(r => Metric(r, "cycleMinutes"));
        var report = new HourlyReport { SessionHours = 52.6 / 60, SessionHoney = 2.019e12,
            Trips = stages.Select((p, i) => new ReportTrip(p.Blessing, p.Bloat, i < 2)).ToList() };
        var comparison = ReportComparison.Compare(User(), Data, [report]).Single(r => r.Id == "honey");
        Assert.Equal(average("honeyIndex"), comparison.Predicted, 1);
        Assert.Equal(2.019e12 * 60 / 52.6, comparison.Measured, 1);
        Assert.InRange(2.019e12 * 60 / 52.6, average("honeyLow"), average("honeyHigh"));
        Assert.InRange(rows.Average(r => Metric(r, "balloonHoney")) / 209.5e9, .78, 1.22);
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void EarlyReturnStopsEarningAndExplainsWhy()
    {
        var h = User();
        Assert.True(h.Scenario.GoHomeWhenFull);
        double original = Metric(Calculator.Calculate(h, Data), "honeyIndex");
        // Composition of the previously selected 22-Tadpole hive. Same gear as the control.
        string[] bees = "Tabby Music Tadpole Digital Tadpole Tadpole Bear Ninja Hasty Tadpole Stubborn Tadpole Bubble Commander Tadpole Looker Photon Music Diamond Tadpole Tadpole Lion Precise Windy Shy Diamond Basic Demon Hasty Cobalt Tadpole Tadpole Rad Tadpole Cool Tadpole Tadpole Tadpole Tadpole Tadpole Frosty Tadpole Tadpole Tadpole Bomber Tadpole Tadpole Music Tadpole Bucko".Split(' ');
        foreach (var (i, bee) in bees.Index()) h.Slots[i] = new() { Bee = bee, Level = h.Slots[i].Level, Gifted = true };
        var first = Calculator.Calculate(h, Data);
        Assert.Equal(0, Metric(first, "balloonsPerSecond"));
        Assert.Equal(1, Metric(first, "fullChance"));
        Assert.InRange(Metric(first, "fullMinutes"), .01, 1);
        Assert.Equal(.25, Metric(first, "tripMinutes") - Metric(first, "fullMinutes"), 9);
        Assert.Contains("Bag full", first.Metrics.Single(m => m.Id == "honeyIndex").Explanation);
        Assert.True(Metric(first, "honeyIndex") < original * .65);
        Assert.Equal(Metric(first, "honeyIndex"), HiveOptimizer.Score(h, Data, new() { Metric = "honeyIndex" }));
        h.Scenario.GatherMinutes = 20;
        Assert.Equal(Metric(first, "honeyPerCycle"), Metric(Calculator.Calculate(h, Data), "honeyPerCycle"));
        h.Scenario.GoHomeWhenFull = false;
        Assert.Equal(20, Metric(Calculator.Calculate(h, Data), "tripMinutes"));
    }

    [Fact]
    public void EmptyStartAndExplicitBounds()
    {
        var h = User(calibrated: false);
        foreach (var s in h.Slots) { s.Bee = null; s.Beequip = null; }
        var options = new OptimizerOptions { Iterations = 10, Restarts = 2, Minimum = new() { ["Basic"] = 2 }, Maximum = new() { ["Buoyant"] = 0 } };
        var r = HiveOptimizer.Optimize(h, Data, options);
        Assert.Equal(50, r.NewBees);
        Assert.True(r.Layout.Slots.Count(s => s.Bee == "Basic") >= 2);
        Assert.DoesNotContain(r.Layout.Slots, s => s.Bee == "Buoyant");
        Assert.Equal(r.Score, HiveOptimizer.Optimize(h, Data, options).Score);
    }

    [Fact]
    public void LegacyCalibrationIsResetOnLoadOnly()
    {
        var h = User(calibrated: false);
        h.Scenario.PickupCorrection = .2;
        h.Scenario.PollenCorrection = 11.72;
        string path = Path.GetTempFileName();
        try
        {
            var legacy = JsonSerializer.SerializeToNode(h, GameData.Json)!;
            legacy["scenario"]!.AsObject().Remove("fieldAdjustments");
            File.WriteAllText(path, legacy.ToJsonString());
            var loaded = LayoutStore.Load(path);
            Assert.Equal(LayoutCorrections.None, LayoutCorrections.Of(loaded.Scenario));
            const string warning = "Outdated calibration removed. Using the default calibration.";
            Assert.EndsWith(warning, loaded.Notes);
            Assert.Contains(warning, Calculator.Calculate(loaded, Data).Warnings);

            const string legacyNotes = "Original notes.\nObsolete tuning removed. Using standard report calibration.";
            loaded.Notes = legacyNotes;
            LayoutStore.Save(path, loaded);
            var reloaded = LayoutStore.Load(path);
            Assert.Equal(legacyNotes, reloaded.Notes);
            Assert.Contains(warning, Calculator.Calculate(reloaded, Data).Warnings);
            Assert.Equal(.2, h.Scenario.PickupCorrection);
        }
        finally { File.Delete(path); }
    }
}
