using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HiveCalc.Core;

/// <summary>Optional trip observations. Bloat is the displayed multiplier, not hours.</summary>
public sealed record ReportTrip(double? Blessing = null, double? BubbleBloat = null, bool? BlueExtract = null, bool? BagLostOnReturn = null);

/// <summary>Numbers read from one hourly report of the macro. A null or missing value was not measured.</summary>
public sealed class HourlyReport
{
    public string Id { get; set; } = "";
    public string? Field { get; set; }
    public double? HoneyEarned { get; set; }
    /// <summary>When the reported hour began, in the local time of the macro.</summary>
    public DateTime? Start { get; set; }
    public double? HourlyAverage { get; set; }
    public double? AverageBalloonHoney { get; set; }
    public double? CurrentHoney { get; set; }
    public double? SessionHoney { get; set; }
    public double? SessionHours { get; set; }
    [JsonIgnore] public bool IsPartSession => SessionHours is >= 0 and < 1;
    [JsonIgnore] public bool UseAsHour => !IsPartSession && HiveChanged != true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ReportTrip>? Trips { get; set; }
    // Conditions during the hour. They replace the layout's own settings while comparing.
    public double? Blessing { get; set; }
    public double? BubbleBloat { get; set; }
    public double? TideBlessing { get; set; }
    public double? WealthClock { get; set; }
    public Dictionary<string, double> NectarPercent { get; set; } = new();
    /// <summary>Mean stacks while gathering, by buff id.</summary>
    public Dictionary<string, double> MeanWhileGathering { get; set; } = new();
    /// <summary>Shares and minutes read from the graphs.</summary>
    public GraphReadings DigitisedFromGraph { get; set; } = new();
    /// <summary>File name of the picture, beside the stored report.</summary>
    public string? Image { get; set; }
    /// <summary>How it came in: "picture", "discord", or something typed by a person.</summary>
    public string? Source { get; set; }
    /// <summary>The hive in use during the hour: its name and its file. Null: not known.</summary>
    public string? Hive { get; set; }
    public string? Layout { get; set; }
    /// <summary>The hive changed during this hour, so it says nothing about either hive.</summary>
    public bool? HiveChanged { get; set; }
    /// <summary>Names of fields the picture shows but the program could not read. Cleared once a person fills them in.</summary>
    public List<string>? Unread { get; set; }
    /// <summary>Fields that were read but do not fit the rest of the picture, with the reason.</summary>
    public Dictionary<string, string>? Doubtful { get; set; }
}

public sealed class GraphReadings
{
    /// <summary>Share of the hour spent gathering.</summary>
    public double? GatherShare { get; set; }
    public double? OtherMinutesInHour { get; set; }
    public int? BagsHome { get; set; }
    public int? BagsLost { get; set; }
    [JsonIgnore] public double? GatherMinutesInHour => GatherShare * 60;
    [JsonIgnore] public double? LostShare => BagsHome is int home && BagsLost is int lost && home + lost > 0
        ? (double)lost / (home + lost) : null;
    [JsonIgnore] public double WorkingHoneyShare =>
        HoneyShareWhileGathering + HoneyShareWhileConverting is double sum ? Math.Clamp(sum, 0, 1) : 1;
    public double? BabyLoveUptime { get; set; }
    public double? BearMorphUptime { get; set; }
    public double? MelodyUptime { get; set; }
    public double? HoneyShareWhileConverting { get; set; }
    public double? HoneyShareWhileGathering { get; set; }
    public double? ConvertMinutesInHour { get; set; }
}

