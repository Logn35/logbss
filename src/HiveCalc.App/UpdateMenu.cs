using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly ToolStripStatusLabel updateStatus = new() { Visible = false, Margin = new Padding(12, 3, 0, 2) };
    private readonly ToolStripStatusLabel updateAction = new() { Visible = false, IsLink = true };
    private ToolStripMenuItem? checkUpdates;
    private CancellationTokenSource? updateCheck;
    private bool checkingAutomatically, restartForUpdate, closedForUpdate;
    private UpdateRelease? readyUpdate;

    private void AddUpdateMenu(ToolStripMenuItem help)
    {
        var service = UpdateRuntime.Service;
        if (capture || !service.Enabled) return;
        checkUpdates = Item("Check for updates...", () => _ = CheckUpdates(true));
        var automatic = new ToolStripMenuItem("Update automatically") { Checked = service.Automatic, CheckOnClick = true };
        automatic.Click += (_, _) =>
        {
            try { service.Automatic = automatic.Checked; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                automatic.Checked = service.Automatic;
                ShowUpdate("Could not save update settings.");
                return;
            }
            if (automatic.Checked) _ = CheckUpdates(false);
            else
            {
                if (checkingAutomatically) updateCheck?.Cancel();
                if (readyUpdate != null) DiscardReadyUpdate();
            }
        };
        help.DropDownItems.AddRange([new ToolStripSeparator(), checkUpdates, automatic]);
    }

    internal void StartUpdates(Version? updated, string? note)
    {
        if (checkUpdates == null) return;
        if (updated == null && note?.StartsWith("updated:", StringComparison.Ordinal) == true)
            Version.TryParse(note[8..], out updated);
        if (updated != null)
            ShowUpdate($"Updated to version {updated}", "Release notes", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasePage(updated)));
        else if (note == "restore-failed")
            ShowUpdate("Could not restore the previous version.", "Open releases", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasesPage));
        else if (note == "failed")
            ShowUpdate("Could not install the update.", "Open releases", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasesPage));
        else if (note == "busy")
            ShowUpdate("Close the other copy before updating.");
        _ = CheckUpdates(false);
    }

    private async Task CheckUpdates(bool manual)
    {
        if (updateCheck != null || !Version.TryParse(Program.Version, out var version)) return;
        var service = UpdateRuntime.Service;
        if (!manual && !service.Automatic) return;
        if (readyUpdate != null)
        {
            if (manual) ShowReady(readyUpdate);
            return;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        updateCheck = cancel;
        checkingAutomatically = !manual;
        if (checkUpdates != null) checkUpdates.Enabled = false;
        if (manual) ShowUpdate("Checking for updates…");
        try
        {
            var release = await Task.Run(() => service.CheckAsync(version, UpdateRuntime.Folder, manual, UpdateRuntime.SelfCheck, cancel.Token));
            if (cancel.IsCancellationRequested || IsDisposed)
            {
                if (release?.StagedFolder != null) ReleaseUpdates.RemoveDownload(Path.GetDirectoryName(release.StagedFolder)!);
                return;
            }
            if (release?.FolderUnwritable == true)
                ShowUpdate($"Version {release.Version} is available.", "Open release", () => UpdateRuntime.OpenPage(release.Page));
            else if (release?.StagedFolder != null)
            {
                readyUpdate = release;
                ShowReady(release);
            }
            else if (manual) ShowUpdate("No update ready.");
        }
        finally
        {
            updateCheck = null;
            checkingAutomatically = false;
            if (checkUpdates != null && !IsDisposed) checkUpdates.Enabled = true;
        }
    }

    private Action? updateClick;

    private void ShowUpdate(string message, string action = "", Action? click = null)
    {
        updateStatus.Text = message;
        updateStatus.Visible = message.Length > 0;
        updateAction.Text = action;
        updateAction.Visible = click != null;
        updateClick = click;
    }

    private void ShowReady(UpdateRelease release) => ShowUpdate($"Version {release.Version} is ready", "Restart now", () =>
    {
        restartForUpdate = true;
        Close();
        if (!closedForUpdate) restartForUpdate = false;
    });

    private void DiscardReadyUpdate()
    {
        if (readyUpdate?.StagedFolder is { } staged)
            ReleaseUpdates.RemoveDownload(Path.GetDirectoryName(staged)!);
        readyUpdate = null;
        ShowUpdate("");
    }

    internal void InstallOnExit()
    {
        if (closedForUpdate && readyUpdate != null)
            UpdateRuntime.StartInstaller(readyUpdate, restartForUpdate);
    }
}
