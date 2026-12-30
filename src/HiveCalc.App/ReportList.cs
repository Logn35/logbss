using System.Collections;
using System.Runtime.InteropServices;

namespace HiveCalc.App;

internal sealed record ReportRow(string Key, string[] Cells, string Group = "", string Tip = "", bool Inactive = false, string Icon = "");

internal sealed class ReportList : ListView
{
    private sealed class ByColumn(int column, int direction) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            string Cell(object? item) => item is ListViewItem row && row.SubItems.Count > column ?
                row.SubItems[column].Text : "";
            var a = Cell(x);
            var b = Cell(y);
            a = a.Replace('−', '-'); b = b.Replace('−', '-');
            if (Ui.Parse(a, out double av) && Ui.Parse(b, out double bv)) return direction * av.CompareTo(bv);
            return direction * string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }
    }

    private int sortColumn = -1;
    private int direction = 1;
    private readonly Dictionary<string, ListViewItem> keys = [];
    private readonly Dictionary<string, ListViewGroup> groups = [];
    internal bool Updating { get; private set; }
    internal string? Selection => SelectedItems.Count == 0 ? null : SelectedItems[0].Name;

    /// <summary>When its window is made the list reports every tick once more; those are no clicks.</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        bool before = Updating;
        Updating = true;
        try { base.OnHandleCreated(e); }
        finally { Updating = before; }
    }

    internal ReportList(params (string title, int width)[] columns)
    {
        DoubleBuffered = true;
        HandleCreated += (_, _) => SetListFont();
        DpiChangedAfterParent += (_, _) => SetListFont();
        Dock = DockStyle.Fill;
        View = View.Details;
        FullRowSelect = true;
        MultiSelect = false;
        HideSelection = false;
        ShowItemToolTips = true;
        foreach (var (title, width) in columns) Columns.Add(title, width);
        SizeChanged += (_, _) =>
        {
            int available = Width - SystemInformation.VerticalScrollBarWidth - 6;
            if (available < 80) return;
            int total = columns.Sum(c => c.width);
            for (int i = 0; i < columns.Length; i++)
                Columns[i].Width = available * columns[i].width / total;
        };
        ColumnClick += (_, e) =>
        {
            direction = e.Column == sortColumn ? -direction : 1;
            sortColumn = e.Column;
            ListViewItemSorter = new ByColumn(sortColumn, direction);
        };
    }

    // Use the system typeface with grayscale smoothing so small × signs have no coloured fringes.
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(int height, int width, int angle, int orientation, int weight,
        int italic, int underline, int strikeout, int charset, int output, int clip, int quality, int pitch, string face);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);
    private nint listFont;
    private void SetListFont()
    {
        if (!IsHandleCreated) return;
        var font = CreateFont(-(int)Math.Round(Font.SizeInPoints * DeviceDpi / 72), 0, 0, 0, 400,
            0, 0, 0, 1, 0, 0, 4, 0, Font.Name);
        if (font == 0) return;
        SendMessage(Handle, 0x30, font, 1); // WM_SETFONT
        if (listFont != 0) DeleteObject(listFont);
        listFont = font;
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        base.OnHandleDestroyed(e);
        if (listFont != 0) DeleteObject(listFont);
        listFont = 0;
    }

    internal Panel WholeRows()
    {
        var frame = new Panel { Dock = DockStyle.Fill };
        Dock = DockStyle.Top;
        frame.Controls.Add(this);
        frame.SizeChanged += (_, _) => FitRows();
        VisibleChanged += (_, _) => FitRows();
        return frame;
    }

    /// <summary>Height for this many rows, for lists that never need more.</summary>
    internal int VisibleRows;
    internal void Pick(string key)
    {
        if (!keys.TryGetValue(key, out var item)) return;
        item.Selected = item.Focused = true;
        item.EnsureVisible();
    }

    private void FitRows()
    {
        if (VisibleRows > 0)
        {
            Dock = DockStyle.Top;
            if (!IsHandleCreated || Items.Count == 0) return;
            var row = GetItemRect(0);
            int shown = Math.Clamp(Items.Count, 1, VisibleRows);
            Height = GetItemRect(TopItem?.Index ?? 0).Y + Height - ClientSize.Height + row.Height * shown + 2;
            return;
        }
        if (Dock != DockStyle.Top || Parent == null || !IsHandleCreated || !Visible) return;
        int height = Parent.ClientSize.Height;
        if (Items.Count > 0)
        {
            var first = GetItemRect(0);
            int head = first.Y + Height - ClientSize.Height;
            int pitch = Items.Count > 1 && Items[0].Group == Items[1].Group ? GetItemRect(1).Y - first.Y : first.Height;
            if (pitch > 0 && height >= head + pitch) height -= (height - head) % pitch;
        }
        Height = height;
    }

    internal void Rows(IEnumerable<ReportRow> source, bool selectFirst = false, bool ordered = false)
    {
        var rows = source.ToArray();
        var remaining = rows.Select(r => r.Key).ToHashSet();
        var selected = Selection;
        int top = -1;
        Updating = true;
        BeginUpdate();
        try
        {
            if (ordered && sortColumn < 0 && !Items.Cast<ListViewItem>().Select(i => i.Name).SequenceEqual(rows.Select(r => r.Key)))
            {
                top = IsHandleCreated && Items.Count > 0 ? TopItem?.Index ?? -1 : -1;
                Items.Clear();
                keys.Clear();
            }
            foreach (var key in keys.Keys.Where(k => !remaining.Contains(k)).ToArray())
            {
                keys[key].Remove();
                keys.Remove(key);
            }
            bool changed = false;
            foreach (var row in rows)
            {
                if (!keys.TryGetValue(row.Key, out var item))
                {
                    item = new ListViewItem(row.Cells) { Name = row.Key };
                    if (row.Group.Length != 0)
                    {
                        if (!groups.TryGetValue(row.Group, out var group))
                            groups[row.Group] = group = Groups.Add(row.Group, row.Group);
                        item.Group = group;
                    }
                    keys.Add(row.Key, item);
                    Items.Add(item);
                }
                else
                {
                    for (int i = 0; i < row.Cells.Length; i++)
                    {
                        if (item.SubItems.Count <= i) item.SubItems.Add(row.Cells[i]);
                        if (item.SubItems[i].Text == row.Cells[i]) continue;
                        item.SubItems[i].Text = row.Cells[i];
                        if (sortColumn == i) changed = true;
                    }
                }
                string tip = row.Tip.Length > 0 ? row.Tip : string.Join("   ", row.Cells);
                if (item.ToolTipText != tip) item.ToolTipText = tip;
                if (row.Icon.Length > 0 && item.ImageKey != row.Icon) item.ImageKey = row.Icon;
                var color = row.Inactive ? SystemColors.GrayText : SystemColors.WindowText;
                if (item.ForeColor != color) item.ForeColor = color;
            }
            if (changed && sortColumn >= 0) Sort();
        }
        finally
        {
            EndUpdate();
            if (ordered && selected != null && keys.TryGetValue(selected, out var prior)) prior.Selected = true;
            if (selectFirst && SelectedItems.Count == 0 && Items.Count > 0)
            {
                Items[0].Selected = true;
                Items[0].Focused = true;
            }
            if (top > 0 && Groups.Count == 0 && Items.Count > 0) TopItem = Items[Math.Min(top, Items.Count - 1)];
            Updating = false;
            FitRows();
        }
    }
}
