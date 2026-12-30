using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Reflection;
using System.Text;
using HiveCalc.Core;

namespace HiveCalc.App;

internal static class Program
{
    internal static string Root => root.Value;
    internal static string Data => Path.Combine(Root, "data");
    internal static string Examples => Path.Combine(Root, "examples");
    /// <summary>Everything of the player. The checks point it at an empty folder.</summary>
    internal static PlayerFiles Files { get; set; } = PlayerFiles.OfThisUser();
    /// <summary>Set in src/Directory.Build.props, nowhere else.</summary>
    internal static string Version => (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?").Split('+')[0];

    internal static MainWindow? Window { get; set; }
    private static bool failing;
    private static readonly Lazy<string> root = new(FindRoot);

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "data")) && Directory.Exists(Path.Combine(d.FullName, "examples")))
                return d.FullName;
        return AppContext.BaseDirectory;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--update-self-check") return UpdateRuntime.CheckCandidate(args);
        if (args.FirstOrDefault() == "--update-install") return UpdateRuntime.Install(args);
        ApplicationConfiguration.Initialize();
        Application.SetDefaultFont(SystemFonts.MessageBoxFont!);
        bool capture = args.FirstOrDefault() == "--screenshot";
        if (!capture)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => Fail(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Fail(e.ExceptionObject as Exception);
        }
        // Pictures must not show, or touch, anything of the player.
        else Files = PlayerFiles.Inside(Path.Combine(Path.GetTempPath(), $"{ProgramNames.Slug}-pictures"));
        try
        {
            Version? updated = null;
            string? updateNote = null;
            FileStream? lease = null;
            if (!capture && UpdateRuntime.Service.Enabled)
            {
                try
                {
                    lease = UpdateRuntime.Open(args, out updated, out updateNote, out bool relaunched);
                    if (relaunched) { lease.Dispose(); return 0; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {
                    // For example LICENSE was deleted: go on without updates.
                    UpdateRuntime.Paused = !UpdateRuntime.Unfinished;
                    if (!UpdateRuntime.Paused)
                    {
                        if (MessageBox.Show("Could not check or repair the installation. Open the release page to download a new copy?",
                            ProgramNames.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                            UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasesPage);
                        return 1;
                    }
                }
            }
            using var installation = lease;
            if (!Directory.Exists(Data))
                throw new DirectoryNotFoundException("The \"data\" folder is missing. Extract the entire zip file first, then start the program from the extracted folder.");
            using var engine = new Engine();
            if (engine.Data.Bees.Count == 0)
                throw new InvalidDataException("Could not read the game data. Extract the zip file again.\r\n\r\n" + string.Join("\r\n", engine.Data.LoadProblems.Take(5)));
            if (!capture) Files.CopyPreviousFolders();
            var moved = capture ? null : MoveOver();
            using var window = Window = new MainWindow(engine, capture);
            if (capture)
            {
                if (args.Length < 3) throw new ArgumentException("--screenshot <layout> <png> [--tab name] [--size WxH] [--dialog name] [--combo code]");
                string Option(string name, string fallback) =>
                    Array.IndexOf(args, name) is int i && i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
                var size = Option("--size", "1366x768").ToLowerInvariant().Split('x');
                window.StartPosition = FormStartPosition.Manual;
                window.Location = new Point(-12000, -12000);
                window.ShowInTaskbar = false;
                window.Size = new Size(int.Parse(size[0], CultureInfo.InvariantCulture), int.Parse(size[1], CultureInfo.InvariantCulture));
                Ui.ScreenArea = new Rectangle(window.Location, window.Size);
                window.Show();
                window.CaptureLayout(args[1], Option("--tab", "Bees"));
                window.CaptureSelection(int.Parse(Option("--slot", "1"), CultureInfo.InvariantCulture));
                if (Option("--combo", "") is { Length: > 0 } combo)
                    window.CaptureCombo(combo, args.Contains("--verify-placement"));
                Application.DoEvents();
                window.Refresh();
                using var bitmap = new Bitmap(window.Width, window.Height);
                window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
                window.CaptureDialog(Option("--dialog", ""), bitmap);
                bitmap.Save(args[2], ImageFormat.Png);
                window.Close();
            }
            else
            {
                if (moved != null) MessageBox.Show(moved, ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                window.Start(args.FirstOrDefault());
                window.Shown += (_, _) => window.StartUpdates(updated, updateNote);
                Application.Run(window);
                window.InstallOnExit();
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (capture) Console.Error.WriteLine(ex);
            else MessageBox.Show(ex.Message, ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>Earlier versions kept the player's hives in the program folder. The sentence to show, or null.</summary>
    internal static string? MoveOver()
    {
        try
        {
            var shipped = ExampleList.Load(Examples).Earlier.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Files.MoveOver(Path.Combine(Root, "layouts"), shipped) is not { } moved) return null;
            string[] what = [.. new[] { moved.Hives == 0 ? "" : moved.Hives == 1 ? "1 hive" : $"{moved.Hives} hives",
                moved.Beequips ? "your beequip list" : "", moved.Others == 0 ? "" : moved.Others == 1 ? "1 other file" : $"{moved.Others} other files" }.Where(t => t.Length > 0)];
            string text = what.Length == 0 ? "" : $"Copied {string.Join(", ", what)} to {Files.Hives}. The original files were not changed.";
            if (moved.Failed.Count > 0) text += $"\r\n\r\nCould not copy these files. The program will try again at the next start: {string.Join(", ", moved.Failed.Take(5))}";
            return text.Length == 0 ? null : text.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return "Could not copy your hives from the program folder. " + ex.Message;
        }
    }

    /// <summary>Nobody caught this. Keep the work, write down where it happened and say so.</summary>
    internal static void Fail(Exception? ex)
    {
        if (failing) return;
        failing = true;
        try
        {
            bool kept = Window?.KeepAfterError() == true;
            bool logged = WriteLog(ex);
            MessageBox.Show($"Something went wrong in {ProgramNames.DisplayName}.\r\n\r\n" + (ex?.Message ?? "") + "\r\n\r\n" +
                (kept ? "Your unsaved work has been kept. Save the hive now, or recover it at the next start." : "") +
                (logged ? $"\r\nError details for the developer, without your data: {Files.Log}" : ""), ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { failing = false; }
    }

    /// <summary>Types and method names only. Messages can hold paths and names of hives.</summary>
    internal static bool WriteLog(Exception? ex)
    {
        try
        {
            var text = new StringBuilder();
            text.AppendLine(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  version {Version}, Windows {Environment.OSVersion.Version}, {CultureInfo.CurrentCulture.Name}");
            for (; ex != null; ex = ex.InnerException)
                text.AppendLine(CultureInfo.InvariantCulture, $"{ex.GetType().FullName} 0x{ex.HResult:X8}").Append(new StackTrace(ex, false));
            string old = File.Exists(Files.Log) ? File.ReadAllText(Files.Log) : "";
            SafeFile.Write(Files.Log, (old.Length > 100_000 ? old[^50_000..] : old) + text + "\r\n");
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { return false; }
    }
}
