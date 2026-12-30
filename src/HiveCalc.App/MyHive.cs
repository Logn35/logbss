using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>"My hive" is the last entry of hives.json, the same one the hourly reports go to. Nothing here looks at file names.</summary>
internal sealed partial class MainWindow
{
    private readonly ToolStripMenuItem openMine = new("Open &my hive"), thisIsMine = new("Set as c&urrent hive...");
    private Button startMine = null!, startSetUp = null!, startChoose = null!;
    private List<ExampleHive>? examples;
    private List<ExampleHive> Examples
    {
        get
        {
            if (examples != null) return examples;
            try { examples = ExampleList.Load(Program.Examples).Hives; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { status.Text = ex.Message; }
            return examples ??= [];
        }
    }

    private static string HiveFileName(string path) => Path.GetFileName(path) is var name && name.EndsWith(".hive.json", StringComparison.OrdinalIgnoreCase) ? name[..^10] : name;

    /// <summary>Where the hive in use is now. Hives from the old program folder are found at their new place.</summary>
    private string? MyHivePath => Library.Mine is { } mine ? Program.Files.Resolve(mine.Layout) : null;

    private void RefreshMine()
    {
        string? name = Library.Mine?.Name;
        openMine.Text = name == null ? "Choose &my hive..." : "Open &my hive: " + name.Replace("&", "&&");
        thisIsMine.Enabled = !(file != null && SameFile(MyHivePath, file));
        startMine.Visible = name != null;
        startSetUp.Visible = startChoose.Visible = name == null;
        startMine.Text = "Open my hive: " + (name?.Length > 45 ? name[..44] + "…" : name);
    }

    private void OpenMine()
    {
        if (MyHivePath is not { } path) { ChooseMine(null); return; }
        if (File.Exists(path)) { Open(path); return; }
        if (MessageBox.Show(this, $"Could not find {Library.Mine!.Name}:\r\n{path}\r\n\r\nDo you want to locate the hive file?", "Open my hive",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) ChooseMine(Library.Mine);
    }

    /// <param name="lost">The entry whose file is gone. The chosen file takes its place, with its reports.</param>
    private void ChooseMine(HiveUse? lost)
    {
        if (ChooseLayout() is not { } path) return;
        Open(path);
        // An example, or a file that did not open, cannot be the player's hive.
        if (SameFile(file, path)) MarkMine(lost?.From ?? Minute(DateTime.Now));
        else if (current.Length > 0 && file == null) status.Text = "This is a copy of an example. Save it, then choose File > Set as current hive.";
    }

    private static DateTime Minute(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);

    private bool MarkMine(DateTime from)
    {
        try { Library.Use(new(from, doc.Name is { Length: > 0 } name ? name : HiveFileName(file!), Path.GetFullPath(file!))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error("Could not save your current hive selection.", ex); return false; }
        RefreshMine();
        status.Text = $"{Library.Mine!.Name} is now your current hive.";
        return true;
    }

    private void ThisIsMine() => UseThisHive(this);

    private void OpenExample()
    {
        using var dialog = Dialog("Open an example", 640, 460);
        var list = new ReportList(("Hive", 250), ("Color", 60), ("Description", 270));
        var ok = Button("Open", () => dialog.DialogResult = DialogResult.OK);
        var cancel = Button("Cancel", dialog.Close);
        list.DoubleClick += (_, _) => ok.PerformClick();
        list.SelectedIndexChanged += (_, _) => ok.Enabled = list.Selection != null;
        (dialog.AcceptButton, dialog.CancelButton) = (ok, cancel);
        list.Rows(Examples.Select(e => new ReportRow(e.Path, [e.Name, e.Colour, e.About], e.Kind, Tip: e.About)), ordered: true);
        dialog.Controls.Add(Stack((Label("Examples open as a copy. The original is not changed."), 0), (list.WholeRows(), 100), (Flow(ok, cancel), 0)));
        dialog.Shown += (_, _) => { if (list.Items.Count > 0) list.Items[0].Selected = true; list.Focus(); };
        if (ShowTool(dialog) == DialogResult.OK && list.Selection is string path) Open(path, true);
    }
}
