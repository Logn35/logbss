namespace HiveCalc.Core;

public sealed record ReportComparisonRow(string Id, string Name, double Predicted, double Measured, string Format)
{
    public double Ratio => Measured != 0 ? Predicted / Measured : double.NaN;
}

/// <summary>One measure over several hours. Spread is how much the reports themselves differ from hour to hour.</summary>
public sealed record ReportSummaryRow(string Id, string Name, double Predicted, double Measured, string Format, int Hours, double? Spread, bool Certain)
{
    public double Ratio => Measured != 0 ? Predicted / Measured : double.NaN;

    // Student's t for 95%, by hours - 1.
    private static readonly double[] limits = [12.71, 4.30, 3.18, 2.78, 2.57, 2.45, 2.36, 2.31, 2.26, 2.23];

    public static ReportSummaryRow Of(IReadOnlyList<ReportComparisonRow> hours)
    {
        int n = hours.Count;
        double Deviation(IEnumerable<double> values)
        {
            double mean = values.Average();
            return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (n - 1));
        }
        double predicted = hours.Average(h => h.Predicted), measured = hours.Average(h => h.Measured);
        if (n < 2) return new(hours[0].Id, hours[0].Name, predicted, measured, hours[0].Format, n, null, false);
        // Each hour has its own conditions, so what counts is how steady the difference is.
        double error = Deviation(hours.Select(h => h.Predicted - h.Measured)) / Math.Sqrt(n);
        double limit = n - 2 < limits.Length ? limits[n - 2] : 2.2;
        return new(hours[0].Id, hours[0].Name, predicted, measured, hours[0].Format, n, Deviation(hours.Select(h => h.Measured)),
            Math.Abs(predicted - measured) > limit * error);
    }
}

/// <summary>Honey: ln(calculated / report). Stacks: typical size of the same for the token rates of the buffs.</summary>
public sealed record TuningError(double? Honey, double? Stacks);

/// <summary>The three visible corrections of a layout. Null: the reports have nothing to fit it on.</summary>
public sealed record LayoutCorrections(double? Pickup, double? Pollen, double? Conversion)
{
    public HoneyRange? Range { get; init; }
    public int Hours { get; init; }
    public double? OtherMinutes { get; init; }
    public double? LostShare { get; init; }
    public static LayoutCorrections None => new(1, 1, 1);
    public static LayoutCorrections Of(Scenario s)
    {
        var a = s.ActiveAdjustment().Adjustment;
        return new(a.Pickup, a.Pollen, a.Conversion) { Range = a.Range, OtherMinutes = a.OtherMinutes, LostShare = a.LostShare };
    }

    public void Apply(Scenario scenario)
    {
        if (Pickup == null && Pollen == null && Conversion == null && OtherMinutes == null && LostShare == null) return;
        var own = scenario.OwnAdjustment ?? FieldAdjustment.None;
        scenario.SetAdjustment(new(Pickup ?? own.Pickup, Pollen ?? own.Pollen, Conversion ?? own.Conversion, Range, Hours,
            OtherMinutes ?? own.OtherMinutes, LostShare ?? own.LostShare));
        if (LostShare.HasValue) scenario.BagLostOnReturn = false;
    }
}

public static class ReportComparison
{
    // Buffs that measure token pickup. Melody, Balloon Aura and the marks have their own unknowns.
    // The global pickup constant (research/lab/fit08.fsx) uses the same list.
    public static readonly string[] PickupBuffs =
        ["blue_boost", "red_boost", "white_boost", "focus", "haste", "inspire", "bomb_combo", "baby_love", "black_bear_morph"];
    // Close to the cap the mean says almost nothing about the token rate.
    public const double SaturatedShare = 0.9;
    // Conservative minimum session length for fitting conversion speed from a single snapshot.
    public const double BloatHours = 2.5;

    public static bool IsInField(HourlyReport report, string field) =>
        string.Equals(report.Field?.Trim(), field, StringComparison.OrdinalIgnoreCase);

