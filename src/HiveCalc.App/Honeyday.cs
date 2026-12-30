using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    // Field and buffs owns the server-wide bonus.
    private readonly ComboBox honeydayScenario = Combo();

    private void SetupHoneyday()
    {
        honeydayScenario.Items.AddRange(Honeyday.Names);
        honeydayScenario.AccessibleName = "Honeyday";
        honeydayScenario.SelectedIndexChanged += (_,_) =>
        {
            if (!syncing && honeydayScenario.SelectedIndex >= 0)
                Change(()=>Honeyday.Set(doc,(HoneydayBonus)honeydayScenario.SelectedIndex));
        };
    }

    private void RefreshHoneyday() => honeydayScenario.SelectedIndex = (int)Honeyday.Get(doc);

    /// <summary>Runs work in the background after the dialog opens and shows its outcome or error in the note.</summary>
    private static void RunOnShow(Form dialog, Label note, Func<CancellationToken, Task> work)
    {
        var cancel = new CancellationTokenSource();
        dialog.FormClosing += (_, _) => cancel.Cancel();
        dialog.Disposed += (_, _) => cancel.Dispose();
        dialog.Shown += async (_, _) =>
        {
            note.Text = "Calculating...";
            try { await work(cancel.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!dialog.IsDisposed) note.Text = ex.GetBaseException().Message; }
        };
    }

    private void CompareHoneyday()
    {
        CommitEdits();
        var layout = LayoutStore.Clone(doc);
        using var dialog = Dialog("Compare Honeyday", 790, 400);
        var rows = new ReportList(("Honeyday", 110), ("Honey per hour", 120), ("Bag and balloon full", 130), ("Conversion time (min)", 130), ("Best gathering time (min)", 155));
        var swaps = new ReportList(("Slot", 60), ("Current", 120), ("New", 120), ("Mutation", 190), ("Honey per hour", 110));
        var note = Label("");
        rows.VisibleRows = 3;
        RunOnShow(dialog, note, async token =>
        {
            var table = await Task.Run(() => Honeyday.Compare(layout, Data), token);
            if (token.IsCancellationRequested) return;
            rows.Rows(table.Select(r => new ReportRow(r.Bonus.ToString(), [Honeyday.Names[(int)r.Bonus], Number(r.Honey),
                Value(r.Fill, "percent"), Number(r.ConvertMinutes), Number(r.BestGather)])));
            string WithWarnings(string status) => string.Join(Environment.NewLine, Honeyday.ComparisonWarnings(table).Append(status));
            var best = await Task.Run(() => Honeyday.BestSwaps(layout, Data, HoneydayBonus.Weekend, cancellationToken: token), token);
            if (token.IsCancellationRequested) return;
            swaps.Rows(best.Select(s => new ReportRow($"{s.Slot} {s.To}", [(s.Slot + 1).ToString(), engine.BeeName(s.From), engine.BeeName(s.To),
                MutationText(s.Mutation, s.MutationValue), Delta(s.Fraction, "%")])));
            note.Text = WithWarnings(best.Count > 0 ? "Level and gifted status stay the same. The beequip is kept if the new bee can use it." :
                "No single swap gives more honey during the weekend.");
        });
        dialog.Controls.Add(Stack((rows, 0), (Label("Best single swaps for the weekend"), 0), (swaps.WholeRows(), 100),
            (note, 0), (Flow(Button("Close", dialog.Close)), 0)));
        ShowTool(dialog);
    }

    private string MutationText(string? id, double value) => id == null || !Data.Mutations.TryGetValue(id, out var m) ? "None" : $"{m.Group} {(m.Op == EffectOp.Add ? "+" : "")}{Amount(value, m.Op)}";
}
