using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>Every result and stat in one list, with the sources of the chosen one.</summary>
internal sealed partial class MainWindow
{
    private readonly ReportList numbers = new(("Result or stat", 270), ("Value", 110), ("Change", 90)) { CheckBoxes = true, AccessibleName = "Results" };
    private readonly TextBox numberSearch = SearchBox("Find a stat, such as instant conversion");
    private readonly ComboBox resultsShow = Pick(140, "Results and stats", "Game stats", "Each bee", "Buff uptime", "Abilities", "Warnings");
    private const int GameView = 1;
    private readonly ReportList gameStats = new(("Stat", 210), ("Value", 100), ("Change", 90)) { CheckBoxes = true, AccessibleName = "Game stats" };
    private readonly ComboBox gameWith = Pick(170, "no token buffs", "average while farming");
    private readonly Label gameWithName = Label("With");
    private readonly ReportList sources = new(("Where it comes from", 310), ("Amount", 125), ("Counts for", 225)) { AccessibleName = "Where it comes from" };
    private readonly ReportList beeStats = new(("Slot", 48), ("Bee", 160), ("Value", 112));
    private readonly ComboBox beeStat = Combo();
    private readonly ReportList uptimes = new(("Buff", 172), ("Amount", 72), ("Uptime", 72), ("Mode", 65));
    private readonly ReportList procs = new(("Source", 140), ("Effect", 560));
    private readonly ReportList warnings = new(("Warning", 710));
    private readonly Label numberTitle = Heading("", 1.1f), numberHow = Label("");
    private CalcResult? baseline;

    private static readonly Dictionary<string, string> PlainNames = new()
    {
        ["honeyIndex"] = "Honey per hour", ["robust"] = "Cautious estimate", ["fill"] = "Bag and balloon after the trip", ["capacity"] = "Capacity in this field",
        ["bestGatherMinutes"] = "Best minutes in the field", ["convertMinutes"] = "Minutes to convert", ["grossRate"] = "Pollen per second",
        ["gatherShare"] = "Time spent gathering", ["pollenPerCycle"] = "Pollen converted per trip", ["balloonBags"] = "Balloon, counted in bags",
        ["honeyPerCycle"] = "Honey per trip", ["cycleMinutes"] = "Whole trip with converting (min)", ["balloonsPerSecond"] = "Balloons per second",
        ["bluePollen"] = "Blue pollen in this field", ["redPollen"] = "Red pollen in this field", ["whitePollen"] = "White pollen in this field",
        ["honeyMultiplier"] = "Honey per pollen at the hive", ["bestHoneyPerHour"] = "Honey per hour at the best minutes"
    };
    private static string PlainName(Metric m) => PlainNames.GetValueOrDefault(m.Id, m.Name);

    private static readonly string[] Parts = ["Honey", "Instant conversion", "Critical", "Pollen", "Converting", "Tokens and balloons", "Capacity", "Attack", "Movement", "Fields", "Nectar", "Other", "More about the trip", "Game stats"];
    private static readonly string[] First = ["honeyIndex", "honeyLow", "honeyHigh", "fieldHoneyShare", "honeyPerCycle", "cycleMinutes", "robust", "bestHoneyPerHour", "blueInstant", "redInstant", "whiteInstant", "criticalChance",
        "criticalPower", "grossRate", "convertMinutes", "honeyMultiplier", "balloonsPerSecond", "capacity", "fill", "bestGatherMinutes"];
    private static string PartOf(Metric m) => m.Id switch
    {
        "honeyIndex" or "honeyLow" or "honeyHigh" or "fieldHoneyShare" or "honeyPerCycle" or "cycleMinutes" or "robust" or "bestHoneyPerHour" => "Honey",
        "blueInstant" or "redInstant" or "whiteInstant" or "instantShare" => "Instant conversion",
        "grossRate" => "Pollen", "convertMinutes" or "honeyMultiplier" => "Converting", "balloonsPerSecond" or "tokenLinks" => "Tokens and balloons", "fill" => "Capacity",
        _ => m.Group is "Critical" or "Pollen" or "Capacity" or "Attack" or "Movement" or "Nectar" ? m.Group : m.Group == "Conversion" ? "Converting" : "More about the trip"
    };
    private static string PartOf(StatTotal s) => s.Group switch
    {
        "Conversion" => s.Stat.Contains("Instant") ? "Instant conversion" : "Converting", "Honey" => "Converting", "Tokens" => "Tokens and balloons", "Field" => "Fields",
        _ => Parts.Contains(s.Group) ? s.Group : "Other"
    };

