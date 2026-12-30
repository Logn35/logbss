using System.Collections.Concurrent;
using System.Numerics;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>All combos with their honey, and the chosen one shown in the hive before it goes in.</summary>
internal sealed partial class MainWindow
{
    private readonly ReportList combos = new(("Combo", 226), ("Effect", 232), ("Honey", 64)) { CheckBoxes = true, AccessibleName = "Combos" };
    private readonly TextBox comboFilter = SearchBox("Find combo, bee or effect");
    private readonly ComboBox comboShow = Pick(130, "Not in the hive", "All combos", "In the hive", "Not working", "Nearly complete", "Possible with current bees"),
        comboGroup = Pick(105), comboOrder = Pick(90, "Best first", "By name", "By size");
    private readonly Label ticked = Label("0 selected"), comboProgress = Label("");
    private readonly HashSet<string> goals = [];
    private readonly ImageList shapes = new() { ColorDepth = ColorDepth.Depth32Bit }, squares = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly ReportList hiveCombos = new(("Combo in this hive", 165), ("Honey", 60), ("Slots", 135)) { AccessibleName = "Combo in this hive" };
    private readonly ReportList swaps = new(("Slot", 40), ("Current", 100), ("New", 110), ("Change", 90));
    private readonly Label comboEffect = Label(""), comboBreaks = Label(""), comboHoney = Label(""), comboWhere = Label(""), comboProblem = Label(""), comboProblemName = Label("Problem");
    private const string ComboPlacementHint = "Point to a position in the hive and click to place the combo.";
    private readonly Button putCombo = Button("Place automatically", () => { });
    private Control comboArea = null!;
    private GroupBox comboPanel = null!;
    private Dictionary<string, ComboMatch> closest = [];
    private Dictionary<string, HoneyChange> gains = [];
    private List<InactiveCombo> inactive = [];
    private int comboRevision = -1;

    /// <summary>Every combo at its best place. Found in the background and kept until the hive changes.</summary>
    private ConcurrentDictionary<string, ComboPlace?> comboBest = [];
    private CancellationTokenSource? combosPending;
    private sealed record HoverPlace(int[] Slots, HiveLayout Hive, string? Reason)
    {
        internal ComboPlace? Measured;
        internal bool Measuring;
    }
    private readonly Dictionary<(string Code, int Anchor), HoverPlace> hoverPlaces = [];
    private int[][]? comboPlaces;
    private HoverPlace? hoverPlace;
    private bool measuringHover, previewBest, putWhenFound;

