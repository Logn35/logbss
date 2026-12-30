using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly ToolStripMenuItem recent = new("Open &recent"), templates = new("&Example hives");
    private readonly ToolStripMenuItem undo = new("&Undo"), redo = new("&Redo");
    private readonly ToolStripMenuItem showCombos = new("Combo &outlines") { CheckOnClick = true, Checked = true };
    private static readonly (string Name, string Id)[] Mutations = [("Convert", "ConvRateMul"), ("Attack", "AttackMul"), ("Gather", "GatherMul"), ("Energy", "Energy"),
        ("Instant", "InstantConversion"), ("Movespeed", "Movespeed"), ("Critical", "CriticalChance"), ("Ability", "AbilityRate")];

    private static ToolStripMenuItem Item(string text, Action action, Keys keys = Keys.None, string shown = "")
    {
        var item = new ToolStripMenuItem(text) { ShortcutKeys = keys };
        if (shown.Length > 0) item.ShortcutKeyDisplayString = shown;
        item.Click += (_, _) => action();
        return item;
    }

    private MenuStrip BuildMenu()
    {
        var menu = new MenuStrip();
        ToolStripMenuItem Add(string title, params ToolStripItem?[] items)
        {
            var entry = new ToolStripMenuItem(title);
            entry.DropDownItems.AddRange([.. items.Select(i => i ?? new ToolStripSeparator())]);
            menu.Items.Add(entry);
            return entry;
        }
        void Files(ToolStripMenuItem parent, Func<IEnumerable<(string Path, string Name)>> files, bool template)
        {
            parent.DropDownItems.Add("");
            parent.DropDownOpening += (_, _) =>
            {
                parent.DropDownItems.Clear();
                foreach (var (path, name) in files()) parent.DropDownItems.Add(Item(name.Replace("&", "&&"), () => Open(path, template)));
                if (parent.DropDownItems.Count == 0) parent.DropDownItems.Add(new ToolStripMenuItem("(None)") { Enabled = false });
            };
        }
        Files(templates, () => Examples.Select(e => (e.Path, e.Name)), true);
        Files(recent, () => RecentFiles().Select(p => (p, HiveFileName(p))), false);
        openMine.ShortcutKeys = Keys.Control | Keys.M;
        openMine.Click += (_, _) => OpenMine();
        thisIsMine.Click += (_, _) => ThisIsMine();
        var files = Add("&File", Item("&New hive", New, Keys.Control | Keys.N), Item("&Open...", () => Open(), Keys.Control | Keys.O), recent, openMine, templates, null,
            Item("&Save", () => Save(false), Keys.Control | Keys.S), Item("Save &as...", () => Save(true), Keys.Control | Keys.Shift | Keys.S), thisIsMine,
            Item("Hive no&tes...", EditNotes), null,
            Item("Export hive as &picture...", () => Export(true)), Item("Export stats to &CSV...", () => Export(false)), null, Item("E&xit", Close));
        files.DropDownOpening += (_, _) => RefreshMine();

        undo.ShortcutKeys = Keys.Control | Keys.Z;
        redo.ShortcutKeys = Keys.Control | Keys.Y;
        undo.Click += (_, _) => History(true);
        redo.Click += (_, _) => History(false);
        Add("&Edit", undo, redo, null, Item("&Copy bees", Copy, Keys.Control | Keys.C), Item("&Paste bees", Paste, Keys.Control | Keys.V),
            Item("Re&move bees", ClearSlots, Keys.Delete), Item("Select &all", SelectAllSlots, Keys.Control | Keys.A), null,
            Item("&Details...", BeeDetails, Keys.Alt | Keys.Enter, "Alt+Enter"));

        var pin = Item("&Keep these bees here", TogglePins);
        var bees = Add("&Hive", Item("&Gift all bees", () => GiftAll(true)), Item("&Ungift all bees", () => GiftAll(false)), Item("Set all &levels...", LevelAll),
            Item("&Remove all bees", RemoveAll), null, Item("&Best bee for this slot", BestBee, Keys.Control | Keys.B), pin, Item("&Arrange for combos...", Arrange), null,
            Item("My bee&quips...", MyBeequips), Item("&Set up my hive...", SetUp));
        bees.DropDownOpening += (_, _) => pin.Checked = hive.Selected.All(hive.Pins.Contains);

        Add("&Tools", Item("&Optimize...", Optimize, Keys.F5), Item("&What to get next...", Upgrades, Keys.F6), Item("What I would &lose without...", WhatMatters), null,
            Item("&Compare with another hive...", Compare), Item("Compare &Honeyday...", CompareHoneyday), Item("Stat &sensitivity...", () => Analyse(false)), null,
            Item("Hourly &reports...", CompareReport), Item("&Advanced settings...", Advanced));

        ToolStripMenuItem Page(string text, int tab, Keys key) => Item(text, () => { if (!startShown) tabs.SelectedIndex = tab; }, Keys.Control | key);
        var pages = new[] { Page("&Bees", BeesTab, Keys.D1), Page("&Combos", CombosTab, Keys.D2), Page("&Gear", GearTab, Keys.D3), Page("Field and b&uffs", FieldTab, Keys.D4), Page("&Results", ResultsTab, Keys.D5) };
        showCombos.CheckedChanged += (_, _) => Highlight();
        var levels = new ToolStripMenuItem("&Levels") { CheckOnClick = true, Checked = true };
        levels.CheckedChanged += (_, _) => { hive.Levels = levels.Checked; hive.Invalidate(); };
        var equips = new ToolStripMenuItem("Bee&quips") { CheckOnClick = true, Checked = true };
        equips.CheckedChanged += (_, _) => { hive.Equipment = equips.Checked; hive.Invalidate(); };
        var view = Add("&View", [.. pages, Item("Game &stats", ShowGameStats, Keys.Control | Keys.G), Item("&Find a stat", FindStat, Keys.Control | Keys.F), null, showCombos, levels, equips]);
        view.DropDownOpening += (_, _) => { foreach (var (i, page) in pages.Index()) page.Checked = tabs.SelectedIndex == i; };
        var help = Add("&Help", Item("&How numbers are calculated", HelpText, Keys.F1), Item($"&About {ProgramNames.DisplayName}", About));
        AddUpdateMenu(help);
        return menu;
    }

    /// <summary>None and every mutation with the colour of its level number.</summary>
    private ToolStripItem[] MutationItems(Action<string?> choose) => [Item("None", () => choose(null)), .. Mutations.Where(m => Data.Mutations.ContainsKey(m.Id)).Select(m =>
    {
        var item = Item(m.Name, () => choose(m.Id));
        item.Image = Square(HiveCanvas.Mutation(m.Name), 16);
        item.Tag = m.Id;
        return item;
    })];

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        var giftedItem = Item("Gifted", () => { bool value = !Occupied.All(s => s.Gifted); EditBees(slots => HiveCalc.Core.HiveEdits.Gift(doc, slots, value)); });
        var mutate = new ToolStripMenuItem("Mutation");
        mutate.DropDownItems.AddRange(MutationItems(id => EditBees(slots => HiveCalc.Core.HiveEdits.Mutate(doc, Data, slots, id))));
        var equip = new ToolStripMenuItem("Beequip");
        equip.DropDownItems.Add("");
        equip.DropDownOpening += (_, _) =>
        {
            equip.DropDownItems.Clear();
            int[] slots = [.. Selection.Where(i => doc.Slots[i].Bee != null)];
            foreach (var option in beequip.Items.Cast<Option>().Where(o => o.Id != Unreleased && InvalidItem(doc, slots, SelectedItem(o.Id)) == null).Take(40))
                equip.DropDownItems.Add(Item(option.Name.Replace("&", "&&"), () => Wear(option.Id)));
        };
        var pin = Item("Keep this bee here", TogglePins);
        ToolStripItem[] forBees = [giftedItem, mutate, equip];
        var more = Item("Place more of this bee", PlaceMore);
        menu.Items.AddRange([.. forBees, Item("Best bee for this slot", BestBee, shown: "Ctrl+B"), more, new ToolStripSeparator(),
            Item("Copy", Copy, shown: "Ctrl+C"), Item("Paste", Paste, shown: "Ctrl+V"), Item("Remove", ClearSlots, shown: "Del"), new ToolStripSeparator(),
            pin, Item("Details...", BeeDetails, shown: "Alt+Enter")]);
        menu.Opening += (_, e) =>
        {
            if (hive.Fixed || startShown) { e.Cancel = true; return; }
            StopPlacing();
            bool any = Occupied.Length > 0;
            foreach (var item in forBees) item.Enabled = any;
            more.Enabled = any;
            giftedItem.Checked = any && Occupied.All(x => x.Gifted);
            pin.Text = hive.Selected.Count > 1 ? "Keep these bees here" : "Keep this bee here";
            pin.Checked = hive.Selected.All(hive.Pins.Contains);
        };
        return menu;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == Keys.Escape)
        {
            if (painting != null) { StopPlacing(); return true; }
            if (tool != Tool.Select) { SetTool(Tool.Select); return true; }
            if (tabs.SelectedIndex == CombosTab && combos.Selection != null) { StopCombo(); return true; }
        }
        if (keys is (Keys.Control | Keys.Z) or (Keys.Control | Keys.Y))
        {
            History(keys == (Keys.Control | Keys.Z));
            return true;
        }
        if (hive.Focused && keys is Keys.V or Keys.G or Keys.M or Keys.E && hive.Focused)
        {
            if (keys == Keys.M) mutationTool.ShowDropDown();
            else SetTool(keys switch { Keys.G => Tool.Gifted, Keys.E => Tool.Erase, _ => Tool.Select });
            return true;
        }
        if (keys is Keys.Delete or (Keys.Control | Keys.C) or (Keys.Control | Keys.V) or (Keys.Control | Keys.A))
        {
            var focused = FromChildHandle(msg.HWnd);
            if (hive.Fixed || startShown || tabs.SelectedIndex != BeesTab && !hive.Focused || focused is TextBoxBase or ComboBox or NumericUpDown or DataGridView ||
                focused?.Parent is NumericUpDown or DataGridView) return false;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }
}
