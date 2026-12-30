using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class WorkingTimeTests
{
    private static Picture Chart(bool clipped = false)
    {
        var p = new Picture(1298, 700, new byte[1298 * 700 * 3]);
        void Dot(int x, int y, byte r, byte g, byte b)
        {
            int at = (y * p.Width + x) * 3;
            p.Pixels[at] = r;
            p.Pixels[at + 1] = g;
            p.Pixels[at + 2] = b;
        }
        for (int x = 138; x < 1217; x++)
        {
            if (x < 678) Dot(x, 365, 160, 255, 160);
            else if (x < 858) Dot(x, 220, 255, 200, 60);
            else Dot(x, 397, 130, 160, 170);
        }
        for (int x = 129; x < 1217; x++)
        {
            Dot(x, 676, 0, 200, 0);
            Dot(x, 677, 0, 200, 0);
        }
        foreach (int x in new[] { 675, 950, clipped ? 1215 : 1090 })
            Dot(x, 504, 245, 0, 0);
        return p;
    }

    [Fact]
    public void TraceAtZeroStillCountsAndOnlyNearbyConversionSavesABag()
    {
        GraphReadings g = new();
        ReportPicture.ReadActivity(Chart(), g);
        Assert.Equal(30, g.GatherMinutesInHour!.Value, 1);
        Assert.Equal(10, g.ConvertMinutesInHour!.Value, 1);
        Assert.Equal(20, g.OtherMinutesInHour!.Value, 1);
        Assert.Equal((1, 2), (g.BagsHome, g.BagsLost));
        Assert.Equal(1, g.WorkingHoneyShare, 8);
    }

    [Fact]
    public void IncompleteReturnAndMissingTraceAreUnknown()
    {
        GraphReadings g = new();
        ReportPicture.ReadActivity(Chart(true), g);
        Assert.Null(g.BagsLost);
        Assert.Null(g.BagsHome);
        Assert.NotNull(g.OtherMinutesInHour);
        var p = Chart();
        Array.Clear(p.Pixels);
        g = new();
        ReportPicture.ReadActivity(p, g);
        Assert.Null(g.OtherMinutesInHour);
        Assert.Null(g.GatherShare);
        Assert.Null(g.BagsLost);
    }

    [Fact]
    public void OnlyWorkingHoneyAndWorkingMinutesCount()
    {
        var hive = Template("Recommended - Blue");
        HourlyReport r = new() { Field = hive.Scenario.Field, HoneyEarned = 100, DigitisedFromGraph = new()
            { OtherMinutesInHour = 20, HoneyShareWhileGathering = .5, HoneyShareWhileConverting = .3 } };
        var rows = ReportComparison.Summary(hive, Data, [r]);
        Assert.Equal(2, rows.Single(x => x.Id == "working").Measured);
        Assert.Equal(100, rows.Single(x => x.Id == "honey").Measured);
        Assert.Equal(20, rows.Single(x => x.Id == "other").Measured);
        Assert.Equal(Math.Log(rows.Single(x => x.Id == "working").Ratio), ReportComparison.Error(hive, Data, r).Honey!.Value, 8);
    }

    [Fact]
    public void FractionalLossKeepsTheBalloonAndScalesConversion()
    {
        var h = Template("Recommended - Blue");
        h.Scenario.OtherMinutes = 12;
        CalcResult Run(double loss)
        {
            h.Scenario.LostShare = loss;
            return Calculator.Calculate(h, Data);
        }
        var all = Run(0);
        var half = Run(.5);
        var none = Run(1);
        Assert.Equal(Metric(all, "balloonHoney"), Metric(half, "balloonHoney"));
        Assert.Equal(Metric(all, "bagPollen") / 2, Metric(half, "bagPollen"));
        Assert.Equal((Metric(all, "convertMinutes") + Metric(none, "convertMinutes")) / 2, Metric(half, "convertMinutes"), 8);
        Assert.Equal(.8, (Metric(half, "tripMinutes") + Metric(half, "convertMinutes")) / Metric(half, "cycleMinutes"), 8);
    }

    [Fact]
    public void FieldFitPoolsBagsAndAveragesMinutesButIgnoresOtherFields()
    {
        var h = Template("Recommended - Blue");
        var s = h.Scenario;
        HourlyReport Hour(double minutes, int count) => new() { Field = s.Field,
            DigitisedFromGraph = new() { OtherMinutesInHour = minutes, BagsHome = count, BagsLost = 1 } };
        var other = Hour(50, 50);
        other.Field = "Another";
        var fit = ReportComparison.Fit(h, Data, [Hour(5, 1), Hour(15, 7), other]);
        fit.Apply(s);
        Assert.Equal(10, s.OtherMinutes);
        Assert.Equal(.2, s.LostShare);
        Assert.Equal(2, fit.Hours);
        var copy = LayoutStore.Clone(h).Scenario;
        copy.Field = "Another";
        copy.OtherMinutes = 2;
        copy.LostShare = 0;
        copy.Field = s.Field;
        Assert.Equal(10, copy.OtherMinutes);
        Assert.Equal(.2, copy.LostShare);
    }

    [Fact]
    public void NoWorkingMinutesDoNotBecomeAnHourlyPollenTarget()
    {
        var h = Template("Recommended - Blue");
        HourlyReport r = new() { Field = h.Scenario.Field, HoneyEarned = 50e9, DigitisedFromGraph = new() { OtherMinutesInHour = 60 } };
        Assert.Null(ReportComparison.WorkingRate(r));
        Assert.Null(ReportComparison.Error(h, Data, r).Honey);
        Assert.Null(ReportComparison.Fit(h, Data, [r]).Pollen);
    }

    [Fact]
    public void ReimportPreservesTypedCountsAndCompletesOlderReports()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var library = new ReportLibrary(folder);
            var hour = new DateTime(2026, 1, 1);
            HourlyReport old = new() { Start = hour, DigitisedFromGraph = new() { BagsLost = 3, GatherShare = .6 } };
            library.Add(new(ReportPage.Hour, old, [], []), [1], "picture");
            HourlyReport newer = new() { Start = hour, DigitisedFromGraph = new()
                { BagsLost = 1, BagsHome = 4, OtherMinutesInHour = 11, GatherShare = .7 } };
            library.Add(new(ReportPage.Hour, newer, [], []), [2], "picture");
            var graph = Assert.Single(new ReportLibrary(folder).Reports).DigitisedFromGraph;
            Assert.Equal((3, 4, 11d, .6), (graph.BagsLost, graph.BagsHome, graph.OtherMinutesInHour, graph.GatherShare));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void EqualWorkingRatesGiveTheSamePollenCorrection()
    {
        var h = Template("Recommended - Blue");
        LayoutCorrections Fit(double other, double honey) => ReportComparison.Fit(h, Data,
            [new() { Field = h.Scenario.Field, HoneyEarned = honey, DigitisedFromGraph = new() { OtherMinutesInHour = other } }]);
        var a = Fit(10, 500e9);
        var b = Fit(20, 400e9);
        Assert.NotNull(a.Pollen);
        Assert.Equal(a.Pollen, b.Pollen);
        Assert.NotEqual(a.OtherMinutes, b.OtherMinutes);
    }
}