    private sealed record Figure(string Key, string Name, string Part, string Text, string Change, string Tip);
    /// <summary>All results, then all stats, with what changed since the hive compared with.</summary>
    private List<Figure> Figures()
    {
        List<Figure> all = [];
        foreach (var m in result.Metrics.Where(m => m.Id is not ("honeyPerHour" or "outsideSample") && !(doc.Scenario.GoHomeWhenFull && m.Id == "bestGatherMinutes")).OrderBy(m => Array.IndexOf(First, m.Id) is >= 0 and int i ? i : First.Length))
        {
            string format = m.Id == "bagSeconds" ? "seconds" : m.Id == "fill" ? "percent" : m.Format;
            string change = baseline?.Metrics.FirstOrDefault(b => b.Id == m.Id) is { } old && old.Value != m.Value ? Delta(m.Value - old.Value, format) : "";
            all.Add(new("metric:" + m.Id, PlainName(m), PartOf(m), Value(m.Value, format), change, $"{PlainName(m)}   {Value(m.Value, format, true)}\r\n{ComboNames(m.Explanation)}"));
        }
        foreach (var s in Totals(result).Where(s => s.Stat is not ("Critical Chance" or "Critical Power")).OrderBy(s => s.Stat))
            all.Add(new("stat:" + s.Stat, s.Stat, PartOf(s), Value(s.Total, s.Format), Difference(s) is "0" or "0%" ? "" : Difference(s),
                $"{s.Stat}   {Value(s.Total, s.Format, true)}\r\nBase {s.Base:G}   Flat {s.Flat:G}   {Value(s.Pct, "%", true)}   ×{s.Mul:G}"));
        return all;
    }
    private List<Figure> figures = [];
    private static bool Named(Figure f, string query) => query.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => f.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    private Control BuildResults()
    {
        numbers.SelectedIndexChanged += (_, _) => { if (!numbers.Updating && numbers.Selection != null) ShowSources(); };
        numbers.ItemChecked += (_, e) => { if (!numbers.Updating && !syncing) KeepStat(e.Item.Name, e.Item.Checked); };
        gameStats.SelectedIndexChanged += (_, _) => { if (!gameStats.Updating && gameStats.Selection != null) ShowSources(); };
        gameStats.ItemChecked += (_, e) => { if (!gameStats.Updating && !syncing) KeepStat(e.Item.Name, e.Item.Checked); };
        gameWith.AccessibleName = "With";
        scenarioHelp.SetToolTip(gameWith, "The game shows no token buffs when you stand at the hive.");
        gameWith.SelectedIndexChanged += (_, _) => { RefreshNumbers(); RefreshMyStats(); };
        numberSearch.Dock = DockStyle.None;
        numberSearch.Width = 260;
        numberSearch.TextChanged += (_, _) => RefreshNumbers();
        beeStat.SelectedIndexChanged += (_, _) => RefreshBeeStats();
        beeStat.AccessibleName = "Result of each bee";
        resultsShow.AccessibleName = "Show";
        Control[] views = [numbers.WholeRows(), gameStats.WholeRows(), Stack((beeStat, 0), (beeStats.WholeRows(), 100)), uptimes.WholeRows(), procs.WholeRows(), warnings.WholeRows()];
        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.AddRange(views);
        numberTitle.Margin = new Padding(3, 5, 3, 3);
        var right = Stack((numberTitle, 0), (numberHow, 0), (sources.WholeRows(), 100), (Flow(Button("Details...", NumberDetails)), 0));
        right.SizeChanged += (_, _) => numberTitle.MaximumSize = numberHow.MaximumSize = new Size(Math.Max(80, right.Width - this.Px(10)), 0);
        var with = Flow(gameWithName, gameWith);
        (with.WrapContents, with.Margin) = (false, Padding.Empty);
        void ShowView()
        {
            for (int i = 0; i < views.Length; i++) views[i].Visible = i == resultsShow.SelectedIndex;
            numberSearch.Visible = resultsShow.SelectedIndex == 0;
            with.Visible = resultsShow.SelectedIndex == GameView;
            right.Visible = resultsShow.SelectedIndex <= GameView;
            if (tabs.SelectedIndex == ResultsTab) RefreshNumbers();
            tabs.SelectedTab?.PerformLayout();
        }
        resultsShow.SelectedIndexChanged += (_, _) => { ShowView(); right.Parent?.PerformLayout(); };
        ShowView();
        foreach (var list in new[] { uptimes, procs, warnings, sources, beeStats })
            list.DoubleClick += (_, _) => { if (list.SelectedItems.Count > 0) DetailsDialog(list.SelectedItems[0].Text, list.SelectedItems[0].ToolTipText.ReplaceLineEndings("\r\n")); };
        var left = Stack((Flow(Label("Show"), resultsShow, numberSearch, with), 0), (host, 100),
            (Flow(Button("Hourly reports...", CompareReport), Button("What I would lose without...", WhatMatters), Button("Export to CSV...", () => Export(false))), 0));
        var head = BuildFacts();
        var page = new Arranged(p =>
        {
            var size = p.ClientSize;
            int width = resultsShow.SelectedIndex > GameView ? size.Width : size.Width * 52 / 100, top = head.GetPreferredSize(new(size.Width, 0)).Height + this.Px(4);
            head.SetBounds(0, 0, size.Width, top);
            left.SetBounds(0, top, width, size.Height - top);
            right.SetBounds(width + 4, top, Math.Max(0, size.Width - width - 4), size.Height - top);
        }) { Dock = DockStyle.Fill };
        (head.Dock, left.Dock, right.Dock) = (DockStyle.None, DockStyle.None, DockStyle.None);
        page.Controls.AddRange([head, left, right]);
        resultsPage = page;
        return page;
    }

