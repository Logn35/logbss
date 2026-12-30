using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    /// <summary>What the player wears and owns on one page, the trip and its buffs on another.</summary>
    private (Control Gear, Control Trip) BuildSetup() =>
        (TwoColumns(BuildGear(), BuildPermanent(), BuildAmulets(), 340, 560), TwoColumns(BuildOther(), null, BuildBuffs(), 322, 760));

    /// <summary>Parts as high as they need at the left, a list with the rest at the right. Too little height gives a scroll bar.</summary>
    private Control TwoColumns(Control first, Control? second, Control list, int leftWidth, int listWidth)
    {
        Control[] parts = second == null ? [first, list] : [first, second, list];
        foreach (var part in parts) part.Dock = DockStyle.None;
        static int High(Control c, int width) => c.GetPreferredSize(new Size(width, 0)).Height;
        int Left(int width) => Math.Min(this.Px(leftWidth), width / 2);
        var page = new Arranged(p =>
        {
            int width = p.ClientSize.Width, height = p.ClientSize.Height, gap = this.Px(6), left = Left(width), top = High(first, left);
            first.SetBounds(0, 0, left, top);
            second?.SetBounds(0, top + gap, left, High(second, left));
            list.SetBounds(left + gap, 0, Math.Min(width - left - gap, this.Px(listWidth)), height);
        }) { Dock = DockStyle.None };
        page.Controls.AddRange(parts);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(page);
        void Fit()
        {
            if (scroll.Width < 50) return;
            int bar = SystemInformation.VerticalScrollBarWidth + 1, left = Left(scroll.Width - bar);
            int least = Math.Max(this.Px(330), High(first, left) + (second == null ? 0 : High(second, left) + this.Px(6)));
            page.Size = new Size(scroll.Width - (least > scroll.Height ? bar : 0), Math.Max(least, scroll.Height));
        }
        scroll.SizeChanged += (_, _) => Fit();
        scroll.VisibleChanged += (_, _) => Fit();
        return scroll;
    }
}
