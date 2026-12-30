using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>Bees in short rows: face, name and one remark. Two columns when all fit without scrolling, else one that scrolls.</summary>
internal sealed class BeeList : ListBox
{
    internal sealed record Row(string Id, string Name, string Tip)
    {
        public override string ToString() => Name;
    }
    /// <summary>The picture of a bee for this size.</summary>
    internal Func<string, int, Image>? Picture;
    /// <summary>The remark of a bee, and whether it cannot be chosen.</summary>
    internal Func<string, (string Text, bool Off)>? Remark;
    /// <summary>A bee is dragged out of the list.</summary>
    internal Action<string>? Dragged;
    private readonly ToolTip tip = new() { AutoPopDelay = 20000 };
    private Point? down;
    private int hover = -1;
    private bool fitting, creating;

    internal BeeList()
    {
        (DrawMode, IntegralHeight, MultiColumn) = (DrawMode.OwnerDrawFixed, false, true);
        Disposed += (_, _) => tip.Dispose();
    }

    internal string? Chosen => (SelectedItem as Row)?.Id;
    internal IEnumerable<string> Shown => Items.Cast<Row>().Select(r => r.Id);
    internal string? At(Point p) => IndexFromPoint(p) is >= 0 and int i && i < Items.Count ? ((Row)Items[i]).Id : null;
    internal void Choose(string? id) => SelectedIndex = id == null ? -1 : Shown.ToList().IndexOf(id);
    internal void Show(IEnumerable<Row> rows)
    {
        string? kept = Chosen;
        BeginUpdate();
        Items.Clear();
        Items.AddRange([.. rows]);
        Choose(kept);
        Fit();
        EndUpdate();
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }
    /// <summary>Another number of columns makes a new window, which must not happen while this one is being made.</summary>
    protected override void CreateHandle()
    {
        Fit();
        creating = true;
        try { base.CreateHandle(); }
        finally { creating = false; }
        if (IsHandleCreated) BeginInvoke(Fit);
    }
    private void Fit()
    {
        if (creating || fitting || IsDisposed || Height < 40) return;
        fitting = true;
        try
        {
            int edge = 2 * SystemInformation.Border3DSize.Height, inside = Height - edge, least = Math.Max(Font.Height, this.Px(19)), half = (Items.Count + 1) / 2;
            int row = half > 0 ? Math.Clamp(inside / half, least, this.Px(23)) : least;
            bool two = inside / row * 2 >= Items.Count;
            if (!two) row = this.Px(21);
            if (MultiColumn != two) MultiColumn = two;
            if (ItemHeight != row) ItemHeight = row;
            if (two && ColumnWidth != (Width - edge) / 2) ColumnWidth = (Width - edge) / 2;
        }
        finally { fitting = false; }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Picture == null || e.Bounds.Width < 10) return;
        var bee = (Row)Items[e.Index];
        var (text, off) = Remark?.Invoke(bee.Id) ?? ("", false);
        bool chosen = e.State.HasFlag(DrawItemState.Selected);
        using var buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, e.Bounds);
        var g = buffer.Graphics;
        var r = e.Bounds;
        g.FillRectangle(chosen ? SystemBrushes.Highlight : SystemBrushes.Window, r);
        int size = Math.Min(r.Height - 1, this.Px(20));
        g.DrawImageUnscaled(Picture(bee.Id, size), r.X + 2, r.Y + (r.Height - size) / 2);
        if (off)
        {
            using var veil = new SolidBrush(Color.FromArgb(150, chosen ? SystemColors.Highlight : SystemColors.Window));
            g.FillRectangle(veil, r.X + 2, r.Y, size + 1, r.Height);
        }
        var ink = chosen ? SystemColors.HighlightText : off ? SystemColors.GrayText : SystemColors.WindowText;
        // The buffer is shifted to the row; without PreserveGraphicsTranslateTransform the words land outside it.
        const TextFormatFlags line = TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var words = new Rectangle(r.X + size + this.Px(6), r.Y, r.Width - size - this.Px(11), r.Height);
        TextRenderer.DrawText(g, bee.Name, Font, words, ink, line);
        TextRenderer.DrawText(g, text, Font, words, chosen ? ink : SystemColors.GrayText, line | TextFormatFlags.Right);
        if (e.State.HasFlag(DrawItemState.Focus) && !e.State.HasFlag(DrawItemState.NoFocusRect)) ControlPaint.DrawFocusRectangle(g, r);
        buffer.Render();
    }

    protected override void WndProc(ref Message m)
    {
        // The rows paint their own background, so only the rest is cleared and new numbers do not flicker.
        if (m.Msg == 0x14 && m.WParam != 0)
        {
            using var g = Graphics.FromHdc(m.WParam);
            for (int i = Math.Max(0, TopIndex); i < Items.Count && GetItemRectangle(i) is var r && r.IntersectsWith(ClientRectangle); i++) g.ExcludeClip(r);
            g.FillRectangle(SystemBrushes.Window, ClientRectangle);
            m.Result = 1;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        down = e.Button == MouseButtons.Left && At(e.Location) != null ? e.Location : null;
    }
    protected override void OnMouseUp(MouseEventArgs e) { down = null; base.OnMouseUp(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = IndexFromPoint(e.Location);
        if (over != hover)
        {
            hover = over;
            tip.SetToolTip(this, over >= 0 && over < Items.Count ? ((Row)Items[over]).Tip : "");
        }
        if (down is not { } from || e.Button != MouseButtons.Left || Math.Abs(e.X - from.X) + Math.Abs(e.Y - from.Y) < SystemInformation.DragSize.Width * 2) return;
        down = null;
        if (At(from) is { } id) Dragged?.Invoke(id);
    }
}
