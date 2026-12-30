using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly DataGridView buffs = Grid("?On", "Buff", "+Amount", "+% of time");
    private readonly DataGridView permanent = Grid("?On", "Permanent", "+Amount", "Effect");
    private readonly TextBox buffFilter = SearchBox("Find buff");
    private readonly TextBox buffDetails = Details(), permanentDetails = Details();
    private readonly ComboBox category = Pick(110), badges = Pick(120);
    private readonly CheckBox autoStacks = Check("Estimate from my bees");
    private readonly CheckBox beesmas = Check("Beesmas");
    private readonly Label seasonHint = Label("");
    private readonly ComboBox buffPreset = Pick(130, "Custom", "None", "Typical macro", "Everything maxed");
    private readonly Label stickerCount = Label("");
    private static bool Dedicated(string id) => id is "honeyday" or "honeyday_week" or "balloon_blessing" or "field_boost"
        or "sticker_stack_base" or "sticker_stack_max" or "cloud_boost" or "cloud_boost_gifted" or "festive_nymph_blessing"
        or "robo_party_blessing" or "cool_breeze" || id.EndsWith("_drive_bee") || id.EndsWith("_passive") || id.StartsWith("bloom_");
    private readonly CheckBox onlyOn = Check("Only what is on", true);
    private static bool IsPermanent(BuffDef b) => b.Category == "Permanent";
    /// <summary>Stays when a preset is chosen: progress of the player, not something switched on for an hour.</summary>
    private static bool Lasting(BuffDef b) => IsPermanent(b) || b.Id is "polar_power" or "tabby_love";
    private static bool Challenge(BuffDef b) => b.Category is "Retro Swarm Challenge" or "Robo Bear Challenge";

    private sealed record BuffInput(string Label, double Min, double? Max, string[]? Choices = null, bool Toggle = false);

    private BuffInput Input(BuffDef b)
    {
        if (b.Inputs.ValueKind == JsonValueKind.Object)
        {
            if (b.Inputs.TryGetProperty("select", out var select))
                return new("Tier", 0, select.GetArrayLength() - 1, select.Deserialize<string[]>());
            if (b.Inputs.TryGetProperty("slider", out var slider))
                return new(b.Inputs.TryGetProperty("label", out var label) ? label.ToString() : "Amount",
                    slider[0].GetDouble(), slider[1].GetDouble());
        }
        return b.Inputs.ToString() == "toggle" ? new("", 1, 1, Toggle: true) :
            new("Stacks", 0, result.BuffStates.GetValueOrDefault(b.Id)?.MaxStacks ?? b.MaxStacks);
    }

    private Control BuildBuffs()
    {
        SetupHoneyday();
        beesmas.CheckedChanged += (_, _) =>
        {
            if (syncing) return;
            Change(() => Beesmas.Set(doc, beesmas.Checked));
            Populate(buffs);
        };
        buffFilter.Dock = DockStyle.None;
        buffFilter.Width = 130;
        category.AccessibleName = "Kind";
        category.Options(Data.Buffs.Values.Where(b => !IsPermanent(b)).Select(b => b.Category).Distinct()
            .Select(s => new Option(s, s)), "", "All kinds");
        buffFilter.TextChanged += (_, _) => Populate(buffs);
        category.SelectedIndexChanged += (_, _) => Populate(buffs);
        onlyOn.CheckedChanged += (_, _) => Populate(buffs);
        SetupBuffGrid(buffs);
        autoStacks.CheckedChanged += (_, _) =>
        {
            if (syncing || buffs.CurrentRow?.Tag is not BuffDef b) return;
            Change(() =>
            {
                var option = doc.Buffs.GetValueOrDefault(b.Id) ?? new BuffChoice();
                option.Auto = autoStacks.Checked;
                buffPreset.SelectedIndex = 0;
                if (option.Auto) option.On = true;
                SetBuff(b, option);
            });
            Sync(() => RefreshBuffRows(buffs));
        };
        buffPreset.SelectionChangeCommitted += (_,_) => { if (buffPreset.SelectedIndex>0) PresetBuffs(buffPreset.SelectedIndex-1); };
        scenarioHelp.SetToolTip(autoStacks, "For the selected buff. Grey numbers are estimates, type a number to use your own.");
        return Group("Buffs", Stack((Flow(Label("Preset"), buffPreset, onlyOn), 0), (Flow(buffFilter, category), 0), (buffs, 100),
            (Flow(autoStacks, Button("Sticker Stack...", StickerStack), stickerCount, Button("Details...", () => DetailsDialog("Buff", buffDetails.Text))), 0)));
    }

    private Control BuildPermanent()
    {
        var badge = Data.Buffs.Values.FirstOrDefault(b => b.Id.StartsWith("badge_"));
        string[] levels = badge == null ? [] : Input(badge).Choices ?? [];
        badges.AccessibleName = "Badges, passes";
        badges.Items.AddRange(["As chosen", "None", .. levels.Skip(1).Select(l => "All " + l)]);
        badges.SelectedIndex = 0;
        badges.SelectionChangeCommitted += (_, _) =>
        {
            int tier = badges.SelectedIndex - 1;
            if (tier < 0) return;
            Change(() =>
            {
                foreach (var b in Data.Buffs.Values.Where(b => b.Id.StartsWith("badge_")))
                    doc.Buffs[b.Id] = new() { On = tier > 0, Amount = tier };
            });
            Populate(permanent);
        };
        SetupBuffGrid(permanent);
        var table = Table([0, 0, 0, 0], [0, 0]);
        table.Dock = DockStyle.Top;
        foreach (var (i, (color, box)) in drives.Index())
        {
            box.Width = 50;
            table.Controls.Add(Label(Title(color)), i % 2 * 2, i / 2);
            table.Controls.Add(box, i % 2 * 2 + 1, i / 2);
        }
        limit.Width = 46;
        return Group("Permanent", Stack((Label("Drives in Digital Bee"), 0), (table, 0), (driveBonus, 0), (Flow(Label("Beequips I can equip"), limit), 0),
            (Flow(Label("Badges, passes"), badges, Button("Choose...", Badges)), 0)), true);
    }
    private void Badges() => ShowKept("Badges and passes", 640, 560, () => (permanent, [Button("Details...", () => DetailsDialog("Permanent bonus", permanentDetails.Text))]));
    private void RefreshBadges()
    {
        var tiers = Data.Buffs.Keys.Where(id => id.StartsWith("badge_")).Select(id => doc.Buffs.GetValueOrDefault(id) is { On: true } b ? (int)b.Amount : 0).Distinct().ToArray();
        badges.SelectedIndex = tiers.Length == 1 && tiers[0] + 1 < badges.Items.Count ? tiers[0] + 1 : 0;
    }

    private void RefreshBuffs()
    {
        buffPreset.SelectedIndex = 0;
        Populate(buffs);
        Populate(permanent);
    }

    private static string BuffText(BuffDef b) => string.Join(", ", b.Effects.Select(e => e.Min.HasValue
        ? $"{Amount(e.Min.Value, e.Op)} to {Amount(e.Max ?? e.Min.Value, e.Op)} {e.Stat}" : Description(e)));

    private void SetupBuffGrid(DataGridView grid)
    {
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        grid.Columns[0].FillWeight = 30;
        grid.Columns[2].MinimumWidth = this.Px(grid == permanent ? 88 : 50);
        grid.Columns[0].MinimumWidth = this.Px(30);
        grid.Columns[1].FillWeight = 150;
        grid.Columns[2].FillWeight = grid == permanent ? 100 : 55;
        if (grid == buffs) { grid.Columns[3].FillWeight = 62; grid.Columns[3].MinimumWidth = this.Px(68); }
        if (grid == permanent) grid.Columns[3].FillWeight = 210;
        grid.SelectionChanged += (_, _) => ShowBuff(grid);
        grid.CellValueChanged += (_, e) =>
        {
            if (syncing || e.RowIndex < 0 || grid.Rows[e.RowIndex].Tag is not BuffDef b) return;
            var row = grid.Rows[e.RowIndex];
            var input = Input(b);
            var val = row.Cells[e.ColumnIndex].Value;
            var choice = doc.Buffs.TryGetValue(b.Id, out var existing) ? Clone(existing) : new BuffChoice();
            switch (e.ColumnIndex)
            {
                case 0:
                    choice.On = val is true;
                    if (choice.On && existing == null && HoneyModel.SupportsAuto(b.Id)) choice.Auto = true;
                    if (choice.On && choice.Amount <= 0) choice.Amount = Math.Max(1, input.Min);
                    break;
                case 2:
                    choice.Auto = false;
                    if (input.Choices != null) choice.Amount = Math.Max(0, Array.IndexOf(input.Choices, val?.ToString()));
                    else if (Parse(val, out var amount))
                    {
                        choice.Amount = Math.Clamp(amount, input.Min, input.Max ?? double.MaxValue);
                        if (input.Label == "Stacks") choice.Amount = Math.Round(choice.Amount);
                    }
                    choice.On = choice.Amount > 0;
                    break;
                case 3 when grid == buffs:
                    choice.Auto = false;
                    if (Parse(val, out var percent)) choice.Uptime = Math.Clamp(percent / 100, 0, 1);
                    break;
                default: return;
            }
            Change(() => SetBuff(b, choice));
            if (grid == buffs) buffPreset.SelectedIndex = 0;
            Sync(() => RefreshBuffRows(grid));
            if (b.Id.EndsWith("_drive_bee")) Sync(RefreshDrives);
            if (grid == buffs && onlyOn.Checked && !choice.On) BeginInvoke(() => Populate(buffs));
            ShowBuff(grid);
        };
    }

    private void ShowBuff(DataGridView grid)
    {
        var details = grid == buffs ? buffDetails : permanentDetails;
        if (grid == buffs) autoStacks.Enabled = grid.CurrentRow?.Tag is BuffDef def && HoneyModel.SupportsAuto(def.Id);
        if (grid.CurrentRow?.Tag is not BuffDef b) { details.Clear(); return; }
        if (grid == buffs) Sync(() => autoStacks.Checked = result.BuffStates.GetValueOrDefault(b.Id)?.Auto == true);
        var input = Input(b);
        string range = input.Toggle || input.Choices != null ? "" :
            $"   {input.Label} ({Number(input.Min)} to {(input.Max is double max ? Number(max) : "no limit")})";
        var state = result.BuffStates.GetValueOrDefault(b.Id);
        details.Text = ComboNames(string.Join("\r\n", new[] { b.Name + range,
                state?.Auto == true ? $"Estimated: {Number(state.Amount)} stacks, active {Value(state.Uptime, "%")} of the time" : "",
                BuffText(b), b.Description, state?.Note }
            .Concat(b.ComboModifiers).Where(s => !string.IsNullOrWhiteSpace(s))));
    }

    private string ComboNames(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\bHC\d+\b",
        m => Data.Combos.GetValueOrDefault(m.Value)?.Name ?? m.Value);

    private bool BuffOn(string id) => doc.Buffs.GetValueOrDefault(id)?.On ??
        result.BuffStates.GetValueOrDefault(id)?.Auto == true; // added by a bee, such as Tabby Blessing or Mother Bear Morph

    private void Populate(DataGridView grid)
    {
        bool fixedBuff = grid == permanent;
        var current = (grid.CurrentRow?.Tag as BuffDef)?.Id;
        int top = grid.FirstDisplayedScrollingRowIndex;
        Sync(() =>
        {
            grid.SuspendLayout();
            grid.Rows.Clear();
            var options = Data.Buffs.Values.Where(b => IsPermanent(b) == fixedBuff && !Dedicated(b.Id) && b.Id != "x2_ticket_chance").OrderByDescending(b => b.Id.StartsWith("x2_")).AsEnumerable();
            if (!fixedBuff)
            {
                string query = buffFilter.Text.Trim();
                options = options.Where(b => (category.Id() == "" || category.Id() == b.Category) &&
                    (!onlyOn.Checked || query.Length > 0 || BuffOn(b.Id) && result.BuffStates.GetValueOrDefault(b.Id) is not { Auto: true, Amount: 0 }) &&
                    (query.Length == 0 || (b.Name + " " + BuffText(b)).Contains(query, StringComparison.CurrentCultureIgnoreCase)));
            }
            int selected = -1;
            foreach (var group in options.GroupBy(b => fixedBuff ? "Permanent" : b.Category).OrderBy(g => g.Key == "Token buffs"))
            {
                if (!fixedBuff && category.Id() == "")
                {
                    int r = grid.Rows.Add();
                    var heading = grid.Rows[r];
                    heading.ReadOnly = true;
                    heading.DefaultCellStyle.BackColor = SystemColors.Control;
                    heading.Cells[0] = new DataGridViewTextBoxCell();
                    heading.Cells[1].Value = group.Key;
                    heading.Cells[1].ToolTipText = group.Key;
                }
                foreach (var b in group.OrderByDescending(b => b.Id == "field_boost" ||
                    b.Category == "Field" && b.Name.StartsWith(doc.Scenario.Field, StringComparison.OrdinalIgnoreCase)))
                {
                    var input = Input(b);
                    var row = grid.Rows[grid.Rows.Add()];
                    row.Tag = b;
                    row.Cells[1].Value = b.Name.Replace(" (gamepass / voucher)", "").Replace(" (old gamepass)", "");
                    if (input.Choices != null)
                    {
                        var combo = new DataGridViewComboBoxCell { DisplayStyleForCurrentCellOnly = true };
                        combo.Items.AddRange(input.Choices);
                        row.Cells[2] = combo;
                    }
                    row.Cells[2].ReadOnly = input.Toggle;
                    row.Cells[2].ToolTipText = input.Label;
                    string effect = ComboNames(BuffText(b)).Replace("{Field}", doc.Scenario.Field);
                    if (fixedBuff) (row.Cells[3].Value, row.Cells[3].ToolTipText) = (effect, effect);
                    row.Cells[1].ToolTipText = b.Name + "\n" + effect;
                    if (current == b.Id || selected < 0) selected = row.Index;
                }
            }
            RefreshBuffRows(grid);
            if (selected >= 0) grid.CurrentCell = grid[1, selected];
            if (top >= 0 && top < grid.Rows.Count && grid.IsHandleCreated)
                grid.FirstDisplayedScrollingRowIndex = top;
            grid.ResumeLayout();
        });
        ShowBuff(grid);
    }

    private void RefreshEstimates()
    {
        Sync(() =>
        {
            var buff = doc.Buffs.GetValueOrDefault("balloon_blessing");
            blessing.Value = buff?.On == true ? (decimal)Math.Clamp(buff.Amount, 0, 100) : 0;
            boostWarning.Visible = doc.Scenario.BalloonFieldBoostFactor == 1 &&
                result.BuffStates.GetValueOrDefault("field_boost")?.Active == true;
            beesmas.Checked = Beesmas.IsOn(doc);
            RefreshBadges();
            RefreshHoneyday();
            stickerCount.Text = BuffOn("sticker_stack_max") ? "All stickers" : $"{doc.Stickers.Count} chosen";
            driveBonus.Text = HoneyModel.AllDrivesInstalled(doc) ? (doc.Slots.Take(doc.SlotCount).Any(s=>s.Bee=="Digital") ?
                "All installed, bonus active" : "Add Digital Bee for the bonus") : "";
            driveBonus.Visible = driveBonus.Text.Length > 0;
            if (doc.Scenario.OtherMinutes == null && Metric("cycleMinutes") > 0)
                otherMinutes.Value = (decimal)Math.Clamp(60 * (1 - (Metric("tripMinutes") + Metric("convertMinutes")) / Metric("cycleMinutes")), 0, 59.99);
            bestMinutes.Text = doc.Scenario.GoHomeWhenFull
                ? $"actual {result.Metrics.FirstOrDefault(m=>m.Id=="tripMinutes")?.Value:0.#} min"
                : $"best {result.Metrics.FirstOrDefault(m=>m.Id=="bestGatherMinutes")?.Value:0.#}";
            alt.Checked = doc.Scenario.PollinationFactor >= 1;
        });
        if (buffs.IsCurrentCellInEditMode && buffs.CurrentCell is DataGridViewTextBoxCell { ReadOnly: false }) return;
        Sync(() =>
        {
            foreach (DataGridViewRow row in buffs.Rows)
            {
                if (row.Tag is not BuffDef b) continue;
                if (!doc.Buffs.ContainsKey(b.Id)) row.Cells[0].Value = BuffOn(b.Id);
                if (!BuffOn(b.Id) ||
                    result.BuffStates.GetValueOrDefault(b.Id) is not { Auto: true } state) continue;
                row.Cells[2].Value = Number(state.Amount);
                row.Cells[3].Value = Number(state.Uptime * 100);
            }
        });
    }

    private void RefreshBuffRows(DataGridView grid)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is not BuffDef b) continue;
            var input = Input(b);
            var choice = doc.Buffs.GetValueOrDefault(b.Id);
            row.Cells[0].Value = BuffOn(b.Id);
            if (grid == buffs) foreach (int i in new[]{2,3})
                row.Cells[i].Style.ForeColor = choice?.Auto == true ? SystemColors.GrayText : SystemColors.WindowText;
            if (grid == buffs && BuffOn(b.Id) && result.BuffStates.GetValueOrDefault(b.Id) is { Auto: true } estimate)
            {
                row.Cells[2].Value = Number(estimate.Amount);
                row.Cells[3].Value = Number(estimate.Uptime * 100);
                continue;
            }
            row.Cells[2].Value = input.Toggle ? "" : input.Choices != null ?
                input.Choices[Math.Clamp((int)(choice?.Amount ?? 0), 0, input.Choices.Length - 1)] :
                (choice?.Amount ?? Math.Max(1, input.Min)).ToString("0.####");
            if (grid == buffs) row.Cells[3].Value = Number((choice?.Uptime ?? 1) * 100);
        }
    }

    private void SetBuff(BuffDef b, BuffChoice choice)
    {
        doc.Buffs[b.Id] = choice;
        if (!choice.On) return;
        foreach (string other in b.ExclusiveWith)
            if (doc.Buffs.TryGetValue(other, out var conflict)) conflict.On = false;
        if (b.Id == "sticker_stack_max") doc.Stickers.Clear();
    }

    private void PresetBuffs(int mode)
    {
        Change(() =>
        {
            foreach (var b in Data.Buffs.Values.Where(b => !Lasting(b) && !Dedicated(b.Id)))
            {
                if (mode != 2 || Challenge(b) && b.Category != category.Id())
                {
                    doc.Buffs.Remove(b.Id);
                    continue;
                }
                var input = Input(b);
                SetBuff(b, new() { Amount = input.Max ?? Math.Max(1, input.Min) });
            }
            if (mode != 1) return;
            foreach (var b in Data.Buffs.Values)
            {
                if (Dedicated(b.Id) || Lasting(b)) continue;
                bool automatic = HoneyModel.SupportsAuto(b.Id);
                // Bubble Bloat belongs to blue hives.
                if (b.Id == "bubble_bloat" && MainColour(doc) == "Red") continue;
                if (!automatic && b.Id is not ("comforting_nectar" or "motivating_nectar" or "satisfying_nectar" or "bubble_bloat"))
                    continue;
                SetBuff(b, new() { Amount = Input(b).Max ?? 1, Auto = automatic });
            }
        });
        Populate(buffs);
    }

    private void StickerStack()
    {
        using var dialog = Dialog("Sticker Stack", 495, 530);
        var search = SearchBox("Find sticker or effect");
        var items = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
        var maximum = Check("I have all stickers", doc.Buffs.GetValueOrDefault("sticker_stack_max")?.On == true);
        var chosen = doc.Stickers.ToHashSet();
        var countLabel = Label($"{chosen.Count} selected");
        bool filling = false;
        void Filter()
        {
            filling = true;
            items.BeginUpdate();
            items.Items.Clear();
            foreach (var s in Data.Stickers.Values)
            {
                string line = $"{s.Name}   {string.Join(", ", s.Effects.Select(Description))}";
                if (line.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase))
                    items.Items.Add(new Option(s.Id, line), chosen.Contains(s.Id));
            }
            items.Enabled = !maximum.Checked;
            items.EndUpdate();
            filling = false;
        }
        items.ItemCheck += (_, e) =>
        {
            if (filling) return;
            string key = ((Option)items.Items[e.Index]!).Id;
            if (e.NewValue == CheckState.Checked) chosen.Add(key); else chosen.Remove(key);
            countLabel.Text = $"{chosen.Count} selected";
        };
        search.TextChanged += (_, _) => Filter();
        maximum.CheckedChanged += (_, _) => Filter();
        Filter();
        var ok = Button("OK", () => dialog.DialogResult = DialogResult.OK);
        var cancel = Button("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        dialog.Controls.Add(Stack((search, 0), (items, 100), (Flow(maximum, countLabel, ok, cancel), 0)));
        if (ShowTool(dialog) != DialogResult.OK) return;
        Change(() =>
        {
            buffPreset.SelectedIndex = 0;
            doc.Stickers = maximum.Checked ? [] : chosen.ToList();
            doc.Buffs["sticker_stack_max"] = new() { On = maximum.Checked };
            doc.Buffs["sticker_stack_base"] = new() { On = !maximum.Checked && chosen.Count > 0 };
        });
        Populate(buffs);
    }
}
