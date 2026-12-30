using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.App;

internal static class UpdateRuntime
{
    private static readonly Dictionary<string, string?> Metadata = typeof(Program).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
    private static readonly string Repository = Metadata.GetValueOrDefault("UpdateRepository") ?? "";
    private static readonly bool ReleaseBuild = Metadata.GetValueOrDefault("UpdateReleaseBuild") == "true";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    /// <summary>Set when this folder cannot be updated now. The program itself still works.</summary>
    internal static bool Paused { get; set; }
    internal static ReleaseUpdates Service => new(Http, Program.Files, Repository, ReleaseBuild && !Paused);
    internal static string Folder => AppContext.BaseDirectory;
    private static string Note(string folder) => Path.Combine(Program.Files.Updates, $"{Key(folder)}.txt");
    private static string Key(string folder) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant())));

    // LICENSE is part of each release. Shared reads allow multiple windows and an exclusive
    // read prevents installation while any is running, even when a folder is opened by an alias.
    private static FileStream Lease(string folder, FileShare share) =>
        new(Path.Combine(folder, "LICENSE"), FileMode.Open, FileAccess.Read, share);

    internal sealed class Gate : IDisposable
    {
        private readonly Mutex mutex;
        internal Gate(string folder)
        {
            mutex = new Mutex(false, @$"Global\{ProgramNames.Slug}.Update." + Key(folder));
            try
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(20))) throw new IOException($"{ProgramNames.DisplayName} is still installing an update.");
                }
                catch (AbandonedMutexException) { }
            }
            catch { mutex.Dispose(); throw; }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    /// <summary>Only an unfinished update is a reason not to start.</summary>
    internal static bool Unfinished => new UpdateSwap(Folder).Pending;

    internal static FileStream Open(string[] args, out Version? updated, out string? note, out bool relaunched)
    {
        using var gate = new Gate(Folder);
        var swap = new UpdateSwap(Folder);
        updated = null;
        note = null;
        relaunched = false;
        if (swap.Pending)
        {
            using var exclusive = Lease(Folder, FileShare.None);
            updated = swap.Recover();
        }
        // A process may have loaded the old image just before the installer replaced it.
        string executable = Path.Combine(Folder, ProgramNames.Executable);
        string? diskVersion = FileVersionInfo.GetVersionInfo(executable).ProductVersion?.Split('+')[0];
        if (Version.TryParse(diskVersion, out _) && diskVersion != Program.Version)
        {
            if (updated != null) SaveNote(Folder, $"updated:{updated}");
            using var process = Launch(executable, args);
            relaunched = true;
        }
        else note = TakeNote();
        return Lease(Folder, FileShare.Read);
    }

    internal static async Task<bool> SelfCheck(string staged, Version version, CancellationToken cancel)
    {
        using var process = Launch(Path.Combine(staged, ProgramNames.Executable), ["--update-self-check", version.ToString(), Repository, ProgramNames.Slug]);
        if (process == null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
        return process.ExitCode == 0;
    }

    internal static int CheckCandidate(string[] args)
    {
        if (!Service.Enabled || args.Length != 4 || args[1] != Program.Version || args[2] != Repository ||
            args[3] != ProgramNames.Slug || !string.Equals(Environment.ProcessPath, Path.Combine(Folder, ProgramNames.Executable), StringComparison.OrdinalIgnoreCase)) return 1;
        try
        {
            var data = GameData.Load(Path.Combine(Folder, "data"));
            string examples = Path.Combine(Folder, "examples");
            var list = JsonSerializer.Deserialize<ExampleList>(File.ReadAllText(Path.Combine(examples, ExampleList.FileName)), JsonSerializerOptions.Web);
            return data.Bees.Count > 0 && data.LoadProblems.Count == 0 && DataChecks.Validate(data).Count == 0 &&
                list?.Hives.Count > 0 && list.Hives.All(hive => hive.File == Path.GetFileName(hive.File) &&
                    hive.File.EndsWith(".hive.json", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(examples, hive.File))) ? 0 : 1;
        }
        catch (Exception) { return 1; }
    }

    internal static void StartInstaller(string staged)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            using var installer = Launch(Path.Combine(staged, ProgramNames.Executable),
                ["--update-install", Folder, Program.Version, current.Id.ToString(CultureInfo.InvariantCulture),
                current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), "restart"]);
            if (installer == null) throw new IOException("The update could not start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SaveNote(Folder, "failed");
        }
    }

    internal static int Install(string[] args)
    {
        if (!Service.Enabled || args.Length != 6 || !Version.TryParse(Program.Version, out var version) ||
            !Version.TryParse(args[2], out var previous) || version <= previous || !int.TryParse(args[3], out int pid) ||
            !long.TryParse(args[4], out long started) || args[5] is not ("restart" or "close")) return 1;
        string destination = Path.GetFullPath(args[1]);
        var package = new DirectoryInfo(Folder);
        if (package.Name != "package" || package.Parent is not { } download ||
            !Guid.TryParseExact(download.Name, "N", out _) ||
            !string.Equals(download.Parent?.FullName, Program.Files.Updates, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(destination, Folder, StringComparison.OrdinalIgnoreCase)) return 1;

        string exe = Path.Combine(destination, ProgramNames.Executable);
        bool restart = args[5] == "restart";
        try
        {
            WaitForParent(pid, started);

            using var gate = new Gate(destination);
            // A second window may have remained open. Leave the installation alone.
            using var exclusive = TryExclusive(destination);
            if (exclusive == null)
            {
                if (restart) SaveNote(destination, "busy");
            }
            else
            {
                var swap = new UpdateSwap(destination);
                var installed = swap.Recover();
                if (installed != null) SaveNote(destination, $"updated:{installed}");
                string? current = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
                if (Version.TryParse(current, out var disk) && disk == previous && version > disk)
                    swap.Install(Folder, version);
                else if (disk == null) SaveNote(destination, "failed");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            SaveNote(destination, ex is UpdateRecoveryException ? "restore-failed" : "failed");
        }
        if (restart)
        {
            try { using var process = Launch(exe, []); }
            catch (System.ComponentModel.Win32Exception) { return 1; }
        }
        return 0;
    }

    private static void WaitForParent(int pid, long started)
    {
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!parent.HasExited && parent.StartTime.ToUniversalTime().Ticks == started) parent.WaitForExit();
        }
        catch (ArgumentException) { } // The process has already ended.
    }

    private static FileStream? TryExclusive(string folder)
    {
        try { return Lease(folder, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return null; }
    }

    private static string? TakeNote()
    {
        string path = Note(Folder);
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            File.Delete(path);
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void SaveNote(string folder, string text)
    {
        try { SafeFile.Write(Note(folder), text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Process? Launch(string exe, string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start);
    }

    internal static void OpenPage(Uri page)
    {
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
