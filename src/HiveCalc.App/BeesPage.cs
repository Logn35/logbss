using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>The bee list, the tools above the hive and placing bees.</summary>
internal sealed partial class MainWindow
{
    private enum Tool { Select, Gifted, Mutation, Erase }
    private readonly BeeList beeList = new() { AccessibleName = "Bees", Dock = DockStyle.Fill };
    private readonly TextBox beeSearch = SearchBox("Find bee or ability");
    private readonly ComboBox beeColour = Pick(92, "All colors", "Blue", "Red", "Colorless"),
        beeRarity = Pick(92, "All rarities", "Common", "Rare", "Epic", "Legendary", "Mythic", "Event"), beeOrder = Pick(92, "By rarity", "By name", "Best first");
    private readonly CheckBox placeGifted = Check("Gifted");
    private readonly NumericUpDown placeLevel = Numeric(1, 25);
    private readonly Label beeNoteFor = Label("");
    private readonly NumericUpDown unlocked = Numeric(25, 50);
    private readonly ToolStripButton selectTool = new("Select"), giftedTool = new("Gifted"), eraseTool = new("Erase");
    private readonly ToolStripDropDownButton mutationTool = new("Mutation");
    private readonly Dictionary<string, Preview> beeChoices = [];
    private readonly Dictionary<(string, int), Bitmap> faces = [];
    private ToolStrip toolBar = null!;
    private ToolStripItem toolSplit = null!;
    private HiveCanvas painter = null!;
    private Control beeArea = null!;
    private Tool tool;
    private string? brush, painting;
    private bool gifting;
    private string BrushName => brush == null ? "no mutation" : Mutations.First(m => m.Id == brush).Name;
    private static bool Unique(BeeDef b) => b.EventUnique || b.Rarity == "Event";
    private string ShortName(string id) => engine.BeeName(id).Replace(" Bee", "");
    private string ItemName(string id) => Data.Beequips.GetValueOrDefault(id)?.Name ?? id + " (unknown)";

    private Control BuildHive()
    {
        painter = new HiveCanvas(engine, true);
        var bar = toolBar = new ToolStrip { AutoSize = false, Height = 26, GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Fill, CanOverflow = false, AccessibleName = "Tools" };
        foreach (var button in new ToolStripItem[] { selectTool, giftedTool, mutationTool, eraseTool }) (button.DisplayStyle, button.Padding) = (ToolStripItemDisplayStyle.Text, new Padding(2, 0, 2, 0));
        selectTool.Click += (_, _) => { StopPlacing(); SetTool(Tool.Select); };
        giftedTool.Click += (_, _) => SetTool(Tool.Gifted);
        eraseTool.Click += (_, _) => SetTool(Tool.Erase);
        mutationTool.DropDownItems.AddRange(MutationItems(id => { brush = id; SetTool(Tool.Mutation); }));
        (selectTool.ToolTipText, giftedTool.ToolTipText) = ("Select bees. Drag or Ctrl+click to select more. (V)", "Click bees to toggle gifted. (G)");
        (mutationTool.ToolTipText, eraseTool.ToolTipText) = ("Choose a mutation, then click bees. (M)", "Click bees to remove them. (E)");
        var all = new ToolStripDropDownButton("All bees") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        all.DropDownItems.AddRange([Item("Make all gifted", () => GiftAll(true)), Item("Make all ungifted", () => GiftAll(false)), Item("Set all levels...", LevelAll), Item("Remove all", RemoveAll)]);
        unlocked.AccessibleName = "Slots";
        unlocked.Width = 46;
        scenarioHelp.SetToolTip(unlocked, "Unlocked hive slots.");
        bar.Items.AddRange([selectTool, giftedTool, mutationTool, eraseTool, new ToolStripSeparator(), all, new ToolStripLabel("Slots"), new ToolStripControlHost(unlocked)]);
        toolSplit = bar.Items[4];
        SetTool(Tool.Select);
        unlocked.ValueChanged += (_, _) => Change(() => doc.SlotCount = (int)unlocked.Value, true);

        hive.SelectionChanged = () =>
        {
            Sync(RefreshBee);
            QueueChoices();
            hive.AccessibleName = hive.Text = $"Hive, slot {hive.CursorIndex + 1}, {doc.Slots[hive.CursorIndex].Bee ?? "empty"}, level {doc.Slots[hive.CursorIndex].Level}";
            UpdateStatus();
        };
        hive.MoveSlot = (from, to, copy) => Change(() =>
        {
            if (copy && doc.Slots[from].Bee is { } id && Data.Bees.TryGetValue(id, out var kind) && Unique(kind)) { status.Text = $"Only one {ShortName(id)} is allowed."; return; }
            if (copy) doc.Slots[to] = Clone(doc.Slots[from]);
            else (doc.Slots[from], doc.Slots[to]) = (doc.Slots[to], doc.Slots[from]);
        }, true);
        hive.Assign = (i, id) => { if (BeeReason(doc, [i], id) is { } why) status.Text = why; else Change(() => PutBee(doc, [i], id), true); };
        hive.Stroke = Work;
        hive.Done = () =>
        {
            Change(() => { }, true);
            if (painting != null && BeeReason(doc, [hive.CursorIndex], painting) != null) StopPlacing();
        };
        hive.SlotHover = i => { hovered = i; if (painting != null) ShowGhost(); };
        hive.ComboPoint = PointCombo;
        hive.PutCombo = PlaceHover;
        hive.Tooltip = i =>
        {
            if (painting != null) return "";
            var slot = doc.Slots[i];
            if (slot.Bee == null) return $"Slot {i + 1} (empty)";
            return $"Slot {i + 1}   {engine.BeeName(slot.Bee)}{(Data.Bees.ContainsKey(slot.Bee) ? "" : " (unknown, not included)")}   Level {slot.Level}\n" +
                (slot.Mutation == null ? "No mutation" : "Mutation: " + MutationText(slot.Mutation, slot.MutationValue)) + (slot.Beequip is { } item ? "\nBeequip: " + ItemName(item.Id) : "") +
                (hive.ComboAt(i) is string code && Data.Combos.TryGetValue(code, out var combo) ? "\nCombo: " + combo.Name : "");
        };
        hive.ContextMenuStrip = BuildContextMenu();
        LinkCombos();
        var panel = Stack((bar, 0), (hive, 100));
        panel.Dock = DockStyle.None;
        return panel;
    }