/// <summary>One value a person can type in. Scale converts it to the printed unit (100 for percent).</summary>
public sealed record ReportField(string Name, string Group, Func<HourlyReport, double?> Get, Action<HourlyReport, double?> Set,
    double Scale = 1, double Max = double.MaxValue)
{
    public static double MaxStacks(string buff) => buff switch { "balloon_aura" or "reindeer_guidance" => 10, "inspire" => 50, "pollen_mark" or "honey_mark" => 5, _ => 15 };

    public static readonly IReadOnlyList<ReportField> All = Build();

    private static List<ReportField> Build()
    {
        static ReportField Entry(string name, string group, Func<HourlyReport, Dictionary<string, double>> table, string key, double max) =>
            new(name, group, r => table(r).TryGetValue(key, out double v) ? v : null, (r, v) =>
            {
                if (v is double number) table(r)[key] = number;
                else table(r).Remove(key);
            }, 1, max);
        static ReportField Nectar(string id) => Entry(char.ToUpperInvariant(id[0]) + id[1..] + " Nectar (%)", "Conditions", r => r.NectarPercent, id, 100);
        static ReportField Stacks(string name, string id) => Entry(name, "Mean stacks", r => r.MeanWhileGathering, id, MaxStacks(id));
        static ReportField Graph(string name, Func<GraphReadings, double?> get, Action<GraphReadings, double?> set) =>
            new(name + " (%)", "Read from graphs", r => get(r.DigitisedFromGraph), (r, v) => set(r.DigitisedFromGraph, v), 100, 100);
        return
        [
            new("Honey earned", "Honey", r => r.HoneyEarned, (r, v) => r.HoneyEarned = v),
            new("Hourly average", "Honey", r => r.HourlyAverage, (r, v) => r.HourlyAverage = v),
            new("Average balloon", "Honey", r => r.AverageBalloonHoney, (r, v) => r.AverageBalloonHoney = v),
            new("Current honey", "Honey", r => r.CurrentHoney, (r, v) => r.CurrentHoney = v),
            new("Session honey", "Honey", r => r.SessionHoney, (r, v) => r.SessionHoney = v),
            new("Session hours", "Honey", r => r.SessionHours, (r, v) => r.SessionHours = v),
            new("Balloon Blessing (×)", "Conditions", r => r.Blessing, (r, v) => r.Blessing = v, 1, 100),
            new("Wealth Clock (×)", "Conditions", r => r.WealthClock, (r, v) => r.WealthClock = v, 1, 5),
            new("Bubble Bloat (×)", "Conditions", r => r.BubbleBloat, (r, v) => r.BubbleBloat = v, 1, 6),
            new("Tide Blessing (×)", "Conditions", r => r.TideBlessing, (r, v) => r.TideBlessing = v, 1, 1.2),
            Nectar("comforting"), Nectar("motivating"), Nectar("refreshing"), Nectar("satisfying"), Nectar("invigorating"),
            Stacks("Red Boost", "red_boost"), Stacks("Blue Boost", "blue_boost"), Stacks("White Boost", "white_boost"),
            Stacks("Focus", "focus"), Stacks("Haste", "haste"), Stacks("Bomb Combo", "bomb_combo"),
            Stacks("Balloon Aura", "balloon_aura"), Stacks("Inspire", "inspire"), Stacks("Reindeer Guidance", "reindeer_guidance"),
            Stacks("Pollen Mark", "pollen_mark"), Stacks("Honey Mark", "honey_mark"),
            Graph("Melody uptime", g => g.MelodyUptime, (g, v) => g.MelodyUptime = v),
            Graph("Bear Morph uptime", g => g.BearMorphUptime, (g, v) => g.BearMorphUptime = v),
            Graph("Baby Love uptime", g => g.BabyLoveUptime, (g, v) => g.BabyLoveUptime = v),
            Graph("Time gathering", g => g.GatherShare, (g, v) => g.GatherShare = v),
            Graph("Honey while converting", g => g.HoneyShareWhileConverting, (g, v) => g.HoneyShareWhileConverting = v),
            Graph("Honey while gathering", g => g.HoneyShareWhileGathering, (g, v) => g.HoneyShareWhileGathering = v),
            new("Minutes converting", "Read from graphs", r => r.DigitisedFromGraph.ConvertMinutesInHour,
                (r, v) => r.DigitisedFromGraph.ConvertMinutesInHour = v, 1, 60),
            new("Other minutes", "Read from graphs", r => r.DigitisedFromGraph.OtherMinutesInHour,
                (r, v) => r.DigitisedFromGraph.OtherMinutesInHour = v, 1, 60),
            new("Bags brought home", "Read from graphs", r => r.DigitisedFromGraph.BagsHome,
                (r, v) => r.DigitisedFromGraph.BagsHome = (int?)v, 1, 3600),
            new("Bags lost", "Read from graphs", r => r.DigitisedFromGraph.BagsLost,
                (r, v) => r.DigitisedFromGraph.BagsLost = (int?)v, 1, 3600)
        ];
    }
}

/// <summary>Reports live next to their layout: "x.hive.json" has "x.reports.json".</summary>
public static class ReportStore
{
    internal static readonly JsonSerializerOptions Format = new(GameData.Json) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string PathFor(string layoutPath)
    {
        const string suffix = ".hive.json";
        string full = Path.GetFullPath(layoutPath);
        return (full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? full[..^suffix.Length] :
            Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full))) + ".reports.json";
    }

    /// <summary>Reports of a known hour are named after it: 2026-12-27_0800.</summary>
    public static string IdOf(DateTime start) => start.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);

    public static DateTime? HourOf(string id) =>
        DateTime.TryParseExact(id, "yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ? start : null;

    /// <summary>Accepts a stored list or a single report.</summary>
    public static List<HourlyReport> Read(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var reports = root.ValueKind == JsonValueKind.Array ? root.Deserialize<List<HourlyReport>>(Format)! : [root.Deserialize<HourlyReport>(Format)!];
            foreach (var r in reports)
            {
                if (r?.NectarPercent == null || r.MeanWhileGathering == null || r.DigitisedFromGraph == null)
                    throw new InvalidDataException($"{Path.GetFileName(path)} has an incomplete report.");
                foreach (var field in ReportField.All)
                    if (field.Get(r) is double v && !(v >= 0 && v * field.Scale <= field.Max + 1e-9))
                        throw new InvalidDataException($"{Path.GetFileName(path)}: {field.Name} is out of range.");
                if (string.IsNullOrWhiteSpace(r.Id)) r.Id = Path.GetFileNameWithoutExtension(path);
                r.Start ??= HourOf(r.Id);
            }
            return reports;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Cannot read {Path.GetFileName(path)}: {ex.Message}", ex);
        }
    }

    public static List<HourlyReport> LoadBeside(string layoutPath) =>
        File.Exists(PathFor(layoutPath)) ? Read(PathFor(layoutPath)) : [];

    public static void SaveBeside(string layoutPath, IReadOnlyCollection<HourlyReport> reports)
    {
        string path = PathFor(layoutPath);
        if (reports.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        WriteAll(path, JsonSerializer.SerializeToUtf8Bytes(reports, Format));
    }

    internal static void WriteAll(string path, byte[] content) => SafeFile.Write(path, content);
}
