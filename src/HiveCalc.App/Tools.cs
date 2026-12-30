using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private void WhatMatters()
    {
        CommitEdits();
        using var dialog = Dialog("Removal impact", 760, 550);
        var layout = LayoutStore.Clone(doc);
        var list = new ReportList(("Removed", 330), ("Honey per hour", 125), ("Loss", 115), ("Loss %", 90));
        var note = Label("");
        static string Plain(HoneyChange r) => r.Group switch
        {
            "Remove beequip" => r.Name + " (beequip)",
            "Remove mutations" => r.Name == "All" ? "All mutations" : r.Name + " (mutations)",
            "Remove gifted" => r.Name == "All" ? "All gifted bonuses" : r.Name + " (gifted)",
            "Replace with Diamond" => r.Name + " Bee (replaced with Diamond Bee)",
            _ => r.Group + " " + r.Name
        };
        RunOnShow(dialog, note, async token =>
        {
            var rows = await Task.Run(() => HoneyAnalysis.WhatMattersMost(layout, Data, "honeyIndex", token), token);
            if (token.IsCancellationRequested) return;
            list.Rows(rows.Select((r, i) => new ReportRow(i.ToString(), [Plain(r), Number(r.After), Delta(r.Delta, "number"), Delta(r.Fraction, "%")])));
            note.Text = rows.Count == 0 ? "This hive has nothing to remove." : $"Current: {Number(rows[0].Before)} honey per hour. Each row is a separate change.";
        });
        dialog.Controls.Add(Stack((note, 0), (list.WholeRows(), 100), (Flow(Button("Close", dialog.Close)), 0)));
        ShowTool(dialog);
    }

    private void About()
    {
        using var dialog = Dialog($"About {ProgramNames.DisplayName}", 460, 340);
        string day(string date) => DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.ToString("d MMMM yyyy") : date;
        var name = Label($"{ProgramNames.DisplayName} {Program.Version}{(Version.TryParse(Program.Version, out var version) && version.Major == 0 ? " (beta)" : "")}");
        name.Font = new Font(Font, FontStyle.Bold);
        var suite = new LinkLabel { Text = $"Part of {ProgramNames.Suite}, tools for Bee Swarm Simulator.", AutoSize = true };
        suite.Links.Add("Part of ".Length, ProgramNames.Suite.Length);
        suite.LinkClicked += (_, _) => UpdateRuntime.OpenPage(UpdateRuntime.Service.RepositoryPage);
        var text = Label($"For the Bee Swarm Simulator version of {day(Data.GameDate)}\r\nGame data last changed {day(Data.DataVersion)}\r\n\r\nHoney numbers: {char.ToLowerInvariant(Tuning.Default[0]) + Tuning.Default[1..]}\r\n\r\n" +
            "Made by players and not affiliated with the makers of the game. The game and its pictures belong to their owner.");
        text.MaximumSize = new Size(dialog.Px(425), 0);
        text.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        var close = Button("Close", dialog.Close);
        dialog.AcceptButton = dialog.CancelButton = close;
        void Outside(string target) { try { OpenOutside(target); } catch (Exception ex) { Error("Could not open the folder.", ex); } }
        dialog.Controls.Add(Stack((name, 0), (suite, 0), (text, 100), (Flow(Button("My hives folder", () => Outside(HivesFolder())), Button("Settings folder", () =>
        {
            try { Directory.CreateDirectory(Program.Files.Settings); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Outside(Program.Files.Settings);
        }), close), 0)));
        ShowTool(dialog);
    }

    private void Compare()
    {
        string? path = capture ? Examples[^1].Path : ChooseLayout();
        if (path == null) return;
        try
        {
            var other = Engine.Load(path);
            var before = engine.Calculate(other);
            var after = engine.Calculate(doc);
            using var dialog = Dialog("Compare hives");
            var list = new ReportList(("Result or stat", 265), ("Other hive", 140), ("This hive", 140), ("Change", 130));
            var changedOnly = Check("Differences only", true);
            void Populate()
            {
                var main = new[] { "honeyIndex", "capacity", "fill", "convertMinutes", "bestGatherMinutes" }
                    .Select(id => (a:before.Metrics.FirstOrDefault(m=>m.Id==id),b:after.Metrics.FirstOrDefault(m=>m.Id==id)))
                    .Where(p=>p.a!=null && p.b!=null).Select(p=>new ReportRow(p.a!.Id, [PlainName(p.a), Value(p.a.Value,p.a.Format),
                        Value(p.b!.Value,p.b.Format),Delta(p.b.Value-p.a.Value,p.a.Format)]));
                list.Rows(main.Concat(LayoutComparer.Compare(before, after).Where(s => !changedOnly.Checked || s.Delta != 0)
                    .Select(s =>
                    {
                        var format = (after.Stats.GetValueOrDefault(s.Stat) ?? before.Stats[s.Stat]).Format;
                        return new ReportRow(s.Stat, [s.Stat, Value(s.Before, format), Value(s.After, format), Delta(s.Delta, format)],
                            Tip: $"{s.Stat}   {Value(s.Before, format, true)} → {Value(s.After, format, true)}");
                    })), ordered:true);
            }
            changedOnly.CheckedChanged += (_, _) => Populate();
            Populate();
            var use = Button("Compare in main window", () =>
            {
                otherHive = before;
                otherName = other.Name;
                Sync(()=>compareWith.SelectedIndex = 3);
                RefreshHeadline();
                RefreshResults();
                dialog.Close();
            });
            dialog.Controls.Add(Stack((Label($"Other hive: {other.Name}\r\nThis hive: {doc.Name}"), 0),
                (list.WholeRows(), 100), (Flow(changedOnly, use, Button("Close", dialog.Close)), 0)));
            ShowTool(dialog);
        }
        catch (Exception ex) { Error("Could not compare the hives.", ex); }
    }

    private void Analyse(bool swap)
    {
        int slot = hive.CursorIndex;
        var layout = LayoutStore.Clone(doc);
        using var dialog = Dialog(swap ? $"Swap analysis for slot {slot + 1}" : "Stat sensitivity", 880);
        var metric = Combo();
        metric.Options(result.Metrics.Where(m => m.Id != "honeyPerHour").Select(m => new Option(m.Id, m.Name)), "honeyIndex", null);
        var list = new ReportList((swap ? "Bee" : "Source or stat", 250), ("Action", 130), ("Honey/hour change", 150),
            ("Metric change", 142), ("New value", 140));
        var note = Label("");
        var all = Check("Include unused buffs");
        all.Visible = !swap;
        var run = Button("Calculate", () => { });
        var head = Table([0, 100, 0], [0]);
        head.Controls.Add(Label("Metric"), 0, 0);
        head.Controls.Add(metric, 1, 0);
        head.Controls.Add(run, 2, 0);
        dialog.Controls.Add(Stack((head, 0), (list.WholeRows(), 100), (Flow(all, note, Button("Close", dialog.Close)), 0)));
        using var cancellation = new CancellationTokenSource();
        async void Calculate(object? sender, EventArgs args)
        {
            string id = metric.Id();
            var token = cancellation.Token;
            bool unused = all.Checked;
            string format = result.Metrics.FirstOrDefault(m => m.Id == id)?.Format ?? "number";
            try
            {
                run.Enabled = metric.Enabled = all.Enabled = false;
                note.Text = "Calculating...";
                var rows = await Task.Run(() => swap ? SwapAnalysis.Analyze(layout, Data, slot, id, token) :
                    Sensitivity.Analyze(layout, Data, id, token, unused), token);
                if (token.IsCancellationRequested) return;
                list.Rows(rows.OrderByDescending(r => r.MetricDelta).Select((r, i) => new ReportRow(i.ToString(),
                    [r.Name, r.Change, Delta(r.HoneyDelta, "number"), Delta(r.MetricDelta, format), Value(r.MetricValue, format)])));
                note.Text = $"{rows.Count} changes tested";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!dialog.IsDisposed) note.Text = ex.Message; }
            finally { if (!dialog.IsDisposed) run.Enabled = metric.Enabled = all.Enabled = true; }
        }
        run.Click += Calculate;
        dialog.Shown += Calculate;
        dialog.FormClosing += (_, _) => cancellation.Cancel();
        ShowTool(dialog);
    }

    private void HelpText()
    {
        using var dialog = Dialog("How numbers are calculated");
        var box = Details();
        try
        {
            box.Text =
                "Most stats use (base + flat) × (1 + percent bonus) × multipliers.\r\n" +
                "Click a result to see where it comes from. \"Details...\" shows the calculation.\r\n" +
                "A bee can be part of only one active combo. Each combo counts once.\r\n" +
                "Honey per hour is an estimate for comparing hives. Actual honey may differ.\r\n\r\n" +
                "Basis of the estimate\r\n" + Tuning.Basis(doc.Scenario) +
                (Tuning.Checked(doc, Data) || doc.Scenario.OwnAdjustment == null && doc.Scenario.ActiveAdjustment().Field != null ? "" : " " + Tuning.NotChecked) +
                " Differences between two hives are more reliable than the number itself. Hourly reports calibrate one field at a time.\r\n\r\n" +
                string.Join("\r\n\r\n", engine.Calculate(doc).Metrics.Where(m => m.Id != "honeyPerHour")
                    .OrderByDescending(m => m.Group == "Macro cycle").Select(m => $"{PlainName(m)}\r\n{ComboNames(m.Explanation)}"));
            box.SelectionStart = 0;
            var close = Button("Close", dialog.Close);
            dialog.CancelButton = close;
            dialog.Controls.Add(Stack((box, 100), (Flow(close), 0)));
            dialog.ActiveControl = close;
            ShowTool(dialog);
        }
        catch (Exception ex) { Error("Could not open the help text.", ex); }
    }
}
