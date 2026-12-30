using System.Runtime.InteropServices;
using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly ToolStripStatusLabel updateStatus = new() { Visible = false, Margin = new Padding(12, 3, 0, 2) };
    private readonly ToolStripStatusLabel updateAction = new() { Visible = false, IsLink = true };
    private ToolStripMenuItem? checkUpdates, automaticUpdates;
    private CancellationTokenSource? updateCheck;
    private bool checkingAutomatically, closedForUpdate;
    private string? stagedUpdate;
    private Action? updateClick;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

    private void AddUpdateMenu(ToolStripMenuItem help)
    {
        var service = UpdateRuntime.Service;
        if (capture || !service.Enabled) return;
        checkUpdates = Item("Check for updates...", () => _ = CheckUpdates(true));
        automaticUpdates = new ToolStripMenuItem(UpdateDialog.AutomaticLabel)
        {
            Checked = service.Automatic,
            CheckOnClick = true
        };
        automaticUpdates.Click += (_, _) => SetAutomaticUpdates(automaticUpdates.Checked);
        help.DropDownItems.AddRange([new ToolStripSeparator(), checkUpdates, automaticUpdates]);
    }

    private bool SetAutomaticUpdates(bool enabled)
    {
        var service = UpdateRuntime.Service;
        try { service.Automatic = enabled; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowUpdate("Could not save update settings.");
            enabled = service.Automatic;
        }
        automaticUpdates!.Checked = enabled;
        if (!enabled && checkingAutomatically) updateCheck?.Cancel();
        return enabled;
    }

    internal void StartUpdates(Version? updated, string? note)
    {
        if (checkUpdates == null) return;
        if (updated == null && note?.StartsWith("updated:", StringComparison.Ordinal) == true)
            Version.TryParse(note[8..], out updated);
        if (updated != null)
            ShowUpdate($"Updated to version {updated}", "Release notes", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasePage(updated)));
        else if (note == "restore-failed")
            ShowUpdate("Could not restore the previous version.", "Open release page", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasesPage));
        else if (note == "failed")
            ShowUpdate("Could not install the update.", "Open release page", () => UpdateRuntime.OpenPage(UpdateRuntime.Service.ReleasesPage));
        else if (note == "busy")
            ShowUpdate("Close the other Hive Calculator window before updating.");
        _ = CheckUpdates(false);
    }

    private async Task CheckUpdates(bool manual)
    {
        if (updateCheck != null || !Version.TryParse(Program.Version, out var version)) return;
        var service = UpdateRuntime.Service;
        if (!manual && !service.Automatic) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        updateCheck = cancel;
        checkingAutomatically = !manual;
        checkUpdates!.Enabled = false;
        if (manual) ShowUpdate("Checking for updates...");
        try
        {
            var offer = await Task.Run(() => service.CheckAsync(version, UpdateRuntime.Folder, manual, cancel.Token));
            if (cancel.IsCancellationRequested || IsDisposed) return;
            if (offer == null)
            {
                if (manual) ShowUpdate("No update found, or the check could not finish.");
                return;
            }
            // Native dialogs disable their owner without changing the WinForms Enabled property.
            while (!IsWindowEnabled(Handle) || WindowState == FormWindowState.Minimized ||
                Application.OpenForms.Cast<Form>().Any(form => form != this && form.Visible))
                await Task.Delay(200, cancel.Token);
            checkingAutomatically = false;
            if (manual) ShowUpdate("");
            var (staged, message) = UpdateDialog.Show(this, service, version, offer, SetAutomaticUpdates);
            if (message != null) ShowUpdate(message);
            if (staged != null)
            {
                stagedUpdate = staged;
                Close(); // The existing close handler asks about changes to the hive.
                if (!closedForUpdate)
                {
                    ReleaseUpdates.RemoveDownload(Path.GetDirectoryName(staged)!);
                    stagedUpdate = null;
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            updateCheck = null;
            checkingAutomatically = false;
            if (!IsDisposed) checkUpdates.Enabled = true;
        }
    }

    private void ShowUpdate(string message, string action = "", Action? click = null)
    {
        updateStatus.Text = message;
        updateStatus.Visible = message.Length > 0;
        updateAction.Text = action;
        updateAction.Visible = click != null;
        updateClick = click;
    }

    internal void InstallOnExit()
    {
        if (closedForUpdate && stagedUpdate != null) UpdateRuntime.StartInstaller(stagedUpdate);
    }
}
