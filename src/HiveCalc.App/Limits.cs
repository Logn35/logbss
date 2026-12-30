using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>What Optimize must respect. Kept while this hive is open.</summary>
internal sealed class Limits
{
    internal readonly Dictionary<string, int> Least = [], Most = [];
    /// <summary>Null until the player chooses: then the combos switched off in this hive.</summary>
    internal HashSet<string>? LeaveOut;
    internal bool? OwnedOnly;
    internal bool Honeydays, KeepSelected;
}

internal sealed partial class MainWindow
{
    private Limits limits = new();
    private HashSet<string> LeftOut => limits.LeaveOut ?? (doc.AllowedCombos == null ? [] : [.. Data.Combos.Keys.Except(doc.AllowedCombos)]);
    private bool OwnedOnly => caseError == null && (limits.OwnedOnly ?? OwnedBeequip.Worn(doc, myItems).Count == doc.Slots.Take(doc.SlotCount).Count(s => s.Beequip != null));
    private int[] Kept => [.. hive.Pins.Concat(limits.KeepSelected ? Selection : []).Where(i => i < doc.SlotCount).Distinct().Order()];
    private int LimitCount(bool items) => limits.Least.Count + limits.Most.Count + LeftOut.Count + (items && OwnedOnly ? 1 : 0) + (limits.Honeydays ? 1 : 0) +
        hive.Pins.Count(i => i < doc.SlotCount) + (limits.KeepSelected ? 1 : 0);

    private void EditLimits(Form owner)
    {
        using var dialog = Dialog("Limits", 660, 520);
        var find = SearchBox("Find bee");
        var grid = Grid("Bee", "In hive", "+At least", "+At most");
        grid.Columns[0].FillWeight = 170;
        var owned = doc.Slots.Take(doc.SlotCount).Where(s => s.Bee != null).CountBy(s => s.Bee!).ToDictionary();
        foreach (var b in Data.Bees.Values.OrderByDescending(b => owned.ContainsKey(b.Id)).ThenBy(b => b.Name))
        {
            string Text(Dictionary<string, int> from) => from.TryGetValue(b.Id, out int n) ? n.ToString() : "";
            int i = grid.Rows.Add(b.Name, owned.GetValueOrDefault(b.Id), Text(limits.Least), Text(limits.Most));
            grid.Rows[i].Tag = b.Id;
        }
        find.TextChanged += (_, _) =>
        {
            grid.EndEdit();
            grid.CurrentCell = null;
            foreach (DataGridViewRow row in grid.Rows) row.Visible = row.Cells[0].Value!.ToString()!.Contains(find.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        };
        var leave = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, AccessibleName = "Combos to leave out" };
        var left = LeftOut;
        foreach (var c in Data.Combos.Values.OrderByDescending(c => left.Contains(c.Code)).ThenBy(c => c.Name)) leave.Items.Add(new Option(c.Code, c.Name), left.Contains(c.Code));
        var ownedOnly = Check("Only beequips I own", OwnedOnly);
        ownedOnly.Enabled = caseError == null;
        var honeydays = Check("Good for Honeyday off, week and weekend together", limits.Honeydays);
        var keep = Check(hive.Selected.Count == 1 ? "Keep the selected bee" : $"Keep the {hive.Selected.Count} selected bees", limits.KeepSelected);
        var pins = hive.Pins.Where(i => i < doc.SlotCount).Order().Select(i => i + 1).ToArray();
        var kept = Label(pins.Length == 0 ? "" : $"Kept in place: slot {string.Join(", ", pins)}");
        kept.Visible = pins.Length > 0;
        var problem = Label("");
        var ok = Button("OK", () =>
        {
            grid.EndEdit();
            Dictionary<string, int> least = [], most = [];
            foreach (DataGridViewRow row in grid.Rows)
                foreach (var (column, target) in new[] { (2, least), (3, most) })
                {
                    string text = row.Cells[column].Value?.ToString()?.Trim() ?? "";
                    if (text.Length == 0) continue;
                    if (int.TryParse(text, out int n) && n >= 0 && n <= doc.SlotCount) target[(string)row.Tag!] = n;
                    else { problem.Text = $"{row.Cells[0].Value}: use a number from 0 to {doc.SlotCount}, or leave it empty."; return; }
                }
            if (least.Where(l => most.TryGetValue(l.Key, out int top) && top < l.Value).Select(l => l.Key).FirstOrDefault() is { } wrong)
            {
                problem.Text = $"{Data.Bees[wrong].Name}: at least is more than at most.";
                return;
            }
            limits.Least.Clear();
            limits.Most.Clear();
            foreach (var (id, n) in least) limits.Least[id] = n;
            foreach (var (id, n) in most) limits.Most[id] = n;
            limits.LeaveOut = [.. leave.CheckedItems.Cast<Option>().Select(o => o.Id)];
            if (ownedOnly.Checked != OwnedOnly) limits.OwnedOnly = ownedOnly.Checked;
            (limits.Honeydays, limits.KeepSelected) = (honeydays.Checked, keep.Checked);
            dialog.DialogResult = DialogResult.OK;
        });
        var clear = Button("Clear all", () =>
        {
            grid.EndEdit();
            foreach (DataGridViewRow row in grid.Rows) row.Cells[2].Value = row.Cells[3].Value = "";
            for (int i = 0; i < leave.Items.Count; i++) leave.SetItemChecked(i, false);
            ownedOnly.Checked = honeydays.Checked = keep.Checked = false;
        });
        var cancel = Button("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        dialog.CancelButton = cancel;
        var body = Table([56, 44], [100]);
        body.Controls.Add(Stack((find, 0), (grid, 100)), 0, 0);
        body.Controls.Add(Stack((Label("Combos to leave out"), 0), (leave, 100)), 1, 0);
        dialog.Controls.Add(Stack((body, 100), (Flow(ownedOnly, keep, honeydays), 0), (kept, 0), (problem, 0), (Flow(ok, clear, cancel), 0)));
        if (captureTool == "limits") ShowTool(dialog);
        else dialog.ShowDialog(owner);
    }
}