    /// <summary>A copy of the layout with the blessing, nectars, clock, tide and bloat of the report.</summary>
    public static HiveLayout Conditions(HiveLayout layout, HourlyReport report)
    {
        var copy = LayoutStore.Clone(layout);
        void Set(string id, double? amount)
        {
            if (amount is double value) copy.Buffs[id] = new() { Amount = value, On = value > 0 };
        }
        Set("balloon_blessing", report.Blessing);
        Set("wealth_clock", report.WealthClock);
        // The report shows the multiplier, the buffs take the hours left.
        Set("bubble_bloat", (Math.Max(1, report.BubbleBloat ?? 1) - 1) / 2 is var bloat && report.BubbleBloat.HasValue ? bloat : null);
        Set("tide_blessing", report.TideBlessing is double tide ? Math.Clamp((tide - 1.01) / 0.19 * 4, 0, 4) : null);
        foreach (var (nectar, percent) in report.NectarPercent) Set(nectar + "_nectar", percent * 24 / 100);
        if (!string.IsNullOrWhiteSpace(report.Field)) copy.Scenario.Field = report.Field.Trim();
        return copy;
    }

    private static IEnumerable<(string Id, double Mean)> Stacks(HourlyReport report)
    {
        foreach (var (id, mean) in report.MeanWhileGathering) yield return (id, mean);
        if (report.DigitisedFromGraph.BabyLoveUptime is double baby) yield return ("baby_love", baby);
        if (report.DigitisedFromGraph.BearMorphUptime is double bear) yield return ("black_bear_morph", bear);
        if (report.DigitisedFromGraph.MelodyUptime is double melody) yield return ("melody", melody);
    }

    private static BuffState? State(CalcResult result, string id) => id == "black_bear_morph"
        ? HoneyModel.AnyMorph(result.BuffStates) : result.BuffStates.GetValueOrDefault(id); // the graph shows any bear

    private static double Mean(BuffState? state) => state is not { Active: true } ? 0 : state.Auto ? state.Amount : state.Amount * state.Uptime;

    /// <summary>Honey per second while standing at the hive.</summary>
    public static double? MeasuredConversion(HourlyReport report) =>
        report.HoneyEarned is double honey && report.DigitisedFromGraph is { HoneyShareWhileConverting: double share, ConvertMinutesInHour: > 0 } graph
            ? honey * share / (graph.ConvertMinutesInHour.Value * 60) : null;

    /// <summary>Compares each report under its own conditions, then averages predicted and measured values.</summary>
    public static List<ReportComparisonRow> Compare(HiveLayout layout, GameData data, IReadOnlyCollection<HourlyReport> reports) =>
        // Keep individual session replay available, but never pool it with full hours.
        Each(layout, data, reports.Count == 1 ? reports : OneField(layout, reports)).GroupBy(r => r.Id)
            .Select(g => g.First() with { Predicted = g.Average(r => r.Predicted), Measured = g.Average(r => r.Measured) }).ToList();

    /// <summary>Like Compare, with the spread between the hours and what can be said about the difference.</summary>
    public static List<ReportSummaryRow> Summary(HiveLayout layout, GameData data, IReadOnlyCollection<HourlyReport> reports) =>
        Each(layout, data, OneField(layout, reports)).GroupBy(r => r.Id).Select(g => ReportSummaryRow.Of([.. g])).ToList();

    private static List<HourlyReport> OneField(HiveLayout layout, IReadOnlyCollection<HourlyReport> reports)
    {
        var hours = reports.Where(r => r.UseAsHour).ToList();
        if (hours.Count <= 1) return hours;
        string? field = hours[0].Field?.Trim();
        if (!string.IsNullOrEmpty(field) && hours.All(r => IsInField(r, field))) return hours;
        return hours.Where(r => IsInField(r, layout.Scenario.Field)).ToList();
    }

    private static double? MeasuredHoney(HourlyReport report) =>
        report is { SessionHours: > 0 and < 1, SessionHoney: double honey } ? honey / report.SessionHours.Value : report.HoneyEarned;

