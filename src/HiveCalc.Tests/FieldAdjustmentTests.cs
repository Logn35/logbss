using System.Text.Json;
using System.Text.Json.Nodes;
using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class FieldAdjustmentTests
{
    private const string Pine = "Pine Tree Forest", Bamboo = "Bamboo Field", Rose = "Rose Field";

    private static HiveLayout Hive() => Template("Recommended - Blue");

    private static double Hourly(HiveLayout hive) => Metric(Calculator.Calculate(hive, Data), "honeyIndex");

    private static void Set(Scenario s, string field, int hours, double pollen, HoneyRange? range = null)
    {
        s.Field = field;
        new LayoutCorrections(.9, pollen, 1.1) { Hours = hours, Range = range }.Apply(s);
    }

    [Fact]
    public void FittingUsesOnlyMatchingFullHoursWithUsableValues()
    {
        var hive = Hive();
        hive.Scenario.Field = Bamboo;
        HourlyReport a = new() { Field = " bamboo field ", HoneyEarned = 100e9 },
            b = new() { Field = Bamboo, HoneyEarned = 120e9 },
            other = new() { Field = Pine, HoneyEarned = 9e12 },
            unknown = new() { HoneyEarned = 8e12 },
            part = new() { Field = Bamboo, SessionHours = .5, HoneyEarned = 7e12 },
            empty = new() { Field = Bamboo };
        var fit = ReportComparison.Fit(hive, Data, [a, b, other, unknown, part, empty]);
        Assert.Equal(ReportComparison.Fit(hive, Data, [a, b]), fit);
        Assert.Equal(2, fit.Hours);
        Assert.Equal(2, fit.Range!.Hours);
        Assert.Null(hive.Scenario.OwnAdjustment);
        fit.Apply(hive.Scenario);
        Assert.True(Tuning.Checked(hive, Data));
        Assert.Equal(Tuning.Own, Tuning.Basis(hive.Scenario));
        Assert.Equal(2, hive.Scenario.OwnAdjustment!.Hours);
        Assert.Equal(1, hive.Scenario.PickupCorrection);

        var measured = ReportComparison.Summary(hive, Data, [a, b, other, unknown, part]).Single();
        Assert.Equal(2, measured.Hours);
        Assert.Equal(110e9, measured.Measured);
    }

    [Fact]
    public void FieldSwitchBorrowsTheMostHoursAndShowsTheSource()
    {
        var hive = Hive();
        var s = hive.Scenario;
        Set(s, Pine, 5, 1.25);
        Set(s, Bamboo, 2, .75);
        Assert.Equal(.75, s.PollenCorrection);
        Assert.True(Tuning.Checked(hive, Data));
        s.Field = Rose;
        Assert.Equal(1.25, s.PollenCorrection);
        Assert.StartsWith("Using the calibration from Pine Tree Forest", Tuning.Source(s));
        Assert.Equal("Calibrated in Pine Tree Forest, not verified in Rose Field.", Tuning.Basis(s));
        Assert.Equal(Tuning.Basis(s), Tuning.Warning(hive, Data));
        Assert.False(Tuning.Checked(hive, Data));

        Set(s, Pine, 2, 1.25);
        s.Field = Rose;
        Assert.Equal(Bamboo, s.ActiveAdjustment().Field);
        s.Field = Pine;
        Assert.Equal(1.25, s.PollenCorrection);
        Assert.Equal("Calibration for Pine Tree Forest (hourly reports).", Tuning.Source(s));
    }

    [Fact]
    public void BorrowingWidensTheRangeWithoutChangingScores()
    {
        var hive = Hive();
        var s = hive.Scenario;
        Set(s, Pine, 3, 1.1, new(.4, 1.4, 3));
        var (checkedRange, _) = HoneyRange.For(hive, Data);
        s.Field = Bamboo;
        var (borrowed, note) = HoneyRange.For(hive, Data);
        Assert.True(borrowed.Low < checkedRange.Low);
        Assert.True(borrowed.High > checkedRange.High);
        Assert.Contains("Extra allowance", note);
        var before = Calculator.Calculate(hive, Data);
        Set(s, Pine, 3, 1.1, new(.95, 1.05, 3));
        s.Field = Bamboo;
        var after = Calculator.Calculate(hive, Data);
        Assert.Equal(Metric(before, "honeyIndex"), Metric(after, "honeyIndex"));
        Assert.Equal(Metric(before, "robust"), Metric(after, "robust"));
        var (range, _) = HoneyRange.For(hive, Data);
        Assert.True(range.Low < HoneyRange.Observed.Low);
        Assert.True(range.High > HoneyRange.Observed.High);
    }

    [Fact]
    public void ReportReplayOptimizerAndUpgradeStepsResolveTheFieldTheyCalculate()
    {
        var hive = Hive();
        Set(hive.Scenario, Bamboo, 2, .75);
        double bambooHoney = Hourly(hive);
        Set(hive.Scenario, Pine, 4, 1.25);
        var report = new HourlyReport { Field = Bamboo, HoneyEarned = bambooHoney };
        Assert.Equal(bambooHoney, Hourly(ReportComparison.Conditions(hive, report)));
        Assert.Equal(0, ReportComparison.Error(hive, Data, report).Honey!.Value, 10);
        hive.Scenario.Field = Bamboo;
        var target = LayoutStore.Clone(hive);
        target.Scenario.Field = Pine;
        target.Buffs["blue_drive_bee"] = new() { On = true, Amount = 500 };
        var steps = UpgradePlanner.Rank(hive, target, Data, []);
        Assert.NotEmpty(steps);
        Assert.All(steps, step =>
        {
            Assert.Equal(bambooHoney, step.Before);
            Assert.Equal(Bamboo, step.Layout.Scenario.Field);
            Assert.Equal(.75, step.Layout.Scenario.PollenCorrection);
        });
        var winner = HiveOptimizer.Optimize(hive, Data, new()
        {
            Metric = "honeyIndex", Threads = 1, Restarts = 1, Iterations = 1, Pinned = [.. Enumerable.Range(0, 50)]
        });
        Assert.Equal(bambooHoney, winner.StartScore);
        Assert.Equal(Bamboo, winner.Layout.Scenario.Field);
        Assert.Equal(1.25, ReportComparison.Conditions(winner.Layout, new() { Field = Pine }).Scenario.PollenCorrection);
    }

    [Fact]
    public void OldFactorsMigrateAndNewFilesKeepTheOldFieldsAndVersion()
    {
        var original = Hive();
        Set(original.Scenario, Bamboo, 4, .781234567891, new(.9, 1.1, 4));
        double expected = Hourly(original);
        var json = JsonSerializer.SerializeToNode(original, GameData.Json)!.AsObject();
        json["scenario"]!.AsObject().Remove("fieldAdjustments");
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".hive.json");
        try
        {
            File.WriteAllText(path, json.ToJsonString());
            var loaded = LayoutStore.Load(path);
            Assert.Equal(expected, Hourly(loaded));
            Assert.Equal(4, loaded.Scenario.OwnAdjustment!.Hours);
            Set(loaded.Scenario, Pine, 2, 1.25);
            loaded.Scenario.Field = Bamboo;
            LayoutStore.Save(path, loaded, backup: false);
            using var saved = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(1, saved.RootElement.GetProperty("formatVersion").GetInt32());
            var scenario = saved.RootElement.GetProperty("scenario");
            Assert.Equal(.781234567891, scenario.GetProperty("pollenCorrection").GetDouble());
            Assert.Equal(1.1, scenario.GetProperty("conversionEfficiency").GetDouble());
            Assert.Equal(4, scenario.GetProperty("reportRange").GetProperty("hours").GetInt32());
            loaded = LayoutStore.Load(path);
            Assert.Equal(expected, Hourly(loaded));
            loaded.Scenario.Field = Pine;
            Assert.Equal(1.25, loaded.Scenario.PollenCorrection);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ManualEditsAndUndoOnlyChangeTheCurrentField()
    {
        var hive = Hive();
        var s = hive.Scenario;
        Set(s, Pine, 4, 1.25);
        s.Field = Bamboo;
        s.PollenCorrection = .8;
        s.ConversionEfficiency = .7;
        s.PickupCorrection = .6;
        Assert.Equal(new(.6, .8, .7), s.OwnAdjustment);
        Assert.False(Tuning.Checked(hive, Data));
        Assert.Equal("Manual calibration for Bamboo Field.", Tuning.Basis(s));
        s.UndoAdjustment();
        Assert.Null(s.OwnAdjustment);
        Assert.Equal(1.25, s.PollenCorrection);
        s.Field = Pine;
        Assert.Equal(4, s.OwnAdjustment!.Hours);
        s.UndoAdjustment();
        Assert.Equal(LayoutCorrections.None, LayoutCorrections.Of(s));
        Assert.Equal(Tuning.Default, Tuning.Basis(s));
    }
}