    /// <summary>With little room the tools stand in two rows, so the hive keeps the width its height asks for.</summary>
    private void FitTools()
    {
        toolSplit.Visible = !small;
        toolBar.LayoutStyle = small ? ToolStripLayoutStyle.Flow : ToolStripLayoutStyle.HorizontalStackWithOverflow;
        if (toolBar.LayoutSettings is FlowLayoutSettings flow) flow.SetFlowBreak(toolBar.Items[5], true); // "Slots" stays with its number.
        toolBar.Height = this.Px(small ? 52 : 26);
    }

    private void SetTool(Tool next)
    {
        if (next != Tool.Select && painting != null) StopPlacing();
        if (next != Tool.Select && hive.Fixed) StopCombo();
        tool = next;
        hive.Painting = next != Tool.Select || painting != null;
        (selectTool.Checked, giftedTool.Checked, eraseTool.Checked) = (next == Tool.Select && painting == null, next == Tool.Gifted, next == Tool.Erase);
        mutationTool.Text = next == Tool.Mutation ? "Mutation: " + (brush == null ? "None" : BrushName) : "Mutation";
        if (current.Length > 0) UpdateStatus();
    }

    /// <summary>One slot of a stroke. The hive changes at once, the Undo step comes when the mouse is up.</summary>
    private void Work(int i, bool first)
    {
        var slot = doc.Slots[i];
        if (painting != null)
        {
            if (BeeReason(doc, [i], painting) != null) return;
            PutBee(doc, [i], painting);
            Sync(() => hive.SelectCells([i], i));
        }
        else if (slot.Bee == null) return;
        else if (tool == Tool.Gifted)
        {
            if (first || !hive.Capture) gifting = !slot.Gifted;
            HiveEdits.Gift(doc, [i], gifting);
        }
        else if (tool == Tool.Mutation) HiveEdits.Mutate(doc, Data, [i], brush);
        else if (tool == Tool.Erase) HiveEdits.Remove(doc, [i]);
        hive.Bind(doc);
    }

