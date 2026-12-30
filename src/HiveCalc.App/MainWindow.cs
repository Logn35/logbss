using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow : Form
{
    private const int BeesTab = 0, CombosTab = 1, GearTab = 2, FieldTab = 3, ResultsTab = 4;
    private readonly Engine engine;
    private GameData Data => engine.Data;
    private readonly bool capture;
    private readonly HiveCanvas hive;
    private string opened = "", previous = "", edit = "";
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, Padding = new Point(14, 4) };
    private Arranged body = null!, beesPage = null!, combosPage = null!;
    private Control hivePanel = null!, comboFrame = null!;
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel count = new() { Margin = new Padding(8, 3, 0, 2) };
    private readonly ToolStripStatusLabel summary = new() { IsLink = true, Margin = new Padding(14, 3, 0, 2) };
    private readonly ToolStripStatusLabel warningCount = new() { IsLink = true, Margin = new Padding(14, 3, 0, 2) };
    private readonly System.Windows.Forms.Timer recoveryTimer = new() { Interval = 2500 };
    private HiveLayout doc = new();
    private CalcResult result = new();
    private int revision, shownRevision;
    private bool calculating => shownRevision != revision;
    private bool syncing;
    private bool Dirty => current != saved;
    private readonly HiveHistory history = new();
    private string current => history.Current;
    private string saved = "";
    private string? file;
    private HiveSlot[] copied = [];
    private IEnumerable<int> Selection => hive.Selected.Order();
    private HiveSlot[] Occupied => Selection.Select(i => doc.Slots[i]).Where(b => b.Bee != null).ToArray();
    /// <summary>Little room beside the hive, such as 1366 pixels at 150%.</summary>
    private bool small;

    internal MainWindow(Engine engine, bool capture)
    {
        this.engine = engine;
        this.capture = capture;
        ReadCase();
        ReadMyStats();
        hive = new HiveCanvas(engine);
        Font = Control.DefaultFont;
        Text = ProgramNames.DisplayName;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(700, 440);
        Size = new Size(1366, 768);
        SuspendLayout();
        // After this point, else the window is scaled before it has any controls and they stay small.
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(Ui.DesignDpi, Ui.DesignDpi);
        syncing = true;
        var menu = BuildMenu();
        MainMenuStrip = menu;
        var footer = new StatusStrip { ShowItemToolTips = true };
        footer.Items.AddRange([status, unfilled, count, summary, warningCount]);
        if (checkUpdates != null)
        {
            footer.Items.AddRange([updateStatus, updateAction]);
            updateAction.Click += (_, _) => updateClick?.Invoke();
        }
        hivePanel = BuildHive();
        comboFrame = BuildHiveCombos();
        tabs.Tab("Bees", beesPage = BuildBees()).Padding = new Padding(2);
        tabs.Tab("Combos", combosPage = BuildCombos()).Padding = new Padding(2);
        var (gear, trip) = BuildSetup();
        tabs.Tab("Gear", gear).Padding = new Padding(2);
        tabs.Tab("Field and buffs", trip).Padding = new Padding(2);
        tabs.Tab("Results", BuildResults()).Padding = new Padding(2);
        body = new Arranged(ArrangeBody) { Dock = DockStyle.Fill };
        body.Controls.AddRange([hivePanel, tabs, BuildStart()]);
        SetupChoices();
        tabs.SelectedIndexChanged += (_, _) => TabChanged();
        Controls.AddRange([body, BuildHeadline(), menu, footer]);
        summary.Click += (_, _) => { comboShow.SelectedIndex = 2; tabs.SelectedIndex = CombosTab; };
        warningCount.Click += (_, _) => ShowWarnings();
        recoveryTimer.Tick += (_, _) => SaveRecovery();
        inboxTimer.Tick += (_, _) => CheckInbox(byUser: false);
        FormClosing += (_, e) =>
        {
            if (capture) return;
            if (!ConfirmClose()) { e.Cancel = true; return; }
            RemoveRecovery();
        };
        FormClosed += (_, _) =>
        {
            closedForUpdate = true;
            foreach (var dialog in kept.Values) dialog.Dispose();
            revision++;
            combosPending?.Cancel();
            recoveryTimer.Dispose();
            inboxTimer.Dispose();
            closing.Cancel();
        };
        syncing = false;
        ResumeLayout(true);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        CheckWidth();
    }
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CheckWidth();
        if (!capture) DrawShapes();
    }
    private void CheckWidth()
    {
        if (tabs == null || hivePanel == null || WindowState == FormWindowState.Minimized) return;
        bool narrow = ClientSize.Width < this.Px(1080);
        if (narrow == small) return;
        small = narrow;
        FitWidth();
    }

    private void FitWidth()
    {
        FitTools();
        body.PerformLayout();
        beesPage.PerformLayout();
        combosPage.PerformLayout();
        UpdateStatus();
    }

    /// <summary>The hive stands at the left with the width its height asks for, the same on every tab.</summary>
    private void ArrangeBody(Arranged page)
    {
        int width = page.ClientSize.Width, height = page.ClientSize.Height;
        int wide = Math.Min(width * 45 / 100, (int)((height - toolBar.Height) * .582) + this.Px(8));
        if (!small) wide = Math.Max(this.Px(386), wide);
        hivePanel.SetBounds(0, 0, wide, height);
        tabs.SetBounds(wide, 0, width - wide, height);
        welcome.SetBounds(wide, 0, width - wide, height);
    }

    private void TabChanged()
    {
        if (tabs.SelectedIndex != BeesTab) StopPlacing();
        RefreshCombos();
        if (tabs.SelectedIndex != CombosTab) ShowCombo();
        Highlight();
        if (tabs.SelectedIndex == FieldTab) Populate(buffs);
        if (tabs.SelectedIndex == GearTab) Sync(RefreshAmulets);
        QueueChoices();
        UpdateStatus();
    }

    internal void CaptureLayout(string path, string tab)
    {
        Reset(path == "-" ? EmptyHive() : Engine.Load(path), path, false);
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => string.Equals(p.Text, tab, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Unknown tab " + tab);
    }

    internal void Start(string? path)
    {
        if (Screen.PrimaryScreen?.WorkingArea is Rectangle area && (Width >= area.Width || Height >= area.Height))
            WindowState = FormWindowState.Maximized;
        if (path == null && File.Exists(Recovery) &&
            MessageBox.Show(this, "Recover the unsaved hive from the previous session?", ProgramNames.DisplayName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            Open(Recovery, true);
            if (current.Length != 0) { StartInbox(); return; }
        }
        Reset(EmptyHive(), null, false);
        path ??= RecentFiles().FirstOrDefault();
        if (path != null) Open(Program.Files.Resolve(path));
        StartInbox();
    }

    /// <summary>A new hive claims nothing: a field with an equal share of every colour, the fewest beequip slots, no blessing, no alt.
    /// It counts buffs by their share of the time, like every example.</summary>
    private static HiveLayout EmptyHive() => new() { Scenario = NewScenario(), BeequipLimit = 11, Unfilled = [.. SetupKeys] };
    private static Scenario NewScenario() => new() { TimeAveraged = true, Field = "Clover Field", GatherMinutes = 10, PollinationFactor = .7 };

    private void Reset(HiveLayout layout, string? path, bool unsaved)
    {
        doc = layout;
        file = path;
        mineOnceSaved = false;
        LoadReports(path);
        history.Reset(doc);
        saved = unsaved ? "" : current;
        opened = current;
        previous = edit = "";
        baseline = null;
        limits = new();
        Sync(() => { compareWith.SelectedIndex = 0; GuessPlaceAs(); });
        StopPlacing();
        SetTool(Tool.Select);
        combos.SelectedItems.Clear();
        tabs.SelectedIndex = BeesTab;
        hive.Pins.Clear();
        hive.Bind(doc);
        hive.SelectCells([0], 0);
        RefreshDocument();
    }

    private void Sync(Action action)
    {
        bool outer = syncing;
        syncing = true;
        try { action(); }
        finally { syncing = outer; }
    }

    private void RefreshDocument()
    {
        Sync(() =>
        {
            unlocked.Value = Math.Clamp(doc.SlotCount, 25, 50);
            hive.Bind(doc);
            RefreshBee();
            RefreshGear();
            RefreshAmulets();
            RefreshBuffs();
            RefreshOther();
        });
        Changed();
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    /// <summary>Every change of the hive goes through here, so each one is one Undo step.</summary>
    private void Change(Action mutation, bool refreshBee = false)
    {
        if (syncing) return;
        mutation();
        NoteFilled();
        string before = current;
        if (!history.Commit(doc, Describe)) return;
        previous = before;
        edit = history.UndoName!;
        if (refreshBee) Sync(RefreshBee);
        Changed();
    }

    private void History(bool undoing)
    {
        string before = current;
        if ((undoing ? history.Undo() : history.Redo()) is not { } hive) return;
        doc = hive;
        previous = before;
        edit = Describe(HiveHistory.Read(before));
        RefreshDocument();
    }

    private void Changed()
    {
        UpdateTitle();
        undo.Enabled = undoButton.Enabled = history.UndoName != null;
        redo.Enabled = redoButton.Enabled = history.RedoName != null;
        undo.Text = ("&Undo " + history.UndoName?.Replace("&", "&&")).Trim();
        redo.Text = ("&Redo " + history.RedoName?.Replace("&", "&&")).Trim();
        scenarioHelp.SetToolTip(undoButton, undo.Text.Replace("&", ""));
        scenarioHelp.SetToolTip(redoButton, redo.Text.Replace("&", ""));
        hive.Bind(doc);
        CountBees();
        if (!capture)
        {
            recoveryTimer.Stop();
            if (Dirty) recoveryTimer.Start();
            else RemoveRecovery();
        }
        ForgetCombos();
        QueueChoices();
        int version = ++revision;
        if (capture) { gains = ComboGains(doc); Display(engine.Calculate(doc)); }
        else Recalculate(version, current);
    }

    private void CountBees()
    {
        var bees = doc.Slots.Take(doc.SlotCount).Where(b => b.Bee != null).ToArray();
        var colours = bees.CountBy(b => Data.Bees.GetValueOrDefault(b.Bee!)?.Color ?? "unknown").OrderByDescending(c => c.Value)
            .Select(c => $"{c.Value} {(c.Key == "Colorless" ? "colorless" : c.Key.ToLowerInvariant())}");
        count.Text = bees.Length == 0 ? "No bees" : bees.Length == 1 ? "1 bee" : $"{bees.Length} bees";
        count.ToolTipText = $"{bees.Count(b => b.Gifted)} gifted, {bees.Select(b => b.Bee).Distinct().Count()} types\n{string.Join(", ", colours)}\nAverage level {bees.Select(b => b.Level).DefaultIfEmpty().Average():0.#}";
    }

    private Dictionary<string, HoneyChange> ComboGains(HiveLayout layout) =>
        HoneyAnalysis.ComboGains(layout, Data).ToDictionary(g => g.Group);

    private async void Recalculate(int version, string snapshot)
    {
        try
        {
            await Task.Delay(32);
            if (version != revision || IsDisposed) return;
            var (next, combos) = await Task.Run(() =>
            {
                var layout = HiveHistory.Read(snapshot);
                return (engine.Calculate(layout), ComboGains(layout));
            });
            if (version != revision || IsDisposed) return;
            gains = combos;
            Display(next);
        }
        catch (Exception ex)
        {
            if (version == revision && !IsDisposed) status.Text = $"Could not calculate. {ex.Message}";
        }
    }

    private void Display(CalcResult next)
    {
        result = next;
        shownRevision = revision;
        comboRevision = -1;
        RefreshHeadline();
        RefreshResults();
        RefreshCombos();
        Highlight();
        RefreshEstimates();
        Sync(ShowBloomHint);
        ShowWhatIf();
        if (tabs.SelectedIndex == FieldTab) ShowBuff(buffs);
        UpdateStatus();
    }

    private void UpdateTitle() => Text = (file == null ? doc.Name : HiveFileName(file)) +
        (Dirty ? " *" : "") + $" - {ProgramNames.DisplayName}";

    /// <summary>Stays in the status bar until the hive changes again.</summary>
    private (string For, string Text) notice = ("", "");
    private void UpdateStatus()
    {
        if (painting != null) { ShowGhost(); return; }
        if (!startShown && tabs.SelectedIndex == CombosTab && shownCombo != null) { status.Text = ComboPlacementStatus(); return; }
        if (notice.For == current && notice.Text.Length > 0) { status.Text = notice.Text; return; }
        status.Text = startShown ? "" : tool switch
        {
            Tool.Gifted => "Click or drag over bees to toggle gifted. Press Esc to cancel.",
            Tool.Mutation => brush == null
                ? "Click or drag over bees to remove their mutation. Press Esc to cancel."
                : $"Click or drag over bees to apply {BrushName}. Press Esc to cancel.",
            Tool.Erase => "Click or drag over bees to remove them. Press Esc to cancel.",
            _ when tabs.SelectedIndex == CombosTab => ComboPlacementStatus(),
            _ when tabs.SelectedIndex == ResultsTab => "Select a stat's check box to show it on the Bees tab.",
            _ => hive.Selected.Count > 1 ? $"{hive.Selected.Count} slots selected. Changes apply to all of them." :
                tabs.SelectedIndex == BeesTab && doc.Slots.All(s => s.Bee == null) ? "Select a bee in the list, then click slots to place it." :
                $"Slot {hive.CursorIndex + 1}" + (small ? "" : ".  Ctrl+click or drag to select more bees.")
        };
    }
}
