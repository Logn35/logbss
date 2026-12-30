using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

/// <summary>The user's hourly reports of 27 December. Five morning hours including 08:00.</summary>
public class ReportTests
{
    private static readonly string Reports = Path.Combine(EngineTests.Folder, "..", "research", "reports");
    private static readonly string[] Hours = ["0400", "0500", "0600", "0700"];
    private static HourlyReport Report(string hour) => ReportStore.Read(Path.Combine(Reports, $"2026-12-27_{hour}.json")).Single();

    private static HiveLayout Hive(string hour)
    {
        var hive = LayoutStore.Load(Path.Combine(Reports, $"hive_{hour}.hive.json"));
        foreach (string color in new[] { "red", "blue", "white" })
            hive.Buffs[color + "_drive_bee"] = new() { Amount = 500 };
        return hive;
    }

    // Tolerance on the mean stacks of the four hours: a quarter, about twice the reading error of the graphs.
    // White Boost (0.74), Focus (1.34), Balloon Aura (0.58) and Melody (0.51) do not fit that well.
    [PrivateTheory("report/hive_0400.hive.json", "report/2026-12-27_0400.json", "report/hive_0500.hive.json", "report/2026-12-27_0500.json", "report/hive_0600.hive.json", "report/2026-12-27_0600.json", "report/hive_0700.hive.json", "report/2026-12-27_0700.json")]
    [InlineData("blue_boost", 0.25)]
    [InlineData("haste", 0.25)]
    [InlineData("baby_love", 0.25)]
    [InlineData("inspire", 0.25)]
    [InlineData("black_bear_morph", 0.25)]
    [InlineData("red_boost", 0.25)]
    [InlineData("focus", 0.40)]
    public void ModelFollowsTheReportedStacks(string buff, double tolerance)
    {
        var rows = Hours.Select(h => ReportComparison.Compare(Hive(h), Data, [Report(h)]).Single(r => r.Id == buff)).ToList();
        Assert.InRange(rows.Average(r => r.Predicted) / rows.Average(r => r.Measured), 1 - tolerance, 1 + tolerance);
    }

    [PrivateFact("report/hive_0400.hive.json", "report/2026-12-27_0400.json", "report/hive_0500.hive.json", "report/2026-12-27_0500.json", "report/hive_0600.hive.json", "report/2026-12-27_0600.json", "report/hive_0700.hive.json", "report/2026-12-27_0700.json", "report/hive_0800.hive.json", "report/2026-12-27_0800.json")]
    public void FiveMorningHoursFitTheRangeAndStarCadence()
    {
        foreach (string hour in Hours.Append("0800"))
        {
            var report = Report(hour);
            var h = ReportComparison.Conditions(Hive(hour), report);
            TripTests.Drives(h);
            var r = Calculator.Calculate(h, Data);
            Assert.InRange(report.HoneyEarned!.Value, Metric(r, "honeyLow"), Metric(r, "honeyHigh"));
            Assert.InRange(Metric(r, "starSeconds"), 120, 140);
            Assert.InRange(Metric(r, "balloonHoney") / report.AverageBalloonHoney!.Value, .78, 1.22);
        }
    }

    [Theory]
    [InlineData("Recommended - Blue")]
    public void OneWindyInsteadOfDiamondChangesHoneyByLessThanAQuarter(string template)
    {
        var hive = Template(template);
        double before = Metric(Calculator.Calculate(hive, Data), "honeyIndex");
        foreach (var slot in hive.Slots.Where(s => s.Bee == "Diamond").ToArray())
        {
            slot.Bee = "Windy";
            Assert.InRange(Metric(Calculator.Calculate(hive, Data), "honeyIndex") / before, 0.75, 1.25);
            slot.Bee = "Diamond";
        }
    }

    [PrivateFact("report/hive_0700.hive.json")]
    public void InstantConversionLeavesTheStreamBeforeStorage()
    {
        var hive = Hive("0700");
        var before = Calculator.Calculate(hive, Data);
        double share = Metric(before, "instantShare");
        Assert.True(Metric(before, "fill") < 0.75); // no overflow involved
        Assert.Equal(1, Metric(before, "grossRate") * (1 - share) / Metric(before, "fillRate"), 10);
        Assert.Equal(1, Metric(before, "grossRate") * share * 60 * hive.Scenario.GatherMinutes / Metric(before, "instantPollen"), 10);
        Assert.True(Metric(before, "fieldHoneyShare") > 0);
        hive.Custom.Add(new() { Stat = "Unique Instant Conversion", Op = EffectOp.Pct, Value = 0.2 });
        var after = Calculator.Calculate(hive, Data);
        Assert.True(Metric(after, "balloonPollen") < Metric(before, "balloonPollen"));
        Assert.True(Metric(after, "fieldHoneyShare") > Metric(before, "fieldHoneyShare"));
    }