    // A complete sequence uses one simulated cycle per observation. Otherwise use the
    // session clock and prorate the last cycle. Never infer a reset from bag fullness.
    internal static IEnumerable<(CalcResult Result, double Weight)> Cycles(HiveLayout layout, GameData data,
        HourlyReport report, HourlyReport? previous = null, LayoutCorrections? tuning = null)
    {
        var h = Conditions(layout, report);
        tuning?.Apply(h.Scenario);
        double conditionsLoss = h.Scenario.LostShare;
        bool observed = report.Trips is { Count: > 0 };
        bool restart = report.SessionHours is > 0 and <= 1;
        if (restart) previous = null;
        if (!observed && !restart && previous == null)
        {
            yield return (Calculator.Calculate(h, data), 1);
            yield break;
        }

        double Seed(string id) => layout.Buffs.GetValueOrDefault(id) is { On: true } b ? b.Amount : 0;
        double end = report.Blessing ?? Seed("balloon_blessing");
        double start = previous?.Blessing ?? Seed("balloon_blessing");
        if (restart && start >= end && report.Blessing.HasValue) start = 0;
        double seconds = previous?.BubbleBloat is double prior ? (prior - 1) * 1800 : Seed("bubble_bloat") * 3600;
        // A full steady-state layout is not a starting observation after a restart.
        if (restart && seconds >= 9000) seconds = 0;
        double ceiling = report.BubbleBloat is double final ? Math.Clamp((final - 1) * 1800, 0, 9000) : 9000;
        if (!observed && restart) seconds = Math.Min(seconds, ceiling);
        double duration = restart ? report.SessionHours!.Value * 60 : 60;
        double elapsed = 0;
        for (int i = 0; observed ? i < report.Trips!.Count : elapsed < duration; i++)
        {
            var trip = observed ? report.Trips![i] : null;
            if (trip?.BubbleBloat is double multiplier) seconds = (multiplier - 1) * 1800;
            double progress = observed ? (double)i / Math.Max(1, report.Trips!.Count - 1) : elapsed / duration;
            double blessing = trip?.Blessing ?? Math.Round(start + progress * (end - start));
            h.Buffs["balloon_blessing"] = new() { On = blessing > 0, Amount = blessing };
            h.Buffs["bubble_bloat"] = new() { On = seconds > 0, Amount = seconds / 3600 };
            if (trip?.BlueExtract is bool extract) h.Buffs["blue_extract"] = new() { On = extract };
            if (observed) h.Scenario.LostShare = trip?.BagLostOnReturn is bool lost ? (lost ? 1 : 0) : conditionsLoss;
            var r = Calculator.Calculate(h, data);
            double minutes = HoneyAnalysis.Value(r, "cycleMinutes");
            yield return (r, observed ? 1 : Math.Min(1, (duration - elapsed) / minutes));
            elapsed += minutes;
            seconds = observed ? r.NextBloatSeconds : Math.Min(ceiling, r.NextBloatSeconds);
        }
    }

    private static List<ReportComparisonRow> Each(HiveLayout layout, GameData data, IReadOnlyCollection<HourlyReport> reports)
    {
        List<ReportComparisonRow> rows = [];
        foreach (var report in reports)
        {
            var previous = report.Start is DateTime start && start > DateTime.MinValue.AddHours(1)
                ? reports.FirstOrDefault(p => p.Start == start.AddHours(-1) && (p.BubbleBloat.HasValue || p.Blessing.HasValue)) : null;
            var cycles = Cycles(layout, data, report, previous).ToList();
            var result = cycles[0].Result;
            double Sum(string id) => cycles.Sum(c => c.Weight * HoneyAnalysis.Value(c.Result, id));
            double minutes = Sum("cycleMinutes"), honey = Sum("honeyPerCycle");
            double speed = cycles.Sum(c => c.Weight * Conversion(c.Result) * HoneyAnalysis.Value(c.Result, "convertMinutes"));
            void Add(string id, string name, double predicted, double? measured, string format = "number")
            {
                if (measured is double value) rows.Add(new(id, name, predicted, value, format));
            }
            Add("honey", "Honey per hour", 60 * honey / minutes, MeasuredHoney(report));
            var graph = report.DigitisedFromGraph;
            double working = Sum("tripMinutes") + Sum("convertMinutes");
            Add("working", "Honey per working minute", honey / working, WorkingRate(report));
            Add("other", "Other min per hour", 60 * (1 - working / minutes), graph.OtherMinutesInHour);
            Add("balloon", "Honey per balloon", Sum("balloonHoney") / cycles.Sum(c => c.Weight), report.AverageBalloonHoney);
            Add("conversion", "Honey per second at the hive", Sum("convertMinutes") > 0 ? speed / Sum("convertMinutes") : Conversion(result), MeasuredConversion(report));
            Add("convertMinutes", "Converting (min/h)", 60 * Sum("convertMinutes") / minutes, graph.ConvertMinutesInHour);
            // The report also has honey while travelling. The calculator only knows two places.
            Add("gatherShare", "Honey while gathering", honey > 0 ? cycles.Sum(c => c.Weight * HoneyAnalysis.Value(c.Result, "fieldHoneyShare") * HoneyAnalysis.Value(c.Result, "honeyPerCycle")) / honey : 0, graph.HoneyShareWhileGathering, "percent");
            foreach (var (id, mean) in Stacks(report))
                if (data.Buffs.TryGetValue(id, out var buff) && !(id == "blue_boost" && State(result, id)?.MaxStacks > 10))
                    Add(id, id == "black_bear_morph" ? "Bear Morph" : buff.Name, Mean(State(result, id)), mean, buff.MaxStacks == 1 ? "percent" : "number");
        }
        return rows;
    }