    private Arranged BuildBees()
    {
        beeList.Picture = Face;
        beeList.Remark = id =>
        {
            if (doc.Slots[hive.CursorIndex].Bee == id && hive.Selected.Count == 1) return ("Current", false);
            return beeChoices.GetValueOrDefault(id) is not { } p ? ("", BeeReason(doc, [.. Selection], id) != null) :
                p.Reason.Length > 0 ? ("In hive", true) : (double.IsNaN(p.Fraction) || !EnoughBees ? "" : Diff(p.Fraction), false);
        };
        foreach (var bee in Data.Bees.Values)
            beeRows[bee.Id] = new(bee.Id, bee.Name.Replace(" Bee", ""), $"{bee.Name}   {Plain(bee.Color)}, {bee.Rarity.ToLowerInvariant()}" + string.Concat(bee.GiftedEffects.Select(e => "\nGifted: " + Description(e))));
        beeSearch.Dock = DockStyle.None;
        beeSearch.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        beeSearch.TextChanged += (_, _) => FilterBees();
        foreach (var box in new[] { beeColour, beeRarity, beeOrder })
        {
            box.AccessibleName = box.Text;
            box.SelectedIndexChanged += (_, _) => { if (!syncing) FilterBees(); };
        }
        placeLevel.Width = 46;
        placeLevel.AccessibleName = "Level";
        scenarioHelp.SetToolTip(placeGifted, "Applies to the bees you place next.");
        scenarioHelp.SetToolTip(placeLevel, "Applies to the bees you place next.");
        placeGifted.CheckedChanged += (_, _) => PlaceAsChanged();
        placeLevel.ValueChanged += (_, _) => PlaceAsChanged();
        beeNoteFor.Margin = new Padding(3, 3, 3, 4);
        beeList.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && beeList.At(e.Location) is { } id && putAt + 600 <= Environment.TickCount64) StartPlacing(id);
        };
        beeList.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || beeList.At(e.Location) is not { } id || putAt + 600 > Environment.TickCount64) return;
            putAt = Environment.TickCount64;
            PutSelected(id);
        };
        beeList.KeyDown += (_, e) =>
        {
            if (beeList.Chosen is not { } id) return;
            if (e.KeyCode == Keys.Enter) PutSelected(id);
            else if (e.KeyCode == Keys.Space) StartPlacing(id);
            else return;
            e.Handled = e.SuppressKeyPress = true;
        };
        beeList.Dragged = id =>
        {
            StopPlacing();
            var data = new DataObject();
            data.SetData(HiveCanvas.PaletteFormat, id);
            beeList.DoDragDrop(data, DragDropEffects.Copy);
        };
        var level = Label("Level");
        level.Margin = new Padding(8, 3, 3, 3);
        beeArea = Stack((beeSearch, 0), (Flow(beeColour, beeRarity, beeOrder), 0), (Flow(Label("Place as"), placeGifted, level, placeLevel), 0), (beeNoteFor, 0), (beeList, 100));
        slotGroup = BuildSlot();
        placingGroup = BuildPlacing();
        statsArea = BuildMyStats();
        var page = new Arranged(ArrangeBees) { Dock = DockStyle.Fill };
        page.Controls.AddRange([beeArea, slotGroup, placingGroup, statsArea]);
        FilterBees();
        return page;
    }

    private readonly Dictionary<string, BeeList.Row> beeRows = [];
    private long putAt = -1000;
    private int hovered = -1;
    private Control slotGroup = null!, placingGroup = null!, statsArea = null!;
    private static string Plain(string colour) => colour == "Colorless" ? "colorless" : colour.ToLowerInvariant();

    private void ArrangeBees(Arranged page)
    {
        int width = page.ClientSize.Width, height = page.ClientSize.Height;
        int list = this.Px(small ? 262 : 300), x = list + this.Px(2), right = Math.Min(width - x, this.Px(640)), least = this.Px(134);
        (slotGroup.Visible, placingGroup.Visible) = (painting == null, painting != null);
        beeArea.SetBounds(0, 0, list, height);
        int top = painting != null ? placingGroup.GetPreferredSize(new(right, 0)).Height : SlotHeight(right, height - least);
        slotGroup.SetBounds(x, 0, right, top);
        placingGroup.SetBounds(x, 0, right, top);
        statsArea.SetBounds(x, top + 4, right, height - top - 4);
    }

    /// <summary>New bees are like most bees of this hive.</summary>
    private void GuessPlaceAs()
    {
        var bees = doc.Slots.Take(doc.SlotCount).Where(s => s.Bee != null).ToArray();
        placeGifted.Checked = bees.Count(s => s.Gifted) * 2 > bees.Length;
        placeLevel.Value = Math.Clamp((bees.Length > 0 ? bees : doc.Slots).CountBy(s => s.Level).MaxBy(c => c.Value).Key, 1, 25);
    }
    private void PlaceAsChanged()
    {
        if (syncing) return;
        beeList.Invalidate();
        ForgetCombos();
        RefreshCombos();
        QueueChoices();
        if (painting != null) UpdatePlacing();
    }

    /// <summary>The face on a square in the colour of its rarity.</summary>
    private Image Face(string id, int size)
    {
        if (faces.TryGetValue((id, size), out var known)) return known;
        var picture = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.Clear(HiveCanvas.Rarity(engine.Rarity(id)));
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        if (HiveLook.FaceOf(id, Data) is { } face)
        {
            float scale = 1f * size / face.Image.Width;
            g.DrawImage(face.Image, size / 2f - face.Middle.X * scale, size / 2f - face.Middle.Y * scale, face.Image.Width * scale, face.Image.Height * scale);
        }
        return faces[(id, size)] = picture;
    }

    private void FilterBees()
    {
        string query = beeSearch.Text.Trim(), colour = beeColour.SelectedIndex == 3 ? "Colorless" : beeColour.Text;
        bool Fits(BeeDef b) => (beeColour.SelectedIndex == 0 || b.Color == colour) && (beeRarity.SelectedIndex == 0 || b.Rarity == beeRarity.Text) &&
            (query.Length == 0 || $"{b.Name} {string.Join(" ", b.Tokens.Concat(b.GiftedTokens))} {string.Join(" ", b.Passives.Select(p => p.Name))} {string.Join(" ", b.GiftedEffects.Select(Description))}"
                .Contains(query, StringComparison.CurrentCultureIgnoreCase));
        double Rank(BeeDef b) => beeOrder.SelectedIndex switch
        {
            0 => Array.IndexOf(["Common", "Rare", "Epic", "Legendary", "Mythic", "Event"], b.Rarity),
            1 => 0,
            _ when doc.Slots[hive.CursorIndex].Bee == b.Id && hive.Selected.Count == 1 => -1000,
            _ => beeChoices.GetValueOrDefault(b.Id) is { Reason: "" } p && !double.IsNaN(p.Fraction) ? -p.Fraction : 1000
        };
        var order = Data.Bees.Values.Where(Fits).OrderBy(Rank).ThenBy(b => b.Name).Select(b => b.Id).ToArray();
        if (beeList.Shown.SequenceEqual(order)) { beeList.Invalidate(); return; }
        beeList.Show(order.Select(id => beeRows[id]));
    }

    /// <summary>Which slot the honey under the bees is for.</summary>
    private void NameSlots()
    {
        string where = hive.Selected.Count == 1 ? $"slot {hive.CursorIndex + 1}" : $"{hive.Selected.Count} slots";
        beeNoteFor.Text = "Honey change when placed in " + (hive.Selected.Count == 1 ? where : "these " + where);
    }

    private void PutBee(HiveLayout h, int[] slots, string id) => HiveEdits.Place(h, Data, slots, id, placeGifted.Checked, (int)placeLevel.Value);
    private string? BeeReason(HiveLayout h, int[] slots, string id)
    {
        if (!Data.Bees.TryGetValue(id, out var kind) || !Unique(kind)) return null;
        int at = Array.FindIndex(h.Slots, 0, h.SlotCount, s => s.Bee == id);
        return at >= 0 && !slots.Contains(at) ? $"Only one is allowed. It is already in slot {at + 1}." : slots.Length > 1 ? $"Only one {ShortName(id)} is allowed." : null;
    }

    private void PutSelected(string id)
    {
        int[] slots = [.. Selection];
        StopPlacing();
        if (BeeReason(doc, slots, id) is { } why) { status.Text = why; return; }
        Change(() => PutBee(doc, slots, id), true);
    }

    private void StartPlacing(string id)
    {
        int[] anywhere = [.. Enumerable.Range(0, doc.SlotCount)];
        if (BeeReason(doc, Data.Bees.TryGetValue(id, out var kind) && Unique(kind) ? [hive.CursorIndex] : anywhere, id) is { } why) { StopPlacing(); status.Text = why; return; }
        tool = Tool.Select;
        painting = id;
        SetTool(Tool.Select);
        beeList.Choose(id);
        UpdatePlacing();
    }

    private void StopPlacing()
    {
        if (painting == null) return;
        painting = null;
        SetTool(Tool.Select);
        beeList.Choose(null);
        hive.Preview(null);
        Highlight();
        beesPage.PerformLayout();
    }

    private void PlaceMore()
    {
        if (Occupied.FirstOrDefault() is not { } like) return;
        tabs.SelectedIndex = BeesTab;
        Sync(() => (placeGifted.Checked, placeLevel.Value) = (like.Gifted, Math.Clamp(like.Level, 1, 25)));
        beeList.Invalidate();
        if (Data.Bees.TryGetValue(like.Bee!, out var kind) && Unique(kind)) { status.Text = $"Only one {ShortName(like.Bee!)} is allowed."; return; }
        StartPlacing(like.Bee!);
    }

    private void BestBee()
    {
        tabs.SelectedIndex = BeesTab;
        StopPlacing();
        beeOrder.SelectedIndex = 2;
        beeList.Focus();
    }

    private readonly Label placingKind = Label(""), placingBonus = Label(""), placingTokens = Label(""), placingCount = Label(""), placingSlot = Label(""), placingHoney = Label("");
    private readonly Button putHere = Button("Place in slot 1", () => { });
    private Control BuildPlacing()
    {
        var facts = Table([0, 100], new float[5]);
        facts.Dock = DockStyle.Top;
        foreach (var (row, (name, value)) in new[] { (Label("Type"), placingKind), (Label("Gifted bonus"), placingBonus), (Label("Tokens"), placingTokens), (Label("In hive"), placingCount), (placingSlot, placingHoney) }.Index())
        {
            name.Margin = value.Margin = new Padding(3, 3, 6, 4);
            name.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            facts.Controls.Add(name, 0, row);
            facts.Controls.Add(value, 1, row);
        }
        putHere.Click += (_, _) => { if (painting is { } id) PutSelected(id); };
        var content = Stack((facts, 0), (Flow(putHere, Button("Cancel", StopPlacing), Button("Details...", () => { if (painting is { } id) DetailsDialog(engine.BeeName(id), BeeText(id, placeGifted.Checked, null)); })), 0));
        var group = Group("Placing", content, true);
        group.Dock = DockStyle.None;
        group.SizeChanged += (_, _) =>
        {
            foreach (var value in new[] { placingBonus, placingTokens, placingHoney }) value.MaximumSize = new Size(Math.Max(80, group.Width - this.Px(112)), 0);
        };
        return group;
    }

    private void UpdatePlacing()
    {
        if (painting is not { } id || !Data.Bees.TryGetValue(id, out var bee)) return;
        placingGroup.Text = $"Placing {(placeGifted.Checked ? "gifted " : "")}{bee.Name}, level {placeLevel.Value}";
        placingKind.Text = $"{bee.Rarity}, {Plain(bee.Color)}";
        placingBonus.Text = string.Join(", ", bee.GiftedEffects.Select(Description));
        placingTokens.Text = string.Join(", ", bee.Tokens.Concat(placeGifted.Checked ? bee.GiftedTokens : []).Distinct());
        placingCount.Text = doc.Slots.Take(doc.SlotCount).Count(s => s.Bee == id).ToString();
        ShowGhost();
        beesPage.PerformLayout();
    }

    /// <summary>The bee as it would stand in the slot under the mouse, else in the selected one, with what that brings.</summary>
    private void ShowGhost()
    {
        if (painting is not { } id || hive.Capture) return;
        int[] slots = hovered >= 0 && hovered < doc.SlotCount ? [hovered] : [.. Selection];
        string where = slots.Length == 1 ? $"slot {slots[0] + 1}" : $"{slots.Length} slots";
        placingSlot.Text = "In " + where;
        int selected = hive.Selected.Count;
        putHere.Text = selected == 1 ? $"Place in slot {hive.CursorIndex + 1}" : $"Place in {selected} slots";
        placingCount.Text = doc.Slots.Take(doc.SlotCount).Count(s => s.Bee == id).ToString();
        if (BeeReason(doc, slots, id) is { } why) { hive.Preview(null); status.Text = placingHoney.Text = why; return; }
        var other = LayoutStore.Clone(doc);
        PutBee(other, slots, id);
        hive.Preview(other, hovered >= 0 ? slots : null);
        var (honey, combos) = HoneyAnalysis.Quick(other, Data);
        double now = Honey(result);
        string[] had = [.. result.Combos.Where(c => c.IsActive).Select(c => c.Code)], has = [.. combos.Select(c => c.Code)];
        string Names(IEnumerable<string> codes) => string.Join(", ", codes.Select(c => Data.Combos[c].Name));
        string effect = (now > 0 && !calculating ? Diff(honey / now - 1) : "") + (had.Except(has).Any() ? ", breaks " + Names(had.Except(has)) : "") + (has.Except(had).Any() ? ", completes " + Names(has.Except(had)) : "");
        placingHoney.Text = effect.Length == 0 ? "" : now > 0 && !calculating ? effect.Insert(effect.IndexOf('%') + 1, " honey per hour") : effect.TrimStart(',', ' ');
        string old = slots.Length == 1 && doc.Slots[slots[0]].Bee is { } b && b != id ? $" instead of {engine.BeeName(b)}" : "";
        status.Text = $"{engine.BeeName(id)} in {where}{old}" + (effect.Length > 0 ? $": {effect.TrimStart(',', ' ')}" : "") + ".  Click to place. Press Esc to cancel.";
    }

    private void GiftAll(bool gifted) => Change(() => HiveEdits.Gift(doc, Enumerable.Range(0, doc.SlotCount), gifted), true);
    private void RemoveAll() => Change(() => HiveEdits.Remove(doc, Enumerable.Range(0, doc.SlotCount)), true);
    private void LevelAll()
    {
        using var dialog = Dialog("Set all levels", 295, 130);
        var box = Numeric(1, 25);
        box.Value = placeLevel.Value;
        var ok = Button("OK", () => dialog.DialogResult = DialogResult.OK);
        var cancel = Button("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        (dialog.AcceptButton, dialog.CancelButton, dialog.MinimumSize) = (ok, cancel, new Size(200, 120));
        dialog.Controls.Add(Stack((Fields(("&Level for all bees", box)), 100), (Flow(ok, cancel), 0)));
        dialog.Shown += (_, _) => box.Select(0, 3);
        if (ShowTool(dialog) != DialogResult.OK) return;
        Change(() => HiveEdits.Level(doc, Data, Enumerable.Range(0, doc.SlotCount), (int)box.Value), true);
        Sync(() => placeLevel.Value = box.Value);
        PlaceAsChanged();
    }

    private void TogglePins()
    {
        if (hive.Selected.All(hive.Pins.Contains)) hive.Pins.ExceptWith(hive.Selected);
        else hive.Pins.UnionWith(hive.Selected);
        hive.Invalidate();
    }

    private void ClearSlots() => Change(() => HiveEdits.Remove(doc, Selection), true);
    private void SelectAllSlots() { if (!hive.Fixed) hive.SelectCells(Enumerable.Range(0, doc.SlotCount), hive.CursorIndex); }

    private void Copy()
    {
        copied = Selection.Select(i => Clone(doc.Slots[i])).ToArray();
        status.Text = copied.Length == 1 ? "Copied 1 slot" : $"Copied {copied.Length} slots";
    }

    private void Paste()
    {
        if (copied.Length == 0) return;
        string[] left = [];
        Change(() =>
        {
            int[] targets = [.. hive.Selected.Count == 1 ? Enumerable.Range(hive.CursorIndex, Math.Min(doc.SlotCount - hive.CursorIndex, copied.Length)) : Selection];
            foreach (var (j, i) in targets.Index())
            {
                var slot = Clone(copied[j % copied.Length]);
                if (slot.Bee != null && BeeReason(doc, [i], slot.Bee) != null) { left = [.. left, ShortName(slot.Bee)]; continue; }
                doc.Slots[i] = slot;
            }
        }, true);
        if (left.Length > 0) { notice = (current, $"Not pasted (only one of each allowed): {string.Join(", ", left.Distinct())}."); status.Text = notice.Text; }
    }
}
