using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class HoneyRangeTests
{
    // Frozen base runs of research/hours28 under each observation's own conditions, B/h.
    [PrivateFact(PrivateFiles.Dec27)]
    public void DefaultRangeEnclosesEveryMeasuredRateWithEitherExtractState()
    {
        (double Actual, double Model)[] rows =
        [
            (195.3, 177.7029), (209.5, 194.9612), (289.7, 254.9783),
            (258.4, 268.1212), (322.6, 317.5547), (2303.0418, 2255.2180),
            (2018, 2558.4140), (2018, 2803.9715), (1879, 3047.5232), (1879, 3195.3643),
            (815.0553, 1059.9367), (1183.74, 1477.8697)
        ];
        var result = Calculator.Calculate(LayoutStore.Load(Path.Combine(Real, "new hive 27 Dec.hive.json")), Data);
        double low = Metric(result, "honeyLow") / Metric(result, "honeyIndex");
        double high = Metric(result, "honeyHigh") / Metric(result, "honeyIndex");
        foreach (var (actual, model) in rows) Assert.InRange(actual, model * low, model * high);
        Assert.Equal(Math.Floor(rows.Min(r => r.Actual / r.Model) * 100) / 100, low, 10);
        Assert.Equal(Math.Ceiling(rows.Max(r => r.Actual / r.Model) * 100) / 100, high, 10);
    }

    [Fact]
    public void AdjustmentUsesTheChosenFullHoursAndCanBeUndone()
    {
        var hive = Template("Recommended - Blue");
        HourlyReport a = new() { Field = hive.Scenario.Field, HoneyEarned = 900e9 },
            b = new() { Field = hive.Scenario.Field, HoneyEarned = 1100e9, SessionHours = 1 };
        HourlyReport part = new() { Field = hive.Scenario.Field, SessionHours = .5, HoneyEarned = 9e12 };
        Assert.Null(HoneyRange.FromReports([a, part]));
        Assert.Null(HoneyRange.FromReports([a, a]));
        var fit = ReportComparison.Fit(hive, Data, [a, b, part]);
        fit.Apply(hive.Scenario);
        var copy = LayoutStore.Clone(hive);
        var result = Calculator.Calculate(copy, Data);
        Assert.Equal(.9, Metric(result, "honeyLow") / Metric(result, "honeyIndex"), 10);
        Assert.Equal(1.1, Metric(result, "honeyHigh") / Metric(result, "honeyIndex"), 10);
        copy.Scenario.ReportRange = null;
        Assert.Equal(Metric(result, "honeyIndex"), Metric(Calculator.Calculate(copy, Data), "honeyIndex"));
        LayoutCorrections.None.Apply(hive.Scenario);
        Assert.Null(hive.Scenario.ReportRange);
    }

    [PrivateFact(PrivateFiles.Dec27, "report/2026-12-28_0400.png")]
    public void MinutesAndSecondsAreReadAsPartOfAnHour()
    {
        var bytes = File.ReadAllBytes(Path.Combine(ReportPictureTests.Folder, "2026-12-28_0400.png"));
        var reading = ReportPicture.Read(ReportPictureTests.Decode(bytes));
        var part = reading.Report;
        Assert.Equal(ReportPage.Hour, reading.Page);
        Assert.DoesNotContain("Session hours", reading.Missing);
        Assert.Equal(37 * 60 + 26, part.SessionHours!.Value * 3600, 7);
        Assert.True(part.IsPartSession);
        Assert.False(part.UseAsHour);
        Assert.Equal(835.3e9, part.SessionHoney);
        var hive = LayoutStore.Load(Path.Combine(Real, "new hive 27 Dec.hive.json"));
        var summary = ReportComparison.Summary(hive, Data, [part, new() { HoneyEarned = 123e9 }]);
        var honey = summary.Single(r => r.Id == "honey");
        Assert.Equal(1, honey.Hours);
        Assert.Equal(123e9, honey.Measured);
        Assert.Null(ReportComparison.Fit(hive, Data, [part]).Pollen);
    }

    [Fact]
    public void CandyRingAllowsObservedConvertAmountOnlyForThatStat()
    {
        var choice = new BeequipChoice { Id = "Candy Ring" };
        choice.Values["bee:Convert Amount:Pct"] = .36;
        Assert.True(BeequipBudget.Calculate(choice, Data.Beequips[choice.Id]).Valid);
        choice.Values["bee:Convert Amount:Pct"] = .99;
        Assert.False(BeequipBudget.Calculate(choice, Data.Beequips[choice.Id]).Valid);
    }
}
