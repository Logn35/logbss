using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class HoneyReasonTests
{
    [Fact]
    public void FasterConversionExplainsAGainDespiteLessPollen()
    {
        var hive = Template("Recommended - Blue");
        var before = Calculator.Calculate(hive, Data);
        hive.Custom.Add(new() { Stat = "Pollen", Op = EffectOp.Mul, Value = .9 });
        hive.Custom.Add(new() { Stat = "Convert Rate", Op = EffectOp.Mul, Value = 3 });
        var after = Calculator.Calculate(hive, Data);

        Assert.True(Metric(after, "bombRate") < Metric(before, "bombRate"));
        Assert.True(Metric(after, "gatherRate") < Metric(before, "gatherRate"));
        Assert.True(Metric(after, "honeyIndex") > Metric(before, "honeyIndex"));
        Assert.Equal("shorter conversion", HoneyReasons.Explain(before, after).First());
    }

    [Theory]
    [InlineData(12, 9, 4, 0, "more balloon honey", "less bag honey")]
    [InlineData(9, 4, 3, 0, "shorter conversion", "less balloon honey")]
    [InlineData(11, 5, 4, 4, "more honey from tokens", "less bag honey")]
    public void AHelpingChangeComesBeforeTheTradeOff(double honey, double balloon, double minutes, double tokens,
        string helps, string hurts)
    {
        var before = Trip(10, 5, 4, 0);
        var after = Trip(honey, balloon, minutes, tokens);
        Assert.True(Metric(after, "honeyIndex") > Metric(before, "honeyIndex"));
        Assert.Equal(new[] { helps, hurts }, HoneyReasons.Explain(before, after));
    }

    [Fact]
    public void AnUnexplainedGainDoesNotListOnlyLosses()
    {
        var before = Trip(10, 5, 4, 0);
        var after = Trip(8, 4, 4, 0);
        int index = after.Metrics.FindIndex(m => m.Id == "honeyIndex");
        after.Metrics[index] = after.Metrics[index] with { Value = Metric(before, "honeyIndex") + 1 };
        Assert.Empty(HoneyReasons.Explain(before, after));
    }

    private static CalcResult Trip(double honey, double balloon, double minutes, double tokens)
    {
        var result = new CalcResult();
        (string Id, double Value)[] values =
        [
            ("honeyIndex", honey * 60 / minutes), ("cycleMinutes", minutes),
            ("honeyPerCycle", honey), ("balloonHoney", balloon), ("convertMinutes", minutes - 2),
            ("tripMinutes", 1), ("fieldHourly", tokens * 60 / minutes),
            ("tokenHoneyRate", tokens / 60), ("instantPollen", 0)
        ];
        result.Metrics.AddRange(values.Select(m => new Metric(m.Id, m.Id, m.Value, "", "", "")));
        return result;
    }
}
