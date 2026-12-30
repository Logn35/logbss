namespace HiveCalc.Core;

public static class HoneyReasons
{
    /// <summary>The strongest measured contribution in the direction of the hourly change, and one trade-off.</summary>
    public static string[] Explain(CalcResult before, CalcResult after)
    {
        static double Read(CalcResult result, string id) =>
            result.Metrics.FirstOrDefault(m => m.Id == id)?.Value ?? double.NaN;
        double hourly = Read(before, "honeyIndex"), nextHourly = Read(after, "honeyIndex");
        double minutes = Read(before, "cycleMinutes"), nextMinutes = Read(after, "cycleMinutes");
        if (hourly == nextHourly || !double.IsFinite(hourly) || !double.IsFinite(nextHourly) ||
            !double.IsFinite(minutes) || !double.IsFinite(nextMinutes) || minutes <= 0 || nextMinutes <= 0) return [];

        double Delta(string id) => Read(after, id) - Read(before, id);
        double Field(CalcResult r) => Read(r, "fieldHourly") * Read(r, "cycleMinutes") / 60;
        double Balloon(CalcResult r) => Math.Clamp(Read(r, "balloonHoney"), 0,
            Math.Max(0, Read(r, "honeyPerCycle") - Field(r)));
        double Instant(CalcResult r) => Math.Clamp(Read(r, "instantPollen") *
            r.Value("Honey Per Pollen") * r.Value("Honey From Instant Conversion"), 0, Math.Max(0, Field(r)));
        double Tokens(CalcResult r) => Math.Clamp(Read(r, "tokenHoneyRate") * Read(r, "tripMinutes") * 60,
            0, Math.Max(0, Field(r) - Instant(r)));

        // Compare honey per trip at equal time, then value time at the old honey rate.
        // The contributions sum to the hourly change after multiplying by 60 / nextMinutes.
        double field = Field(after) - Field(before), balloon = Balloon(after) - Balloon(before);
        double instant = Instant(after) - Instant(before), tokens = Tokens(after) - Tokens(before);
        double conversion = Delta("convertMinutes"), oldPerMinute = hourly / 60;
        (double Effect, string Helps, string Hurts)[] changes =
        [
            (balloon, "more balloon honey", "less balloon honey"),
            (Delta("honeyPerCycle") - field - balloon, "more bag honey", "less bag honey"),
            (instant, "more instant honey", "less instant honey"),
            (tokens, "more honey from tokens", "less honey from tokens"),
            (field - instant - tokens, "more field conversion honey", "less field conversion honey"),
            (-conversion * oldPerMinute, "shorter conversion", "longer conversion"),
            (-(nextMinutes - minutes - conversion) * oldPerMinute, "shorter gathering trips", "longer gathering trips")
        ];
        double direction = nextHourly > hourly ? 1 : -1;
        double noise = Math.Max(hourly, nextHourly) * nextMinutes / 60 * 1e-10;
        var known = changes.Where(change => double.IsFinite(change.Effect)).ToArray();
        var main = known.Where(change => change.Effect * direction > noise)
            .DefaultIfEmpty()
            .MaxBy(change => change.Effect * direction);
        if (main.Effect == 0) return [];
        var tradeOff = known.Where(change => change.Effect * direction < -noise &&
                Math.Abs(change.Effect) >= Math.Abs(main.Effect) * .05)
            .DefaultIfEmpty()
            .MinBy(change => change.Effect * direction);
        static string Words((double Effect, string Helps, string Hurts) change) => change.Effect > 0 ? change.Helps : change.Hurts;
        return tradeOff.Effect == 0 ? [Words(main)] : [Words(main), Words(tradeOff)];
    }
}
