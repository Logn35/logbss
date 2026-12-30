using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>The guided start. What the player leaves open stays listed under the honey line until it is filled in.</summary>
internal sealed partial class MainWindow
{
    private static readonly (string Key, string Name)[] SetupNames = [("slots", "hive slots"), ("levels", "bee levels"), ("beequipSlots", "beequip slots"),
        ("field", "field"), ("minutes", "minutes per trip"), ("blessing", "blessing"), ("gear", "gear")];
    private static IEnumerable<string> SetupKeys => SetupNames.Select(n => n.Key);
    private static readonly string[][] SetupSteps = [["slots", "levels", "beequipSlots"], ["field", "minutes", "blessing"], ["gear"]];
    /// <summary>The hive comes from the guided start, so its first save makes it "my hive".</summary>
    private bool mineOnceSaved;

    private static string NamesOf(IEnumerable<string> open) => string.Join(", ", SetupNames.Where(n => open.Contains(n.Key)).Select(n => n.Name));

    private void ShowUnfilled()
    {
        unfilled.Text = doc.Unfilled is { Count: > 0 } open && !startShown ? "Still to fill in: " + (open.Count < 3 ? NamesOf(open) : $"{NamesOf([SetupKeys.First(open.Contains)])} and {open.Count - 1} more") : "";
        unfilled.ToolTipText = unfilled.Text.Length > 0 ? NamesOf(doc.Unfilled!) : "";
        unfilled.Visible = unfilled.Text.Length > 0;
    }

    /// <summary>A setting that changed is filled in, wherever that happened.</summary>
    private void NoteFilled()
    {
        if (doc.Unfilled is not { } open || current.Length == 0) return;
        var old = JsonSerializer.Deserialize<HiveLayout>(current)!;
        static BuffChoice Blessing(HiveLayout h) => h.Buffs.GetValueOrDefault("balloon_blessing") ?? new() { On = false, Amount = 0 };
        if (old.SlotCount != doc.SlotCount) open.Remove("slots");
        if (old.Slots.Zip(doc.Slots).Any(p => p.First.Bee != null && p.First.Bee == p.Second.Bee && p.First.Level != p.Second.Level)) open.Remove("levels");
        if (old.BeequipLimit != doc.BeequipLimit) open.Remove("beequipSlots");
        if (old.Scenario.Field != doc.Scenario.Field) open.Remove("field");
        if (old.Scenario.GatherMinutes != doc.Scenario.GatherMinutes) open.Remove("minutes");
        if (Blessing(old).Amount != Blessing(doc).Amount || Blessing(old).On != Blessing(doc).On) open.Remove("blessing");
        if (doc.Gear.Count > 0) open.Remove("gear");
        if (open.Count == 0) doc.Unfilled = null;
    }

    private void StartEmpty()
    {
        started = true;
        ShowStart(false);
        ShowUnfilled();
        hive.Focus();
    }

    private void SetUp()
    {
        if (!ConfirmClose()) return;
        var layout = EmptyHive();
        layout.Name = "My hive";
        if (!AskSetup(layout, 0)) return;
        Reset(layout, null, true);
        mineOnceSaved = true;
        StartEmpty();
        Display(engine.Calculate(doc));
        status.Text = "Choose a bee in the list, then click slots to place it. Save when you are done.";
        beeList.Focus();
    }

    /// <summary>The same questions for what is still open.</summary>
    private void FillIn()
    {
        CommitEdits();
        var layout = LayoutStore.Clone(doc);
        int step = Math.Max(0, Array.FindIndex(SetupSteps, keys => keys.Any(k => doc.Unfilled?.Contains(k) == true)));
        if (!AskSetup(layout, step)) return;
        Change(() => doc = layout);
        RefreshDocument();
    }

