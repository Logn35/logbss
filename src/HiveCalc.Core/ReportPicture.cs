using System.Globalization;

namespace HiveCalc.Core;

public enum ReportPage
{
    /// <summary>The page with honey, nectars and stacks.</summary>
    Hour,
    /// <summary>Another page of the same macro, for example the activity times.</summary>
    Other,
    NotAReport
}

/// <summary>A value that was read but does not fit the rest of the picture.</summary>
public sealed record ReportDoubt(string Field, string Reason);

/// <summary>What a picture says. Missing holds names of <see cref="ReportField"/>s that could not be read.</summary>
public sealed record ReportReading(ReportPage Page, HourlyReport Report, List<string> Missing, List<ReportDoubt> Doubts);

/// <summary>Reads the hourly report picture of Revolution Macro 0.9d. All places are pixels of the original 1298 x 2000 picture.</summary>
public static class ReportPicture
{
    public const int Width = 1298, Height = 2000;
    public const string StartField = "Date and hour";
    /// <summary>Hears how well each text matched. For checks from the command line.</summary>
    public static Action<string>? Log { get; set; }

    private const double Big = 15.5, Nectar = 14.5, Counter = 9.7, Small = 11.75;
    private static readonly Rgb white = new(255, 255, 255), label = new(180, 180, 180);
    private static readonly string[] months = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[..12];
    // The picture leaves out zeros at the end: 1.39 T.
    private static readonly (string Text, double Value)[] units = [("", 1), (" K", 1e3), (" M", 1e6), (" B", 1e9), (" T", 1e12), (" Qd", 1e15)];
    private static readonly string[] numbers = ["#", "##", "###", "#.#", "##.#", "###.#", "#.##", "##.##", "#.###"];
    private static readonly string[] amounts = [.. units.SelectMany(u => numbers.Select(n => n + u.Text))];

    internal static readonly (string Buff, double Baseline, Rgb Color)[] Stacks =
    [
        ("red_boost", 766.5, new(236, 79, 79)), ("blue_boost", 777.75, new(80, 154, 237)), ("white_boost", 789, new(235, 235, 235)),
        ("focus", 876.5, new(30, 255, 0)), ("haste", 963.75, new(240, 240, 240)), ("bomb_combo", 1051.25, new(160, 160, 160)),
        ("balloon_aura", 1138.5, new(50, 80, 190)), ("inspire", 1225.75, new(245, 240, 20)), ("reindeer_guidance", 1313, new(204, 44, 44)),
        ("pollen_mark", 1400.25, new(235, 232, 147)), ("honey_mark", 1487.5, new(255, 200, 80))
    ];
    internal static readonly (string Id, double X, Rgb Color)[] Nectars =
    [
        ("comforting", 813.6, new(175, 220, 250)), ("motivating", 890.6, new(200, 165, 236)), ("refreshing", 966.2, new(170, 250, 160)),
        ("satisfying", 1042.4, new(250, 210, 230)), ("invigorating", 1119.1, new(240, 120, 110))
    ];

    public static ReportReading Read(Picture source)
    {
        HourlyReport report = new();
        var picture = source.Width == Width ? source : source.Resize(Width, (int)Math.Round((double)source.Height * Width / source.Width));
        if (Math.Abs(picture.Height - Height) > 4 || !IsHour(picture))
            return new(IsMacro(picture) ? ReportPage.Other : ReportPage.NotAReport, report, [], []);
        if (picture.Height != Height) picture = source.Resize(Width, Height);

        ReadTexts(picture, report);
        double? top = ReadGraphs(picture, report, out double area);
        // Lines one pixel wide get lost when a picture is made smaller. The shares would be off by several percent.
        if (source.Width < Width * 0.9) report.DigitisedFromGraph = new();
        List<string> missing = [.. ReportField.All.Where(f => f.Get(report) == null).Select(f => f.Name)];
        if (report.Start == null) missing.Insert(0, StartField);
        return new(ReportPage.Hour, report, missing, Doubts(picture, report, top, area));
    }

    private static bool Shows(Picture p, string text, double x, double baseline, double size, Rgb color, int back = 50) =>
        PictureText.Read(p, new(x, baseline, size, color, TextAlign.Left, 1.5, 1.5, back, false), text) is { Error: < 0.35 };

    // The unscaled labels. Two of three are enough, a word may be damaged.
    private static bool IsHour(Picture p) => (Shows(p, "Honey Earned:", 118.5, 40.5, Big, label) ? 1 : 0) +
        (Shows(p, "Average Balloon:", 118.5, 92.5, Big, label) ? 1 : 0) + (Shows(p, "Session Duration:", 490.5, 92.5, Big, label) ? 1 : 0) >= 2;

