namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private Bitmap? captureTarget;
    private string captureTool = "";

    internal void CaptureSelection(int slot) => hive.SelectCells([slot - 1], slot - 1);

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
            if (buttons.Any(b => !b.Enabled && b.Text is "Calculate" or "Search" or "Search again" or "Use arrangement") ||
                Children(dialog).OfType<Label>().Any(l => l.Text == "Calculating...")) return;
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
