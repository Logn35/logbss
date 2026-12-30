using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>The blooms of the chosen field, in a window of their own. The user says how often petals are held. Nothing is assumed.</summary>
internal sealed partial class MainWindow
{
    private readonly DataGridView blooms = Grid([ "Blooms", "+Active %", "+Petals held", .. Blooms.Shares.Select(s => $"What if {s:0%}")]);
    private readonly Label bloomHint = Label(""), bloomWarning = Label("");
    private CancellationTokenSource? bloomsPending;
    private const int FirstWhatIf = 3;

    private Control BuildBlooms()
    {
        blooms.AccessibleName = "Blooms";
        blooms.Dock = DockStyle.Top;
        blooms.ScrollBars = ScrollBars.None;
        blooms.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        blooms.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        blooms.Columns[0].FillWeight = 135; // room for "(uncommon)"
        blooms.Columns[1].HeaderCell.ToolTipText = "Share of the hour you hold petals. Enter your own estimate.";
        blooms.Columns[2].HeaderCell.ToolTipText = "Average number of petals held during that time, up to 100.";
        for (int i = FirstWhatIf; i < blooms.ColumnCount; i++)
        {
            blooms.Columns[i].DefaultCellStyle.ForeColor = SystemColors.GrayText;
            blooms.Columns[i].HeaderCell.ToolTipText = $"Honey per hour with {Blooms.Petals:0} petals held for this share of the hour. Not a prediction.";
        }
        blooms.CellValueChanged += (_, e) =>
        {
            if (syncing || e.RowIndex < 0 || e.ColumnIndex is not (1 or 2) || blooms.Rows[e.RowIndex].Tag is not BloomDef b) return;
            var (active, petals) = BloomNumbers(b);
            if (Parse(blooms[e.ColumnIndex, e.RowIndex].Value, out double typed))
                if (e.ColumnIndex == 1) active = Math.Clamp(typed / 100, 0, 1); else petals = Math.Clamp(typed, 0, 100);
            Change(() =>
            {
                if (active == 0 && petals == 0) doc.Buffs.Remove(b.Buff);
                else doc.Buffs[b.Buff] = new() { On = active > 0 && petals > 0, Uptime = active, Amount = petals };
            });
            Sync(() => { ShowBloomNumbers(blooms.Rows[e.RowIndex], b); ShowBloomHint(); });
        };
        blooms.SizeChanged += (_, _) => FitBlooms();
        blooms.VisibleChanged += (_, _) => ShowWhatIf();
        FormClosed += (_, _) => bloomsPending?.Cancel();
        bloomWarning.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.Firebrick;
        return ScrollPage(Stack((blooms, 0), (bloomHint, 0), (bloomWarning, 0)));
    }
    private void OpenBlooms() => ShowKept("Blooms", 660, 330, () => (BuildBlooms(), []));

    private (double Active, double Petals) BloomNumbers(BloomDef b) => doc.Buffs.GetValueOrDefault(b.Buff) is not { } c ? (0, 0) :
        // Switched off in an older version: both numbers are set, but it does not count.
        !c.On && c.Uptime > 0 && c.Amount > 0 ? (0, c.Amount) : (c.Uptime, c.Amount);

    private void ShowBloomNumbers(DataGridViewRow row, BloomDef b)
    {
        var (active, petals) = BloomNumbers(b);
        row.Cells[1].Value = (active * 100).ToString("0.##");
        row.Cells[2].Value = petals.ToString("0.##");
    }

    private void RefreshBlooms()
    {
        var here = Blooms.In(doc.Scenario.Field, Data);
        blooms.Rows.Clear();
        foreach (var b in here)
        {
            string how = b.In(doc.Scenario.Field)!.How;
            var row = blooms.Rows[blooms.Rows.Add()];
            row.Tag = b;
            row.Cells[0].Value = b.Name + (how == "common" ? "" : $" ({how})");
            row.Cells[0].ToolTipText = Data.Buffs.TryGetValue(b.Buff, out var buff) ? BuffText(buff) : "";
            ShowBloomNumbers(row, b);
        }
        blooms.Visible = here.Length > 0;
        FitBlooms();
        ShowBloomHint();
        ShowWhatIf();
    }

    private void FitBlooms()
    {
        int height = blooms.ColumnHeadersHeight + blooms.Rows.GetRowsHeight(DataGridViewElementStates.Visible) + 3;
        if (blooms.Height != height) blooms.Height = height;
    }

    private void ShowBloomHint()
    {
        var here = blooms.Rows.Cast<DataGridViewRow>().Select(r => (BloomDef)r.Tag!).ToArray();
        var half = here.Where(b => BloomNumbers(b) is var (a, p) && (a > 0) != (p > 0)).Select(b => b.Name).ToArray();
        bloomHint.Text = here.Length == 0 ? "No blooms are known for this field." :
            half.Length > 0 ? $"{string.Join(", ", half)}: enter both numbers, or the bloom is not included." :
            "0 means not included. How often blooms appear is unknown." +
            $"\r\nWhat if: honey per hour with {Blooms.Petals:0} petals for that share of the hour. Not a prediction.";
        string? twice = Blooms.Warning(doc, Data);
        bloomWarning.Text = twice ?? "";
        bloomWarning.Visible = twice != null;
    }

    /// <summary>Fills the "What if" columns. Only while the window is open.</summary>
    private async void ShowWhatIf()
    {
        bloomsPending?.Cancel();
        if (IsDisposed || current.Length == 0 || blooms.Rows.Count == 0 || !blooms.Visible || kept.GetValueOrDefault("Blooms")?.Visible != true) return;
        using var job = new CancellationTokenSource();
        bloomsPending = job;
        var layout = LayoutStore.Clone(doc);
        var ids = blooms.Rows.Cast<DataGridViewRow>().Select(r => ((BloomDef)r.Tag!).Buff).ToArray();
        BloomRange[] Run() => [.. ids.Select(id => Blooms.WhatIf(layout, Data, id, job.Token))];
        try
        {
            BloomRange[] ranges;
            if (capture) ranges = Run();
            else
            {
                await Task.Delay(60, job.Token);
                ranges = await Task.Run(Run, job.Token);
            }
            if (IsDisposed || job.IsCancellationRequested || blooms.Rows.Count != ids.Length) return;
            Sync(() =>
            {
                for (int r = 0; r < ids.Length; r++)
                    for (int i = 0; i < Blooms.Shares.Length; i++)
                    {
                        double honey = ranges[r].With[i], without = ranges[r].Without;
                        blooms[FirstWhatIf + i, r].Value = Number(honey) + (without > 0 ? "\n" + Delta(honey / without - 1, "%") : "");
                        blooms[FirstWhatIf + i, r].ToolTipText = $"Not a prediction. Compared with having no {((BloomDef)blooms.Rows[r].Tag!).Name} petals.";
                    }
            });
            FitBlooms();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!IsDisposed && !job.IsCancellationRequested) status.Text = "Could not estimate blooms. " + ex.Message; }
        finally { if (bloomsPending == job) bloomsPending = null; }
    }
}
