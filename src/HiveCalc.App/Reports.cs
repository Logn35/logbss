using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private List<HourlyReport> reports = [];
    private bool reportsChanged, reportsUnreadable;

    private void LoadReports(string? layoutPath)
    {
        (reports, reportsChanged, reportsUnreadable) = ([], false, false);
        if (layoutPath is null or "-") return;
        try { reports = ReportStore.LoadBeside(layoutPath); }
        catch (Exception ex)
        {
            // Keep the file as it is instead of overwriting it later.
            reportsUnreadable = true;
            status.Text = $"Could not read the hourly reports. {ex.Message}";
        }
    }

    /// <summary>Writes the reports beside a layout that has a file.</summary>
    private void SaveReports(string? layoutPath, bool newPath = false)
    {
        if (layoutPath == null || reportsUnreadable || !(newPath ? reports.Count > 0 : reportsChanged)) return;
        ReportStore.SaveBeside(layoutPath, reports);
        reportsChanged = false;
    }

    private static string Corrections(Scenario s) =>
        (s.OwnAdjustment is { Hours: not 0 } ? $"{s.Field}. " : "") +
        $"{Tuning.Basis(s)} Token pickup ×{s.PickupCorrection:0.###}, pollen ×{s.PollenCorrection:0.###}, conversion ×{s.ConversionEfficiency:0.###}";

    private bool Corrected => doc.Scenario.OwnAdjustment != null;

    private void Correct(LayoutCorrections? corrections = null)
    {
        Change(() =>
        {
            if (corrections == null) doc.Scenario.UndoAdjustment();
            else corrections.Apply(doc.Scenario);
        });
        Sync(RefreshOther);
    }

    // Number() keeps three digits only. A typed 258.4B must stay readable as such. Q means Qd.
    private static string Exact(double value)
    {
        int unit = 0;
        while (value >= 1e6 && unit < 1 || unit is > 0 and < 5 && value >= 1000) { value /= 1000; unit++; }
        return value.ToString("0.####") + (unit == 0 ? "" : "KMBTQ"[unit - 1]);
    }

    private static bool SameFile(string? a, string? b) => a != null && b != null &&
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Typed reports of this hive and stored pictures of hours in which it was in use, or of which nobody said the hive.</summary>
    private List<HourlyReport> ReportsOfThisHive()
    {
        var pictures = Library.Reports.Where(r => r.Layout == null || SameFile(Program.Files.Resolve(r.Layout), file)).ToList();
        var ids = pictures.Select(r => r.Id).ToHashSet();
        return [.. reports.Where(r => !ids.Contains(r.Id)).Concat(pictures).OrderBy(r => r.Start ?? DateTime.MaxValue)];
    }

    /// <summary>Asks from when on the open hive is the one in the game.</summary>
    private bool UseThisHive(Form owner)
    {
        // The choice is stored by path, so the hive needs a file.
        if (file == null && !Save(true)) return false;
        using var dialog = Dialog("Set as current hive", 380, 170);
        var since = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "d MMM yyyy   HH:mm", AccessibleName = "Since",
            Value = DateTime.Now, Width = dialog.Px(170), Anchor = AnchorStyles.Left };
        var words = Label($"Reports from this time on are assigned to {doc.Name}.");
        words.MaximumSize = new Size(dialog.Px(345), 0);
        var ok = Button("OK", () => { });
        ok.DialogResult = DialogResult.OK;
        var cancel = Button("Cancel", () => { });
        cancel.DialogResult = DialogResult.Cancel;
        (dialog.AcceptButton, dialog.CancelButton) = (ok, cancel);
        dialog.Controls.Add(Stack((words, 0), (Fields(("&Since", since)), 100), (Flow(ok, cancel), 0)));
        if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
        return MarkMine(Minute(since.Value));
    }

    private void CompareReport()
    {
        CommitEdits();
        using var dialog = Dialog("Hourly reports", 1060, 660);
        var list = new CheckedListBox { Dock = DockStyle.Fill, IntegralHeight = false, CheckOnClick = false, HorizontalScrollbar = true, AccessibleName = "Reports" };
        var grid = Grid("From the report", "+Value");
        grid.Columns[0].FillWeight = 120;
        grid.Columns[1].FillWeight = 116;
        var results = new ReportList(("Measure", 158), ("Calculator", 96), ("Report", 72), ("Spread", 75), ("Error", 72), ("Conclusive", 107));
        var tunings = new ReportList(("Hour", 100), ("Honey error", 85), ("Stack error", 85));
        var which = Combo();
        which.Items.AddRange(["Selected hours in one field", "Highlighted hour only"]);
        which.SelectedIndex = 0;
        var corrections = Label("");
        var note = Label("");
        var summaryNote = Label("");
        summaryNote.Name = "reportSummary";
        var inUse = Label("");
        var show = new TabControl { Dock = DockStyle.Fill };
        // A message that has to survive the next comparison.
        string tell = "";
        bool filling = false;
        int round = 0;
        List<HourlyReport> shown = [];
        HashSet<HourlyReport> off = [];
        using var cancellation = new CancellationTokenSource();
        // Its text colour goes with it, so it can be read in high contrast too.
        var attention = SystemInformation.HighContrast ? SystemColors.Info : Color.FromArgb(255, 239, 190);
        var attentionText = SystemInformation.HighContrast ? SystemColors.InfoText : Color.Black;

        HourlyReport? Selected() => list.SelectedIndex >= 0 ? shown[list.SelectedIndex] : null;
        List<HourlyReport> Used() => which.SelectedIndex == 1 ? (Selected() is { UseAsHour: true } one ? [one] : []) :
            [.. list.CheckedIndices.Cast<int>().Select(i => shown[i]).Where(r => r.UseAsHour)];
        string Unsaved() => reportsUnreadable ? "Could not read the manually entered reports for this hive. New ones will not be saved." :
            file == null && reports.Count > 0 ? "Save the hive to keep its manually entered reports." : "";
        string Title(HourlyReport r) => HourName(r) + (r.IsPartSession ? "  partial session" : "") + (r.HiveChanged == true ? "  hive changed" : "") +
            (r.Unread?.Count > 0 ? $"  {r.Unread.Count} unread" : "") + (r.Layout == null && r.HiveChanged != true && Library.Has(r) && Library.Hives.Count > 0 ? "  no hive assigned" : "");

        var paste = Button("Paste picture", () => { });
        var open = Button("Open picture...", () => { });
        var connect = Button("Discord...", () => { });
        var check = Button("Check now", () => { });
        var import = Button("Import...", () => { });
        var picture = Button("Show picture", () => { });
        var reportField = Button("Field...", () => { });
        var fieldName = Label("");
        var adjust = Button("Calibrate from reports", () => { });
        var reset = Button("Reset calibration", () => { });
        var use = Button("Set as current hive...", () => { });
        var undoUse = Button("Undo", () => { });

        int hourRow = grid.Rows.Add(ReportPicture.StartField, "");
        foreach (var group in ReportField.All.GroupBy(f => f.Group))
        {
            int header = grid.Rows.Add(group.Key, "");
            grid.Rows[header].ReadOnly = true;
            grid.Rows[header].DefaultCellStyle.BackColor = SystemColors.Control;
            grid.Rows[header].DefaultCellStyle.ForeColor = SystemColors.ControlText;
            foreach (var field in group)
            {
                // Keep the original key for saved unread and doubtful values.
                bool minutes = field.Name == "Time gathering (%)";
                grid.Rows[grid.Rows.Add(minutes ? "Minutes gathering" : field.Name, "")].Tag =
                    minutes ? field with { Scale = 60, Max = 60 } : field;
            }
        }

        void Buttons()
        {
            corrections.Text = Corrections(doc.Scenario);
            reset.Enabled = Corrected;
            check.Visible = DiscordReady;
            check.Enabled = !checkingInbox;
            picture.Enabled = Selected() is { } r && Library.PictureOf(r) != null;
            reportField.Enabled = Selected() != null;
            fieldName.Text = Selected() is { } hour ? hour.Field ?? "Field not set" : "";
            undoUse.Visible = Library.Hives.Count > 0;
            int others = Library.Reports.Count - Library.Reports.Count(shown.Contains);
            inUse.Text = (Library.Hives.Count == 0 ? "Set your hive so that reports are assigned to the right one." :
                $"In use since {Library.Hives[^1].From:d MMM HH:mm}: {Library.Hives[^1].Name}.") + (others > 0 ? $" {others} report{(others == 1 ? "" : "s")} for other hives not shown." : "");
        }
        async void Compare()
        {
            Buttons();
            var used = Used().Select(Clone).ToList();
            adjust.Enabled = used.Count > 0;
            var named = used.Where(r => !string.IsNullOrWhiteSpace(r.Field)).ToList();
            int mine = ++round;
            var layout = LayoutStore.Clone(doc);
            List<ReportSummaryRow> rows = [];
            List<(HourlyReport Report, TuningError Own)> fits = [];
            if (named.Count > 0)
                try
                {
                    (rows, fits) = await Task.Run(() => (ReportComparison.Summary(layout, Data, named), named.Select(r => (r,
                        ReportComparison.Error(layout, Data, r))).ToList()), cancellation.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { if (mine == round) note.Text = ex.Message; return; }
            if (mine != round || dialog.IsDisposed) return;
            bool mixed = named.Count > 1 && named.Any(r => !ReportComparison.IsInField(r, named[0].Field!.Trim()));
            var graphs = named.Where(r => !mixed || ReportComparison.IsInField(r, layout.Scenario.Field))
                .Select(r => r.DigitisedFromGraph).ToList();
            var bags = graphs.Where(g => g.LostShare.HasValue).ToList();
            int lost = bags.Sum(g => g.BagsLost!.Value);
            double? other = graphs.Average(g => g.OtherMinutesInHour);
            summaryNote.Text = (mixed ? $"{layout.Scenario.Field} only. " : "") +
                (lost > 0 ? $"{lost} of {lost + bags.Sum(g => g.BagsHome!.Value)} bags lost. " : "") +
                (other >= 10 ? $"{other:0.#} other min/h. " : "") + "\"Not yet\" means there are too few hours.";
            results.Rows(rows.Select(r => new ReportRow(r.Id, [r.Name, Value(r.Predicted, r.Format), Value(r.Measured, r.Format),
                r.Spread is double s ? "±" + Value(s, r.Format) : "", double.IsNaN(r.Ratio) ? "" : (r.Ratio - 1).ToString("+0%;-0%;0%"), r.Certain ? "Yes" : r.Predicted == r.Measured ? "" : "Not yet"],
                Tip: $"{r.Name}, {r.Hours} hour{(r.Hours == 1 ? "" : "s")}\r\nCalculator {Value(r.Predicted, r.Format, true)}\r\nReport {Value(r.Measured, r.Format, true)}" +
                    (r.Certain ? "" : "\r\nThe difference is within the normal variation between hours. Too few hours to be conclusive."), Inactive: !r.Certain)), ordered: true);
            tunings.Rows(fits.Select(f => new ReportRow(f.Report.Id, [HourName(f.Report), Off(f.Own.Honey), Around(f.Own.Stacks)],
                Tip: "Honey per working minute when known, otherwise per hour. Stacks: typical error of the token rates.")), ordered: true);
            var unread = Selected()?.Unread?.Count ?? 0;
            note.Text = tell.Length > 0 ? tell : shown.Count == 0 ? "Paste (Ctrl+V) or drop a Revolution Macro hourly report picture here. For other macros, click New and enter the values." :
                Selected()?.IsPartSession == true ? "Partial session. Only complete hours are used for comparison and calibration." :
                Selected()?.HiveChanged == true ? "The hive changed during this hour, so the hour is not compared." :
                used.Any(r => string.IsNullOrWhiteSpace(r.Field)) ? "Set the field of each hour before calibrating." :
                unread > 0 ? "Yellow values could not be read. Check the picture and enter them." :
                Selected()?.Doubtful?.Count > 0 ? "Yellow values do not match the rest of the picture. Point to one to see why." : Unsaved();
            tell = "";
        }
        static string Off(double? log) => log is double v ? (Math.Exp(v) - 1).ToString("+0%;-0%;0%") : "";
        static string Around(double? log) => log is double v ? "±" + (Math.Exp(v) - 1).ToString("0%") : "";
        void Fill()
        {
            filling = true;
            var report = Selected();
            grid.Enabled = report != null;
            foreach (DataGridViewRow row in grid.Rows)
            {
                string name = row.Index == hourRow ? ReportPicture.StartField : (row.Tag as ReportField)?.Name ?? "";
                if (name.Length == 0) continue;
                var cell = row.Cells[1];
                cell.Value = report == null ? "" : row.Index == hourRow ? report.Start?.ToString("d MMM yyyy HH:mm") ?? "" :
                    ((ReportField)row.Tag!).Get(report) is double v ? Exact(v * ((ReportField)row.Tag).Scale) : "";
                bool unread = report?.Unread?.Contains(name) == true;
                string? doubt = report?.Doubtful?.GetValueOrDefault(name);
                cell.Style.BackColor = unread || doubt != null ? attention : Color.Empty;
                cell.Style.ForeColor = unread || doubt != null ? attentionText : Color.Empty;
                cell.ToolTipText = unread ? "Could not be read from the picture." : doubt ?? "";
            }
            filling = false;
        }
        void Refill(HourlyReport? select = null)
        {
            select ??= Selected();
            int index = list.SelectedIndex;
            for (int i = 0; i < list.Items.Count; i++)
                if (list.GetItemChecked(i)) off.Remove(shown[i]); else if (shown[i].UseAsHour) off.Add(shown[i]);
            filling = true;
            shown = ReportsOfThisHive();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in shown) list.Items.Add(Title(r), r.UseAsHour && !off.Contains(r));
            list.EndUpdate();
            list.SelectedIndex = select != null && shown.IndexOf(select) is >= 0 and int at ? at : Math.Min(Math.Max(0, index), shown.Count - 1);
            filling = false;
            Fill();
            Compare();
        }
        void Keep(HourlyReport report)
        {
            if (!Library.Has(report)) { reportsChanged = true; return; }
            try { Library.Save(report); }
            catch (Exception ex) { Error("Could not save the report.", ex); }
        }
        bool AskField(HourlyReport report)
        {
            using var ask = Dialog("Report field", 390, 140);
            var names = Combo(true);
            names.Items.AddRange(field.Items.Cast<string>().ToArray());
            names.Text = report.Field ?? "";
            var ok = Button("OK", () =>
            {
                if (string.IsNullOrWhiteSpace(names.Text)) { names.Focus(); return; }
                ask.DialogResult = DialogResult.OK;
            });
            var cancel = Button("Cancel", () => { });
            cancel.DialogResult = DialogResult.Cancel;
            (ask.AcceptButton, ask.CancelButton) = (ok, cancel);
            ask.Controls.Add(Stack((Label($"Which field did you gather in for {HourName(report)}?"), 0),
                (Fields(("&Field", names)), 100), (Flow(ok, cancel), 0)));
            if (ask.ShowDialog(dialog) != DialogResult.OK) return false;
            report.Field = names.Text.Trim();
            Keep(report);
            return true;
        }
        void Add(IEnumerable<HourlyReport> added)
        {
            var news = added.ToList();
            reports.AddRange(news);
            reportsChanged = true;
            Refill(news.LastOrDefault());
        }
        bool reading = false;
        async void Take(Func<List<(string Name, byte[] Bytes)>> source, string nothing)
        {
            if (reading) return;
            reading = true;
            string message = nothing;
            HourlyReport? last = null;
            try
            {
                List<string> said = [];
                foreach (var (name, bytes) in source())
                {
                    note.Text = "Reading the picture...";
                    var found = await Task.Run(() => ReportPicture.Read(Decode(bytes)));
                    if (dialog.IsDisposed) return;
                    if (found.Page != ReportPage.Hour)
                    {
                        said.Add(name + (found.Page == ReportPage.Other ? " is a different report page. Only the page with honey and stacks can be used." : " is not a complete Revolution Macro hourly report. Pictures from other macros cannot be read. Click New and enter the values."));
                        continue;
                    }
                    var (result, report) = Library.Add(found, bytes, "picture");
                    last = report;
                    said.Add(HourName(report) + (result == ReportAdded.New ? " added." : result == ReportAdded.Completed ? " completed." : " is already in the list."));
                    if (!ReportsOfThisHive().Contains(report)) said.Add($"It is assigned to {report.Hive}.");
                }
                if (said.Count > 0) message = string.Join(" ", said.TakeLast(3)) is var text ? char.ToUpper(text[0]) + text[1..] : "";
            }
            catch (Exception ex) { message = "Could not read the picture. " + ex.Message; }
            finally { reading = false; }
            if (dialog.IsDisposed) return;
            if (last != null) Refill(last);
            if (grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Cells[1].Style.BackColor == attention) is { } first)
                grid.FirstDisplayedScrollingRowIndex = Math.Max(0, first.Index - 3);
            bool attentionNeeded = last?.Unread?.Count > 0;
            note.Text = attentionNeeded ? message + " Enter the yellow values." : message;
            tell = note.Text;
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            if (filling) return;
            grid.EndEdit();
            Fill();
            Compare();
        };
        // The check state changes after this event.
        list.ItemCheck += (_, e) =>
        {
            if (filling) return;
            if (!shown[e.Index].UseAsHour) e.NewValue = CheckState.Unchecked;
            dialog.BeginInvoke(Compare);
        };
        which.SelectedIndexChanged += (_, _) => Compare();
        grid.CellValueChanged += (_, e) =>
        {
            if (filling || e.RowIndex < 0 || e.ColumnIndex != 1 || Selected() is not { } report) return;
            string text = grid[1, e.RowIndex].Value?.ToString()?.Trim() ?? "";
            if (e.RowIndex == hourRow)
            {
                if (DateTime.TryParse(text, out var time))
                {
                    time = new(time.Year, time.Month, time.Day, time.Hour, 0, 0);
                    if (!Library.Has(report)) { (report.Start, report.Id) = (time, ReportStore.IdOf(time)); reportsChanged = true; }
                    else if (!Library.SetStart(report, time)) { MessageBox.Show(dialog, "There is already a report for that hour.", dialog.Text); }
                }
                // Rebuilding the list from inside the grid's own event is not allowed.
                dialog.BeginInvoke(() => Refill(report));
                return;
            }
            if (grid.Rows[e.RowIndex].Tag is not ReportField field) return;
            bool valid = Parse(text, out double value) && value >= 0 && value <= field.Max &&
                (!field.Name.StartsWith("Bags ") || value == Math.Truncate(value));
            if (text.Length == 0 || valid)
            {
                field.Set(report, text.Length == 0 ? null : value / field.Scale);
                bool marked = report.Unread?.Remove(field.Name) == true | report.Doubtful?.Remove(field.Name) == true;
                Keep(report);
                if (marked || field.Name == "Session hours")
                {
                    grid[1, e.RowIndex].Style.BackColor = grid[1, e.RowIndex].Style.ForeColor = Color.Empty;
                    grid[1, e.RowIndex].ToolTipText = "";
                    filling = true;
                    list.Items[list.SelectedIndex] = Title(report);
                    if (field.Name == "Session hours") list.SetItemChecked(list.SelectedIndex, report.UseAsHour && !off.Contains(report));
                    filling = false;
                }
                Compare();
            }
            filling = true;
            grid[1, e.RowIndex].Value = field.Get(report) is double v ? Exact(v * field.Scale) : "";
            filling = false;
            if (text.Length > 0 && !valid)
                note.Text = field.Name.StartsWith("Bags ") ? "Enter a whole number of bags from 0 to 3600." :
                    $"{grid[0, e.RowIndex].Value}: enter a number from 0" + (field.Max < 1e6 ? $" to {field.Max:0.##}." : ". You can use K, M, B, T and Q.");
        };

        void Paste() => Take(() => PicturesIn(Clipboard.GetDataObject()), "The clipboard does not contain a picture.");
        paste.Click += (_, _) => Paste();
        dialog.KeyPreview = true;
        dialog.KeyDown += (_, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.V) || grid.IsCurrentCellInEditMode && Clipboard.ContainsText()) return;
            e.SuppressKeyPress = true;
            Paste();
        };
        dialog.AllowDrop = true;
        dialog.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true || e.Data?.GetDataPresent(DataFormats.Bitmap) == true ? DragDropEffects.Copy : DragDropEffects.None;
        dialog.DragDrop += (_, e) => Take(() => PicturesIn(e.Data), "Only PNG and JPEG pictures can be read.");
        open.Click += (_, _) =>
        {
            using var choose = new OpenFileDialog { Filter = "Report pictures (*.png;*.jpg)|*.png;*.jpg;*.jpeg", Multiselect = true };
            if (choose.ShowDialog(dialog) == DialogResult.OK) Take(() => [.. choose.FileNames.Select(f => (Path.GetFileName(f), ReadPicture(f)))], "");
        };
        picture.Click += (_, _) => { if (Selected() is { } r && Library.PictureOf(r) is string path) OpenOutside(path); };
        reportField.Click += (_, _) => { if (Selected() is { } r && AskField(r)) Compare(); };
        connect.Click += (_, _) => { SetUpDiscord(dialog); Buttons(); if (checkingInbox) note.Text = "Contacting Discord..."; };
        check.Click += (_, _) => { CheckInbox(byUser: true); Buttons(); note.Text = "Contacting Discord..."; };
        void Arrived(string message)
        {
            if (!grid.IsCurrentCellInEditMode) Refill();
            else Buttons();
            if (message.Length > 0) note.Text = tell = message;
        }
        use.Click += (_, _) => { if (UseThisHive(dialog)) Refill(); };
        undoUse.Click += (_, _) => { Library.UndoUse(); RefreshMine(); Refill(); };
        import.Click += (_, _) =>
        {
            using var choose = new OpenFileDialog { Filter = "Hourly reports (*.json)|*.json", Multiselect = true };
            if (choose.ShowDialog(dialog) != DialogResult.OK) return;
            try { Add(choose.FileNames.SelectMany(ReportStore.Read).ToList()); }
            catch (Exception ex) { Error("Could not import the report.", ex); }
        };
        var add = Button("New", () => { Add([new() { Id = $"Report {reports.Count + 1}" }]); grid.Focus(); });
        var delete = Button("Delete", () =>
        {
            if (Selected() is not { } report) return;
            grid.CancelEdit();
            if (Library.Has(report))
            {
                if (MessageBox.Show(dialog, $"Delete the report for {HourName(report)} and its picture?", dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                try { Library.Delete(report); }
                catch (Exception ex) { Error("Could not delete the report.", ex); }
            }
            else
            {
                reports.Remove(report);
                reportsChanged = true;
            }
            Refill();
        });
        adjust.Click += async (_, _) =>
        {
            grid.EndEdit();
            var layout = LayoutStore.Clone(doc);
            var selected = Used();
            foreach (var report in selected.Where(r => string.IsNullOrWhiteSpace(r.Field)))
                if (!AskField(report)) { Compare(); return; }
            string current = layout.Scenario.Field;
            var used = selected.Where(r => ReportComparison.IsInField(r, current)).Select(Clone).ToList();
            if (used.Count == 0)
            {
                tell = $"No selected hours are in {current}.";
                Compare();
                return;
            }
            if (used.Count != selected.Count && MessageBox.Show(dialog, $"Some selected hours are in other fields. Use only {current}?",
                dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { Compare(); return; }
            var token = cancellation.Token;
            Control[] inputs = [list, grid, which, paste, open, connect, check, add, import, delete, adjust, reset, use, undoUse, reportField];
            foreach (var c in inputs) c.Enabled = false;
            note.Text = "Calculating...";
            string message = "";
            try
            {
                var fit = await Task.Run(() => ReportComparison.Fit(layout, Data, used, token), token);
                if (token.IsCancellationRequested) return;
                static double? Round(double? v) => v is double x ? Math.Max(0.001, Math.Round(x, 3)) : null;
                fit = fit with { Pickup = Round(fit.Pickup), Pollen = Round(fit.Pollen), Conversion = Round(fit.Conversion) };
                Correct(fit);
                string[] missing = [.. fit.Pickup == null ? ["token pickup (needs stacks)"] : Array.Empty<string>(),
                    .. fit.Pollen == null ? ["pollen (needs honey earned)"] : Array.Empty<string>(),
                    .. fit.Conversion == null ? ["conversion (needs honey while converting, minutes converting and a session of 2.5 hours)"] : Array.Empty<string>()];
                message = fit.Hours == 0 ? "These hours have no values to calibrate from." :
                    missing.Length == 0 ? "" : "Could not calibrate " + string.Join(", ", missing) + ".";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { message = ex.Message; }
            foreach (var c in inputs) c.Enabled = true;
            Fill();
            tell = message;
            Compare();
        };
        reset.Click += (_, _) => { Correct(); Compare(); };

        var left = Stack((Label("Select hours to compare"), 0), (list, 100), (Flow(add, import, delete, picture), 0));
        show.Tab("Calculator and reports", Stack((which, 0), (results.WholeRows(), 100), (summaryNote, 0)));
        show.Tab("Errors by hour", tunings.WholeRows());
        var body = Table([19, 30, 51], [100]);
        body.Controls.Add(left, 0, 0);
        body.Controls.Add(Stack((Flow(reportField, fieldName), 0), (grid, 100)), 1, 0);
        body.Controls.Add(show, 2, 0);
        dialog.Controls.Add(Stack((Flow(paste, open, connect, check), 0), (body, 100), (Flow(use, undoUse, inUse), 0), (corrections, 0), (note, 0),
            (Flow(adjust, reset, Button("Close", dialog.Close)), 0)));
        inUse.Margin = new Padding(3, 8, 3, 0);
        dialog.FormClosing += (_, _) => { grid.EndEdit(); cancellation.Cancel(); };
        InboxChecked += Arrived;
        try
        {
            Refill();
            if (Library.Unreadable.Count > 0) note.Text = tell = "Could not read in the reports folder: " + string.Join(", ", Library.Unreadable.Take(3)) + ".";
            ShowTool(dialog);
        }
        finally { InboxChecked -= Arrived; }
        if (capture) return;
        try { SaveReports(file); }
        catch (Exception ex) { Error("Could not save the reports.", ex); }
    }
}
