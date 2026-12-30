using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly ComboBox mutation = Pick(148), beequip = Pick(190), stars = Pick(52), preset = Pick(104, "My values", "Low", "Average", "Good roll", "Best possible");
    private readonly CheckBox gifted = Check("Gifted");
    private readonly NumericUpDown level = Numeric(1, 25), mutationValue = Numeric(0, 1000, 2);
    private readonly DataGridView rolls = Grid("Stat", "+Value", "Lowest", "Highest");
    private readonly CheckBox unreleased = Check("Show unreleased beequips");
    private const string Unreleased = "!unreleased";
    private readonly Label budget = Label("");
    private Control slotTop = null!, slotFields = null!, slotFill = null!;
    private Button placeMore = null!, removeBee = null!;

    private Control BuildSlot()
    {
        removeBee = Button("Remove bee", ClearSlots);
        placeMore = Button("Place more", PlaceMore);
        scenarioHelp.SetToolTip(placeMore, "Place this bee in other slots too.");
        level.Width = 46;
        level.AccessibleName = "Level";
        var levelName = Label("Level");
        levelName.Margin = new Padding(8, 3, 3, 3);
        slotTop = Flow(gifted, levelName, level, removeBee, placeMore);
        mutationValue.AccessibleName = "Mutation value";
        mutationValue.Width = 62;
        slotFields = Fields(("Mutation", Line(mutation, mutationValue)), ("Beequip", Line(beequip, Button("My beequips...", MyBeequips))));
        mutation.AccessibleName = "Mutation";
        beequip.AccessibleName = "Beequip";
        gifted.CheckStateChanged += (_, _) =>
        {
            bool value = gifted.Checked;
            EditBees(slots => HiveEdits.Gift(doc, slots, value));
        };
        level.ValueChanged += (_, _) => EditBees(slots => HiveEdits.Level(doc, Data, slots, (int)level.Value));
        // Combos ask for "Convert Rate", the bee itself shows "Convert Amount".
        mutation.Options(Data.Mutations.Values.Select(m => new Option(m.Id, m.Group +
            (m.Op == EffectOp.Mul ? " ×" : m.Op == EffectOp.Add ? " +" : " %"))));
        unreleased.CheckedChanged += (_, _) => Sync(RefreshBee);
        mutation.SelectionChangeCommitted += (_, _) => EditBees(slots => HiveEdits.Mutate(doc, Data, slots, mutation.Id() is { Length: > 0 } id ? id : null));
        mutationValue.ValueChanged += (_, _) =>
        {
            if (syncing || !Data.Mutations.TryGetValue(mutation.Id(), out var def)) return;
            double value = (double)mutationValue.Value / Scale(def.Op);
            EditBees(slots => { foreach (int i in slots) ComboPlaces.SetMutation(doc.Slots[i], Data, def.Id, value); });
        };
        beequip.SelectionChangeCommitted += (_, _) => Wear(beequip.Id());
        rolls.Columns[0].FillWeight = 200;
        rolls.Columns[1].HeaderCell.ToolTipText = "Leave it empty if the item does not have this stat.";
        rolls.Columns[2].HeaderCell.ToolTipText = rolls.Columns[3].HeaderCell.ToolTipText = "Lowest first roll and highest value with upgrades.";
        rolls.CellValueChanged += (_, e) =>
        {
            if (syncing || e.RowIndex < 0 || e.ColumnIndex != 1 || rolls.Rows[e.RowIndex].Tag is not BeequipStat stat) return;
            var cell = rolls[1, e.RowIndex];
            var (min, max) = RollBounds(stat);
            bool clear = string.IsNullOrWhiteSpace(cell.Value?.ToString());
            bool valid = Parse(cell.Value, out var v);
            double value = Math.Clamp(v / Scale(stat.Op), min, max);
            if (clear || valid) Change(() =>
            {
                foreach (var s in Occupied)
                {
                    if (s.Beequip == null) continue;
                    s.Beequip.OwnedId = null;
                    if (clear) s.Beequip.Values.Remove(stat.Key);
                    else s.Beequip.Values[stat.Key] = value;
                }
            });
            Sync(() => { cell.Value = RollText(stat); preset.SelectedIndex = 0; });
            ShowBudget();
        };
        preset.SelectionChangeCommitted += (_, _) => { if (preset.SelectedIndex > 0) ApplyRolls(preset.SelectedIndex == 4 ? "Theoretical maximum" : preset.Text); };
        preset.AccessibleName = "Fill with";
        stars.AccessibleName = "Stars";
        scenarioHelp.SetToolTip(stars, "Stars of this item in the game. Only used to check the values.");
        stars.Options(Enumerable.Range(0, 11).Select(i => new Option(i.ToString(), $"{i / 2d:0.#}")), "", "");
        stars.SelectionChangeCommitted += (_, _) =>
        {
            double? value = int.TryParse(stars.Id(), out int n) ? n / 2d : null;
            Change(() => { foreach (var s in Occupied) if (s.Beequip != null) s.Beequip.Potential = value; }, true);
        };
        budget.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.Firebrick;
        slotRolls = Line(Label("Fill with"), preset, Label("Stars"), stars);
        var bottom = Table([0, 0], [0]);
        bottom.Dock = DockStyle.Top;
        bottom.Controls.Add(slotRolls, 0, 0);
        bottom.Controls.Add(Button("Details...", BeeDetails), 1, 0);
        slotFill = bottom;
        var group = Group("Slot 1", Stack((slotTop, 0), (slotFields, 0), (rolls, 100), (budget, 0), (bottom, 0)));
        group.Dock = DockStyle.None;
        return group;
    }
    private Control slotRolls = null!;

    /// <summary>Room for the rows of the beequip, at most this height.</summary>
    private int SlotHeight(int width, int most)
    {
        int inside = Math.Max(50, width - this.Px(20));
        int High(Control c) => c.GetPreferredSize(new Size(inside, 0)).Height + c.Margin.Vertical;
        budget.MaximumSize = new Size(inside, 0);
        int height = slotGroup.Font.Height + this.Px(16) + High(slotTop) + High(slotFields) + High(slotFill) + (budget.Text.Length > 0 ? High(budget) : 0);
        if (rolls.Rows.Count == 0) return height + this.Px(4);
        int row = rolls.Rows[0].Height, head = rolls.ColumnHeadersHeight + rolls.Margin.Vertical + this.Px(20);
        return Math.Max(height + head + 2 * row, Math.Min(most, height + head + row * Math.Min(8, rolls.Rows.Count)));
    }

    private void Wear(string id)
    {
        if (id == Unreleased) { unreleased.Checked = !unreleased.Checked; Sync(RefreshBee); QueueChoices(); return; }
        var item = SelectedItem(id);
        if (InvalidItem(doc, [.. Selection.Where(i => doc.Slots[i].Bee != null)], item) is string why) { status.Text = why; Sync(RefreshBee); return; }
        EditBees(slots => { foreach (int i in slots) doc.Slots[i].Beequip = item == null ? null : Clone(item); });
    }

    private static double Scale(EffectOp op) => op == EffectOp.Pct ? 100 : 1;
    private static double Limit(double value, double low, double high, double step = 0)
    {
        if (step > 0) value = low + Math.Round((value - low) / step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(value, Math.Min(low, high), Math.Max(low, high));
    }

    /// <summary>Changes every bee in the selected slots together.</summary>
    private void EditBees(Action<int[]> action) => Change(() => action([.. Selection.Where(i => doc.Slots[i].Bee != null)]), true);

    private static (double low, double high) RollBounds(BeequipStat stat)
    {
        var lo = stat.BaseMin ?? (stat.Op == EffectOp.Mul ? 1 : 0);
        var hi = stat.MaxTotal ?? stat.BaseMax ?? (stat.Token ? 1 : lo);
        return (Math.Min(lo, hi), Math.Max(lo, hi));
    }

    private void ShowBudget()
    {
        budget.Text = "";
        Choose(stars, Shared(Occupied.Select(s => s.Beequip == null ? null : (s.Beequip.Potential * 2)?.ToString())));
        if (!Data.Beequips.TryGetValue(ItemType(), out var def)) return;
        var costs = Occupied.Select(s => s.Beequip).OfType<BeequipChoice>()
            .Select(c => BeequipBudget.Calculate(c, def)).ToArray();
        if (costs.Length == 0) return;
        int points = costs.Max(b => b.Points);
        bool tooLow = Occupied.Any(s => s.Beequip is { } q && q.Potential is double value &&
            value < BeequipBudget.Calculate(q, def).MinimumStars);
        string issue = costs.SelectMany(b => b.Problems).FirstOrDefault() ?? "";
        if (tooLow) issue = "An item with these stars cannot have these values.";
        budget.Text = issue;
        beesPage.PerformLayout();
    }

    private void ApplyRolls(string which)
    {
        if (!Data.Beequips.TryGetValue(ItemType(), out var def)) return;
        Change(() =>
        {
            foreach (var s in Occupied)
            {
                if (s.Beequip == null) continue;
                s.Beequip.OwnedId = null;
                s.Beequip.Values = BeequipBudget.Preset(def, which).Values;
            }
        }, true);
    }

    private string RollText(BeequipStat stat)
    {
        var vs = Occupied.Select(s => s.Beequip?.Values.TryGetValue(stat.Key, out var v) == true ?
            Amount(v, stat.Op) : "").Distinct().ToArray();
        return vs.Length == 1 ? vs[0] : "";
    }

    private static string? Shared(IEnumerable<string?> values)
    {
        var items = values.Select(v => v ?? "").Distinct().ToArray();
        return items.Length > 1 ? null : items.FirstOrDefault() ?? "";
    }

    private static void Choose(ComboBox control, string? id)
    {
        control.SelectedIndex = control.Items.Cast<Option>().ToList().FindIndex(x => x.Id == id);
        if (control.SelectedIndex < 0) control.Text = "";
    }

    private void RefreshBee()
    {
        var slots = Occupied;
        bool any = slots.Length > 0;
        slotGroup.Text = hive.Selected.Count == 1 ? $"Slot {hive.CursorIndex + 1}: {(doc.Slots[hive.CursorIndex].Bee is string only ? engine.BeeName(only) : "empty")}" :
            $"{hive.Selected.Count} slots selected, {slots.Length} bees";
        level.Enabled = gifted.Enabled = mutation.Enabled = beequip.Enabled = placeMore.Enabled = any;
        removeBee.Enabled = any;
        removeBee.Text = slots.Length > 1 ? "Remove bees" : "Remove bee";
        level.Value = Math.Clamp(slots.FirstOrDefault()?.Level ?? 1, 1, 25);
        level.Text = !any || slots.Select(s => s.Level).Distinct().Count() > 1 ? "" : level.Value.ToString();
        gifted.CheckState = slots.Select(s => s.Gifted).Distinct().Count() > 1 ? CheckState.Indeterminate :
            slots.FirstOrDefault()?.Gifted == true ? CheckState.Checked : CheckState.Unchecked;
        Choose(mutation, any ? Shared(slots.Select(s => s.Mutation)) : null);
        mutationValue.Enabled = false;
        string range = "";
        if (any && Data.Mutations.TryGetValue(mutation.Id(), out var m))
        {
            var limits = slots.Select(s => m.Range(s.Level)).ToArray();
            double lo = limits.Min(x => x.Min), hi = limits.Max(x => x.Max);
            decimal scale = (decimal)Scale(m.Op);
            mutationValue.Enabled = true;
            mutationValue.DecimalPlaces = m.Step * Scale(m.Op) is > 0 and var step && step == Math.Round(step) ? 0 : 2;
            mutationValue.Minimum = Math.Min(mutationValue.Minimum, (decimal)lo * scale);
            mutationValue.Maximum = (decimal)hi * scale;
            mutationValue.Minimum = (decimal)lo * scale;
            mutationValue.Increment = m.Step > 0 ? (decimal)m.Step * scale : 1;
            mutationValue.Value = (decimal)Limit(slots[0].MutationValue, lo, hi) * scale;
            range = $"{Amount(lo, m.Op)} to {Amount(hi, m.Op)} at this level";
            mutationValue.Text = slots.Select(s => s.MutationValue).Distinct().Count() > 1 ? "" :
                mutationValue.Value.ToString("0.##");
        }
        else mutationValue.Text = "";
        scenarioHelp.SetToolTip(mutationValue, range);
        scenarioHelp.SetToolTip(mutation, range);

        ItemOptions();
        rolls.Rows.Clear();
        bool worn = Data.Beequips.TryGetValue(ItemType(), out var item);
        rolls.Visible = slotRolls.Visible = worn;
        if (item != null)
            foreach (var stat in item.Stats.OrderBy(s => RollText(s).Length == 0))
            {
                var (low, high) = RollBounds(stat);
                string label = stat.Stat + (stat.Target == "hive" ? ", whole hive" : "");
                int row = rolls.Rows.Add(label, RollText(stat), Amount(low, stat.Op), Amount(high, stat.Op));
                rolls.Rows[row].Tag = stat;
                rolls[0, row].ToolTipText = label + (stat.CausticOnly ? ", caustic wax only" : "");
            }
        rolls.ClearSelection();
        ShowBudget();
        preset.SelectedIndex = item == null ? 0 : Enumerable.Range(1, 4).FirstOrDefault(i =>
        {
            var values = BeequipBudget.Preset(item, i == 4 ? "Theoretical maximum" : preset.Items[i]!.ToString()!).Values;
            return slots.All(s => s.Beequip?.Values.Count == values.Count && values.All(kv => s.Beequip.Values.TryGetValue(kv.Key, out var v) && v == kv.Value));
        }, 0);
        NameSlots();
        beesPage.PerformLayout();
    }

    private string BeeText(string id, bool gifted, BeequipDef? item) => !Data.Bees.TryGetValue(id, out var def) ? engine.BeeName(id) :
        string.Join("\r\n", new[] { $"{def.Name}   {def.Rarity}, {def.Color}" }
            .Concat(def.GiftedEffects.Select(e => "Gifted: " + Description(e)))
            .Concat(def.Tokens).Concat(def.Passives.Select(p => $"{p.Name}   {p.Text}"))
            .Concat(HoneyModel.Uncounted(def, gifted, item, Data)
                .Select(u => $"{(u.Partial ? "Partly counted" : "Not counted")}: {u.Ability}. {u.Reason}")));

    private void BeeDetails()
    {
        if (combos.Selection != null && tabs.SelectedIndex == CombosTab) { ComboDetails(); return; }
        if (tabs.SelectedIndex == ResultsTab && !hive.Focused) { NumberDetails(); return; }
        var kinds = Occupied.Select(s => s.Bee!).Distinct().ToArray();
        if (kinds.Length == 0) { status.Text = "Select a bee first."; return; }
        DetailsDialog(kinds.Length == 1 ? engine.BeeName(kinds[0]) : "Bees", string.Join("\r\n\r\n", kinds.Select(id => BeeText(id, Occupied.Any(s => s.Bee == id && s.Gifted),
            Data.Beequips.GetValueOrDefault(Occupied.First(s => s.Bee == id).Beequip?.Id ?? "")))));
    }
}