    public static double? WorkingRate(HourlyReport report) =>
        !report.IsPartSession && report.DigitisedFromGraph is { OtherMinutesInHour: >= 0 and < 60 and double other } graph
            ? report.HoneyEarned * graph.WorkingHoneyShare / (60 - other) : null;

    /// <summary>How far a tuning is from one report. Null where the report has nothing to compare.</summary>
    public static TuningError Error(HiveLayout layout, GameData data, HourlyReport report, LayoutCorrections? tuning = null)
    {
        var cycles = Cycles(layout, data, report, tuning: tuning).ToList();
        var result = cycles[0].Result;
        double Sum(string id) => cycles.Sum(c => c.Weight * HoneyAnalysis.Value(c.Result, id));
        double? honey = WorkingRate(report) is > 0 and double rate
            ? Math.Log(Sum("honeyPerCycle") / (Sum("tripMinutes") + Sum("convertMinutes")) / rate)
            : report.DigitisedFromGraph.OtherMinutesInHour == null && MeasuredHoney(report) is > 0 and double measured ? Math.Log(60 * Sum("honeyPerCycle") / Sum("cycleMinutes") / measured) : null;
        var stacks = PickupErrors(result, report);
        return new(honey, stacks.Count == 0 ? null : Math.Sqrt(stacks.Average(s => s.LogRatio * s.LogRatio)));
    }

    private static double Conversion(CalcResult result) => HoneyAnalysis.Value(result, "balloonConvert") * HoneyAnalysis.Value(result, "honeyMultiplier");

    /// <summary>ln(predicted token rate / rate that gives the reported mean) for every unsaturated pickup buff.</summary>
    public static List<(string Id, double LogRatio)> PickupErrors(CalcResult result, HourlyReport report)
    {
        List<(string, double)> errors = [];
        foreach (var (id, mean) in Stacks(report))
        {
            if (!PickupBuffs.Contains(id) || State(result, id) is not { Active: true, Auto: true } state) continue;
            double cap = state.MaxStacks ?? 1;
            if (id == "blue_boost" && cap > 10) continue;
            if (mean <= 0 || mean >= SaturatedShare * cap || state.TokenRate <= 0) continue;
            errors.Add((id, Math.Log(state.TokenRate / HoneyModel.RequiredRate(mean, state.DurationSec ?? 0, cap, state.DrainRate))));
        }
        return errors;
    }

