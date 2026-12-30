using System.Text;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private const string LayoutFilter = "Hive layouts (*.hive.json)|*.hive.json|JSON files (*.json)|*.json";
    private static string Recovery => Program.Files.Recovery;
    private static string RecentList => Program.Files.Recent;

    /// <summary>The player's folder for hives. It appears once a file window needs it.</summary>
    private static string HivesFolder()
    {
        try { Directory.CreateDirectory(Program.Files.Hives); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Program.Files.Hives;
    }

    private IEnumerable<string> RecentFiles()
    {
        try { return File.Exists(RecentList) ? File.ReadAllLines(RecentList).Select(Program.Files.Resolve).Where(File.Exists).ToArray() : []; }
        catch (Exception ex) { status.Text = ex.Message; return []; }
    }

    private void Remember(string path)
    {
        try
        {
            SafeFile.WriteLines(RecentList, RecentFiles().Prepend(Path.GetFullPath(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(10));
        }
        catch (Exception ex) { status.Text = $"Could not save recent files. {ex.Message}"; }
    }

    private void SaveRecovery()
    {
        recoveryTimer.Stop();
        if (!Dirty) return;
        try { LayoutStore.Save(Recovery, doc, backup: false); }
        catch (Exception ex) { status.Text = $"Recovery copy failed. {ex.Message}"; }
    }

    /// <summary>After an unexpected error. True when there was unsaved work and it is on disk.</summary>
    internal bool KeepAfterError()
    {
        try
        {
            if (capture || IsDisposed || !Dirty) return false;
            LayoutStore.Save(Recovery, doc, backup: false);
            return true;
        }
        catch (Exception) { return false; }
    }

    private void RemoveRecovery()
    {
        try { if (File.Exists(Recovery)) File.Delete(Recovery); }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void CommitEdits()
    {
        foreach (var grid in new[] { custom, amuletGrid, rolls, buffs, permanent })
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
        Validate();
    }

    private bool ConfirmClose()
    {
        CommitEdits();
        return !Dirty || MessageBox.Show(this, $"Save changes to {doc.Name}?", ProgramNames.DisplayName,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch
        {
            DialogResult.Yes => Save(false),
            DialogResult.No => true,
            _ => false
        };
    }

    private void New()
    {
        if (ConfirmClose()) Reset(EmptyHive(), null, false);
    }

    private string? ChooseLayout()
    {
        using var open = new OpenFileDialog { Filter = LayoutFilter, InitialDirectory = HivesFolder() };
        return open.ShowDialog(this) == DialogResult.OK ? open.FileName : null;
    }

    private void Open(string? path = null, bool template = false)
    {
        path ??= ChooseLayout();
        if (path == null) return;
        // An example is a starting point. However it was opened, its file stays as it is.
        template |= InProgramExamples(path);
        try
        {
            if (!ConfirmClose()) return;
            var layout = Engine.Load(path);
            Reset(layout, template ? null : path, template);
            var bonus = Honeyday.CustomBonus(layout);
            if (bonus != HoneydayBonus.Off && MessageBox.Show(this,
                $"This hive has a custom Honeyday bonus. Replace those two effects with {Honeyday.Names[(int)bonus]} in Field and buffs? This also replaces any existing Honeyday setting.",
                "Use the Honeyday setting", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                Change(() => Honeyday.ConvertCustom(doc));
                Sync(() => { RefreshOther(); RefreshBuffs(); });
            }
            if (template) LoadReports(path); // the unsaved copy takes the reports along
            else Remember(path);
        }
        catch (Exception ex)
        {
            string previous = SafeFile.BackupOf(path);
            if (!File.Exists(previous)) { Error($"Could not open {Path.GetFileName(path)}.", ex); return; }
            if (MessageBox.Show(this, $"Could not open {Path.GetFileName(path)}.\r\n\r\n{ex.Message}\r\n\r\nOpen the version before the last save instead?", ProgramNames.DisplayName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) Open(previous, true);
        }
    }

    private static bool InProgramExamples(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Program.Examples), StringComparison.OrdinalIgnoreCase);

    private bool Save(bool saveAs)
    {
        CommitEdits();
        string? path = file;
        if (saveAs || path == null)
        {
            using var save = new SaveFileDialog { InitialDirectory = HivesFolder(), Filter = LayoutFilter,
                FileName = Path.GetFileName(file) ?? SafeName() + ".hive.json", DefaultExt = "hive.json",
                SupportMultiDottedExtensions = true };
            if (save.ShowDialog(this) != DialogResult.OK) return false;
            path = save.FileName;
            if (InProgramExamples(path))
            {
                MessageBox.Show(this, "The examples of the program stay as they are. Choose another folder.", ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }
        try
        {
            Engine.Save(path, doc);
            SaveReports(path, newPath: path != file);
            file = path;
            saved = current;
            RefreshHeadline();
            RefreshResults();
            UpdateTitle();
            Remember(path);
            RemoveRecovery();
            if (mineOnceSaved) { mineOnceSaved = false; MarkMine(Minute(DateTime.Now)); }
            RefreshMine();
            return true;
        }
        catch (Exception ex) { Error("Could not save the layout.", ex); return false; }
    }

    private string SafeName() => string.Join("_", (doc.Name ?? "Hive").Split(Path.GetInvalidFileNameChars()));
    private void Export(bool picture)
    {
        CommitEdits();
        using var save = new SaveFileDialog { InitialDirectory = HivesFolder(), FileName = SafeName(),
            Filter = picture ? "PNG image|*.png" : "CSV file|*.csv" };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (picture)
            {
                using var image = hive.Picture();
                image.Save(save.FileName, System.Drawing.Imaging.ImageFormat.Png);
                return;
            }
            var calculated = engine.Calculate(doc);
            using var writer = new StreamWriter(save.FileName, false, new UTF8Encoding(true));
            void Row(params string[] cells) => writer.WriteLine(string.Join(",", cells.Select(Csv)));
            Row("Group", "Stat", "Total", "Base", "Flat", "+%", "Multiplier", "Change");
            foreach (var metric in calculated.Metrics)
                Row(metric.Group, metric.Name, Value(metric.Value, metric.Format, true), "", "", "", "", "");
            foreach (var s in Totals(calculated))
                Row(s.Group, s.Stat, Value(s.Total, s.Format, true), s.Base.ToString("G"), s.Flat.ToString("G"), Value(s.Pct, "%", true),
                    s.Mul.ToString("G"), Difference(s));
            status.Text = $"Saved {save.FileName}";
        }
        catch (Exception ex) { Error("Could not export this layout.", ex); }
    }

    private void Error(string title, Exception ex) => MessageBox.Show(this, title + "\r\n\r\n" + ex.Message,
        ProgramNames.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
}