    // Every page of the macro names it at the bottom left.
    private static bool IsMacro(Picture p) => Shows(p, "Revolution Macro", 13, p.Height - 10, Small, new(134, 134, 134), 26);

    private static void ReadTexts(Picture p, HourlyReport report)
    {
        double? Amount(double x, double baseline)
        {
            if (PictureText.Read(p, new(x, baseline, Big, white, TextAlign.Left), amounts) is not { Sure: true } match) return null;
            string number = match.Text.Split(' ')[0];
            if (match.Text.Length > 1 && match.Text[0] == '0' && char.IsDigit(match.Text[1])) return null;
            return (double)((decimal)Number(number) * (decimal)units.First(u => u.Text == match.Text[number.Length..]).Value);
        }
        double? Times(double x, double baseline, double size, Rgb color, params string[] patterns) =>
            PictureText.Read(p, new(x, baseline, size, color), patterns) is { Sure: true } match ? Number(match.Text[..^1]) : null;

        report.HoneyEarned = Amount(222.5, 40.5);
        report.HourlyAverage = Amount(232.75, 66.5);
        report.AverageBalloonHoney = Amount(238.5, 92.5);
        report.CurrentHoney = Amount(598.25, 40.5);
        report.SessionHoney = Amount(601.25, 66.5);
        string[] durations = [.. from days in new[] { "", "#d", "##d" } from rest in new[] { "#h#m", "#h##m", "##h#m", "##h##m" } select days + rest, "#m", "##m", "#m#s", "#m##s", "##m#s", "##m##s"];
        if (PictureText.Read(p, new(615.5, 92.5, Big, white, TextAlign.Left), durations) is { Sure: true } session)
            report.SessionHours = Duration(session.Text);

        foreach (var (id, x, color) in Nectars)
            if (Times(x, 99.25, Nectar, color, "#%", "##%", "###%") is double percent && percent <= 100) report.NectarPercent[id] = percent;

        double? Count(double x, double baseline, Rgb icon, double max)
        {
            // The icon stands 35 pixels above. Without it the number could belong to something else.
            if (!Near(p[(int)x - 10, (int)baseline - 35], icon)) return null;
            return Times(x, baseline, Counter, new(245, 245, 245), "#x", "##x", "###x", "#.##x") is double value && value <= max ? value : null;
        }
        report.Blessing = Count(1206.9, 59.25, new(211, 213, 71), 100);
        report.WealthClock = Count(1265, 59.25, new(226, 172, 53), 5);
        report.BubbleBloat = Count(1221.4, 104.25, new(72, 128, 204), 6);
        report.TideBlessing = Count(1250.3, 104.25, new(145, 194, 253), 1.2);

        foreach (var (buff, baseline, color) in Stacks)
            if (Times(59.8, baseline, Small, color, "#.###x", "##.###x") is double mean && mean <= ReportField.MaxStacks(buff)) report.MeanWhileGathering[buff] = mean;

        var dates = months.SelectMany(m => new[] { $"{m} #, #### (##:## - ##:##)", $"{m} ##, #### (##:## - ##:##)" });
        if (PictureText.Read(p, new(648.5, 1990, Small, new(134, 134, 134), Back: 26), dates) is { Sure: true } date &&
            DateTime.TryParseExact(date.Text[..^9].Replace(" (", " "), ["MMMM d, yyyy HH:mm", "MMMM dd, yyyy HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var start) && start.Year is >= 2021 and < 2100) report.Start = start;
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static double? Duration(string text)
    {
        double hours = 0;
        foreach (var (unit, value) in new[] { ('d', 24.0), ('h', 1), ('m', 1 / 60.0), ('s', 1 / 3600.0) })
        {
            int end = text.IndexOf(unit);
            if (end < 0) continue;
            double part = Number(text[..end]);
            if (unit is 'm' or 's' && part >= 60 || unit == 'h' && part >= 24 && hours > 0) return null;
            hours += part * value;
            text = text[(end + 1)..];
        }
        return hours;
    }

    private static bool Near(Rgb a, Rgb b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 75;

    // research/reports/read_graph.py explains the places.
    private const int X0 = 129, X1 = 1217, HoneyX0 = 138, HoneyBottom = 397, HoneyTop = 157;
    private const double LineGap = (X1 - X0) / 12.0;

    /// <summary>Returns the honey per second at the top of the honey graph.</summary>
    private static double? ReadGraphs(Picture p, HourlyReport report, out double area)
    {
        var graph = report.DigitisedFromGraph;
        var gathering = Gathering(p);
        int gathered = gathering.Count(g => g);
        // Half covered edges of the gray blocks do not count, as in the reports the model was fitted to.
        // The row icons prove that the rows are where they should be.
        double? Uptime(int row, Rgb icon) => gathered == 0 || !Near(p[45, row - 14], icon) ? null :
            Math.Round(Enumerable.Range(0, gathering.Length).Count(i => gathering[i] && p[X0 + i, row].R > 100) / (double)gathered, 3);
        graph.MelodyUptime = Uptime(1575, new(255, 255, 255));
        graph.BearMorphUptime = Uptime(1622, new(180, 110, 60));
        graph.BabyLoveUptime = Uptime(1668, new(139, 226, 244));

        area = ReadActivity(p, Clean(p) ? graph : new());
        string[] tops = [.. from u in units from n in numbers select n + u.Text.Trim()];
        area /= (HoneyBottom - 159.0) * (X1 - HoneyX0);
        return PictureText.Read(p, new(111.5, 163, Small, new(150, 150, 150), TextAlign.Right, 1.5), tops) is { Sure: true } match
            ? Number(match.Text.TrimEnd('K', 'M', 'B', 'T', 'Q', 'd')) * units.Last(u => match.Text.EndsWith(u.Text.Trim(), StringComparison.Ordinal)).Value : null;
    }

    // The honey trace and backpack have different time axes. Read the bright stroke,
    // including at zero, rather than the fill (which disappears at low rates).
    private enum Activity { Unknown, Gather, Convert, Other }

    internal static double ReadActivity(Picture p, GraphReadings graph)
    {
        const int width = X1 - HoneyX0;
        var states = new Activity[width];
        var heights = new double[width];
        for (int i = 0; i < width; i++)
        {
            for (int y = HoneyTop; y <= HoneyBottom + 1; y++)
            {
                var c = p[HoneyX0 + i, y];
                if (c.Max <= 110) continue;
                if (c.G > Math.Max(c.R, c.B) + 12) states[i] = Activity.Gather;
                else if (c.R > c.B + 35 && c.R > c.G) states[i] = Activity.Convert;
                else if (c.B > c.R + 8 || c.Max <= 140 && c.Max - c.Min < 14) states[i] = Activity.Other;
                else continue;
                // Top of a two-pixel stroke, including antialiasing.
                heights[i] = Math.Max(0, HoneyBottom - y - 1);
                break;
            }
        }
        double area = heights.Sum();
        if (states.Count(s => s == Activity.Unknown) > width / 100) return area;
        // The first sample can start up to three pixels after the hour tick.
        int first = Array.FindIndex(states, s => s != Activity.Unknown);
        if (first > 3) return area;
        Array.Fill(states, states[first], 0, first);
        for (int i = first; i < width; i++)
            if (states[i] == Activity.Unknown)
            {
                if (i == 0 || i == width - 1 || states[i + 1] == Activity.Unknown) return area;
                states[i] = states[i - 1];
            }
        double Share(Activity state) => states.Count(s => s == state) / (double)width;
        graph.GatherShare = Share(Activity.Gather);
        graph.ConvertMinutesInHour = 60 * Share(Activity.Convert);
        graph.OtherMinutesInHour = 60 * Share(Activity.Other);
        if (area > 0)
        {
            double Honey(Activity state) => heights.Where((_, i) => states[i] == state).Sum() / area;
            graph.HoneyShareWhileConverting = Honey(Activity.Convert);
            graph.HoneyShareWhileGathering = Honey(Activity.Gather);
        }

        // Require a full bag followed by an empty baseline. Brief full spikes
        // that settle back to a partial bag are not returns.
        int home = 0, lost = 0, full = -100;
        for (int x = X0; x < X1; x++)
        {
            var baseline = p[x, 676];
            if (baseline.G < 90 || baseline.G <= baseline.R + 30) return area;
            if (p[x, 504].R > 150) full = x;
            if (x == full || x - full > 24 || p[x, 671].G > 90 || p[x, 677].G < 120) continue;
            full = -100;
            int at = (int)Math.Round((x - X0) * width / (double)(X1 - X0));
            // Allow for the walk. At least ten seconds of conversion above 2% of the scale
            // distinguishes a return from a yellow flicker at zero.
            int end = Math.Min(width, at + 18);
            int yellow = 0;
            for (int i = Math.Max(0, at - 5); i < end; i++)
                if (states[i] == Activity.Convert && heights[i] >= 5) yellow++;
            if (yellow >= 3) home++;
            else if (yellow > 0 || end == width) return area;
            else lost++;
        }
        graph.BagsHome = home;
        graph.BagsLost = lost;
        return area;
    }

    /// <summary>Bomb Combo above about one stack means gathering. Gaps under 50 seconds are closed.</summary>
    private static bool[] Gathering(Picture p)
    {
        // The line or the fill below it. The gray line across the middle of the row is left out.
        var on = Enumerable.Range(X0, X1 - X0).Select(x => Enumerable.Range(1032, 70).Any(y => (y < 1066 || y > 1077) && p[x, y].R > 80)).ToArray();
        // The gray lines from top to bottom, one every five minutes, hide the graph. Take the column beside them.
        for (int line = 0; line <= 12; line++)
        {
            int at = (int)Math.Round(line * LineGap);
            bool before = at >= 4 && on[at - 4], after = at + 4 < on.Length && on[at + 4];
            for (int i = Math.Max(0, at - 3); i < Math.Min(on.Length, at + 4); i++) on[i] = i < at && at >= 4 ? before : at + 4 < on.Length ? after : before;
        }
        for (int i = 0; i < on.Length; i++)
        {
            if (on[i]) continue;
            int end = i;
            while (end < on.Length && !on[end]) end++;
            if ((end - i) * 3600.0 / on.Length < 50 && i > 0 && end < on.Length) Array.Fill(on, true, i, end - i);
            i = end;
        }
        return on;
    }

    /// <summary>Strong compression leaves shadows around the letters. Then the colours of the graphs are not reliable either.</summary>
    private static bool Clean(Picture p)
    {
        double sum = 0;
        for (int y = 23; y < 27; y++)
            for (int x = 118; x < 215; x++) sum += Math.Abs(p[x, y].R - 50) + Math.Abs(p[x, y].G - 50) + Math.Abs(p[x, y].B - 50);
        return sum / (4 * 97) < 1.5;
    }

    /// <summary>Mean height of a stack graph while gathering.</summary>
    private static double GraphMean(Picture p, bool[] gathering, int bottom, int top, double max, Func<Rgb, bool> line)
    {
        double sum = 0;
        for (int i = 0; i < gathering.Length; i++)
        {
            if (!gathering[i]) continue;
            int y = top - 3;
            while (y <= bottom && !line(p[X0 + i, y])) y++;
            sum += Math.Clamp((bottom - Math.Min(y, bottom)) / (double)(bottom - top) * max, 0, max);
        }
        return sum / gathering.Count(g => g);
    }

    private static List<ReportDoubt> Doubts(Picture p, HourlyReport r, double? top, double area)
    {
        List<ReportDoubt> doubts = [];
        void Doubt(string field, string reason) => doubts.Add(new(field, reason));
        // The macro counts the hour as part of the session.
        if (!r.IsPartSession && r.HoneyEarned > r.SessionHoney * 1.01) Doubt("Honey earned", "Higher than the session total.");
        if (r.HourlyAverage * Math.Floor(r.SessionHours ?? 0) > r.SessionHoney * 1.02) Doubt("Hourly average", "Does not match the session honey.");
        if (r.SessionHoney > r.CurrentHoney * 1.01) Doubt("Session honey", "Higher than your current honey. Normal after spending a lot.");
        if (!r.IsPartSession && r.HoneyEarned is > 0 and double honey && top is double height && Math.Abs(Math.Log(height * area * 3600 / honey)) > Math.Log(1.25))
            Doubt("Honey earned", "Does not match the honey graph.");
        var gathering = Gathering(p);
        if (!gathering.Contains(true)) return doubts;
        void Check(string buff, string field, double graph)
        {
            if (r.MeanWhileGathering.TryGetValue(buff, out double mean) && Math.Abs(mean - graph) > Math.Max(.5, .3 * graph))
                Doubt(field, $"The graph shows about {graph:0.0}.");
        }
        Check("focus", "Focus", GraphMean(p, gathering, 937, 857, 10, c => c.G > 150 && c.R < 90));
        Check("haste", "Haste", GraphMean(p, gathering, 1024, 944, 10, c => c.Min > 170));
        Check("inspire", "Inspire", GraphMean(p, gathering, 1286, 1206, 5, c => c.R > 150 && c.G > 150 && c.B < 110));
        return doubts;
    }
}
