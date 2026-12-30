using System.Text;

namespace HiveCalc.Core;

public sealed partial class PlayerFiles
{
    private const string LegacyMarker = ".logbss-folders-copied";
    private (string Hives, string Settings, bool Shared)[] previousFolders = [];

    /// <summary>Copies the previous version's folders before the app opens any player files.</summary>
    public void CopyPreviousFolders()
    {
        if (previousFolders.Length == 0) return;
        EnsureUnlinked(Path.GetDirectoryName(Settings)!);
        EnsureUnlinked(Settings);
        string marker = Path.Combine(Settings, $".{Identity.Slug}-folders-copied");
        if (File.Exists(marker)) return;

        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Settings.ToUpperInvariant())));
        using var mutex = new Mutex(false, @$"Global\{Identity.Slug}.PlayerFolders." + key);
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { } // The previous copy was interrupted.
        try
        {
            if (File.Exists(marker)) return;
            foreach (var (hives, settings, shared) in previousFolders)
            {
                EnsureUnlinked(Path.GetDirectoryName(Hives)!);
                CopyFolder(hives, Hives, entry => !shared || entry is FileInfo && IsHiveFile(entry.Name));
                CopyFolder(settings, Settings, entry =>
                    !entry.FullName.Equals(hives, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Name.Equals(Path.GetFileName(Recent), StringComparison.OrdinalIgnoreCase) &&
                    !entry.Name.Equals(LegacyMarker, StringComparison.OrdinalIgnoreCase) &&
                    (!shared || IsSetting(entry.Name, entry is DirectoryInfo)));
            }
            MergeRecent();
            SafeFile.Write(marker, "Copied\r\n");
        }
        finally { mutex.ReleaseMutex(); }
    }

    private void MergeRecent()
    {
        static string[] ReadRecent(string path)
        {
            try { return File.ReadAllLines(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        }
        string[] existing = ReadRecent(Recent);
        var previous = previousFolders.SelectMany(source => ReadRecent(Path.Combine(source.Settings, Path.GetFileName(Recent))));
        string[] paths = existing.Concat(previous).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Resolve).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        if (!paths.SequenceEqual(existing)) SafeFile.WriteLines(Recent, paths);
    }

    private static bool IsHiveFile(string name)
    {
        if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.EndsWith(".hive.json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".reports.json", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSetting(string name, bool folder)
    {
        if (folder) return name.Equals(Path.GetFileName(Reports), StringComparison.OrdinalIgnoreCase) ||
            name.Equals(Path.GetFileName(Updates), StringComparison.OrdinalIgnoreCase);
        if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return new[] { Panes, MyStats, Recovery, Beequips, Log, MovedFile }
            .Any(path => name.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
    }

    private string Relocate(string path)
    {
        foreach (var (hives, settings, shared) in previousFolders)
        {
            string? relative = PathInside(path, hives);
            if (relative != null && (!shared || Path.GetFileName(relative) == relative && IsHiveFile(relative)))
            {
                string copy = Path.Combine(Hives, relative);
                if (File.Exists(copy)) return copy;
            }
            relative = PathInside(path, settings);
            if (relative != null && (!shared || IsSharedSettingPath(relative)))
            {
                string copy = Path.Combine(Settings, relative);
                if (File.Exists(copy)) return copy;
            }
        }
        return path;
    }

    private bool IsSharedSettingPath(string relative)
    {
        int separator = relative.IndexOf(Path.DirectorySeparatorChar);
        return separator == -1 ? IsSetting(relative, false) : IsSetting(relative[..separator], true);
    }

    private static string? PathInside(string path, string old)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        string root = Path.TrimEndingDirectorySeparator(old) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : null;
    }

    private static void CopyFolder(string source, string destination, Func<FileSystemInfo, bool>? include = null)
    {
        FileSystemInfo[] entries;
        try
        {
            var folder = new DirectoryInfo(source);
            if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            entries = folder.GetFileSystemInfos();
        }
        catch (DirectoryNotFoundException) { return; }
        EnsureUnlinked(destination);
        Directory.CreateDirectory(destination);
        foreach (var entry in entries)
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || include?.Invoke(entry) == false) continue;
            string target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo)
            {
                CopyFolder(entry.FullName, target);
            }
            else
            {
                CopyMissingFile(entry.FullName, target);
            }
        }
    }

    private static void EnsureUnlinked(string folder)
    {
        if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Could not copy player files into the linked folder {folder}.");
    }

    private static void CopyMissingFile(string source, string target)
    {
        if (File.Exists(target)) return;
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".hive-copy-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target)) { } // A destination file appeared during the copy.
        }
        finally { File.Delete(temp); }
    }
}