    private Arranged resultsPage = null!;
    private bool started, startShown = true;
    private readonly FlowLayoutPanel welcome = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(18, 18, 6, 6) };
    /// <summary>In place of the tabs until there is a hive.</summary>
    private Control BuildStart()
    {
        startMine = Button("Open my hive", OpenMine);
        startMine.UseMnemonic = false;
        startSetUp = Button("Set up my hive...", SetUp);
        startChoose = Button("Choose a file...", () => ChooseMine(null));
        welcome.Controls.AddRange([Heading("Which hive do you want to see?", 1.22f), startMine, startSetUp, startChoose, Button("Open an example...", OpenExample),
            Button("Start with an empty hive", StartEmpty)]);
        RefreshMine();
        return welcome;
    }
    private void ShowStart(bool show)
    {
        (welcome.Visible, tabs.Visible, hivePanel.Enabled) = (show, !show, !show);
        foreach (Control part in strip.Controls) part.Visible = !show;
        count.Visible = summary.Visible = !show;
        if (show == startShown) return;
        startShown = show;
        ShowUnfilled();
        UpdateStatus();
        beesPage.PerformLayout();
    }

    private static string PlainColour(string id) => id switch { "blueInstant" => "Blue", "redInstant" => "Red", _ => "White" };

    private string[] StatsBehind(string id) => id switch
    {
        "criticalChance" => ["Critical Chance"],
        "criticalPower" => ["Critical Power"],
        "blueInstant" or "redInstant" or "whiteInstant" =>
            ["Instant Conversion", "Unique Instant Conversion", $"Instant {doc.Scenario.Field} Conversion",
             $"Instant {PlainColour(id)} Conversion", $"Unique Instant {PlainColour(id)} Conversion"],
        "capacity" => ["Capacity", "Blue Field Capacity", "Red Field Capacity", "White Field Capacity", doc.Scenario.Field + " Capacity"],
        "convertMinutes" => ["Convert Rate", "Convert Rate At Hive", "Convert Amount"],
        "grossRate" or "fill" or "bestGatherMinutes" => ["Pollen", "Blue Pollen", "Red Pollen", "White Pollen", "Bee Gather Pollen", "Bee Ability Pollen", doc.Scenario.Field + " Pollen"],
        _ => ["Pollen", .. MainColour(doc) is { Length: > 0 } colour ? new[] { colour + " Pollen" } : ["Blue Pollen", "Red Pollen", "White Pollen"], "Bee Gather Pollen", "Bee Ability Pollen", "Honey Per Pollen", "Honey At Hive", "Convert Rate", "Capacity"]
    };

    /// <summary>Opens Results at the sources of this number.</summary>
    private void ShowNumber(string key)
    {
        Sync(() => numberSearch.Clear());
        bool game = key.StartsWith("game:");
        resultsShow.SelectedIndex = game ? GameView : 0;
        tabs.SelectedIndex = ResultsTab;
        RefreshNumbers();
        var list = game ? gameStats : numbers;
        list.Pick(key);
        ShowSources();
        list.Focus();
    }

    private void ShowGameStats()
    {
        if (startShown) return;
        resultsShow.SelectedIndex = GameView;
        tabs.SelectedIndex = ResultsTab;
        gameStats.Focus();
    }

    private void FindStat()
    {
        if (startShown) return;
        if (tabs.SelectedIndex != ResultsTab) { tabs.SelectedIndex = BeesTab; quickStat.Focus(); quickStat.SelectAll(); return; }
        resultsShow.SelectedIndex = 0;
        numberSearch.Focus();
        numberSearch.SelectAll();
    }

    private void RefreshNumbers()
    {
        if (syncing) return;
        Sync(() =>
        {
            numbers.Rows((numberSearch.Text.Trim().Length > 0 ? figures.Concat(GameFigures()) : figures).Where(f => Named(f, numberSearch.Text)).OrderBy(f => Array.IndexOf(Parts, f.Part))
                .Select(f => new ReportRow(f.Key, [f.Name, f.Text, f.Change], f.Part, f.Tip)), true, ordered: true);
            var kept = MyStats();
            foreach (ListViewItem item in numbers.Items) if (item.Checked != kept.Contains(item.Name)) item.Checked = !item.Checked;
            if (resultsShow.SelectedIndex != GameView) return;
            gameStats.Rows(GameFigures().Select(f => new ReportRow(f.Key, [f.Name, f.Text, f.Change], f.Part, f.Tip)), true, ordered: true);
            foreach (ListViewItem item in gameStats.Items) if (item.Checked != kept.Contains(item.Name)) item.Checked = !item.Checked;
        });
        ShowSources();
    }

    /// <summary>The stats of the game, made only when something shows them.</summary>
    private List<Figure> GameFigures()
    {
        var key = (result, baseline, gameWith.SelectedIndex);
        if (gameKey == key) return gameFigures;
        gameKey = key;
        CalcResult Page(HiveLayout hive) => engine.Calculate(StatPage.WithoutTokens(hive, Data));
        gameNow = gameWith.SelectedIndex == 0 ? Page(doc) : result;
        var old = baselineHive == null ? null : gameWith.SelectedIndex == 0 ? Page(baselineHive) : baseline;
        return gameFigures = [.. StatPage.Lines.Select(line =>
        {
            double? now = StatPage.Value(line, gameNow), before = old == null ? null : StatPage.Value(line, old);
            string text = StatPage.Text(line, now), change = before == null || StatPage.Text(line, before) == text ? "" : Delta(now!.Value - before.Value, text.EndsWith('%') ? "%" : "number");
            return new Figure(line.Key, line.Name, line.Group, text, change, now is double v ? $"{line.Name}   {v:G}" : "Not known to the calculator");
        })];
    }
    private (CalcResult?, CalcResult?, int) gameKey;
    private CalcResult gameNow = new();
    private List<Figure> gameFigures = [];

    private string? ChosenKey => resultsShow.SelectedIndex == GameView ? gameStats.Selection : numbers.Selection;
    private PageLine? ChosenLine => ChosenKey is { } key && key.StartsWith("game:") ? StatPage.Lines.FirstOrDefault(l => l.Key == key) : null;
    private CalcResult Behind => ChosenLine == null ? result : gameNow;
    private Figure? ChosenFigure => (ChosenLine == null ? figures : GameFigures()).Find(f => f.Key == ChosenKey);
    private Metric? ChosenMetric => ChosenKey is { } key && key.StartsWith("metric:") ? result.Metrics.FirstOrDefault(m => m.Id == key[7..]) : null;
    private string[] ChosenStats => ChosenKey is not { } key ? [] : ChosenLine is { } line ? line.Stats : ChosenMetric is { } m ? StatsBehind(m.Id) : [key[(key.IndexOf(':') + 1)..]];

    private void ShowSources()
    {
        var figure = ChosenFigure;
        numberTitle.Text = figure == null ? "" : $"{figure.Name}   {figure.Text}";
        string how = ChosenMetric is { } m ? ComboNames(m.Explanation) : "";
        if (ChosenMetric?.Id is "blueInstant" or "redInstant" or "whiteInstant" && PlainColour(ChosenMetric.Id) is var colour)
        {
            double all = result.Stats.GetValueOrDefault("Instant Conversion")?.Total ?? 0, own = result.Stats.GetValueOrDefault($"Instant {colour} Conversion")?.Total ?? 0;
            if (Math.Abs(1 - (1 - all) * (1 - own) - ChosenMetric.Value) < 1e-6) how = $"Of the pollen left after {Value(all, "%")}, another {Value(own, "%")} converts.";
        }
        if (ChosenLine is { } line) how = line.Stats.Length == 0 ? "Not known to the calculator." : line.Stats.Length > 1 ?
            $"Of the pollen left after {Value(gameNow.Stats.GetValueOrDefault(line.Stats[0])?.Total ?? 0, "%")}, another {Value(gameNow.Stats.GetValueOrDefault(line.Stats[1])?.Total ?? 0, "%")} converts." : "";
        scenarioHelp.SetToolTip(numberHow, how);
        numberHow.Text = how.IndexOf(". ") is > 0 and int end ? how[..(end + 1)] : how;
        string Counts(string stat, Contribution c) => !c.Active ? c.Note ?? "Not now" : !string.IsNullOrEmpty(c.Note) ? ComboNames(c.Note) :
            stat is "Instant Conversion" or "Unique Instant Conversion" ? "all pollen" : new[] { "Blue", "Red", "White" }.FirstOrDefault(x => stat.EndsWith($"Instant {x} Conversion")) is { } only ? only.ToLowerInvariant() + " pollen" : "";
        bool one = ChosenMetric == null;
        // Largest source first within each stat. Flat amounts, percentages and multipliers follow each other.
        sources.Rows(ChosenStats.Select(s => Behind.Stats.GetValueOrDefault(s)).OfType<StatTotal>().Where(t => t.Contributions.Any(c => c.Active || one)).SelectMany(t => t.Contributions
            .Where(c => (c.Active || one) && c.Value != (c.Op == EffectOp.Mul ? 1 : 0)).OrderByDescending(c => c.Active).ThenByDescending(c => c.Op).ThenByDescending(c => Math.Abs(c.Value))
            .Select((c, i) => new ReportRow($"{t.Stat} {i}", [ComboNames(c.Source), Amount(c.Value, c.Op), Counts(t.Stat, c)], $"{t.Stat}   {Value(t.Total, t.Format)}",
                Tip: $"{ComboNames(c.Source)}   {Value(c.Value, c.Op.ToString(), true)} {t.Stat}\r\n{ComboNames(c.Note ?? "")}", Inactive: !c.Active))), ordered: true);
    }

    private void NumberDetails()
    {
        if (ChosenFigure is not { } figure) return;
        var lines = ChosenStats.Where(Behind.Stats.ContainsKey).Select(k => Behind.Stats[k])
            .Select(t => t.Stat + "   " + Value(t.Total, t.Format) + "\r\n" + string.Join("\r\n",
                t.Contributions.Where(c => c.Active).Select(c => $"  {c.Source}   {Amount(c.Value, c.Op)}")));
        DetailsDialog(figure.Name, $"{figure.Name}   {figure.Text}\r\n{ChosenMetric?.Explanation}\r\n\r\n" + string.Join("\r\n\r\n", lines));
    }

    private static string Delta(double value, string format)
    {
        if (format == "multiplier") format = "number";
        string formatted = Value(Math.Abs(value), format);
        if (value != 0 && formatted is "0" or "0%") formatted = "<0.01" + (formatted.EndsWith('%') ? "%" : "");
        return (value < 0 ? "-" : value > 0 ? "+" : "") + formatted;
    }

    private string Difference(StatTotal total) => baseline == null ? "" :
        Delta(total.Total - (baseline.Stats.GetValueOrDefault(total.Stat)?.Total ?? total.Base), total.Format);

    private IEnumerable<StatTotal> Totals(CalcResult calculated)
    {
        foreach (var stat in calculated.Stats.Values) yield return stat;
        if (baseline == null) yield break;
        // Removing the last source still needs a row to show the change.
        foreach (var old in baseline.Stats.Values)
            if (!calculated.Stats.ContainsKey(old.Stat))
                yield return new StatTotal { Stat = old.Stat, Base = old.Base, Total = old.Base,
                    Group = old.Group, Format = old.Format };
    }

    private void RefreshResults()
    {
        ShowStart(result.Bees.Count == 0 && !started);
        figures = Figures();
        RefreshHiveCombos();
        RefreshNumbers();
        RefreshMyStats();
        resultsPage.PerformLayout();
        var columns = result.Bees.SelectMany(b => b.Stats.Keys).Distinct().ToArray();
        if (!columns.SequenceEqual(beeStat.Items.Cast<string>()))
        {
            string selected = beeStat.Text.Length == 0 ? "Class Pollen" : beeStat.Text;
            beeStat.Items.Clear();
            beeStat.Items.AddRange(columns);
            beeStat.SelectedIndex = columns.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(columns, selected));
        }
        RefreshBeeStats();
        var tokenUptimes = result.Metrics.Where(m => m.Id is "tornadoUptime" or "glitchUptime")
            .Select(m => new ReportRow(m.Id, [m.Id == "tornadoUptime" ? "Tornado" : "Glitch", "—", Value(m.Value, "%"), "Auto"],
                Tip: m.Explanation));
        uptimes.Rows(tokenUptimes.Concat(result.BuffStates.Where(p => p.Value.Active || p.Value.Auto && BuffOn(p.Key))
            .OrderByDescending(p => p.Value.Auto).ThenBy(p => Data.Buffs.GetValueOrDefault(p.Key)?.Name).Select(p =>
            {
                var b = p.Value;
                string name = Data.Buffs.GetValueOrDefault(p.Key)?.Name ?? p.Key;
                return new ReportRow(p.Key, [name, Number(b.Amount), Value(b.Uptime, "%"), b.Auto ? "Auto" : "Manual"],
                    Tip: $"{name}   {b.Amount:G}   {Value(b.Uptime, "%", true)}\r\n{ComboNames(b.Note ?? "")}");
            })));
        procs.Rows(result.Procs.Select((p, i) => new ReportRow(i.ToString(), [p.Source, p.Text], Tip: p.Text)));
        warnings.Rows(result.Warnings.Distinct().DefaultIfEmpty("No warnings").Select(w => new ReportRow(w,
            [w.Replace("BalloonFieldBoostFactor", "the balloon size setting in Advanced")], Tip: w)));
    }

    private void RefreshBeeStats()
    {
        string key = beeStat.Text;
        beeStats.Rows(result.Bees.Select(b => new ReportRow(b.SlotIndex.ToString(),
            [(b.SlotIndex + 1).ToString(), engine.BeeName(b.Bee), b.Stats.TryGetValue(key, out double v) ? Value(v, key.EndsWith(" Time") ? "seconds" : "number") : ""],
            Tip: string.Join("\r\n", b.Stats.Select(p => $"{p.Key}   {p.Value:G}")))));
    }
}