    /// <summary>Pickup from the stacks, then conversion from the speed at the hive, then pollen from working minutes when available.</summary>
    public static LayoutCorrections Fit(HiveLayout layout, GameData data, IReadOnlyCollection<HourlyReport> reports,
        CancellationToken cancellationToken = default)
    {
        reports = reports.Where(r => r.UseAsHour && IsInField(r, layout.Scenario.Field)).ToList();
        var times = reports.Where(r => r.DigitisedFromGraph.OtherMinutesInHour is >= 0 and < 60).ToList();
        var bags = reports.Where(r => r.DigitisedFromGraph.LostShare.HasValue).ToList();
        double? other = times.Average(r => r.DigitisedFromGraph.OtherMinutesInHour);
        double? loss = other.HasValue ? Scenario.DefaultLostShare : null;
        if (bags.Count > 0)
        {
            double lost = bags.Sum(r => (double)r.DigitisedFromGraph.BagsLost!.Value);
            loss = lost / (lost + bags.Sum(r => (double)r.DigitisedFromGraph.BagsHome!.Value));
        }
        var work = reports.Select(r => (Report: r, Layout: Conditions(layout, r))).ToArray();
        void Use(LayoutCorrections corrections) { foreach (var w in work) corrections.Apply(w.Layout.Scenario); }
        List<CalcResult> Run()
        {
            cancellationToken.ThrowIfCancellationRequested();
            return work.Select(w => Calculator.Calculate(w.Layout, data)).ToList();
        }

        Use(LayoutCorrections.None);
        foreach (var w in work)
        {
            if ((w.Report.DigitisedFromGraph.LostShare ?? loss) is double rate) w.Layout.Scenario.LostShare = rate;
            if (other.HasValue) w.Layout.Scenario.OtherMinutes = other;
        }
        double Loss(double log)
        {
            Use(new(Math.Exp(log), null, null));
            return Run().Zip(work, (r, w) => PickupErrors(r, w.Report)).SelectMany(x => x).Sum(x => x.LogRatio * x.LogRatio);
        }
        var pickupHours = Run().Zip(work, (r, w) => (w.Report, Errors: PickupErrors(r, w.Report)))
            .Where(x => x.Errors.Count > 0).Select(x => x.Report).ToArray();
        double? pickup = pickupHours.Length > 0
            ? Math.Exp(Minimize(Loss, Math.Log(0.05), Math.Log(20))) : null;
        Use(new(pickup ?? 1, 1, 1));

        var speeds = Run().Zip(work, (r, w) => (Model: Conversion(r), Measured: MeasuredConversion(w.Report), w.Report))
            .Where(x => x.Model > 0 && x.Measured > 0 && !(x.Report.SessionHours < BloatHours)).ToList();
        double? conversion = speeds.Count > 0 ? Math.Exp(speeds.Average(x => Math.Log(x.Measured!.Value / x.Model))) : null;
        Use(new(null, null, conversion ?? 1));

        // Never mix elapsed-hour errors into a working-minute fit. Older
        // typed reports with only a total still support an hourly-only fit.
        bool working = reports.Any(r => WorkingRate(r) > 0);
        double? Target(HourlyReport r) => working || r.DigitisedFromGraph.OtherMinutesInHour.HasValue ? WorkingRate(r) : r.HoneyEarned;
        double Predicted(CalcResult r) => working ? HoneyAnalysis.Value(r, "honeyPerCycle") /
            (HoneyAnalysis.Value(r, "tripMinutes") + HoneyAnalysis.Value(r, "convertMinutes")) : HoneyAnalysis.Value(r, "honeyIndex");
        double Honey(double log)
        {
            Use(new(null, Math.Exp(log), null));
            return Run().Zip(work, (r, w) => Target(w.Report) is > 0 and double honey ? Math.Log(Predicted(r) / honey) : 0).Sum();
        }
        double? pollen = null;
        double low = Math.Log(0.001), high = Math.Log(1000);
        // Early returns make honey non-monotone near the first full bag.
        if (reports.Any(r => Target(r) > 0) && double.IsFinite(Honey(0)))
            pollen = Math.Exp(Minimize(log => Math.Abs(Honey(log)), low, high));
        var used = pickupHours.Concat(speeds.Select(x => x.Report))
            .Concat(pollen == null ? [] : reports.Where(r => Target(r) > 0)).Concat(times).Concat(bags).Distinct();
        return new(pickup, pollen, conversion) { Range = HoneyRange.FromReports(reports), Hours = used.Count(), OtherMinutes = other, LostShare = loss };
    }

    // The loss need not have one minimum: scan first, then refine by golden section.
    internal static double Minimize(Func<double, double> f, double low, double high)
    {
        const int steps = 24;
        double width = (high - low) / steps;
        double best = Enumerable.Range(0, steps + 1).Select(i => low + i * width).MinBy(f);
        double a = Math.Max(low, best - width), b = Math.Min(high, best + width);
        double golden = (Math.Sqrt(5) - 1) / 2;
        double c = b - golden * (b - a), d = a + golden * (b - a), fc = f(c), fd = f(d);
        for (int i = 0; i < 25; i++)
            if (fc < fd) { b = d; d = c; fd = fc; c = b - golden * (b - a); fc = f(c); }
            else { a = c; c = d; fc = fd; d = a + golden * (b - a); fd = f(d); }
        return (a + b) / 2;
    }
}
