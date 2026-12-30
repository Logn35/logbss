using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private static readonly (string Name, string[] Kinds)[] StepKinds = [("All", []), ("Required for a combo", []), ("Bees and gifted", ["Bee", "Gift"]),
        ("Mutations", ["Mutation", "Combo"]), ("Beequips", ["Beequip"]), ("Gear and amulets", ["Gear", "Amulet"]), ("Drives", ["Drives"])];

    private string? lastTarget;

    /// <summary>The colour most bees have, or empty when no colour leads.</summary>
    private string MainColour(HiveLayout h)
    {
        var colours = h.Slots.Take(h.SlotCount).Select(s => s.Bee == null ? null : Data.Bees.GetValueOrDefault(s.Bee)?.Color)
            .Where(c => c is "Blue" or "Red").CountBy(c => c!).OrderByDescending(c => c.Value).ToArray();
        return colours.Length == 0 || colours.Length > 1 && colours[0].Value == colours[1].Value ? "" : colours[0].Key;
    }

    private void Upgrades()
    {
        CommitEdits();
        var original = LayoutStore.Clone(doc);
        using var dialog = Dialog("Upgrade suggestions", 980, 600);
        CancellationTokenSource? pending = null;
        List<UpgradeStep> steps = [];
        var target = Combo();
        target.Items.AddRange(Examples.Select(e => new Option(e.Path, $"{e.Name}, {e.Colour.ToLowerInvariant()} example")).ToArray());
        // Hives of the player too, a plan of their own fits better than any example.
        if (!capture && Directory.Exists(Program.Files.Hives))
            target.Items.AddRange(Directory.EnumerateFiles(Program.Files.Hives, "*.hive.json").Where(p => !SameFile(p, file))
                .Order(StringComparer.CurrentCultureIgnoreCase).Select(p => new Option(p, HiveFileName(p))).ToArray());
        // The goal chosen last, else an example of the same colour. No example is a goal for a hive of another colour.
        string colour = MainColour(original);
        target.SelectedIndex = target.Items.Cast<Option>().ToList().FindIndex(o => o.Id == lastTarget) is >= 0 and int last ? last :
            Examples.FindIndex(e => colour.Length == 0 || e.Colour == colour);
        var kind = Combo();
        kind.Items.AddRange(StepKinds.Select(k => k.Name).ToArray());
        kind.SelectedIndex = 0;
        var list = new ReportList(("Upgrade", 385), ("Honey per hour", 110), ("Change", 70), ("Notes", 260));
        UpgradeStep? Selected() => int.TryParse(list.Selection, out int i) && i < steps.Count ? steps[i] : null;
        var state = Label("");
        var detail = new Label { Dock = DockStyle.Top, AutoEllipsis = true, UseMnemonic = false, Text = " ", Height = Font.Height + 6 };
        UpgradeStep? chosen = null;
        bool unreleasedToo = unreleased.Checked;
        var apply = Button("Apply to my hive", () => { chosen = Selected(); dialog.DialogResult = DialogResult.OK; });
        apply.Enabled = false;
        var close = Button("Close", dialog.Close);
        dialog.CancelButton = close;
        // A step can be small by itself. Say what the whole combo brings, so a mutation is not dismissed too early.
        static string Remarks(UpgradeStep s) => s.RequiredBy == null ? s.Kind is "Gear" or "Beequip" || s.Uncertain ? s.Note : "" : "Required for " + s.RequiredBy +
            (s.ComboFraction > 0 && s.Kind != "Combo" ? $" ({Delta(s.ComboFraction, "%")} when complete)" : "");
        void ShowRows()
        {
            bool Wanted(UpgradeStep s) => kind.SelectedIndex == 0 || (kind.SelectedIndex == 1 ? s.RequiredBy != null : StepKinds[kind.SelectedIndex].Kinds.Contains(s.Kind));
            list.Rows(steps.Select((s, i) => (s, i)).Where(x => Wanted(x.s)).Select(x => new ReportRow(x.i.ToString(),
                [x.s.Name, Delta(x.s.Gain, "number"), Delta(x.s.Fraction, "%"), Remarks(x.s)], x.s.Uncertain ? "Uncertain" : "Calculated",
                Tip: x.s.Name + (x.s.Note.Length > 0 ? "\r\n" + x.s.Note : ""))), true, ordered: true);
            state.Text = steps.Count == 0 ? "No upgrades found." : list.Items.Count == 0 ? "No upgrades of this type found." :
                $"Current: {Number(steps[0].Before)} honey per hour. Each row is a separate change. New mutations and amulet stats use average rolls.";
            Picked();
        }
        void Picked()
        {
            apply.Enabled = Selected() != null;
            detail.Text = Selected() is { } s ? s.Name + (s.Note.Length > 0 ? ". " + s.Note + "." : ".") : " ";
        }
        async void Calculate()
        {
            pending?.Cancel();
            using var job = new CancellationTokenSource();
            pending = job;
            steps = [];
            list.Rows([]);
            Picked();
            state.Text = "Calculating...";
            try
            {
                if (target.SelectedItem is not Option choice) { state.Text = "Choose a target hive. There is no example in this color."; return; }
                lastTarget = choice.Id;
                var goal = Engine.Load(choice.Id);
                var found = await Task.Run(() => UpgradePlanner.Rank(original, goal, Data, myItems, job.Token, unreleasedToo), job.Token);
                if (job.IsCancellationRequested) return;
                steps = found;
                ShowRows();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!job.IsCancellationRequested) state.Text = ex.GetBaseException().Message; }
            finally { if (pending == job) pending = null; }
        }
        var browse = Button("Browse...", () =>
        {
            if (ChooseLayout() is not { } path) return;
            target.SelectedIndex = target.Items.Add(new Option(path, HiveFileName(path)));
        });
        list.SelectedIndexChanged += (_, _) => { if (!list.Updating) Picked(); };
        list.DoubleClick += (_, _) => apply.PerformClick();
        kind.SelectedIndexChanged += (_, _) => ShowRows();
        var top = Table([0, 100, 0], [0, 0]);
        top.Dock = DockStyle.Top;
        target.AccessibleName = "Target hive";
        kind.AccessibleName = "Show";
        top.Controls.Add(Label("Target hive"), 0, 0);
        top.Controls.Add(target, 1, 0);
        top.Controls.Add(browse, 2, 0);
        top.Controls.Add(Label("Show"), 0, 1);
        top.Controls.Add(kind, 1, 1);
        dialog.Controls.Add(Stack((top, 0), (state, 0), (list.WholeRows(), 100), (detail, 0), (Flow(apply, close), 0)));
        target.SelectedIndexChanged += (_, _) => Calculate();
        dialog.Shown += (_, _) => Calculate();
        dialog.FormClosing += (_, _) => pending?.Cancel();
        if (ShowTool(dialog) != DialogResult.OK || chosen is not { } step) return;
        var lost = original.Buffs.Where(b => b.Value.On && step.Layout.Buffs.GetValueOrDefault(b.Key) is { On: false }).Select(b => Data.Buffs.GetValueOrDefault(b.Key)).OfType<BuffDef>().ToArray();
        var kept = Data.Buffs.Values.Where(b => b.SustainedAmount != null && step.Layout.Buffs.GetValueOrDefault(b.Id) is { On: true } &&
            original.Buffs.GetValueOrDefault(b.Id) is not { On: true }).ToArray();
        Change(() => doc = step.Layout);
        RefreshDocument();
        if (lost.Length + kept.Length > 0) SayBuffs(lost, kept);
        if (step.Slot >= 0) hive.SelectCells([step.Slot], step.Slot);
    }
}
