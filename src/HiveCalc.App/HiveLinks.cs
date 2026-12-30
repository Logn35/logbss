namespace HiveCalc.App;

/// <summary>The outlines on the hive and the list of combos point at each other.</summary>
internal sealed partial class MainWindow
{
    private void LinkCombos()
    {
        hive.Codes = () => outlined;
        hive.ComboHover = code =>
        {
            foreach (ListViewItem row in hiveCombos.Items)
            {
                bool on = row.Name == code;
                var back = on ? SystemColors.Highlight : SystemColors.Window;
                if (row.BackColor == back) continue;
                row.BackColor = back;
                row.ForeColor = on ? SystemColors.HighlightText : row.SubItems[1].Text != "Not working" ? SystemColors.WindowText : SystemColors.GrayText;
            }
        };
        var list = hiveCombos;
        list.MouseMove += (_, e) => hive.Light(Shown(list.GetItemAt(e.X, e.Y)?.Name));
        list.MouseLeave += (_, _) => hive.Light(null);
        list.Leave += (_, _) => hive.Light(null);
        // With the arrow keys the selected row lights up.
        list.KeyUp += (_, e) => { if (e.KeyCode is Keys.Up or Keys.Down) hive.Light(Shown(list.Selection)); };
        string? Shown(string? code) => code != null && Enumerable.Range(0, 50).Any(i => hive.ComboAt(i) == code) ? code : null;
    }
}