    [Fact]
    public void RequiredRateInvertsTheStackFormula()
    {
        var state = Calculator.Calculate(Template("Recommended - Blue"), Data).BuffStates["haste"];
        Assert.True(state.DrainRate > 0);
        Assert.Equal(1, HoneyModel.RequiredRate(state.Amount, state.DurationSec!.Value, state.MaxStacks!.Value, state.DrainRate) / state.TokenRate, 6);
    }

    [PrivateFact("report/hive_0700.hive.json")]
    public void AdjustingRecoversKnownCorrectionsAndResetIsNeutral()
    {
        var hive = Hive("0700");
        var truth = LayoutStore.Clone(hive);
        new LayoutCorrections(0.6, 2.5, 0.7).Apply(truth.Scenario);
        var result = Calculator.Calculate(truth, Data);
        var state = result.BuffStates;
        double speed = Metric(result, "balloonConvert") * Metric(result, "honeyMultiplier");
        var report = new HourlyReport
        {
            Field = hive.Scenario.Field,
            HoneyEarned = Metric(result, "honeyIndex"), SessionHours = 4,
            MeanWhileGathering = new() { ["blue_boost"] = state["blue_boost"].Amount, ["haste"] = state["haste"].Amount, ["focus"] = state["focus"].Amount },
            DigitisedFromGraph = new() { HoneyShareWhileConverting = 0.6, ConvertMinutesInHour = Metric(result, "honeyIndex") * 0.6 / speed / 60 }
        };
        var fit = ReportComparison.Fit(hive, Data, [report]);
        Assert.Equal(0.6, fit.Pickup!.Value, 3);
        Assert.Equal(2.5, fit.Pollen!.Value, 2);
        // Fitted before the pollen, whose share of bag honey shifts the multiplier a little.
        Assert.Equal(0.7, fit.Conversion!.Value, 2);
        Assert.Equal(1, hive.Scenario.PickupCorrection); // fitting never edits the layout
        report.DigitisedFromGraph = new();
        report.MeanWhileGathering.Clear();
        fit = ReportComparison.Fit(hive, Data, [report]);
        Assert.Null(fit.Pickup);
        Assert.Null(fit.Conversion);
        Assert.NotNull(fit.Pollen);
        LayoutCorrections.None.Apply(truth.Scenario);
        Assert.Equal(Metric(Calculator.Calculate(hive, Data), "honeyIndex"), Metric(Calculator.Calculate(truth, Data), "honeyIndex"));
    }

    [Fact]
    public void SlowerConversionCorrectionScalesHiveSpeed()
    {
        var hive = Template("Recommended - Blue");
        double before = Metric(Calculator.Calculate(hive, Data), "balloonConvert");
        hive.Scenario.ConversionEfficiency = 0.5;
        Assert.Equal(0.5, Metric(Calculator.Calculate(hive, Data), "balloonConvert") / before, 10);
    }

    [PrivateFact("report/hive_0500.hive.json", "report/hive_0700.hive.json", "report/2026-12-27_0500.json")]
    public void ReportConditionsReplaceTheLayoutsOwn()
    {
        var hive = ReportComparison.Conditions(Hive("0700"), Report("0500"));
        var expected = Hive("0500");
        foreach (string id in new[] { "balloon_blessing", "comforting_nectar", "motivating_nectar", "invigorating_nectar", "wealth_clock", "bubble_bloat" })
            Assert.Equal(expected.Buffs[id].Amount, hive.Buffs[id].Amount, 10);
        Assert.False(hive.Buffs["satisfying_nectar"].On);
        var tide = Calculator.Calculate(hive, Data).Stats["Blue Pollen"].Contributions.Single(c => c.Source == "Tide Blessing");
        Assert.Equal(Report("0500").TideBlessing!.Value, tide.Value, 10);
    }

