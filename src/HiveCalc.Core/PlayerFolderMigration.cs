using System.Text;

namespace HiveCalc.Core;

public sealed partial class PlayerFiles
{
    private const string MigrationMarker = ".logbss-folders-copied";
    private string? previousHives;
    private string? previousSettings;

    /// <summary>Copies the previous version's folders before the app opens any player files.</summary>
    public void CopyPreviousFolders()
    {
        if (previousHives == null || previousSettings == null) return;
        EnsureUnlinked(Settings);
        string marker = Path.Combine(Settings, MigrationMarker);
        if (File.Exists(marker)) return;

        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Settings.ToUpperInvariant())));
        using var mutex = new Mutex(false, @"Global\logbss.PlayerFolders." + key);
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { } // The previous copy was interrupted.
        try
        {
            if (File.Exists(marker)) return;
            CopyFolder(previousHives, Hives);
            CopyFolder(previousSettings, Settings, [previousHives, Path.Combine(previousSettings, "recent.txt"),
                Path.Combine(previousSettings, MigrationMarker)]);
            MergeRecent(Path.Combine(previousSettings, "recent.txt"));
            SafeFile.Write(marker, "Copied\r\n");
        }
        finally { mutex.ReleaseMutex(); }
    }

    private void MergeRecent(string oldRecent)
    {
        static string[] ReadRecent(string path)
        {
            try { return File.ReadAllLines(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        }
        string[] existing = ReadRecent(Recent);
        string[] previous = ReadRecent(oldRecent);
        string[] paths = existing.Concat(previous).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Resolve).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        if (!paths.SequenceEqual(existing)) SafeFile.WriteLines(Recent, paths);
    }

    private string Relocate(string path) =>
        PathInside(path, previousHives, Hives) ?? PathInside(path, previousSettings, Settings) ?? path;

    private static string? PathInside(string path, string? old, string destination)
    {
        if (old == null || !Path.IsPathFullyQualified(path)) return null;
        string root = Path.TrimEndingDirectorySeparator(old) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? Path.Combine(destination, full[root.Length..]) : null;
    }

    private static void CopyFolder(string source, string destination, string[]? skip = null)
    {
        FileSystemInfo[] entries;
        try { entries = new DirectoryInfo(source).GetFileSystemInfos(); }
        catch (DirectoryNotFoundException) { return; }
        EnsureUnlinked(destination);
        Directory.CreateDirectory(destination);
        foreach (var entry in entries)
        {
            if (skip?.Contains(entry.FullName, StringComparer.OrdinalIgnoreCase) == true) continue;
            string target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo)
            {
                if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    CopyFolder(entry.FullName, target, skip);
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
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".logbss-copy-{Guid.NewGuid():N}.tmp");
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
