namespace HiveCalc.Core;

/// <summary>Observed spread relative to the hourly estimate. Does not affect scoring.</summary>
public sealed record HoneyRange(double Low, double High, int Hours)
{
    // research/hours28/model.csv, base rows: five 27 Dec mornings, staged 17-18,
    // 28 Dec 05-06 and 06-07 with Extract both ways, and filmed C1/C2.
    // Measured / predicted, rounded outwards to whole percentages.
    // Extremes: 1879 / 3195.3643 (28 Dec 07 on), 289.7 / 254.9783 (27 Dec 06).
    internal static readonly HoneyRange Observed = new(.58, 1.14, 0);

    internal string Explanation => Hours > 0
        ? $"Based on the lowest and highest of your {Hours} full hours relative to their average."
        : "Based on observed differences between estimates and eight recorded hours or sessions and two filmed trips.";

    internal static (HoneyRange Range, string Explanation) For(HiveLayout layout, GameData data)
    {
        var range = layout.Scenario.ReportRange ?? Observed;
        if (Tuning.Checked(layout, data)) return (range, range.Explanation);
        // Judgement, not a measurement: cover both the source and default ranges, then
        // add ten percentage points at each end. A rate cannot be less than zero.
        return (new(Math.Max(0, Math.Min(range.Low, Observed.Low) - .10),
            Math.Max(range.High, Observed.High) + .10, 0),
            "Extra allowance for a hive or field without matching hourly reports.");
    }

    internal static HoneyRange? FromReports(IEnumerable<HourlyReport> reports)
    {
        var values = reports.Where(r => r.UseAsHour && r.HoneyEarned is > 0).Select(r => r.HoneyEarned!.Value).ToArray();
        if (values.Length < 2 || values.Min() == values.Max()) return null;
        double mean = values.Average();
        return new(values.Min() / mean, values.Max() / mean, values.Length);
    }
}