    private bool AskSetup(HiveLayout layout, int step)
    {
        var open = layout.Unfilled ??= [];
        using var dialog = Dialog("Set up my hive", 500, 430);
        dialog.Name = "setup";
        // An empty box means "not filled in". The program does not pretend to know.
        NumericUpDown Ask(string key, decimal min, decimal max, decimal value, int decimals = 0)
        {
            var box = Numeric(min, max, decimals);
            box.Value = Math.Clamp(value, min, max);
            if (open.Contains(key)) box.Text = "";
            return box;
        }
        static decimal? Given(NumericUpDown box) => box.Text.Trim().Length == 0 ? null : box.Value;
        var name = new TextBox { Text = layout.Name, Dock = DockStyle.Fill };
        var slots = Ask("slots", 25, 50, layout.SlotCount);
        var levels = Ask("levels", 1, 25, layout.Slots.Take(layout.SlotCount).Where(s => s.Bee != null).Select(s => s.Level).DefaultIfEmpty(1).Max());
        var items = Ask("beequipSlots", 11, 15, layout.BeequipLimit);
        var where = Combo();
        where.Options(field.Items.Cast<string>().Select(f => new Option(f, f)), open.Contains("field") ? null : layout.Scenario.Field, null);
        var goHome = Check("Go home when the bag is full", layout.Scenario.GoHomeWhenFull);
        var trip = Ask("minutes", .1m, 1440, (decimal)layout.Scenario.GatherMinutes, 1);
        var blessed = Ask("blessing", 0, 100, layout.Buffs.GetValueOrDefault("balloon_blessing") is { On: true } b ? (decimal)b.Amount : 0);
        var helper = Check("An alt with Fuzzy or Tadpole helps", layout.Scenario.PollinationFactor >= 1);
        scenarioHelp.SetToolTip(helper, HoneyModel.PollinationHelp);
        var gear = Data.Gear.Values.GroupBy(g => g.Slot).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g =>
        {
            var box = Combo();
            box.Options(g.Select(x => new Option(x.Id, x.Name)), layout.Gear.GetValueOrDefault(g.Key) ?? "");
            return box;
        });
        var summary = Label("");
        (string Title, Control Page)[] pages =
        [
            ("Your hive", Fields(("&Name", name), ("&Unlocked hive slots (25 to 50)", slots), ("&Level of most bees", levels), ("&Beequip slots (11 to 15)", items))),
            ("Where you gather", Stack((Fields(("&Field", where), ("&Minutes in the field per trip", trip), ("Balloon &Blessing (×)", blessed)), 0), (goHome, 0), (helper, 0), (Label(""), 100))),
            ("What you wear", ScrollPage(Fields([.. gear.Select(g => (Title(g.Key), (Control)g.Value))]))),
            ("Ready", summary)
        ];
        bool[] skipped = new bool[SetupSteps.Length];
        var title = Label("");
        title.Font = new Font(Font, FontStyle.Bold);
        title.Margin = new Padding(3, 4, 3, 8);
        var host = new Panel { Dock = DockStyle.Fill };
        foreach (var (_, page) in pages) { page.Visible = false; host.Controls.Add(page); }
        summary.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        host.SizeChanged += (_, _) => summary.MaximumSize = new Size(Math.Max(100, host.ClientSize.Width - 8), 0);
        var back = Button("< &Back", () => { });
        var skip = Button("&Skip this step", () => { });
        var next = Button("&Next >", () => { });
        var cancel = Button("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        (dialog.AcceptButton, dialog.CancelButton) = (next, cancel);

        HashSet<string> Missing()
        {
            Dictionary<string, bool> given = new()
            {
                ["slots"] = Given(slots) != null, ["levels"] = Given(levels) != null, ["beequipSlots"] = Given(items) != null, ["field"] = where.SelectedIndex >= 0,
                ["minutes"] = Given(trip) != null, ["blessing"] = Given(blessed) != null, ["gear"] = gear.Values.Any(g => g.Id().Length > 0)
            };
            return [.. SetupSteps.SelectMany((keys, i) => keys.Where(k => skipped[i] ? open.Contains(k) : !given[k]))];
        }
        void Show(int to)
        {
            step = to;
            for (int i = 0; i < pages.Length; i++) pages[i].Page.Visible = i == step;
            title.Text = $"{step + 1} of {pages.Length}   {pages[step].Title}";
            back.Enabled = step > 0;
            skip.Visible = step < SetupSteps.Length;
            bool last = step == pages.Length - 1;
            next.Text = last ? "&Go to my hive" : "&Next >";
            if (!last) { pages[step].Page.SelectNextControl(null, true, true, true, false); return; }
            var missing = Missing();
            summary.Text = (missing.Count == 0 ? "Everything is filled in." : $"Not filled in: {NamesOf(missing)}.\r\nA link at the bottom of the window brings you back to it.") +
                "\r\n\r\nNext, choose a bee in the list and click its slots. Amulets, buffs and permanent bonuses are in Gear and in Field and buffs.";
            next.Focus();
        }
        back.Click += (_, _) => Show(step - 1);
        skip.Click += (_, _) => { skipped[step] = true; Show(step + 1); };
        next.Click += (_, _) =>
        {
            if (step == pages.Length - 1) { dialog.DialogResult = DialogResult.OK; return; }
            skipped[step] = false;
            Show(step + 1);
        };
        dialog.Controls.Add(Stack((title, 0), (host, 100), (Flow(back, skip, next, cancel), 0)));
        dialog.Shown += (_, _) => Show(step);
        if (ShowTool(dialog) != DialogResult.OK) return false;

        var left = Missing();
        if (!skipped[0])
        {
            if (name.Text.Trim().Length > 0) layout.Name = name.Text.Trim();
            if (Given(slots) is decimal s) layout.SlotCount = (int)s;
            // Every slot, also the empty ones, so a bee placed later has this level.
            if (Given(levels) is decimal l && open.Contains("levels")) foreach (var slot in layout.Slots) slot.Level = (int)l;
            if (Given(items) is decimal n) layout.BeequipLimit = (int)n;
        }
        if (!skipped[1])
        {
            if (where.SelectedIndex >= 0) layout.Scenario.Field = where.Id();
            layout.Scenario.GoHomeWhenFull = goHome.Checked;
            if (Given(trip) is decimal m) layout.Scenario.GatherMinutes = (double)m;
            if (Given(blessed) is decimal x) layout.Buffs["balloon_blessing"] = new() { On = x > 0, Amount = (double)x };
            if (helper.Checked != layout.Scenario.PollinationFactor >= 1) layout.Scenario.PollinationFactor = helper.Checked ? 1 : .7;
        }
        if (!skipped[2]) foreach (var (slot, box) in gear) if (box.Id() != (layout.Gear.GetValueOrDefault(slot) ?? "") && box.SelectedIndex >= 0) SetGear(layout, slot, box.Id());
        layout.Unfilled = left.Count == 0 ? null : left;
        return true;
    }
}
