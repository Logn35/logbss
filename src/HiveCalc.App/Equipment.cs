using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, ComboBox> gearBoxes = [];
    private readonly TextBox gearDetails = Details();
    private readonly ReportList amuletList = new(("Amulet", 90), ("Type", 200)) { AccessibleName = "Amulets", VisibleRows = 7 };
    private readonly ComboBox amuletType = Pick(190), amuletFill = Pick(110, "Custom", "Low", "Average", "Best");
    private readonly DataGridView amuletGrid = Grid(">Stat", "+Value");
    private readonly FlowLayoutPanel passives = Flow();
    private readonly ContextMenuStrip otherPassives = new();
    private const string RemoveRoll = "(Remove)";

    private static string Title(string id) => char.ToUpperInvariant(id[0]) + Readable(id)[1..];

    private Control BuildGear()
    {
        var groups = Data.Gear.Values.GroupBy(g => g.Slot).Where(g => g.Key.Length > 0)
            .OrderBy(g => Array.IndexOf(["mask", "bag", "collector"], g.Key) is >= 0 and int at ? at : 3).ToArray();
        var form = Table([0, 100], new float[groups.Length]);
        form.Dock = DockStyle.Top;
        int row = 0;
        foreach (var group in groups)
        {
            var box = Combo();
            gearBoxes.Add(group.Key, box);
            string name = group.Key == "collector" ? "Tool" : Title(group.Key).Replace(" Guard", " guard");
            box.AccessibleName = name;
            box.Options(group.Select(g => new Option(g.Id, g.Name)));
            box.SelectionChangeCommitted += (_, _) =>
            {
                ChangeWorn(() => SetGear(doc, group.Key, box.Id()));
                GearSummary(group.Key);
            };
            box.Enter += (_, _) => GearSummary(group.Key);
            form.Controls.Add(Label(name), 0, row);
            form.Controls.Add(box, 1, row++);
        }
        return Group("Gear", Stack((form, 0), (Flow(bestGear, Button("Details...", () => DetailsDialog("Gear", gearDetails.Text))), 0)), true);
    }

    private (List<BuffDef> Lost, BuffDef[] Kept) SetGear(HiveLayout h, string slot, string id) => Equipped.Wear(h, Data, slot, id);

    /// <summary>A change of gear or amulets. Says which buffs went off with the removed item or on with the new one.</summary>
    private void ChangeWorn(Func<List<BuffDef>> change) => ChangeWorn(() => (change(), []));
    private void ChangeWorn(Func<(List<BuffDef> Lost, BuffDef[] Kept)> change)
    {
        (List<BuffDef> Lost, BuffDef[] Kept) buffs = ([], []);
        Change(() => buffs = change());
        if (buffs.Lost.Count == 0 && buffs.Kept.Length == 0) return;
        Sync(RefreshBuffs);
        SayBuffs(buffs.Lost, buffs.Kept);
    }
    private void SayBuffs(IReadOnlyCollection<BuffDef> lost, IReadOnlyCollection<BuffDef> kept)
    {
        List<string> parts = [];
        if (lost.Count > 0) parts.Add("Turned off: " + string.Join(", ", lost.Select(b => $"{b.Name} (requires {Equipped.Needs(b, Data)})")) + ".");
        if (kept.Count > 0) parts.Add($"Turned on: {string.Join(", ", kept.Select(b => b.Name))}, at the level reached after a few hours of macroing.");
        notice = (current, string.Join(" ", parts));
        status.Text = notice.Text;
    }

    private void RefreshGear()
    {
        foreach (var (key, box) in gearBoxes)
        {
            string? id = doc.Gear.GetValueOrDefault(key);
            Choose(box, string.IsNullOrWhiteSpace(id) ? "" : id);
            if (box.SelectedIndex < 0) box.SelectedIndex = box.Items.Add(new Option(id!, id + " (unknown)"));
        }
        GearSummary("");
    }

    private void GearSummary(string first)
    {
        static IEnumerable<string> Lines(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var item in el.EnumerateArray())
                        foreach (var line in Lines(item)) yield return line;
                    break;
                case JsonValueKind.Object:
                    foreach (var p in el.EnumerateObject())
                    {
                        if (p.Name is "src" or "conf" or "effects") continue;
                        foreach (string part in Lines(p.Value)) yield return $"{Title(p.Name)}   {part}";
                    }
                    break;
                case JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                    yield return el.ToString();
                    break;
            }
        }
        var sections = doc.Gear.OrderByDescending(p => p.Key == first).Select(kv => Data.Gear.GetValueOrDefault(kv.Value))
            .OfType<GearDef>().Select(g => string.Join("\r\n", new[] { g.Name }.Concat(g.Effects.Select(Description))
                .Concat(Lines(g.Passive)).Concat(Lines(g.Tool)).Concat(Lines(g.Sprinkler))));
        foreach (var (slot, box) in gearBoxes)
        {
            string text = Data.Gear.GetValueOrDefault(doc.Gear.GetValueOrDefault(slot) ?? "") is { } g ? string.Join(", ", g.Effects.Select(Description)) : "None selected";
            scenarioHelp.SetToolTip(box, text);
        }
        gearDetails.Text = string.Join("\r\n\r\n", sections);
    }

    private string AmuletSlot => amuletList.Selection ?? Data.Amulets.Values.First().Slot;
    private Control BuildAmulets()
    {
        amuletList.SelectedIndexChanged += (_, _) => { if (!syncing && !amuletList.Updating && amuletList.Selection != null) Sync(RefreshAmulets); };
        amuletType.AccessibleName = "Type";
        amuletType.SelectionChangeCommitted += (_, _) =>
        {
            ChangeWorn(() => Equipped.Swap(doc, Data, () =>
            {
                if (!Data.Amulets.TryGetValue(amuletType.Id(), out var def)) { doc.Amulets.Remove(AmuletSlot); return; }
                var choice = new AmuletChoice { Id = def.Id, Stats = def.Guaranteed.Select(s => Roll(s, 1)).ToList(),
                    Passives = def.Passives.Take(def.PassiveCount.Min).ToList() };
                ResizeRolls(def, choice, def.RollCount.Max);
                doc.Amulets[def.Slot] = choice;
            }));
            Sync(RefreshAmulets);
        };
        amuletGrid.Columns[0].FillWeight = 150;
        amuletGrid.Columns[1].FillWeight = 62;
        amuletGrid.CellValueChanged += (_, e) =>
        {
            int i = e.RowIndex;
            if (syncing || i < 0 || !CurrentAmulet(out var d, out var c)) return;
            if (e.ColumnIndex == 0)
            {
                string? display = amuletGrid[0, i].Value?.ToString();
                var stat = d.Pool.FirstOrDefault(s => RollLabel(s) == display);
                if (i < d.Guaranteed.Length || stat == null && display != RemoveRoll) return;
                Change(() =>
                {
                    if (stat == null) c.Stats.RemoveAt(i);
                    else if (i < c.Stats.Count) c.Stats[i] = Roll(stat, 1);
                    else c.Stats.Add(Roll(stat, 1));
                });
                BeginInvoke(() => Sync(RefreshAmulets));
                return;
            }
            if (i >= c.Stats.Count) return;
            var kind = Template(d, c, i);
            if (Parse(amuletGrid[1, i].Value, out double v))
                Change(() => c.Stats[i] = kind with { Value = Limit(v / Scale(kind.Op), kind.Min ?? kind.Value,
                    kind.Max ?? kind.Value, kind.Step ?? 0) });
            Sync(() => amuletGrid[1, i].Value = Amount(c.Stats[i].Value, kind.Op));
        };
        amuletFill.AccessibleName = "Preset";
        amuletFill.SelectionChangeCommitted += (_, _) =>
        {
            int preset = amuletFill.SelectedIndex - 1;
            if (preset < 0 || !CurrentAmulet(out var d, out var c)) return;
            Change(() => c.Stats = Enumerable.Range(0, c.Stats.Count).Select(i => Roll(Template(d, c, i), preset)).ToList());
            Sync(RefreshAmulets);
        };
        return Group("Amulets", Stack((amuletList, 0), (Fields(("Type", Line(amuletType)), ("Preset", Line(amuletFill, Button("Details...", AmuletDetails)))), 0), (amuletGrid, 100), (passives, 0)));
    }

    private void AmuletDetails() => DetailsDialog("Amulets", string.Join("\r\n\r\n", doc.Amulets.Values.Select(a => (Choice: a, Def: Data.Amulets.GetValueOrDefault(a.Id))).Where(a => a.Def != null)
        .Select(a => string.Join("\r\n", new[] { a.Def!.Name }.Concat(a.Choice.Stats.Select((s, i) => Template(a.Def, a.Choice, i) is var t ?
            $"{RollLabel(s)}   {Amount(s.Value, s.Op)}   (minimum {Amount(t.Min ?? t.Value, t.Op)}, maximum {Amount(t.Max ?? t.Value, t.Op)})" : "")).Concat(a.Choice.Passives)))));

    private void TogglePassive(string p)
    {
        if (!CurrentAmulet(out var d, out var c)) return;
        bool adding = !c.Passives.Contains(p);
        if (!adding && c.Passives.Count <= d.PassiveCount.Min) status.Text = $"{d.Name} has at least {d.PassiveCount.Min} passive.";
        else if (adding && c.Passives.Count >= d.PassiveCount.Max && d.PassiveCount.Max > 1) status.Text = $"{d.Name} has at most {d.PassiveCount.Max} passives.";
        else ChangeWorn(() => Equipped.Swap(doc, Data, () =>
        {
            if (!adding) c.Passives.Remove(p);
            else if (d.PassiveCount.Max == 1) c.Passives = [p];
            else c.Passives.Add(p);
        }));
        BeginInvoke(() => Sync(RefreshAmulets));
    }

    private bool CurrentAmulet(out AmuletDef def, out AmuletChoice choice)
    {
        choice = doc.Amulets.GetValueOrDefault(AmuletSlot)!;
        def = Data.Amulets.GetValueOrDefault(choice?.Id ?? "")!;
        return choice != null && def != null;
    }

    private static string RollLabel(Effect s) => s.Stat + (s.Op == EffectOp.Add ? "" : s.Op == EffectOp.Pct ? " %" : " ×");
    private static Effect Template(AmuletDef d, AmuletChoice c, int i) => i < d.Guaranteed.Length ? d.Guaranteed[i] :
        d.Pool.FirstOrDefault(s => RollLabel(s) == RollLabel(c.Stats[i])) ?? c.Stats[i];

    private static Effect Roll(Effect e, int preset)
    {
        double lo = e.Min ?? e.Value, hi = e.Max ?? e.Value;
        return e with { Group = 0, Value = Limit(preset switch { 0 => lo, 1 => (lo + hi) / 2, _ => hi }, lo, hi, e.Step ?? 0) };
    }

    private static void ResizeRolls(AmuletDef def, AmuletChoice c, int n)
    {
        int length = n + def.Guaranteed.Length;
        if (c.Stats.Count > length) c.Stats.RemoveRange(length, c.Stats.Count - length);
        foreach (var e in def.Pool)
        {
            if (c.Stats.Count >= length) break;
            if (!c.Stats.Any(s => RollLabel(s) == RollLabel(e))) c.Stats.Add(Roll(e, 1));
        }
    }

    private void RefreshAmulets()
    {
        amuletList.Rows(Data.Amulets.Values.Select(a => a.Slot).Distinct().Select(slot => new ReportRow(slot, [Title(slot),
            doc.Amulets.GetValueOrDefault(slot) is { } worn ? Data.Amulets.GetValueOrDefault(worn.Id)?.Name ?? worn.Id + " (unknown)" : "None"])), true, ordered: true);
        amuletType.Options(Data.Amulets.Values.Where(a => a.Slot == AmuletSlot).Select(a => new Option(a.Id, a.Name)),
            doc.Amulets.GetValueOrDefault(AmuletSlot)?.Id ?? "", "None");
        amuletFill.SelectedIndex = 0;
        amuletGrid.Rows.Clear();
        passives.Controls.Clear();
        amuletFill.Enabled = CurrentAmulet(out var def, out var c);
        if (def == null) return;
        var used = c.Stats.Select(RollLabel).ToHashSet();
        string[] free = [.. def.Pool.Select(RollLabel).Where(s => !used.Contains(s)).Distinct()];
        int most = def.Guaranteed.Length + def.RollCount.Max;
        for (int i = 0; i < Math.Min(most, c.Stats.Count + 1) || i < c.Stats.Count; i++)
        {
            bool fixedStat = i < def.Guaranteed.Length, blank = i >= c.Stats.Count;
            int row = amuletGrid.Rows.Add();
            var cell = (DataGridViewComboBoxCell)amuletGrid[0, row];
            string now = blank ? "" : RollLabel(c.Stats[i]);
            cell.Items.Add(now);
            if (!fixedStat)
            {
                cell.Items.AddRange([.. free]);
                if (!blank && c.Stats.Count - def.Guaranteed.Length > def.RollCount.Min) cell.Items.Add(RemoveRoll);
            }
            else (cell.ReadOnly, cell.DisplayStyle) = (true, DataGridViewComboBoxDisplayStyle.Nothing);
            cell.Value = now;
            cell.ToolTipText = fixedStat ? "This amulet always has this stat." : blank ? "Choose a stat to add." : "";
            if (blank) { amuletGrid[1, row].ReadOnly = true; continue; }
            var kind = Template(def, c, i);
            amuletGrid[1, row].Value = Amount(c.Stats[i].Value, kind.Op);
            amuletGrid[1, row].ToolTipText = $"Minimum {Amount(kind.Min ?? kind.Value, kind.Op)}, maximum {Amount(kind.Max ?? kind.Value, kind.Op)}";
            amuletGrid[1, row].ReadOnly = kind.Min == kind.Max;
        }
        amuletGrid.ClearSelection();
        if (def.PassiveCount.Max == 0) return;
        passives.Controls.Add(Label("Passives"));
        bool all = def.Passives.Length < 3;
        foreach (string p in all ? def.Passives.AsEnumerable() : c.Passives)
        {
            var box = Check(p, c.Passives.Contains(p));
            box.CheckedChanged += (_, _) => TogglePassive(p);
            passives.Controls.Add(box);
        }
        if (all) return;
        otherPassives.Items.Clear();
        foreach (string p in def.Passives)
        {
            var item = Item(p, () => TogglePassive(p));
            item.Checked = c.Passives.Contains(p);
            otherPassives.Items.Add(item);
        }
        Button others = null!;
        others = Button("More", () => otherPassives.Show(others, new Point(0, others.Height)));
        passives.Controls.Add(others);
    }
}
