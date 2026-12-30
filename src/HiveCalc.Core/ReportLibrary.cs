using System.Security.Cryptography;
using System.Text.Json;

namespace HiveCalc.Core;

/// <summary>From this moment on the player has this hive in the game.</summary>
public sealed record HiveUse(DateTime From, string Name, string Layout);

public enum ReportAdded { New, Completed, AlreadyThere }

/// <summary>The local folder with one JSON file and one picture per reported hour. Described in data/README.md.</summary>
public sealed class ReportLibrary
{
    private const string HivesFile = "hives.json";
    private readonly Dictionary<HourlyReport, string> paths = [];

    public string Folder { get; }
    public List<HourlyReport> Reports { get; } = [];
    public List<HiveUse> Hives { get; } = [];
    /// <summary>"My hive": the one chosen last. Null until the player says so.</summary>
    public HiveUse? Mine => Hives.LastOrDefault();
    /// <summary>Files that could not be read. They are left alone.</summary>
    public List<string> Unreadable { get; } = [];

    public ReportLibrary(string folder)
    {
        Folder = Path.GetFullPath(folder);
        if (!Directory.Exists(Folder)) return;
        foreach (string path in Directory.GetFiles(Folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            bool hives = Path.GetFileName(path).Equals(HivesFile, StringComparison.OrdinalIgnoreCase);
            try
            {
                if (hives) Hives.AddRange((JsonSerializer.Deserialize<List<HiveUse>>(File.ReadAllText(path), ReportStore.Format) ?? []).OrderBy(h => h.From));
                else foreach (var report in ReportStore.Read(path).Take(1)) Keep(report, path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                Unreadable.Add(Path.GetFileName(path));
            }
        }
        Sort();
    }

    private void Keep(HourlyReport report, string path)
    {
        paths[report] = path;
        Reports.Add(report);
    }

    private void Sort() => Reports.Sort((a, b) =>
    {
        int byTime = (a.Start ?? DateTime.MaxValue).CompareTo(b.Start ?? DateTime.MaxValue);
        return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
    });

    public bool Has(HourlyReport report) => paths.ContainsKey(report);

    public string? PictureOf(HourlyReport report) =>
        report.Image is string name && Path.GetFileName(name) == name && File.Exists(Path.Combine(Folder, name)) ? Path.Combine(Folder, name) : null;

    /// <summary>Stores a read picture. An hour that is already there only gets the values it still misses.</summary>
    public (ReportAdded Result, HourlyReport Report) Add(ReportReading reading, byte[] picture, string source)
    {
        if (reading.Page != ReportPage.Hour) throw new ArgumentException("Not an hourly report.");
        var report = reading.Report;
        // Without a readable hour the same picture must still not come in twice.
        report.Id = report.Start is DateTime start ? ReportStore.IdOf(start) :
            "undated_" + Convert.ToHexString(SHA256.HashData(picture))[..10].ToLowerInvariant();
        if (Reports.FirstOrDefault(r => r.Id == report.Id || report.Start != null && r.Start == report.Start) is { } old)
        {
            int filled = 0;
            foreach (string name in (old.Unread ?? []).Concat(["Other minutes", "Bags brought home", "Bags lost"]).Distinct().ToArray())
                if (ReportField.All.FirstOrDefault(f => f.Name == name) is { } field && field.Get(report) is double value && field.Get(old) == null)
                {
                    field.Set(old, value);
                    old.Unread?.Remove(name);
                    filled++;
                }
            if (filled == 0) return (ReportAdded.AlreadyThere, old);
            Save(old);
            return (ReportAdded.Completed, old);
        }
        report.Unread = reading.Missing.Count == 0 ? null : [.. reading.Missing];
        report.Doubtful = reading.Doubts.Count == 0 ? null :
            reading.Doubts.GroupBy(d => d.Field).ToDictionary(g => g.Key, g => string.Join(" ", g.Select(d => d.Reason)));
        report.Source = source;
        report.Image = report.Id + (picture is [0xFF, 0xD8, ..] ? ".jpg" : ".png");
        Directory.CreateDirectory(Folder);
        ReportStore.WriteAll(Path.Combine(Folder, report.Image), picture);
        Assign(report);
        Keep(report, Path.Combine(Folder, report.Id + ".json"));
        Sort();
        Save(report);
        return (ReportAdded.New, report);
    }

    public void Save(HourlyReport report)
    {
        Directory.CreateDirectory(Folder);
        ReportStore.WriteAll(paths[report], JsonSerializer.SerializeToUtf8Bytes(report, ReportStore.Format));
    }

    /// <summary>False when another report already has this hour.</summary>
    public bool SetStart(HourlyReport report, DateTime start)
    {
        string id = ReportStore.IdOf(start), old = paths[report];
        if (Reports.Any(r => r != report && r.Start == start)) return false;
        string? picture = PictureOf(report);
        (report.Start, report.Id) = (start, id);
        report.Unread?.Remove(ReportPicture.StartField);
        if (picture != null)
        {
            report.Image = id + Path.GetExtension(picture);
            File.Move(picture, Path.Combine(Folder, report.Image), overwrite: true);
        }
        paths[report] = Path.Combine(Folder, id + ".json");
        Assign(report);
        Save(report);
        if (!old.Equals(paths[report], StringComparison.OrdinalIgnoreCase)) File.Delete(old);
        Sort();
        return true;
    }

    public void Delete(HourlyReport report)
    {
        if (PictureOf(report) is string picture) File.Delete(picture);
        File.Delete(paths[report]);
        paths.Remove(report);
        Reports.Remove(report);
    }

    /// <summary>The hive at the start of the hour, and whether it changed before the hour was over.</summary>
    public (HiveUse? Hive, bool Changed) HiveAt(DateTime start) =>
        (Hives.LastOrDefault(h => h.From <= start), Hives.Any(h => h.From > start && h.From < start.AddHours(1)));

    /// <summary>Marks the hive in use from a moment on and sorts all reports again.</summary>
    public void Use(HiveUse use)
    {
        Hives.RemoveAll(h => h.From == use.From);
        Hives.Add(use);
        SaveHives();
    }

    /// <summary>Takes back the last change of hive.</summary>
    public void UndoUse()
    {
        if (Hives.Count == 0) return;
        Hives.RemoveAt(Hives.Count - 1);
        SaveHives();
    }

    private void SaveHives()
    {
        Hives.Sort((a, b) => a.From.CompareTo(b.From));
        Directory.CreateDirectory(Folder);
        SafeFile.Write(Path.Combine(Folder, HivesFile), JsonSerializer.SerializeToUtf8Bytes(Hives, ReportStore.Format), backup: true);
        foreach (var report in Reports)
        {
            var before = (report.Hive, report.Layout, report.HiveChanged);
            Assign(report);
            if (before != (report.Hive, report.Layout, report.HiveChanged)) Save(report);
        }
    }

    private void Assign(HourlyReport report)
    {
        var (hive, changed) = report.Start is DateTime start ? HiveAt(start) : (null, false);
        (report.Hive, report.Layout, report.HiveChanged) = (hive?.Name, hive?.Layout, changed ? true : null);
    }
}
