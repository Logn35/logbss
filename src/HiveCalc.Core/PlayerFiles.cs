using System.Security.Cryptography;
using System.Text.Json;

namespace HiveCalc.Core;

/// <summary>What the first start of a version with its own player folders copied from the old layouts folder.</summary>
public sealed class MoveRecord
{
    public string From { get; set; } = "";
    public DateTime When { get; set; }
    /// <summary>Old path to new path, for hives named in recent files and in hives.json.</summary>
    public Dictionary<string, string> Files { get; set; } = [];
}

public sealed record MoveResult(int Hives, bool Beequips, int Others, IReadOnlyList<string> Failed)
{
    public bool Anything => Hives > 0 || Beequips || Others > 0;
}

/// <summary>The two folders of the player. The program folder itself is only read.</summary>
public sealed partial class PlayerFiles
{
    /// <summary>When set, the player's folders are inside this one. For a portable copy and for the checks.</summary>
    public const string Variable = "LOGBSS_HOME";

    public ProgramIdentity Identity { get; }
    public string Hives { get; }
    public string Settings { get; }
    public string Updates => Path.Combine(Settings, "updates");
    public string Recent => Path.Combine(Settings, "recent.txt");
    public string Panes => Path.Combine(Settings, "panes.txt");
    /// <summary>The stats the player keeps beside the hive.</summary>
    public string MyStats => Path.Combine(Settings, "my stats.txt");
    public string Recovery => Path.Combine(Settings, "recovery.hive.json");
    public string Beequips => Path.Combine(Settings, "My beequips.json");
    public string Reports => Path.Combine(Settings, "reports");
    public string Log => Path.Combine(Settings, "errors.log");
    private string MovedFile => Path.Combine(Settings, "moved.json");

    private Dictionary<string, string>? moved;

    public PlayerFiles(string hives, string settings, ProgramIdentity? identity = null)
    {
        Hives = Path.GetFullPath(hives);
        Settings = Path.GetFullPath(settings);
        Identity = identity ?? ProgramIdentity.Calculator;
    }

    public static PlayerFiles Inside(string folder, ProgramIdentity? identity = null) =>
        InRoots(Path.Combine(folder, "Documents"), folder, "Settings", identity);