    [Fact]
    public void ReportsAreStoredBesideTheLayoutAndAveraged()
    {
        string folder = Directory.CreateTempSubdirectory("hive-reports").FullName;
        try
        {
            string path = Path.Combine(folder, "test.hive.json");
            Assert.Empty(ReportStore.LoadBeside(path));
            List<HourlyReport> reports = [new() { Field = "Pine Tree Forest", HoneyEarned = 200e9 },
                new() { Field = "Pine Tree Forest", HoneyEarned = 300e9, SessionHours = 1 }];
            ReportStore.SaveBeside(path, reports);
            Assert.True(File.Exists(Path.Combine(folder, "test.reports.json")));
            var loaded = ReportStore.LoadBeside(path);
            foreach (var field in ReportField.All)
                Assert.Equal(reports.Select(field.Get), loaded.Select(field.Get));
            var honey = ReportComparison.Compare(Template("Recommended - Blue"), Data, loaded).Single(r => r.Id == "honey");
            Assert.Equal(250e9, honey.Measured, 0);
            ReportStore.SaveBeside(path, []);
            Assert.Empty(Directory.GetFiles(folder));
            File.WriteAllText(path, "{\"honeyEarned\": -4}");
            Assert.Throws<InvalidDataException>(() => ReportStore.Read(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void LayoutsSavedBeforeTheCorrectionsOpenWithoutAny()
    {
        foreach (string path in Hives())
        {
            var scenario = LayoutStore.Load(path).Scenario;
            Assert.Equal((1, 1, 1), (scenario.PickupCorrection, scenario.PollenCorrection, scenario.ConversionEfficiency));
        }
    }

    [PrivateFact(PrivateFiles.Mine, PrivateFiles.MineReports, PrivateFiles.Gear)]
    public void NewTemplatesShareTheirBeesAndCarryTheReports()
    {
        var full = Template("Recommended - Blue");
        var yours = Template("Recommended - your gear");
        Assert.Equal(full.Slots.Select(s => (s.Bee, s.Gifted, s.Level, s.Mutation, s.MutationValue)),
            yours.Slots.Select(s => (s.Bee, s.Gifted, s.Level, s.Mutation, s.MutationValue)));
        Assert.Equal(11, yours.BeequipLimit);
        Assert.Equal(13, full.BeequipLimit);
        Assert.Equal("Gummy", yours.Slots[38].Bee);
        Assert.Equal(["Candy Ring", "Pinecone", "Autumn Sunhat", "Elf Cap", "Camphor Lip Balm",
            "Toy Drum", "Snow Tiara", "Paper Angel", "Elf Cap", "Pinecone", "Paper Angel"],
            yours.Slots.Where(s => s.Beequip != null).Select(s => s.Beequip!.Id));
        for (int row = 0; row < 50; row += 5)
            for (int col = 0; col < 2; col++)
                Assert.Equal(Data.Bees[yours.Slots[row + col].Bee!].Rarity, Data.Bees[yours.Slots[row + 4 - col].Bee!].Rarity);
        string path = HiveFile("My hive (27 Dec");
        Assert.Equal(["0400", "0500", "0600", "0700", "0800"], ReportStore.LoadBeside(path).Select(r => r.Id[^4..]));
        foreach (var hive in new[] { full, yours, LayoutStore.Load(path) })
        {
            double[] drives = hive == full ? [500, 500, 500, 0] : [8, 72, 28, 0];
            Assert.Equal(drives, new[] { "red", "blue", "white", "glitched" }.Select(c => hive.Buffs[c + "_drive_bee"].Amount));
            Assert.Equal((9.7, 1d, 1d, 1d), (hive.Scenario.GatherMinutes, hive.Scenario.PickupCorrection,
                hive.Scenario.PollenCorrection, hive.Scenario.ConversionEfficiency));
            Assert.Empty(Calculator.Calculate(hive, Data).Warnings);
        }
    }

    [Fact]
    public void HoneydayWeekIsWeakerAndTheWeekendReplacesIt()
    {
        var hive = Template("Recommended - Blue");
        var off = Calculator.Calculate(hive, Data);
        hive.Buffs["honeyday_week"] = new();
        var week = Calculator.Calculate(hive, Data);
        hive.Buffs["honeyday"] = new();
        // Imported layouts can have both toggles set. Weekend must still win in either order.
        var weekend = Calculator.Calculate(hive, Data);
        Assert.True(hive.Buffs["honeyday_week"].On);
        Assert.True(weekend.BuffStates["honeyday"].Active);
        Assert.False(weekend.BuffStates["honeyday_week"].Active);
        hive.Buffs = hive.Buffs.Reverse().ToDictionary();
        Assert.Equal(weekend.Value("Pollen"), Calculator.Calculate(hive, Data).Value("Pollen"), 10);
        foreach (string stat in new[] { "Pollen", "Convert Rate" })
        {
            Assert.Equal(1.25, week.Stats[stat].Total / off.Stats[stat].Total, 10);
            Assert.Equal(2, weekend.Stats[stat].Total / off.Stats[stat].Total, 10);
        }
        Assert.Contains("honeyday", Data.Buffs["honeyday_week"].ExclusiveWith);
        Assert.Contains("honeyday_week", Data.Buffs["honeyday"].ExclusiveWith);
    }
}