    private Control BuildHiveCombos()
    {
        hiveCombos.HandleCreated += (_, _) => hiveCombos.SmallImageList ??= squares;
        squares.ImageSize = new Size(14, 14);
        void OpenCombo()
        {
            if (hiveCombos.Selection is not string code) return;
            Sync(() => { comboFilter.Clear(); comboShow.SelectedIndex = 1; comboGroup.SelectedIndex = 0; });
            tabs.SelectedIndex = CombosTab;
            RefreshCombos();
            combos.Pick(code);
        }
        hiveCombos.DoubleClick += (_, _) => OpenCombo();
        hiveCombos.Click += (_, _) => { if (tabs.SelectedIndex == CombosTab) OpenCombo(); };
        hiveCombos.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) OpenCombo(); };
        var frame = hiveCombos.WholeRows();
        frame.Dock = DockStyle.None;
        frame.Padding = new Padding(3, 0, 3, 0);
        return frame;
    }

    private Arranged BuildCombos()
    {
        string[] groups = ["Pollen", "Capacity", "Conversion", "Honey", "Critical", "Attack",
            "Movement", "Tokens", "Field", "Nectar", "Other"];
        comboGroup.Options(groups.Select(s => new Option(s, s)), "", "All effects");
        comboFilter.Dock = DockStyle.None;
        comboFilter.Width = 165;
        comboFilter.TextChanged += (_, _) => RefreshCombos();
        foreach (var (box, name) in new[] { (comboShow, "Show"), (comboGroup, "Effect"), (comboOrder, "Order") })
        {
            box.AccessibleName = name;
            box.SelectedIndexChanged += (_, _) => RefreshCombos();
        }
        combos.HandleCreated += (_, _) =>
        {
            if (combos.SmallImageList != null) return;
            shapes.ImageSize = ShapeSize;
            combos.SmallImageList = shapes;
        };
        combos.SelectedIndexChanged += (_, _) => { if (!combos.Updating && !syncing) ShowCombo(); };
        combos.ItemDrag += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Item is not ListViewItem item || item.Name != combos.Selection || !hive.PlacingCombo) return;
            var data = new DataObject();
            data.SetData(HiveCanvas.ComboFormat, item.Name);
            combos.DoDragDrop(data, DragDropEffects.Copy);
            if (hive.PlacingCombo) PointCombo(-1, default);
        };
        combos.QueryContinueDrag += (_, e) => { if (e.EscapePressed) StopCombo(); };
        combos.ItemChecked += (_, e) =>
        {
            if (combos.Updating || syncing) return;
            if (e.Item.Checked) goals.Add(e.Item.Name);
            else goals.Remove(e.Item.Name);
            ticked.Text = $"{goals.Count} selected";
        };
        combos.Columns[2].TextAlign = HorizontalAlignment.Left;
        scenarioHelp.SetToolTip(comboHoney, "Honey change at the position shown, at the best position, or from a combo already in the hive.");
        var arrange = Button("Arrange selected...", Arrange);
        scenarioHelp.SetToolTip(arrange, "Rearranges your bees to fit the selected combos.");
        comboArea = Stack((Flow(comboFilter, comboShow, comboGroup, comboOrder), 0), (combos.WholeRows(), 100), (Flow(arrange, ticked, comboProgress), 0));

        var facts = Table([0, 100], [0, 0, 0, 0, 0]);
        facts.Dock = DockStyle.Top;
        foreach (var (row, (name, value)) in new[] { (comboProblemName, comboProblem), (Label("Effect"), comboEffect), (Label("Position"), comboWhere), (Label("Breaks"), comboBreaks), (Label("Honey"), comboHoney) }.Index())
        {
            name.Margin = value.Margin = new Padding(3, 3, 6, 3);
            name.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            facts.Controls.Add(name, 0, row);
            facts.Controls.Add(value, 1, row);
        }
        putCombo.Click += (_, _) => PlaceBest();
        putCombo.MouseEnter += (_, _) => PreviewBest(true);
        putCombo.MouseLeave += (_, _) => PreviewBest(false);
        putCombo.Enter += (_, _) => PreviewBest(true);
        putCombo.Leave += (_, _) => PreviewBest(false);
        var table = swaps.WholeRows();
        table.Height = 128;
        table.Dock = DockStyle.Top;
        comboPanel = Group("Combo", Stack((facts, 0), (table, 0), (Flow(putCombo, Button("Cancel", StopCombo), Button("Details...", ComboDetails)), 0)), true);
        comboPanel.Dock = DockStyle.None;
        comboPanel.SizeChanged += (_, _) =>
        {
            foreach (var value in new[] { comboProblem, comboEffect, comboWhere, comboBreaks, comboHoney }) value.MaximumSize = new Size(Math.Max(80, comboPanel.Width - this.Px(78)), 0);
        };
        var page = new Arranged(p =>
        {
            int width = p.ClientSize.Width, height = p.ClientSize.Height, below = this.Px(152);
            bool chosen = combos.Selection != null, narrow = width < this.Px(840);
            comboPanel.Visible = chosen;
            table.Visible = !narrow || height > this.Px(520);
            int side = narrow ? width : Math.Min(this.Px(440), width * 41 / 100);
            comboPanel.Width = side;
            int panel = !chosen ? 0 : comboPanel.GetPreferredSize(new(side, 0)).Height;
            // The chosen combo stands beside the list, or takes the place of the combos in the hive.
            int left = chosen && !narrow ? width - side : width, low = narrow && chosen ? panel : below;
            comboArea.SetBounds(0, 0, left, height - low);
            comboFrame.Visible = !(narrow && chosen);
            comboFrame.SetBounds(0, height - below, left, below);
            comboPanel.SetBounds(narrow ? 0 : left, narrow ? height - panel : 0, side, panel);
        }) { Dock = DockStyle.Fill };
        page.Controls.AddRange([comboArea, comboPanel, comboFrame]);
        return page;
    }

    private Size ShapeSize => new(this.Px(52), this.Px(44));
    private readonly Dictionary<string, Image> drawn = [];
    /// <summary>Draws the shapes a few at a time while nothing else happens, so the Combos tab opens at once.</summary>
    private void DrawShapes()
    {
        var left = new Queue<ComboDef>(Data.Combos.Values);
        var timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) =>
        {
            if (IsDisposed || shapes.Images.Count > 0 || left.Count == 0) { timer.Dispose(); return; }
            for (int i = 0; i < 3 && left.TryDequeue(out var combo); i++) drawn[combo.Code] = ShapeOf(combo);
        };
        timer.Start();
    }
    private Image ShapeOf(ComboDef combo)
    {
        painter.Shape(combo.Slots.Select(s => (s.Col, s.Row, s.Bee, s.Gifted)));
        return painter.Drawing(ShapeSize);
    }

    private static string Times(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\bx(?=[\d.])", "×");

    private IEnumerable<string> ComboGroups(ComboDef combo)
    {
        foreach (var effect in combo.Effects)
        {
            if (result.Stats.TryGetValue(effect.Stat, out var total)) yield return total.Group;
            else yield return effect.Stat switch
            {
                var s when s.Contains("Capacity") => "Capacity",
                var s when s.Contains("Honey") => "Honey",
                var s when s.Contains("Convert") || s.Contains("Conversion") => "Conversion",
                var s when s.Contains("Attack") => "Attack",
                var s when s.Contains("Crit") => "Critical",
                var s when s.Contains("Pollen") || s.Contains("Goo") => "Pollen",
                var s when s.Contains("Move") => "Movement",
                var s when s.Contains("Nectar") => "Nectar",
                var s when s.Contains("Field") => "Field",
                var s when s.Contains("Token") || s.Contains("Ability") || s.Contains("Stacks") => "Tokens",
                _ => "Other"
            };
        }
        if (combo.Effects.Length == 0) yield return "Other";
    }

    private IEnumerable<string> NeededBees(ComboDef combo)
    {
        var available = doc.Slots.Take(doc.SlotCount).ToList();
        foreach (var need in combo.Slots.OrderByDescending(s => s.Gifted))
        {
            int i = available.FindIndex(s => string.Equals(s.Bee, need.Bee, StringComparison.OrdinalIgnoreCase) &&
                (!need.Gifted || s.Gifted) && (combo.Mutation == null || engine.MutationName(s.Mutation) == combo.Mutation));
            if (i >= 0) available.RemoveAt(i);
            else yield return (need.Gifted ? "Gifted " : "") + engine.BeeName(need.Bee) +
                (combo.Mutation == null ? "" : $" ({combo.Mutation})");
        }
    }

    private static string ComboStatus(ComboMatch? match, bool possible) => match switch
    {
        { IsActive: true } => "Active",
        _ when possible => "Possible",
        { Missing: 1 or 2 } => "Nearly complete",
        _ => "Missing bees"
    };

    private void RefreshCombos()
    {
        if (tabs.SelectedIndex != CombosTab || syncing || IsDisposed) return;
        if (comboRevision != revision)
        {
            closest = result.Combos.Concat(result.BlockedCombos).Concat(ComboFinder.NearlyComplete(doc, Data))
                .GroupBy(m => m.Code).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Missing).First());
            comboRevision = revision;
        }
        if (combos.SmallImageList != null && shapes.Images.Count == 0)
            {
            // One call: a list view follows every single change of its images.
            combos.SmallImageList = null;
            foreach (var c in Data.Combos.Values) shapes.Images.Add(c.Code, drawn.Remove(c.Code, out var ready) ? ready : ShapeOf(c));
            combos.SmallImageList = shapes;
        }
        double now = Honey(result);
        bool Wanted(ComboDef c)
        {
            var match = closest.GetValueOrDefault(c.Code);
            return comboShow.SelectedIndex switch
            {
                0 => match?.IsActive != true,
                2 => match?.IsActive == true,
                3 => inactive.Any(x => x.Code == c.Code),
                4 => match?.Missing is 1 or 2,
                5 => !NeededBees(c).Any() && ComboFinder.Placements(c, doc.SlotCount).Any(),
                _ => true
            } && (comboGroup.Id() == "" || ComboGroups(c).Contains(comboGroup.Id())) &&
                $"{c.Name} {string.Join(" ", c.Text)} {string.Join(" ", c.Slots.Select(s => s.Bee))}".Contains(comboFilter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }
        double? Gain(string code) => gains.TryGetValue(code, out var g) ? g.Fraction : comboBest.GetValueOrDefault(code) is { } best && now > 0 ? best.Honey / now - 1 : null;
        string Shown(string code) => Gain(code) is double gain ? Diff(gain) : now <= 0 ? "" : comboBest.TryGetValue(code, out var none) && none == null ? "—" : "…";
        var rows = Data.Combos.Values.Where(Wanted);
        rows = comboOrder.SelectedIndex switch
        {
            0 => rows.OrderByDescending(c => Gain(c.Code) ?? double.NegativeInfinity).ThenBy(c => c.Name),
            1 => rows.OrderBy(c => c.Name),
            _ => rows.OrderBy(c => c.Slots.Length).ThenBy(c => c.Name)
        };
        Sync(() =>
        {
            combos.Rows(rows.Select(c => new ReportRow(c.Code, [c.Name, string.Join("; ", c.Text.Select(Times)), Shown(c.Code)],
                Tip: $"{c.Name}\r\n{string.Join("\r\n", c.Text.Select(Times))}", Icon: c.Code)), ordered: true);
            foreach (ListViewItem item in combos.Items) item.Checked = goals.Contains(item.Name);
        });
        ticked.Text = $"{goals.Count} selected";
        FindCombos();
        ShowCombo();
    }

    private void ForgetCombos()
    {
        combosPending?.Cancel();
        combosPending = null;
        comboBest = [];
        hoverPlaces.Clear();
        comboPlaces = null;
        hoverPlace = null;
        previewBest = putWhenFound = false;
        hive.PlacingCombo = false;
        comboProgress.Text = "";
    }

    /// <summary>Tries every combo at every place, beside the window. The list fills as it goes.</summary>
    private async void FindCombos()
    {
        if (combosPending != null || calculating || current.Length == 0) return;
        var job = new CancellationTokenSource();
        combosPending = job;
        var token = job.Token;
        var (layout, found, gift, rank) = (LayoutStore.Clone(doc), comboBest, placeGifted.Checked, (int)placeLevel.Value);
        var active = result.Combos.Where(c => c.IsActive).Select(c => c.Code).ToHashSet();
        var todo = Data.Combos.Values.Where(c => !active.Contains(c.Code)).OrderBy(c => c.Slots.Length).ToArray();
        var queue = new ConcurrentQueue<ComboDef>(todo);
        var remaining = new ConcurrentDictionary<string, ComboDef>(todo.ToDictionary(c => c.Code));
        ComboDef? Next()
        {
            if (shownCombo is { } selected && remaining.TryRemove(selected, out var wanted)) return wanted;
            while (queue.TryDequeue(out var next))
                if (remaining.TryRemove(next.Code, out _)) return next;
            return null;
        }
        int workers = Math.Max(1, Environment.ProcessorCount / 2);
        try
        {
            var work = Task.Run(() => Parallel.For(0, workers,
                new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = workers }, _ =>
                {
                    while (Next() is { } combo)
                    {
                        token.ThrowIfCancellationRequested();
                        Behind(() => found.TryAdd(combo.Code, ComboPlaces.Best(layout, Data, combo, gift, rank, token: token)));
                    }
                }), token);
            while (await Task.WhenAny(work, Task.Delay(1000, token)) != work)
            {
                if (token.IsCancellationRequested || IsDisposed) return;
                comboProgress.Text = $"Calculating honey: {found.Count} of {todo.Length}";
                if (tabs.SelectedIndex == CombosTab) RefreshCombos();
            }
            await work;
            if (token.IsCancellationRequested || IsDisposed) return;
            comboProgress.Text = "";
            RefreshCombos();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested && !IsDisposed) status.Text = "Could not calculate the combos. " + ex.GetBaseException().Message; }
    }

    private volatile string? shownCombo;
    private void ShowCombo()
    {
        string? code = tabs.SelectedIndex == CombosTab ? combos.Selection : null;
        if (shownCombo != code || comboPlaces == null)
        {
            shownCombo = code;
            comboPlaces = code == null ? [] : [.. ComboFinder.Placements(Data.Combos[code], doc.SlotCount)];
            hoverPlace = null;
            previewBest = putWhenFound = false;
        }
        bool wasFixed = hive.Fixed;
        hive.Fixed = code != null;
        if (code == null || !Data.Combos.TryGetValue(code, out var combo))
        {
            hive.PlacingCombo = false;
            if (!wasFixed && !comboPanel.Visible) return;
            hive.Preview(null);
            Highlight();
            combosPage.PerformLayout();
            UpdateStatus();
            return;
        }
        if (tool != Tool.Select) SetTool(Tool.Select);
        hive.PlacingCombo = closest.GetValueOrDefault(code) is not { IsActive: true };
        if (putWhenFound && comboBest.TryGetValue(code, out var best))
        {
            putWhenFound = false;
            if (best != null) { Place(best.Hive, best.Slots); return; }
        }
        DrawCombo();
        ShowTrial(combo);
    }

    private void PointCombo(int slot, Vector2 point)
    {
        if (!hive.PlacingCombo || shownCombo is not { } code || comboPlaces == null) return;
        var combo = Data.Combos[code];
        var slots = slot < 0 ? null : ComboPlaces.Nearest(comboPlaces, slot, point, hive.Center);
        if (!previewBest && slots?[0] == hoverPlace?.Slots[0]) return;
        previewBest = false;
        hoverPlace = slots == null ? null : PrepareHover(combo, slots);
        DrawCombo();
        ShowTrial(combo);
        MeasureHover();
    }

    private HoverPlace PrepareHover(ComboDef combo, int[] slots)
    {
        var key = (combo.Code, slots[0]);
        if (hoverPlaces.TryGetValue(key, out var cached)) return cached;
        var layout = LayoutStore.Clone(doc);
        bool gifted = placeGifted.Checked;
        int level = (int)placeLevel.Value;
        string? reason = ComboPlaces.Put(layout, Data, combo, slots, gifted, level);
        if (reason != null)
            foreach (var (j, i) in slots.Index())
            {
                var need = combo.Slots[j];
                layout.Slots[i] = new HiveSlot { Bee = need.Bee, Gifted = need.Gifted || gifted, Level = level };
            }
        return hoverPlaces[key] = new(slots, layout, reason);
    }

    private async void MeasureHover()
    {
        if (measuringHover) return;
        measuringHover = true;
        try
        {
            while (!IsDisposed && hoverPlace is { Reason: null, Measuring: false, Measured: null } pending)
            {
                pending.Measuring = true;
                var before = result.Combos.Where(c => c.IsActive).Select(c => c.Code).ToArray();
                try
                {
                    pending.Measured = await Task.Run(() => Behind(() =>
                    {
                        var (honey, combos) = HoneyAnalysis.Quick(pending.Hive, Data);
                        return new ComboPlace(pending.Slots, pending.Hive, honey, [.. before.Except(combos.Select(c => c.Code))]);
                    }));
                    if (!IsDisposed && hoverPlace == pending && shownCombo is { } code) ShowTrial(Data.Combos[code]);
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && hoverPlace == pending) status.Text = $"Could not calculate honey. {ex.GetBaseException().Message}";
                }
            }
        }
        finally { measuringHover = false; }
    }

    private void PreviewBest(bool show)
    {
        if (!hive.PlacingCombo || shownCombo is not { } code || doc.AllowedCombos?.Contains(code) == false || previewBest == show) return;
        previewBest = show;
        hoverPlace = null;
        DrawCombo();
        ShowTrial(Data.Combos[code]);
    }

    private void DrawCombo()
    {
        var active = shownCombo == null ? null : closest.GetValueOrDefault(shownCombo);
        if (active is { IsActive: true }) hive.Preview(doc, active.SlotIndexes, true);
        else if (hoverPlace is { } hover) hive.Preview(hover.Hive, hover.Slots, warning: hover.Reason != null);
        else if (previewBest && shownCombo != null && comboBest.GetValueOrDefault(shownCombo) is { } best) hive.Preview(best.Hive, best.Slots);
        else hive.Preview(null);
        Highlight();
    }

    private void ShowTrial(ComboDef combo)
    {
        var active = closest.GetValueOrDefault(combo.Code) is { IsActive: true } match ? match : null;
        bool off = doc.AllowedCombos?.Contains(combo.Code) == false;
        bool searched = comboBest.TryGetValue(combo.Code, out var best);
        var trial = hoverPlace?.Measured ?? (previewBest ? best : null);
        var shown = hoverPlace is { Reason: null } hover ? hover.Hive : trial?.Hive;
        comboPanel.Text = combo.Name;
        comboEffect.Text = string.Join("\r\n", combo.Text.Select(Times));
        var problem = inactive.Find(x => x.Code == combo.Code);
        comboProblem.Text = hoverPlace?.Reason ?? (off ? "Turned off in this hive" : problem?.Reason ?? "");
        comboProblem.Visible = comboProblemName.Visible = comboProblem.Text.Length > 0;
        comboWhere.Text = (active?.SlotIndexes ?? hoverPlace?.Slots ?? trial?.Slots) is { } at ? "Slots " + string.Join(", ", at.Order().Select(i => i + 1)) :
            hive.PlacingCombo ? ComboPlacementHint : "";
        double now = Honey(result);
        comboBreaks.Text = trial != null ? trial.Lost.Length == 0 ? "None" : ComboNames(trial.Lost) :
            hoverPlace is { Reason: null } ? "…" : "";
        comboHoney.Text = active != null ? (gains.TryGetValue(combo.Code, out var g) ? Diff(g.Fraction) + " in this hive" : "…") :
            hoverPlace != null ? hoverPlace.Reason != null ? "" : trial == null ? "…" : PlaceHoney(trial, now, "at this position") :
            best != null ? PlaceHoney(best, now, "at the best position") :
            off ? "" : comboPlaces?.Length == 0 ? "Needs more unlocked slots" : searched ? "Cannot be placed in this hive" : "Finding the best position…";
        var count = doc.Slots.Take(doc.SlotCount).Where(s => s.Bee != null).CountBy(s => s.Bee!).ToDictionary();
        string Name(HiveSlot s, HiveSlot other) => s.Bee == null ? "empty" : ShortName(s.Bee) + (s.Mutation != other.Mutation && s.Mutation != null ? ", " + engine.MutationName(s.Mutation)!.Split(' ')[0] : "");
        int[] shape = hoverPlace?.Slots ?? trial?.Slots ?? [];
        int[] slots = active?.SlotIndexes ?? (shown == null ? [] : [.. shape.Union(HiveChanges.Slots(doc, shown))]);
        swaps.Rows(slots.Order().Select(i =>
        {
            var a = doc.Slots[i];
            var b = shown?.Slots[i] ?? a;
            string remark = a.Bee == b.Bee ? a.Mutation != b.Mutation ? "New mutation" : a.Gifted != b.Gifted ? "Make gifted" : "No change" : count.GetValueOrDefault(b.Bee ?? "") is int have and > 0 ?
                Data.Bees.TryGetValue(b.Bee!, out var kind) && Unique(kind) || !shape.Contains(i) ? "Move" : $"{have} in hive" : "New bee";
            return new ReportRow(i.ToString(), [(i + 1).ToString(), Name(a, b), Name(b, a), remark]);
        }), ordered: true);
        putCombo.Text = off ? "Turn on" : "Place automatically";
        putCombo.Enabled = off || active == null && comboPlaces is { Length: > 0 } && (!searched || best != null);
        scenarioHelp.SetToolTip(putCombo, off ? "Turn on this combo in this hive." : "Place this combo at the best position.");
        combosPage.PerformLayout();
        UpdateStatus();
    }

    private string ComboNames(IEnumerable<string> codes) => string.Join(", ", codes.Select(c => Data.Combos[c].Name));
    private static string PlaceHoney(ComboPlace place, double now, string where) => now > 0
        ? $"{Diff(place.Honey / now - 1)} {where}, {Number(now)} to {Number(place.Honey)}"
        : $"{Number(place.Honey)} {where}";

    private string ComboPlacementStatus()
    {
        if (shownCombo == null) return "Select a combo to see its effects.";
        if (!hive.PlacingCombo) return "Press Esc to clear the selection.";
        if (hoverPlace is { Reason: not null } refused) return $"{refused.Reason}. Press Esc to cancel.";
        if (hoverPlace is { } hover)
        {
            const string click = "Click to place. Press Esc to cancel.";
            if (hover.Measured is not { } place) return click;
            var effects = new List<string>();
            double now = Honey(result);
            if (now > 0) effects.Add(Diff(place.Honey / now - 1));
            if (place.Lost.Length > 0) effects.Add("breaks " + ComboNames(place.Lost));
            return effects.Count == 0 ? click : $"{string.Join(", ", effects)}. {click}";
        }
        return putWhenFound ? "Finding the best position. Press Esc to cancel." : ComboPlacementHint;
    }

    private void StopCombo()
    {
        combos.SelectedItems.Clear();
        ShowCombo();
    }

    private void PlaceBest()
    {
        if (combos.Selection is not { } code) return;
        if (doc.AllowedCombos?.Contains(code) == false)
        {
            Change(() => { doc.AllowedCombos.Add(code); if (doc.AllowedCombos.Count >= Data.Combos.Count) doc.AllowedCombos = null; });
            return;
        }
        if (!hive.PlacingCombo) return;
        if (comboBest.TryGetValue(code, out var best))
        {
            if (best != null) Place(best.Hive, best.Slots);
        }
        else
        {
            putWhenFound = true;
            FindCombos();
            UpdateStatus();
        }
    }

    private bool PlaceHover()
    {
        if (hoverPlace is not { Reason: null } place) return false;
        Place(place.Hive, place.Slots);
        return true;
    }

    private void Place(HiveLayout layout, int[] slots)
    {
        StopCombo();
        Change(() => doc.Slots = LayoutStore.Clone(layout).Slots, true);
        Sync(() => hive.SelectCells(slots, slots[0]));
        Sync(RefreshBee);
    }

    private void ComboDetails()
    {
        if (!Data.Combos.TryGetValue(combos.Selection ?? "", out var c)) return;
        var match = closest.GetValueOrDefault(c.Code);
        string[] missing = NeededBees(c).ToArray();
        bool fits = ComboFinder.Placements(c, doc.SlotCount).Any();
        var lines = new List<string> { ComboStatus(match, missing.Length == 0 && fits) };
        if (inactive.Find(x => x.Code == c.Code) is { } stopped) lines[0] = "Not working. " + stopped.Reason + ".";
        lines.AddRange(new[] { comboHoney.Text }.Where(t => t.Length > 1));
        if (doc.AllowedCombos?.Contains(c.Code) == false) lines.Add("Turned off in this hive.");
        if (!fits) lines.Add("This shape needs more unlocked slots.");
        lines.AddRange(c.Text.Select(Times));
        if (c.Mutation != null) lines.Add($"Every bee in this combo needs {("AEIOU".Contains(c.Mutation[0]) ? "an" : "a")} {c.Mutation} mutation.");
        if (match != null) lines.AddRange(match.Requirements.Select(r => $"Slot {r.SlotIndex + 1} needs {r.Reason}."));
        if (missing.Length > 0) lines.Add("Missing: " + string.Join(", ", missing));
        lines.Add("Bees: " + string.Join(", ", c.Slots.Select(s => (s.Gifted ? "Gifted " : "") + engine.BeeName(s.Bee))));
        DetailsDialog(c.Name, string.Join("\r\n", lines));
    }

    private string[] outlined = [];
    /// <summary>The ribbons in the hive, of the hive shown.</summary>
    private void Highlight()
    {
        hive.Highlights.Clear();
        var preview = hoverPlace is { Reason: null } hover ? hover.Hive :
            previewBest && shownCombo != null ? comboBest.GetValueOrDefault(shownCombo)?.Hive : null;
        var shown = !showCombos.Checked ? [] : preview == null ? result.Combos.Where(m => m.IsActive).ToArray() :
            ComboFinder.Active(preview, Data).Where(m => m.Code != shownCombo).ToArray();
        outlined = [.. shown.Select(m => m.Code)];
        foreach (var (group, match) in shown.Index())
            foreach (int i in match.SlotIndexes) hive.Highlights[i] = group;
        hive.Invalidate();
    }

    /// <summary>Combos of this hive, those that work first, then those whose bees are in place but that do nothing.</summary>
    private void RefreshHiveCombos()
    {
        inactive = result.Bees.Count == 0 ? [] : ComboReasons.Inactive(doc, Data, result.Combos);
        var busy = result.Combos.SelectMany(c => c.SlotIndexes).ToHashSet();
        // A shape inside a working combo is no mistake of the player, so it only shows on the Combos tab.
        var broken = inactive.Where(c => !c.SlotIndexes.Any(busy.Contains)).ToArray();
        var colours = HiveLook.Colours(result.Combos.Select(c => c.Code));
        string Colour(string code)
        {
            string key = code + colours[code].ToArgb();
            if (!squares.Images.ContainsKey(key)) squares.Images.Add(key, Square(colours[code], squares.ImageSize.Width));
            return key;
        }
        static string Slots(int[] at) => string.Join(", ", at.Order().Select(i => i + 1));
        hiveCombos.Rows(result.Combos.OrderByDescending(c => gains.GetValueOrDefault(c.Code)?.Fraction ?? 0).ThenBy(c => c.Name)
            .Select(c => new ReportRow(c.Code, [c.Name, gains.TryGetValue(c.Code, out var g) ? Diff(g.Fraction) : "…", Slots(c.SlotIndexes)],
                Tip: $"{c.Name}\r\n{string.Join("\r\n", Data.Combos[c.Code].Text.Select(Times))}", Icon: Colour(c.Code)))
            .Concat(broken.Select(c => new ReportRow(c.Code, [c.Name, "Not working", Slots(c.SlotIndexes)], Tip: c.ToString(), Inactive: true))), ordered: true);
        int active = result.Combos.Count;
        summary.Text = active == 0 && broken.Length == 0 ? "" : $"{active} combo{(active == 1 ? "" : "s")}" + (broken.Length > 0 ? $", {broken.Length} not working" : "");
        summary.ToolTipText = doc.Scenario.ActiveAdjustment().Field == null ? "" : Tuning.Basis(doc.Scenario);
    }

    private void Arrange()
    {
        if (goals.Count == 0)
        {
            tabs.SelectedIndex = CombosTab;
            if (MessageBox.Show(this, "No combos are selected. Find the arrangement of your bees with the most combos?",
                "Arrange for combos", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        }
        var layout = LayoutStore.Clone(doc);
        var codes = goals.ToArray();
        var pins = hive.Pins.Where(i => i < doc.SlotCount).ToArray();
        using var dialog = Dialog("Arrange for combos", 490, 325);
        using var cancel = new CancellationTokenSource();
        var progress = new ProgressBar { Dock = DockStyle.Top, Maximum = 100 };
        var info = Details();
        info.Text = ("Searching." + (pins.Length == 0 ? "" : pins.Length == 1 ? " 1 slot is locked." : $" {pins.Length} slots are locked.") + "\r\n") + string.Join("\r\n", codes.Select(id => Data.Combos.GetValueOrDefault(id)?.Name ?? id));
        var apply = Button("Apply arrangement", () => dialog.DialogResult = DialogResult.OK);
        apply.Enabled = false;
        dialog.Controls.Add(Stack((progress, 0), (info, 100), (Flow(apply,
            Button("Cancel", () => dialog.DialogResult = DialogResult.Cancel)), 0)));
        ArrangeResult? best = null;
        dialog.FormClosing += (_, _) => cancel.Cancel();
        dialog.Shown += async (_, _) =>
        {
            var report = new Progress<double>(v => { if (!progress.IsDisposed) progress.Value = (int)(100 * Math.Clamp(v, 0, 1)); });
            try
            {
                var token = cancel.Token;
                best = await Task.Run(() => ComboArranger.Arrange(layout, Data, codes, pins, cancellationToken: token, progress: report));
                if (dialog.IsDisposed || token.IsCancellationRequested) return;
                var active = best.Combos.Where(c => c.IsActive).ToArray();
                var missing = codes.Except(active.Select(c => c.Code)).Select(id => Data.Combos.GetValueOrDefault(id)?.Name ?? id).ToArray();
                info.Text = $"Active combos ({active.Length})\r\n" + string.Join("\r\n", active.Select(c => c.Name)) +
                    (missing.Length == 0 ? "" : "\r\n\r\nNot possible\r\n" + string.Join("\r\n", missing));
                progress.Visible = false;
                apply.Enabled = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!dialog.IsDisposed) info.Text = ex.Message; }
        };
        if (ShowTool(dialog) == DialogResult.OK && best != null) Change(() =>
        {
            doc.Slots = best.Layout.Slots;
        }, true);
    }
}