    public static PlayerFiles OfThisUser(ProgramIdentity? identity = null)
    {
        string? home = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(home) && (identity == null || identity == ProgramIdentity.Calculator))
            home = Environment.GetEnvironmentVariable("HIVECALCULATOR_HOME");
        if (!string.IsNullOrEmpty(home)) return Inside(home, identity);
        // Windows gives the real place of Documents, also when OneDrive took it over.
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return InRoots(documents, local, Path.GetFileNameWithoutExtension(ProgramNames.Executable), identity);
    }

    private static PlayerFiles InRoots(string documents, string local, string oldSettingsName, ProgramIdentity? identity)
    {
        identity ??= ProgramIdentity.Calculator;
        string sharedSettings = Path.GetFullPath(Path.Combine(local, ProgramNames.Suite));
        string sharedHives = documents.Length == 0 ? Path.Combine(sharedSettings, "hives") :
            Path.GetFullPath(Path.Combine(documents, ProgramNames.Suite));
        string settings = Path.Combine(sharedSettings, identity.DisplayName);
        var files = new PlayerFiles(documents.Length == 0 ? Path.Combine(settings, "hives") :
            Path.Combine(sharedHives, identity.DisplayName), settings, identity);
        if (identity == ProgramIdentity.Calculator)
        {
            string oldSettings = Path.GetFullPath(Path.Combine(local, oldSettingsName));
            files.previousFolders =
            [
                (sharedHives, sharedSettings, true),
                (documents.Length == 0 ? Path.Combine(oldSettings, "hives") :
                    Path.GetFullPath(Path.Combine(documents, ProgramNames.DisplayName)), oldSettings, false)
            ];
        }
        return files;
    }

    /// <summary>Redirects paths from either of the previous player storage locations.</summary>
    public string Resolve(string path)
    {
        moved ??= Record()?.Files is { } files ? new(files, StringComparer.OrdinalIgnoreCase) : [];
        try
        {
            if (moved.TryGetValue(Path.GetFullPath(path), out var copy))
            {
                string relocated = Relocate(copy);
                if (File.Exists(relocated)) return relocated;
            }
            return Relocate(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return path; }
    }

    private MoveRecord? Record()
    {
        try { return File.Exists(MovedFile) ? JsonSerializer.Deserialize<MoveRecord>(File.ReadAllText(MovedFile), ReportStore.Format) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Copies everything of the player out of the old layouts folder, once. The originals stay as they are.
    /// Null: there was nothing to do.</summary>
    /// <param name="shipped">SHA-256 of files that came with earlier versions. Unchanged ones are not the player's.</param>
    public MoveResult? MoveOver(string old, IReadOnlySet<string> shipped)
    {
        if (File.Exists(MovedFile) || !Directory.Exists(old)) return null;
        old = Path.GetFullPath(old);
        var record = new MoveRecord { From = old, When = DateTime.Now };
        var failed = new List<string>();
        int hives = 0, others = 0;
        bool beequips = false;
        const string hive = ".hive.json", reports = ".reports.json";
        var files = Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList();

        // A shipped hive that the player opened as a file or named as the hive in use is theirs.
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string list = Path.Combine(old, ".recent");
        string[] recent = [];
        Try(list, () => { if (File.Exists(list)) recent = File.ReadAllLines(list); });
        named.UnionWith(recent);
        named.UnionWith(new ReportLibrary(Reports).Hives.Select(h => h.Layout));

        void Try(string path, Action copy)
        {
            try { copy(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(Path.GetRelativePath(old, path)); }
        }
        // A file of the same name with other contents stays. The copy then gets a number.
        string Free(string wanted, string suffix, Func<string, bool> fits)
        {
            string stem = wanted.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? wanted[..^suffix.Length] : wanted;
            for (int i = 1; ; i++)
            {
                string path = i == 1 ? wanted : $"{stem} ({i}){suffix}";
                if (fits(path)) return path;
            }
        }
        bool Same(string from, string to) => !File.Exists(to) || Hash(from) == Hash(to);

        foreach (string path in files)
        {
            string relative = Path.GetRelativePath(old, path);
            switch (relative.ToLowerInvariant())
            {
                case ".recent": continue;
                case ".panes": Try(path, () => { if (!File.Exists(Panes)) Copy(path, Panes); }); continue;
                case ".recovery.hive.json":
                    Try(path, () => Copy(path, File.Exists(Recovery) && Hash(path) != Hash(Recovery) ?
                        Free(Path.Combine(Hives, "Recovered hive" + hive), hive, to => Same(path, to)) : Recovery));
                    continue;
                case "my beequips.json":
                    Try(path, () =>
                    {
                        Copy(path, Free(Beequips, ".json", to => Same(path, to)));
                        beequips = true;
                    });
                    continue;
            }
            // Typed reports go along with their hive.
            if (path.EndsWith(reports, StringComparison.OrdinalIgnoreCase) && File.Exists(path[..^reports.Length] + hive)) continue;
            string beside = ReportStore.PathFor(path);
            bool isHive = path.EndsWith(hive, StringComparison.OrdinalIgnoreCase), hasReports = isHive && File.Exists(beside);
            Try(path, () =>
            {
                if (!hasReports && !named.Contains(path) && shipped.Contains(Hash(path))) return;
                string target = Free(Path.Combine(Hives, relative), isHive ? hive : Path.GetExtension(path), to => Same(path, to) &&
                    (!isHive || (hasReports ? Same(beside, ReportStore.PathFor(to)) : !File.Exists(ReportStore.PathFor(to)))));
                if (hasReports) Copy(beside, ReportStore.PathFor(target));
                Copy(path, target);
                record.Files[path] = target;
                if (isHive) hives++; else others++;
            });
        }
        if (recent.Length > 0)
            Try(list, () => SafeFile.WriteLines(Recent, (File.Exists(Recent) ? File.ReadAllLines(Recent) : [])
                .Concat(recent.Select(p => record.Files.FirstOrDefault(f => f.Key.Equals(p, StringComparison.OrdinalIgnoreCase)).Value ?? p))
                .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(10)));
        // Without this record the next start tries again. Files that are already there are recognised.
        if (failed.Count == 0) SafeFile.Write(MovedFile, JsonSerializer.SerializeToUtf8Bytes(record, ReportStore.Format));
        moved = new(record.Files, StringComparer.OrdinalIgnoreCase);
        return new(hives, beequips, others, failed);
    }

    private static void Copy(string from, string to)
    {
        if (File.Exists(to) && Hash(from) == Hash(to)) return;
        SafeFile.Write(to, File.ReadAllBytes(from));
        File.SetLastWriteTime(to, File.GetLastWriteTime(from));
    }
}
