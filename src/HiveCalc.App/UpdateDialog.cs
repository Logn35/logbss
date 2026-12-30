using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal static class UpdateDialog
{
    internal const string AutomaticLabel = $"Check for updates when {ProgramNames.DisplayName} starts";

    internal static (string? Staged, string? Message) Show(Form owner, ReleaseUpdates service, Version current,
        UpdateOffer offer, Func<bool, bool> setAutomatic)
    {
        using var form = Dialog($"{ProgramNames.DisplayName} update", 530, 448);
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = form.MinimizeBox = form.ShowIcon = false;
        form.Padding = new Padding(14, 12, 14, 12);
        var heading = Heading($"{ProgramNames.DisplayName} {offer.Version} is available", 1.45f);
        using var headingFont = heading.Font;
        heading.Margin = new Padding(0, 0, 0, 2);
        var introduction = Label($"You have version {current}. Your hives and reports will be kept.");
        introduction.Margin = new Padding(1, 0, 0, 10);

        var box = new RichTextBox
        {
            AccessibleName = "Release notes", ReadOnly = true, Dock = DockStyle.Fill,
            BackColor = SystemColors.Window, BorderStyle = BorderStyle.None,
            DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical
        };
        var frame = new Panel
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window,
            Padding = new Padding(10, 8, 2, 6), Margin = new Padding(0, 0, 0, 10)
        };
        frame.Controls.Add(box);
        using var sectionFont = new Font(box.Font, FontStyle.Bold);
        using var versionFont = new Font(box.Font.FontFamily, box.Font.Size * 1.17f, FontStyle.Bold, box.Font.Unit);

        void Append(string text, Font font, bool bullet = false, Color? color = null)
        {
            box.Select(box.TextLength, 0);
            box.SelectionFont = font;
            box.SelectionColor = color ?? SystemColors.WindowText;
            box.SelectionBullet = bullet;
            box.BulletIndent = 12;
            box.AppendText(text);
            box.SelectionBullet = bullet;
            box.AppendText("\n");
        }

        foreach (var (i, note) in offer.Notes.Index())
        {
            if (i > 0) Append("", box.Font);
            var date = note.Date is { } day ? $",  {day:d MMMM yyyy}" : "";
            Append($"Version {note.Version}{date}", versionFont);
            foreach (var line in note.Lines)
                Append(line.Text, line.Heading ? sectionFont : box.Font, !line.Heading,
                    line.Heading && !SystemInformation.HighContrast ? Color.FromArgb(0, 51, 153) : null);
        }
        // The last paragraph needs no trailing empty bullet.
        box.ReadOnly = false;
        box.Select(box.TextLength - 1, 1);
        box.SelectedText = "";
        box.ReadOnly = true;
        box.Select(0, 0);

        var automatic = Check(AutomaticLabel, service.Automatic);
        automatic.Margin = new Padding(1, 0, 0, 10);
        automatic.Click += (_, _) =>
        {
            bool saved = setAutomatic(automatic.Checked);
            if (saved != automatic.Checked) automatic.Checked = saved;
        };
        var info = Label("");
        info.Margin = new Padding(0, 0, 0, 4);
        var progress = new ProgressBar { Dock = DockStyle.Fill, Height = 16, Margin = new Padding(0, 0, 0, 10) };
        var busy = Stack((info, 0), (progress, 0));
        busy.Dock = DockStyle.Fill;
        busy.Visible = false;

        var link = new LinkLabel { Text = "All releases on GitHub", AutoSize = true, Anchor = AnchorStyles.Left };
        link.LinkClicked += (_, _) => UpdateRuntime.OpenPage(service.ReleasesPage);
        string? staged = null, message = null;
        using var cancel = new CancellationTokenSource();
        bool downloading = false;
        var action = new Button
        {
            Text = offer.CanInstall ? "Update and restart" : "Open release page", AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, UseVisualStyleBackColor = true, Padding = new Padding(3, 0, 3, 0)
        };
        var later = Button("Later", form.Close);
        var skip = Button("Skip this version", () =>
        {
            try { service.Skip(offer.Version); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                message = "Could not save update settings.";
            }
            form.Close();
        });
        var stop = Button("Cancel", cancel.Cancel);
        stop.Visible = false;
        foreach (var button in new[] { action, later, skip, stop })
            button.Margin = new Padding(6, 0, 0, 0);

        var bar = Table([100, 0, 0, 0, 0], [0]);
        bar.Controls.Add(link, 0, 0);
        bar.Controls.Add(action, 1, 0);
        bar.Controls.Add(later, 2, 0);
        bar.Controls.Add(skip, 3, 0);
        bar.Controls.Add(stop, 4, 0);
        form.Controls.Add(Stack((heading, 0), (introduction, 0), (frame, 100), (automatic, 0), (busy, 0), (bar, 0)));
        form.AcceptButton = action;
        form.CancelButton = later;
        form.ActiveControl = action;
        form.FormClosing += (_, e) =>
        {
            if (!downloading) return;
            e.Cancel = true;
            cancel.Cancel();
        };
        action.Click += async (_, _) =>
        {
            if (!offer.CanInstall)
            {
                UpdateRuntime.OpenPage(offer.Page);
                form.Close();
                return;
            }
            downloading = true;
            automatic.Visible = action.Visible = later.Visible = skip.Visible = false;
            busy.Visible = stop.Visible = true;
            form.AcceptButton = null;
            form.CancelButton = stop;
            stop.DialogResult = DialogResult.None;
            stop.Focus();
            info.Text = $"Downloading {offer.Version}...";
            var activity = new Progress<UpdateProgress>(p =>
            {
                if (!downloading) return;
                progress.Value = (int)(100 * p.Received / p.Total);
                info.Text = p.Received == p.Total ? "Verifying the download..." :
                    $"Downloading {offer.Version}: {p.Received / 1048576.0:0.#} of {p.Total / 1048576.0:0.#} MB";
            });
            staged = await Task.Run(() => service.DownloadAsync(offer, UpdateRuntime.Folder, UpdateRuntime.SelfCheck, activity, cancel.Token));
            downloading = false;
            if (cancel.IsCancellationRequested && staged != null)
            {
                ReleaseUpdates.RemoveDownload(Path.GetDirectoryName(staged)!);
                staged = null;
            }
            if (staged == null && !cancel.IsCancellationRequested) message = "Could not download or verify the update.";
            form.Close();
        };
        form.ShowDialog(owner);
        return (staged, message);
    }
}
