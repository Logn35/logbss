using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private Bitmap? captureTarget;
    private string captureTool = "";

    internal void CaptureSelection(int slot) => hive.SelectCells([slot - 1], slot - 1);

    internal void CaptureCombo(string code, bool verifyPlacement)
    {
        comboShow.SelectedIndex = 1; // All combos, including combos already active.
        if (!Data.Combos.TryGetValue(code, out var combo)) throw new ArgumentException("Unknown combo " + code);
        comboFilter.Text = combo.Name;
        combos.Pick(code);

        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!comboBest.ContainsKey(code) && timeout.Elapsed < TimeSpan.FromSeconds(20))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        RefreshCombos();
        PreviewBest(true);
        if (!verifyPlacement) return;

        var before = current;
        if (comboBest.GetValueOrDefault(code) is not { } best || !putCombo.Enabled || !hive.PlacingCombo)
            throw new InvalidOperationException("Expected a placeable combo.");
        putCombo.PerformClick();
        if (HiveChanges.Slots(doc, best.Hive).Length != 0 || current == before)
            throw new InvalidOperationException("Place automatically did not apply the best position.");
        History(true);
        if (current != before || history.UndoName != null)
            throw new InvalidOperationException("One Undo did not restore the starting hive.");
    }

    internal void CaptureDialog(string name, Bitmap target)
    {
        captureTarget = target;
        captureTool = name.ToLowerInvariant();
        switch (captureTool)
        {
            case "": return;
            case "upgrades": Upgrades(); break;
            case "inventory": MyBeequips(); break;
            case "optimize": case "optimized": Optimize(); break;
            case "what matters most": WhatMatters(); break;
            case "compare": Compare(); break;
            case "compare report": CompareReport(); break;
            case "discord": SetUpDiscord(this); break;
            case "arrange": goals.Add("HC388"); Arrange(); break;
            case "sticker stack": StickerStack(); break;
            case "sensitivity": Analyse(false); break;
            case "swap": Analyse(true); break;
            case "limits": EditLimits(this); break;
            case "setup": AskSetup(LayoutStore.Clone(doc), 0); break;
            case "setup gathering": AskSetup(LayoutStore.Clone(doc), 1); break;
            case "setup gear": AskSetup(LayoutStore.Clone(doc), 2); break;
            case "setup finish": AskSetup(LayoutStore.Clone(doc), 3); break;
            case "advanced": Advanced(); break;
            case "blooms": OpenBlooms(); break;
            case "badges": Badges(); break;
            case "honeyday": CompareHoneyday(); break;
            case "help": HelpText(); break;
            case "about": About(); break;
            default: throw new ArgumentException("Unknown dialog " + name);
        }
    }

    private DialogResult ShowTool(Form dialog)
    {
        if (captureTarget == null) return dialog.ShowDialog(this);
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = Location;
        static IEnumerable<Control> Children(Control control) =>
            control.Controls.Cast<Control>().SelectMany(c => Children(c).Prepend(c));
        var buttons = Children(dialog).OfType<Button>().ToArray();
        var totals = captureTool == "optimized"
            ? Children(dialog).OfType<ReportList>().Single(list => list.AccessibleName == "Current and new") : null;
        var reportSummary = captureTool == "compare report"
            ? Children(dialog).OfType<Label>().Single(label => label.Name == "reportSummary") : null;
        using var timer = new System.Windows.Forms.Timer { Interval = 200 };
        int ticks = 0;
        dialog.Shown += (_, _) =>
        {
            if (captureTool == "optimized") buttons.First(b => b.Text == "Search").PerformClick();
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            if (++ticks > 150) { dialog.Close(); return; }
            if (buttons.Any(b => !b.Enabled && b.Text is "Calculate" or "Search" or "Search again" or "Apply arrangement") ||
                Children(dialog).OfType<Label>().Any(l => l.Text == "Calculating...") ||
                (totals is { Items.Count: 0 } && buttons.Any(b => b.Text == "Search again")) ||
                reportSummary is { Text.Length: 0 }) return;
            timer.Stop();
            dialog.DrawToBitmap(captureTarget, new Rectangle((Width - dialog.Width) / 2, (Height - dialog.Height) / 2,
                dialog.Width, dialog.Height));
            dialog.Close();
        };
        dialog.ShowDialog(this);
        if (ticks > 150) throw new TimeoutException(dialog.Text);
        return DialogResult.Cancel;
    }
}
