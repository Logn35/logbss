using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private static double Metric(CalcResult r, string id) => r.Metrics.FirstOrDefault(m => m.Id == id)?.Value ?? 0;

    private void Optimize()
    {
        CommitEdits();
        using var dialog = Dialog("Optimize", 1340, 660);
        var original = LayoutStore.Clone(doc);
        int bees = original.Slots.Take(original.SlotCount).Count(s => s.Bee != null);
        var maxNew = Numeric(0, original.SlotCount);
        maxNew.Value = bees == 0 ? original.SlotCount : Math.Min(4, original.SlotCount);
        maxNew.Width = 48;
        maxNew.AccessibleName = "Maximum new bees";
        var depth = Pick(90, "Normal", "Quick", "Thorough");
        depth.AccessibleName = "Search";
        CheckBox changeBees = Check("Bees", true), mutations = Check("Mutations"), items = Check("Beequips"), places = Check("Bee positions");
        scenarioHelp.SetToolTip(places, "Allows existing bees to swap slots.");
        var limitButton = Button("Limits...", () => { });
        var run = Button("Search", () => { });
        var may = Label("Can change");
        may.Margin = new Padding(16, 3, 3, 3);
        var settings = Flow(Label("Maximum new bees"), maxNew, Label("Search"), depth, may, changeBees, mutations, items, places, limitButton, run);

        HiveCanvas Small() => new(engine, true) { BackColor = HiveLook.Back, Levels = hive.Levels, Equipment = hive.Equipment, AccessibleName = "Hive" };
        HiveCanvas nowHive = Small(), newHive = Small();
        void Draw(HiveCanvas canvas, HiveLayout layout)
        {
            ComboMatch[] shown = showCombos.Checked ? [.. ComboFinder.Active(layout, Data)] : [];
            string[] codes = [.. shown.Select(c => c.Code)];
            canvas.Codes = () => codes;
            canvas.Highlights.Clear();
            foreach (var (group, combo) in shown.Index())
                foreach (int i in combo.SlotIndexes) canvas.Highlights[i] = group;
            canvas.Bind(layout);
        }
        Label nowTitle = Heading(""), newTitle = Heading("");
        Draw(nowHive, original);
        nowTitle.Text = "Current   " + Number(Honey(result));
        Control nowSide = Stack((nowTitle, 0), (nowHive, 100)), newSide = Stack((newTitle, 0), (newHive, 100));

        var need = Heading("");
        var list = new ReportList(("Slot", 76), ("Current", 102), ("New", 110), ("Gain", 93), ("Reason", 620)) { CheckBoxes = true, AccessibleName = "Changes" };
        scenarioHelp.SetToolTip(list, "Gain: honey this change adds on top of the other selected changes.");
        var counted = Label("");
        var table = new ReportList(("", 200), ("Current", 170), ("New", 170), ("Change", 110)) { VisibleRows = 7, AccessibleName = "Current and new" };
        var icon = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(20, 20), Margin = new Padding(4, 3, 2, 0) };
        var line = Label("");
        var plain = line.Font;
        var bold = new Font(plain, FontStyle.Bold);
        dialog.Disposed += (_, _) => bold.Dispose();
        var sure = Flow(icon, line);
        var progress = new ProgressBar { Dock = DockStyle.Top, Height = 18 };
        var searching = Label("");
        Button all = Button("Select all", () => { }), none = Button("Select none", () => { });
        var ticks = Stack((Flow(all, none), 0), (counted, 0));
        var right = Stack((need, 0), (list, 100), (ticks, 0), (table, 0), (sure, 0));
        var wait = Stack((progress, 0), (searching, 0));
        wait.Dock = DockStyle.Bottom;
        var body = new Arranged(p =>
        {
            int gap = p.Px(6), width = p.ClientSize.Width, height = p.ClientSize.Height;
            int one = Math.Min(p.Px(296), width * (width < p.Px(1000) ? 16 : 19) / 100);
            nowSide.SetBounds(0, 0, one, height);
            newSide.SetBounds(one + gap, 0, one, height);
            int x = 2 * (one + gap), bottom = wait.Visible ? wait.PreferredSize.Height : 0;
            foreach (var text in new[] { need, line, counted }) text.MaximumSize = new Size(Math.Max(60, width - x - p.Px(text == line ? 36 : 8)), 0);
            wait.SetBounds(x, height - bottom, width - x, bottom);
            right.SetBounds(x, 0, width - x, height - bottom);
        }) { Dock = DockStyle.Fill };
        foreach (var part in new Control[] { nowSide, newSide, right, wait }) part.Dock = DockStyle.None;
        body.Controls.AddRange([nowSide, newSide, right, wait]);
        var apply = Button("Apply selected changes", () => dialog.DialogResult = DialogResult.OK);
        var save = Button("Save as new hive...", () => { });
        var cancel = Button("Cancel", () => { });
        dialog.CancelButton = cancel;
        dialog.Controls.Add(Stack((settings, 0), (body, 100), (Flow(apply, save, cancel), 0)));

        using var closed = new CancellationTokenSource();
        CancellationTokenSource? search = null;
        HiveLayout? best = null;
        List<ChangeGroup> groups = [];
        List<bool> ticked = [];
        int[] changed = [];
        int version = 0, round = 0;
        bool filling = false, busy = false;
        var nowResult = result;
        string real = "";
        dialog.FormClosing += (_, _) => { closed.Cancel(); search?.Cancel(); };
        cancel.Click += (_, _) => { if (busy) search?.Cancel(); else dialog.DialogResult = DialogResult.Cancel; };

        void ShowState()
        {
            right.Visible = best != null && !busy;
            newSide.Visible = best != null && !busy;
            ticks.Visible = changed.Length > 0;
            wait.Visible = busy || searching.Text.Length > 0;
            progress.Visible = busy;
            cancel.Text = busy ? "Stop" : "Cancel";
            run.Text = best == null ? "Search" : "Search again";
            run.Enabled = !busy && (changeBees.Checked || mutations.Checked || items.Checked || places.Checked);
            maxNew.Enabled = !busy && changeBees.Checked;
            foreach (var c in new Control[] { depth, changeBees, mutations, items, places, limitButton }) c.Enabled = !busy;
            apply.Enabled = save.Enabled = !busy && best != null && ticked.Contains(true);
            int set = LimitCount(items.Checked);
            limitButton.Text = set == 0 ? "Limits..." : $"Limits ({set} set)...";
            body.PerformLayout();
        }
        foreach (var box in new[] { changeBees, mutations, items, places }) box.CheckedChanged += (_, _) => ShowState();
        limitButton.Click += (_, _) => { EditLimits(dialog); ShowState(); };

        HiveLayout Chosen() => HiveChanges.Mix(original, best!, groups.Where((_, k) => ticked[k]).SelectMany(g => g.Slots));
        void Tick(bool on)
        {
            for (int k = 0; k < ticked.Count; k++) ticked[k] = on;
            Recount();
        }
        all.Click += (_, _) => Tick(true);
        none.Click += (_, _) => Tick(false);
        list.ItemChecked += (_, e) =>
        {
            if (filling || list.Updating || !int.TryParse(e.Item.Name.Split(':')[^1], out int slot)) return;
            int k = groups.FindIndex(g => g.Slots.Contains(slot));
            if (k < 0 || ticked[k] == e.Item.Checked) return;
            ticked[k] = e.Item.Checked;
            Recount();
        };

        async void Recount()
        {
            int mine = ++version;
            var hiveNow = Chosen();
            var marks = ticked.ToArray();
            void Checks()
            {
                filling = true;
                foreach (ListViewItem item in list.Items) item.Checked = marks[groups.FindIndex(g => g.Slots.Contains(int.Parse(item.Name.Split(':')[^1])))];
                filling = false;
            }
            Checks();
            Draw(newHive, hiveNow);
            newHive.Preview(null, changed);
            counted.Text = $"{groups.Where((_, k) => marks[k]).Sum(g => g.Slots.Length)} of {changed.Length} selected. The new hive and its numbers include only the selected changes.";
            need.Text = Needs(original, hiveNow);
            apply.Enabled = save.Enabled = marks.Contains(true);
            try
            {
                var (next, parts) = await Task.Run(() => (engine.Calculate(hiveNow), HiveChanges.Parts(original, best!, groups, marks, Data, closed.Token)));
                if (mine != version || closed.IsCancellationRequested) return;
                string prefix = $"{round}:";
                double Adds(int k) => Honey(parts[k].Without) is > 0 and double old ? Honey(parts[k].With) / old - 1 : 0;
                list.Rows(groups.SelectMany((g, k) => g.Slots.Select((i, n) =>
                {
                    string oldBee = BeeText(original.Slots[i]), newBee = BeeText(best!.Slots[i]);
                    string reason = Because(parts[k].Without, parts[k].With, i, n == 0);
                    string group = g.Slots.Length > 1 ? prefix + g.Slots[0] : groups.Any(x => x.Slots.Length > 1) ? prefix + "single" : "";
                    return new ReportRow(prefix + i, [(i + 1).ToString(), oldBee, newBee,
                        g.Slots.Length > 1 ? "" : Diff(Adds(k)), reason], group, $"{oldBee} → {newBee}\r\n{reason}");
                })));
                Checks();
                foreach (ListViewGroup shown in list.Groups)
                {
                    if (shown.Name == prefix + "single") shown.Header = "Independent changes";
                    else if (shown.Name?.StartsWith(prefix) == true && groups.FindIndex(g => prefix + g.Slots[0] == shown.Name) is >= 0 and int k)
                        shown.Header = $"{(groups[k].Combos.Length > 0 ? string.Join(", ", groups[k].Combos.Select(c => Data.Combos[c].Name)) + ", " : "")}{groups[k].Slots.Length} linked slots: {Diff(Adds(k))}";
                }
                double before = Honey(nowResult), after = Honey(next);
                newTitle.Text = $"New   {Number(after)}   {(before > 0 ? Diff(after / before - 1) : "")}";
                table.Rows(Numbers(nowResult, next));
                if (changed.Length > 0) Sureness(hiveNow, next);
            }
            catch (Exception) when (closed.IsCancellationRequested) { }
            catch (Exception ex) { if (mine == version) SetLine(ex.GetBaseException().Message, true); }
        }
        void SetLine(string text, bool warn)
        {
            line.Text = text;
            line.Font = warn ? bold : plain;
            icon.Image?.Dispose();
            icon.Image = (warn ? SystemIcons.Warning : SystemIcons.Information).ToBitmap();
        }
        void Sureness(HiveLayout layout, CalcResult next)
        {
            string far = Far(layout, next);
            SetLine(far.Length > 0 ? $"Outside the measured range: {far}. Treat the new number as a rough estimate." : real, far.Length > 0);
        }

        run.Click += async (_, _) =>
        {
            using var stop = search = new CancellationTokenSource();
            var token = stop.Token;
            var input = LayoutStore.Clone(original);
            var left = LeftOut;
            input.AllowedCombos = left.Count == 0 ? null : [.. Data.Combos.Keys.Except(left)];
            var (restarts, iterations) = captureTool == "optimized" ? (2, 80) : depth.SelectedIndex switch { 1 => (3, 500), 2 => (32, 6000), _ => (12, 3000) };
            var options = new OptimizerOptions
            {
                Metric = "honeyIndex", Restarts = restarts, Iterations = iterations,
                Scenarios = limits.Honeydays ? Enum.GetValues<HoneydayBonus>() : [],
                OwnedBeequips = items.Checked && OwnedOnly ? [.. myItems.Where(i => Data.Beequips.ContainsKey(i.Item.Id))] : null,
                ChangeBees = changeBees.Checked, ChangeMutations = mutations.Checked, ReassignBeequips = items.Checked, Rearrange = places.Checked, KeepPlaces = !places.Checked && bees > 0,
                MaxNewBees = (int)maxNew.Value, Minimum = new(limits.Least), Maximum = new(limits.Most), Pinned = [.. Kept]
            };
            busy = true;
            progress.Value = 0;
            searching.Text = "Searching...";
            ShowState();
            var updates = new Progress<OptimizerProgress>(p =>
            {
                if (token.IsCancellationRequested || !busy) return;
                progress.Value = (int)(100 * Math.Clamp(p.Fraction, 0, 1));
                searching.Text = $"Searching, {progress.Value}%. Best so far {Number(p.BestScore)}.";
            });
            string problem = "";
            try
            {
                var found = await Task.Run(() =>
                {
                    var hit = HiveOptimizer.Optimize(input, Data, options, token, updates);
                    bool Allowed(HiveLayout h)
                    {
                        var counts = h.Slots.Take(h.SlotCount).Where(s => s.Bee != null).CountBy(s => s.Bee!).ToDictionary();
                        return !options.ChangeBees || options.Minimum.All(m => counts.GetValueOrDefault(m.Key) >= m.Value) && options.Maximum.All(m => counts.GetValueOrDefault(m.Key) <= m.Value);
                    }
                    var after = bees == 0 ? hit.Layout : HiveChanges.Prune(original, hit.Layout, Data, h => HiveOptimizer.Score(h, Data, options), Allowed, token);
                    return (Hive: after, Groups: HiveChanges.Groups(original, after, Data), Now: engine.Calculate(original), Real: LastHour(original));
                }, token);
                (best, groups, nowResult, real) = found;
                changed = HiveChanges.Slots(original, best);
                ticked = [.. groups.Select(_ => true)];
                round++;
                Draw(nowHive, original);
                nowHive.Preview(null, changed);
                nowTitle.Text = "Current   " + Number(Honey(nowResult));
                list.Rows([]);
                if (changed.Length == 0) SetLine("No change gives a gain large enough to be reliable.", false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { problem = (ex.GetBaseException()).Message; }
            busy = false;
            search = null;
            if (closed.IsCancellationRequested) return;
            searching.Text = problem;
            ShowState();
            if (best != null) Recount();
        };
        save.Click += (_, _) =>
        {
            using var ask = new SaveFileDialog { InitialDirectory = HivesFolder(), Filter = LayoutFilter, FileName = SafeName() + " new.hive.json", DefaultExt = "hive.json", SupportMultiDottedExtensions = true };
            if (ask.ShowDialog(dialog) != DialogResult.OK) return;
            if (InProgramExamples(ask.FileName))
            {
                MessageBox.Show(dialog, "The included examples cannot be overwritten. Choose another folder.", ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                var copy = LayoutStore.Clone(Chosen());
                copy.Name = HiveFileName(ask.FileName);
                Engine.Save(ask.FileName, copy);
                Remember(ask.FileName);
                counted.Text = $"Saved as {copy.Name}.";
            }
            catch (Exception ex) { Error("Could not save the hive.", ex); }
        };
        ShowState();
        if (ShowTool(dialog) != DialogResult.OK || best == null) return;
        var chosen = LayoutStore.Clone(Chosen());
        Change(() => (doc.Slots, doc.AllowedCombos) = (chosen.Slots, chosen.AllowedCombos), true);
        hive.SelectCells(groups.Where((_, k) => ticked[k]).SelectMany(g => g.Slots), changed[0]);
    }

    private string BeeText(HiveSlot s) => s.Bee == null ? "Empty" : engine.BeeName(s.Bee).Replace(" Bee", "") +
        (s.Mutation == null ? "" : ", " + MutationText(s.Mutation, s.MutationValue)) + (s.Beequip == null ? "" : ", " + ItemName(s.Beequip.Id));

    private static string Needs(HiveLayout before, HiveLayout after)
    {
        static Dictionary<string, int> Count(HiveLayout h) => h.Slots.Take(h.SlotCount).Where(s => s.Bee != null).CountBy(s => s.Bee!).ToDictionary();
        var (now, next) = (Count(before), Count(after));
        string Difference(int sign) => string.Join(", ", now.Keys.Union(next.Keys).Select(b => (b, n: sign * (next.GetValueOrDefault(b) - now.GetValueOrDefault(b))))
            .Where(x => x.n > 0).OrderByDescending(x => x.n).Select(x => $"{x.n} {x.b}"));
        string get = Difference(1), leave = Difference(-1);
        return get.Length + leave.Length == 0 ? "No new bees needed." :
            (get.Length > 0 ? $"Bees to add: {get}." : "") + (leave.Length > 0 ? $"   Bees to remove: {leave}." : "");
    }

    private static readonly (string Id, string Name)[] Reasons = [("bubbleRate", "bubble pollen"), ("bombRate", "bomb pollen"), ("gatherRate", "bee gather pollen"), ("honeyMultiplier", "honey at the hive"), ("capacity", "capacity")];
    /// <summary>The largest differences this change makes, and the combos it makes or breaks.</summary>
    private string Because(CalcResult without, CalcResult with, int slot, bool numbers)
    {
        IEnumerable<string> Codes(CalcResult a, CalcResult b) => a.Combos.Where(c => c.SlotIndexes.Contains(slot) && b.Combos.All(o => o.Code != c.Code)).Select(c => c.Name).Distinct();
        var words = new List<string>();
        words.AddRange(Codes(with, without).Select(n => "completes " + n));
        words.AddRange(Codes(without, with).Select(n => "breaks " + n));
        if (numbers)
            words.AddRange(Reasons.Select(r => (r.Name, By: Metric(without, r.Id) is > 0 and double old ? Metric(with, r.Id) / old - 1 : 0)).Where(r => Math.Abs(r.By) >= .01)
                .GroupBy(r => r.By > 0).SelectMany(g => g.OrderByDescending(r => Math.Abs(r.By)).Take(2)).OrderByDescending(r => r.By).Select(r => $"{r.Name} {Diff(r.By)}"));
        return string.Join(", ", words);
    }

    private static IEnumerable<ReportRow> Numbers(CalcResult now, CalcResult next)
    {
        ReportRow Row(string name, Func<CalcResult, string> show, string id = "") => new(name, [name, show(now), show(next),
            id.Length > 0 && Metric(now, id) > 0 ? Diff(Metric(next, id) / Metric(now, id) - 1) : ""]);
        static string Whole(double v) => (v * 100).ToString("0") + "%";
        yield return Row("Honey per hour", r => Number(Honey(r)), "honeyIndex");
        yield return Row("Pollen per second", r => Number(Metric(r, "grossRate")), "grossRate");
        yield return Row("Balloons per second", r => Metric(r, "balloonsPerSecond").ToString("0.000"), "balloonsPerSecond");
        yield return Row("Bag and balloon fill", r => Metric(r, "fullChance") > .5 ? $"full after {Metric(r, "fullMinutes"):0.0} min" : Whole(Math.Min(1, Metric(r, "fill"))) + " full");
        yield return Row("Conversion time (min)", r => Metric(r, "convertMinutes").ToString("0.0"));
        yield return Row("Honey while gathering", r => Whole(Metric(r, "fieldHoneyShare")));
    }

    /// <summary>Why the hours behind the calculator say little about this hive. Empty when they do.</summary>
    private static string Far(HiveLayout layout, CalcResult r)
    {
        if (Metric(r, "outsideSample") == 0) return "";
        var bees = HoneyModel.UntestedBees(layout);
        if (bees.Length > 0) return $"no recorded hours with {string.Join(", ", bees)} {(bees.Length == 1 ? "Bee" : "bees")}";
        if (Metric(r, "fullChance") > .5) return $"the bag is full after {Metric(r, "fullMinutes"):0.0} minutes";
        string caution = r.Metrics.First(m => m.Id == "outsideSample").Explanation;
        return caution.Contains("trip length") ? $"trips of {Metric(r, "tripMinutes"):0.#} minutes" : caution.Contains("instant share") ? "a different share of instant conversion" :
            caution.Contains("fill") ? $"bag and balloon {Metric(r, "fill") * 100:0}% full" : $"no recorded hours in {layout.Scenario.Field}";
    }

    /// <summary>The last hour of the player with this hive beside the calculation for that hour.</summary>
    private string LastHour(HiveLayout layout)
    {
        var last = ReportsOfThisHive().LastOrDefault(r => r.HoneyEarned > 0 && r.UseAsHour);
        return last == null ? "No recorded hours for this hive yet." :
            $"Last recorded hour for this hive: {Number(last.HoneyEarned!.Value)}. Calculator estimate: {Number(Honey(engine.Calculate(ReportComparison.Conditions(layout, last))))}.";
    }
}
