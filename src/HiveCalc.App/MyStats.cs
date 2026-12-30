using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>The few stats the player wants to see beside the hive, and the quick way to any other.</summary>
internal sealed partial class MainWindow
{
    private readonly ReportList myStats = new(("My stats", 165), ("Value", 80), ("Change", 90)) { AccessibleName = "My stats" };
    private readonly TextBox quickStat = SearchBox("Find a stat, such as instant conversion");
    private List<string>? chosenStats;

    private Control BuildMyStats()
    {
        quickStat.TextChanged += (_, _) => RefreshMyStats();
        void Open() { if (myStats.Selection is { } key) ShowNumber(key); }
        myStats.DoubleClick += (_, _) => Open();
        myStats.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) Open(); };
        var choose = Button("Choose...", () => { tabs.SelectedIndex = ResultsTab; resultsShow.SelectedIndex = 0; numbers.Focus(); });
        scenarioHelp.SetToolTip(choose, "Choose or tick stats on the Results tab.");
        var row = Table([100, 0], [0]);
        row.Dock = DockStyle.Top;
        quickStat.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        quickStat.Dock = DockStyle.None;
        row.Controls.Add(quickStat, 0, 0);
        row.Controls.Add(choose, 1, 0);
        var area = Stack((row, 0), (myStats.WholeRows(), 100));
        area.Dock = DockStyle.None;
        return area;
    }

    /// <summary>What the player ticked, else instant conversion in the colour of the hive and the two critical stats.</summary>
    private List<string> MyStats() => chosenStats ?? ["metric:" + (MainColour(doc) is { Length: > 0 } colour ? colour.ToLowerInvariant() : "white") + "Instant", "metric:criticalChance", "metric:criticalPower"];

    private void RefreshMyStats()
    {
        bool search = quickStat.Text.Trim().Length > 0;
        var all = search || MyStats().Any(k => k.StartsWith("game:")) ? figures.Concat(GameFigures()).ToList() : figures;
        var byKey = all.ToDictionary(f => f.Key);
        var shown = search ? all.Where(f => Named(f, quickStat.Text)) : MyStats().Select(byKey.GetValueOrDefault).OfType<Figure>();
        myStats.Rows(shown.Select(f => new ReportRow(f.Key, [f.Key.StartsWith("game:") ? f.Name + ", game page" : f.Name, f.Text, f.Change], Tip: f.Tip)), ordered: true);
    }

    private void KeepStat(string key, bool keep)
    {
        if (MyStats().Contains(key) == keep) return;
        chosenStats = MyStats();
        if (!keep) chosenStats.Remove(key);
        else if (!chosenStats.Contains(key)) chosenStats.Add(key);
        RefreshMyStats();
        try { SafeFile.WriteLines(Program.Files.MyStats, chosenStats); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "Could not store My stats. " + ex.Message; }
    }

    private void ReadMyStats()
    {
        try { if (File.Exists(Program.Files.MyStats)) chosenStats = [.. File.ReadAllLines(Program.Files.MyStats).Where(l => l.Contains(':')).Distinct()]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
