using HiveCalc.Core;
using static HiveCalc.App.Ui;
using System.Text.Json;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly Label hourly = Heading("", 1.35f), perTrip = Label("");
    private readonly Label lastEffect = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly ComboBox compareWith = Pick(120, "Last edit", "Last saved", "Opened version", "Another hive...");
    private Button undoButton = null!, redoButton = null!;
    private readonly LinkLabel advancedCount = new() { AutoSize = true };
    private readonly ToolStripStatusLabel unfilled = new() { IsLink = true, Margin = new Padding(14, 3, 0, 2) };
    private readonly ToolStripStatusLabel borrowedAdjustment = new() { Visible = false };
    private readonly Label notChecked = Label("");
    private readonly (string Id, Label Text)[] five = [.. new[] { "grossRate", "fill", "convertMinutes", "bestGatherMinutes", "capacity" }.Select(id => (id, Label("")))];
    private Control strip = null!, facts = null!;
    private HiveLayout? baselineHive, otherLayout;
    private CalcResult? otherHive;
    private string otherName = "";
    private static double Honey(CalcResult r) => r.Metrics.FirstOrDefault(m => m.Id == "honeyIndex")?.Value ?? 0;
    private void EditNotes()
    {
        using var dialog = Dialog("Hive notes", 540, 330);
        var title = new TextBox { Text = doc.Name, Dock = DockStyle.Fill };
        var text = new TextBox { Text = doc.Notes, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        dialog.Controls.Add(Stack((Fields(("Name", title)),0),(text,100),(Flow(Button("Save notes", () =>
        {
            Change(() => { doc.Name = title.Text; doc.Notes = text.Text; });
            dialog.Close();
        }),Button("Cancel",dialog.Close)),0)));
        dialog.ShowDialog(this);
    }
    private Control BuildHeadline()
    {
        hourly.Cursor = Cursors.Hand;
        hourly.Click += (_, _) => { if (NeedsBag) tabs.SelectedIndex = GearTab; else if (EnoughBees) ShowNumber("metric:honeyIndex"); };
        unfilled.Click += (_, _) => FillIn();
        undoButton = Button("Undo", () => History(true));
        redoButton = Button("Redo", () => History(false));
        var buttons = Flow(Button("Save", () => Save(false)), undoButton, redoButton, Button("What to get next...", Upgrades), Button("Optimize...", Optimize));
        buttons.WrapContents = false;
        // One line as high as its buttons, also while the parts are hidden on the start page.
        var top = new Arranged(p =>
        {
            Size need = buttons.PreferredSize, text = hourly.PreferredSize;
            p.Height = need.Height + 2;
            int width = p.ClientSize.Width, x = this.Px(9), left = width - need.Width - 2;
            buttons.SetBounds(left, 1, need.Width, need.Height);
            hourly.SetBounds(x, (p.Height - text.Height) / 2, Math.Min(text.Width, left - x), text.Height);
            x = hourly.Right + this.Px(10);
            lastEffect.SetBounds(x, 0, Math.Max(0, left - x), p.Height);
        }) { Dock = DockStyle.Top };
        hourly.TextChanged += (_, _) => top.PerformLayout();
        top.Controls.AddRange([hourly, lastEffect, buttons]);
        return strip = top;
    }

    /// <summary>The numbers of a trip above the results, and what this hive is compared with.</summary>
    private Control BuildFacts()
    {
        notChecked.ForeColor = SystemColors.GrayText;
        advancedCount.Anchor = AnchorStyles.Left;
        advancedCount.LinkClicked += (_, _) => Advanced();
        compareWith.AccessibleName = "Compare with";
        compareWith.SelectedIndexChanged += (_, _) =>
        {
            if (syncing) return;
            if (compareWith.SelectedIndex == 3)
            {
                var path = ChooseLayout();
                if (path == null) { compareWith.SelectedIndex = 0; return; }
                try { var h = Engine.Load(path); (otherLayout, otherHive, otherName) = (h, engine.Calculate(h), h.Name); }
                catch (Exception ex) { Error("Could not open that hive.", ex); compareWith.SelectedIndex = 0; return; }
            }
            RefreshHeadline();
            RefreshResults();
        };
        var grid = Table([0, 0, 100], [0, 0]);
        grid.Dock = DockStyle.Top;
        foreach (var (i, (id, text)) in five.Prepend(("honeyPerCycle", perTrip)).Index())
        {
            text.Cursor = Cursors.Hand;
            text.Margin = new Padding(3, 3, 18, 3);
            text.Click += (_, _) => ShowNumber("metric:" + id);
            scenarioHelp.SetToolTip(text, "Click to see where the number comes from.");
            grid.Controls.Add(text, i % 3, i / 3);
        }
        facts = grid;
        return Stack((grid, 0), (Flow(Label("Compare with"), compareWith, notChecked, advancedCount), 0));
    }

    /// <summary>What changed since this hive, in a few words.</summary>
    private string Describe(HiveLayout old)
    {
        int[] slots = Enumerable.Range(0,50).Where(i => JsonSerializer.Serialize(old.Slots[i]) != JsonSerializer.Serialize(doc.Slots[i])).ToArray();
        if (old.SlotCount != doc.SlotCount) return $"{doc.SlotCount} slots";
        if (slots.Length > 1) return Together() ?? $"{slots.Length} slots";
        if (slots.Length == 1)
        {
            int i = slots[0];
            var a = old.Slots[i]; var b = doc.Slots[i];
            string slot = $"Slot {i+1} ";
            if (a.Bee != b.Bee) return slot + $"{a.Bee ?? "empty"} to {b.Bee ?? "empty"}";
            if (a.Gifted != b.Gifted) return slot + (b.Gifted ? "gifted" : "ungifted");
            if (a.Level != b.Level) return slot + $"level {b.Level}";
            if (a.Mutation != b.Mutation || a.MutationValue != b.MutationValue) return slot + MutationText(b.Mutation, b.MutationValue);
            return slot + (b.Beequip == null ? "without beequip" : ItemName(b.Beequip.Id));
        }
        foreach (var key in old.Gear.Keys.Union(doc.Gear.Keys))
            if (old.Gear.GetValueOrDefault(key) != doc.Gear.GetValueOrDefault(key))
                return Data.Gear.GetValueOrDefault(doc.Gear.GetValueOrDefault(key) ?? "")?.Name ?? Title(key) + " removed";
        if (JsonSerializer.Serialize(old.Amulets) != JsonSerializer.Serialize(doc.Amulets)) return "Amulet change";
        if (Honeyday.Get(old) != Honeyday.Get(doc)) return "Honeyday " + Honeyday.Names[(int)Honeyday.Get(doc)];
        foreach (var key in old.Buffs.Keys.Union(doc.Buffs.Keys))
            if (JsonSerializer.Serialize(old.Buffs.GetValueOrDefault(key)) != JsonSerializer.Serialize(doc.Buffs.GetValueOrDefault(key)))
                return Data.Buffs.GetValueOrDefault(key)?.Name ?? "Buffs";
        if (old.Scenario.Field != doc.Scenario.Field) return doc.Scenario.Field;
        if (old.Scenario.GatherMinutes != doc.Scenario.GatherMinutes) return $"Gather {doc.Scenario.GatherMinutes:G4} min";
        if (old.BeequipLimit != doc.BeequipLimit) return "Beequip slots";
        return "Hive settings";

        // One tool over many bees, such as "10 bees gifted".
        string? Together()
        {
            string bees = $"{slots.Length} bees ";
            var pairs = slots.Select(i => (Old: old.Slots[i], New: doc.Slots[i])).ToArray();
            if (pairs.All(p => p.New.Bee == null)) return bees + "removed";
            if (pairs.Any(p => p.Old.Bee != p.New.Bee)) return null;
            if (pairs.All(p => p.Old.Gifted != p.New.Gifted) && pairs.All(p => p.New.Gifted)) return bees + "gifted";
            if (pairs.All(p => p.Old.Gifted != p.New.Gifted) && pairs.All(p => !p.New.Gifted)) return bees + "not gifted";
            if (pairs.All(p => p.Old.Level != p.New.Level) && pairs.Select(p => p.New.Level).Distinct().Count() == 1) return bees + $"level {pairs[0].New.Level}";
            if (pairs.All(p => p.Old.Mutation != p.New.Mutation) && pairs.Select(p => p.New.Mutation).Distinct().Count() == 1)
                return bees + (engine.MutationName(pairs[0].New.Mutation) ?? "without mutation");
            return null;
        }
    }
    private void RefreshHeadline()
    {
        var reference = compareWith.SelectedIndex switch { 1 => saved, 2 => opened, 3 => "", _ => previous };
        baselineHive = compareWith.SelectedIndex == 3 ? otherLayout : reference.Length == 0 ? null : HiveHistory.Read(reference);
        baseline = compareWith.SelectedIndex == 3 ? otherHive : baselineHive == null ? null : engine.Calculate(baselineHive);
        var label = compareWith.SelectedIndex switch { 1 => "last saved", 2 => "opened version", 3 => otherName, _ => edit };
        double now = Honey(result), old = baseline == null ? 0 : Honey(baseline);
        bool known = EnoughBees && !NeedsBag && now > 0;
        string range = known ? $" (likely {Number(Metric("honeyLow"))} to {Number(Metric("honeyHigh"))})" : "";
        hourly.Text = !EnoughBees ? "Place bees to see honey" : NeedsBag ? "Choose a bag to see honey" : $"Honey per hour   {Number(now)}{range}";
        bool borrowed = doc.Scenario.OwnAdjustment == null && doc.Scenario.ActiveAdjustment().Field != null;
        borrowedAdjustment.Text = borrowed ? Tuning.Basis(doc.Scenario).TrimEnd('.') : "";
        borrowedAdjustment.Visible = borrowed;
        scenarioHelp.SetToolTip(hourly, known ? (borrowed ? Tuning.Basis(doc.Scenario) + " " : "") +
            result.Metrics.First(m => m.Id == "honeyLow").Explanation : "");
        lastEffect.Text = !known || baseline == null ? "" :
            Delta(now - old, "number") + (old > 0 ? " (" + Delta(now / old - 1, "%") + ")" : "") + (compareWith.SelectedIndex > 0 ? " compared with " : ": ") + label;
        scenarioHelp.SetToolTip(lastEffect, lastEffect.Text);
        string caution = Metric("outsideSample") > 0 ? result.Metrics.First(m => m.Id == "outsideSample").Explanation : "";
        perTrip.Text = $"Honey per trip: {Number(Metric("honeyPerCycle"))}" + (caution.Length > 0 ? ", less certain" : "");
        scenarioHelp.SetToolTip(perTrip, caution.Length > 0 ? caution : "Click to see where the number comes from.");
        bool full = Metric("fullChance") > .5;
        foreach (var (id, text) in five) text.Text = id switch
        {
            "grossRate" => "Pollen per second: " + Number(Metric(id)),
            "fill" => full ? $"Bag is full after {Metric("fullMinutes"):0.0} min" : $"Bag and balloon after a trip: {Math.Min(1, Metric(id)) * 100:0}% full",
            "convertMinutes" => $"Time at the hive to convert: {Metric(id):0.0} min",
            "bestGatherMinutes" when doc.Scenario.GoHomeWhenFull => $"Time in the field: {Metric("tripMinutes"):0.0} min",
            "bestGatherMinutes" => $"Best time in the field: {Metric(id):0.0} min",
            _ => "Bag size in this field: " + Number(Metric(id))
        };
        facts.Visible = known;
        notChecked.Text = !known || borrowed || Tuning.Checked(doc, Data) ? "" : Tuning.NotChecked.TrimEnd('.');
        notChecked.Visible = notChecked.Text.Length > 0;
        ShowUnfilled();
        int count = AdvancedChanges();
        advancedCount.Text = $"Advanced: {count} changed";
        advancedCount.Visible = count > 0;
        warningCount.Text = result.Warnings.Count == 1 ? "1 warning" : $"{result.Warnings.Count} warnings";
        warningCount.Visible = result.Warnings.Count > 0;
    }
    private bool EnoughBees => result.Bees.Count >= 5;
    private bool NeedsBag => EnoughBees && !doc.Gear.ContainsKey("bag");
    private double Metric(string id) => result.Metrics.FirstOrDefault(m => m.Id == id)?.Value ?? 0;
    private void ShowWarnings() => DetailsDialog("Warnings", result.Warnings.Count == 0 ? "No warnings." : string.Join("\r\n\r\n",result.Warnings.Select(ComboNames)));
    private void DetailsDialog(string title, string text)
    {
        using var d = Dialog(title,580,360);
        var body = Details();
        body.Text = ComboNames(text);
        var ok = Button("Close",d.Close);
        d.CancelButton = ok;
        d.Controls.Add(Stack((body,100),(Flow(ok),0)));
        d.ActiveControl = ok;
        ShowTool(d);
    }
    private static Control ScrollPage(Control child, int height = 0)
    {
        var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        child.Dock = DockStyle.Top;
        panel.Controls.Add(child);
        if (height > 0)
        {
            void Fit() => child.Height = Math.Max(panel.Px(height),panel.ClientSize.Height);
            panel.SizeChanged += (_,_) => Fit();
            Fit();
        }
        return panel;
    }
}
