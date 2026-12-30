using System.Security.Cryptography;
using System.Text.Json;

namespace HiveCalc.Core;

public sealed class UpdateRecoveryException(Exception cause) : IOException("The previous version could not be restored.", cause);

/// <summary>A transaction in the program folder. The launch executable is always present.</summary>
public sealed class UpdateSwap(string programFolder, ProgramIdentity? identity = null)
{
    private static readonly string[] Folders = ["data", "examples"];
    private const string Preparing = "preparing", Swapping = "swapping", Committed = "committed", RolledBack = "rolled-back";
    private ProgramIdentity Identity => identity ?? ProgramIdentity.Calculator;
    private string Work => Path.Combine(programFolder, $".{Identity.Slug}-update");
    private string JournalPath => Path.Combine(Work, "journal.json");
    private string Exe => Path.Combine(programFolder, Identity.Executable);
    private string NextExe => Path.Combine(Work, "new", Identity.Executable);
    private string BackupExe => Path.Combine(Work, "old", Identity.Executable);
    public bool Pending => File.Exists(JournalPath);

    private sealed record Journal(string State, string Version, string? OldExeHash);

    public static bool CanWrite(string folder, ProgramIdentity? identity = null)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(folder, $".{(identity ?? ProgramIdentity.Calculator).Slug}-update-{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The callback lets tests interrupt the transaction at each completed operation.</summary>
    public void Install(string staged, Version version, Action<string>? step = null)
    {
        if (Directory.Exists(Work) && (!RemoveJournalTemps() || Directory.EnumerateFileSystemEntries(Work).Any()))
            throw new IOException("An earlier update needs to be checked first.");
        Directory.CreateDirectory(Work);
        var journal = new Journal(Preparing, version.ToString(), null);
        try
        {
            Write(journal);
            step?.Invoke("journal");
            CopyTree(Path.Combine(staged, "data"), Path.Combine(Work, "new", "data"));
            step?.Invoke("stage data");
            CopyTree(Path.Combine(staged, "examples"), Path.Combine(Work, "new", "examples"));
            step?.Invoke("stage examples");
            File.Copy(Path.Combine(staged, Identity.Executable), NextExe);
            step?.Invoke("stage exe");
            Directory.CreateDirectory(Path.GetDirectoryName(BackupExe)!);
            File.Copy(Exe, BackupExe);
            step?.Invoke("back up exe");
            journal = journal with { State = Swapping, OldExeHash = Hash(BackupExe) };
            Write(journal);
            step?.Invoke("open swap");
            foreach (string name in Folders)
            {
                Directory.Move(Path.Combine(programFolder, name), Path.Combine(Work, "old", name));
                step?.Invoke($"back up {name}");
                Directory.Move(Path.Combine(Work, "new", name), Path.Combine(programFolder, name));
                step?.Invoke($"install {name}");
            }
            File.Move(NextExe, Exe, overwrite: true);
            step?.Invoke("install exe");
            step?.Invoke("close journal");
            Write(journal with { State = Committed });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Pending) throw;
            try { Undo(journal); }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new UpdateRecoveryException(rollback);
            }
            throw;
        }
    }

    /// <summary>Run under the exclusive installation lock before loading any game data.</summary>
    public Version? Recover()
    {
        if (!Pending) return null;
        if ((File.GetAttributes(Work) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The update journal is in a linked folder.");
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath));
        if (journal == null || !Version.TryParse(journal.Version, out var version))
            throw new InvalidDataException("The update journal cannot be read.");

        if (journal.State == Swapping && !File.Exists(NextExe) && journal.OldExeHash != Hash(Exe))
        {
            // The last overwrite already happened. Both folders were swapped before it.
            journal = journal with { State = Committed };
            Write(journal);
        }
        else if (journal.State is Preparing or Swapping)
        {
            Undo(journal);
            journal = journal with { State = RolledBack };
        }
        if (journal.State is not (Committed or RolledBack))
            throw new InvalidDataException("The update journal cannot be read.");

        // Keep the closed journal until cleanup finishes so an interrupted cleanup can resume.
        foreach (string name in new[] { "new", "old" })
        {
            string path = Path.Combine(Work, name);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        string restore = Path.Combine(Work, "restore.exe");
        if (File.Exists(restore)) File.Delete(restore);
        RemoveJournalTemps();
        File.Delete(JournalPath);
        if (!Directory.EnumerateFileSystemEntries(Work).Any()) Directory.Delete(Work);
        return journal.State == Committed ? version : null;
    }

    private void Undo(Journal journal)
    {
        if (journal.State == Swapping)
        {
            if (!File.Exists(NextExe) && journal.OldExeHash != Hash(Exe))
            {
                string restore = Path.Combine(Work, "restore.exe");
                File.Copy(BackupExe, restore, overwrite: true);
                File.Move(restore, Exe, overwrite: true);
            }
            foreach (string name in Folders.Reverse())
            {
                string saved = Path.Combine(Work, "old", name);
                if (!Directory.Exists(saved)) continue;
                string live = Path.Combine(programFolder, name);
                if (Directory.Exists(live)) Directory.Move(live, Path.Combine(Work, "new", name));
                Directory.Move(saved, live);
            }
        }
        Write(journal with { State = RolledBack });
    }

    private void Write(Journal journal) => SafeFile.Write(JournalPath, JsonSerializer.Serialize(journal));

    private bool RemoveJournalTemps()
    {
        if ((File.GetAttributes(Work) & FileAttributes.ReparsePoint) != 0) return false;
        foreach (string file in Directory.EnumerateFiles(Work, "journal.json.*.tmp"))
        {
            string[] name = Path.GetFileName(file).Split('.');
            if (name.Length == 4 && Guid.TryParseExact(name[2], "N", out _)) File.Delete(file);
        }
        return true;
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string directory in Directory.EnumerateDirectories(from))
            CopyTree(directory, Path.Combine(to, Path.GetFileName(directory)));
    }
}
