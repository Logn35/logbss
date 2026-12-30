using System.Globalization;
using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed record Option(string Id, string Name)
{
    public override string ToString() => Name;
}

internal static class Ui
{
    /// <summary>Sizes in the code are for this DPI. Only the scaling checks lower it.</summary>
    internal static float DesignDpi = 96;
    internal static int Px(this Control c, int size) => (int)Math.Round(c.LogicalToDeviceUnits(size) * 96 / DesignDpi);

    internal static TextBox Details() => new()
    {
        Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = SystemColors.Window, WordWrap = true
    };

    /// <summary>Only the scaling checks set this, to act as a smaller screen.</summary>
    internal static Rectangle? ScreenArea { get; set; }

    internal static Form Dialog(string title, int width = 800, int height = 550)
    {
        var form = new Form
        {
            Text = title, Size = new Size(width, height), MinimumSize = new Size(295, 225),
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, Padding = new Padding(6),
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi)
        };
        // Large text can make a window taller than a small screen. Keep its buttons in reach.
        form.Shown += (_, _) =>
        {
            var area = ScreenArea ?? Screen.FromControl(form.Owner ?? form).WorkingArea;
            if (area.Contains(form.Bounds)) return;
            var size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            form.Bounds = new Rectangle(Math.Clamp(form.Left, area.Left, area.Right - size.Width),
                Math.Clamp(form.Top, area.Top, area.Bottom - size.Height), size.Width, size.Height);
        };
        return form;
    }

    internal static Label Label(string title) => new()
    {
        Text = title, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false
    };

    internal static Button Button(string title, Action action)
    {
        var button = new Button { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            UseVisualStyleBackColor = true, Padding = new Padding(3, 0, 3, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    internal static CheckBox Check(string title, bool value = false) => new()
    {
        Text = title, Checked = value, AutoSize = true, Anchor = AnchorStyles.Left
    };

    internal static NumericUpDown Numeric(decimal min, decimal max, int decimals = 0) => new()
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Value = min, Width = decimals > 0 ? 90 : 58,
        Anchor = AnchorStyles.Left, Increment = decimals > 0 ? 0.1m : 1
    };

    internal static ComboBox Combo(bool search = false)
    {
        var c = new ComboBox { DropDownStyle = search ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill, IntegralHeight = false, DropDownHeight = 310 };
        if (search)
        {
            c.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            c.AutoCompleteSource = AutoCompleteSource.ListItems;
        }
        c.DropDown += (_, _) => c.DropDownWidth = Math.Max(c.Width, c.Items.Cast<object>()
            .Select(x => TextRenderer.MeasureText(x.ToString(), c.Font).Width + SystemInformation.VerticalScrollBarWidth + 8)
            .DefaultIfEmpty().Max());
        return c;
    }

    internal static string Id(this ComboBox box) => (box.SelectedItem as Option)?.Id ?? "";
    internal static void Options(this ComboBox box, IEnumerable<Option> options, string? id = "", string? first = "(None)")
    {
        var items = options.ToList();
        if (first != null) items.Insert(0, new("", first));
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.AddRange(items.ToArray());
        box.SelectedIndex = id == null ? -1 : items.FindIndex(x => x.Id == id);
        if (box.SelectedIndex < 0) box.Text = "";
        box.EndUpdate();
    }

    internal static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, Margin = Padding.Empty };
        panel.Controls.AddRange(controls);
        return panel;
    }

    /// <summary>Work on another thread that leaves the processor to the window.</summary>
    internal static T Behind<T>(Func<T> work)
    {
        var (thread, before) = (Thread.CurrentThread, Thread.CurrentThread.Priority);
        thread.Priority = ThreadPriority.BelowNormal;
        try { return work(); }
        finally { thread.Priority = before; }
    }

    /// <summary>One line that never wraps, for a field in a form.</summary>
    internal static FlowLayoutPanel Line(params Control[] controls)
    {
        var line = Flow(controls);
        line.WrapContents = false;
        return line;
    }

    // 0 sizes to content, positive weights share the remaining space, a negative number is a size.
    internal static TableLayoutPanel Table(float[] columns, float[] rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns.Length,
            RowCount = rows.Length, Margin = Padding.Empty, AutoSize = !rows.Any(x => x > 0),
            AutoSizeMode = AutoSizeMode.GrowAndShrink };
        foreach (var w in columns) t.ColumnStyles.Add(new ColumnStyle(w == 0 ? SizeType.AutoSize : w < 0 ? SizeType.Absolute : SizeType.Percent, Math.Abs(w)));
        foreach (var h in rows) t.RowStyles.Add(new RowStyle(h == 0 ? SizeType.AutoSize : h < 0 ? SizeType.Absolute : SizeType.Percent, Math.Abs(h)));
        return t;
    }

    internal static TableLayoutPanel Fields(params (string name, Control control)[] fields)
    {
        var table = Table([0, 100], new float[fields.Length]);
        table.Dock = DockStyle.Top;
        foreach (var (i, field) in fields.Index())
        {
            var label = Label(field.name);
            label.UseMnemonic = true;
            label.TabIndex = i*2;
            field.control.TabIndex = i*2+1;
            field.control.AccessibleName ??= field.name.Replace("&","");
            table.Controls.Add(label, 0, i);
            table.Controls.Add(field.control, 1, i);
        }
        return table;
    }

    internal static TableLayoutPanel Stack(params (Control control, float weight)[] rows)
    {
        var t = Table([100], rows.Select(r => r.weight).ToArray());
        for (int i = 0; i < rows.Length; i++) t.Controls.Add(rows[i].control, 0, i);
        return t;
    }

    internal static GroupBox Group(string title, Control content, bool fits = false)
    {
        var group = new GroupBox { Text = title, Dock = fits ? DockStyle.Top : DockStyle.Fill, Padding = new Padding(8, 4, 6, 6), Margin = new Padding(4, 2, 4, 4), UseCompatibleTextRendering = false };
        content.Dock = fits ? DockStyle.Top : DockStyle.Fill;
        if (fits) (group.AutoSize, group.AutoSizeMode) = (true, AutoSizeMode.GrowAndShrink);
        group.Controls.Add(content);
        return group;
    }

    internal static ComboBox Pick(int width, params string[] items)
    {
        var box = Combo();
        (box.Dock, box.Anchor, box.Width) = (DockStyle.None, AnchorStyles.Left, width);
        box.Items.AddRange(items);
        if (items.Length > 0) box.SelectedIndex = 0;
        return box;
    }

    internal static Label Heading(string text, float size = 1)
    {
        var label = Label(text);
        var font = Control.DefaultFont;
        label.Font = new Font(font.FontFamily, font.Size * size, FontStyle.Bold, font.Unit);
        return label;
    }

    /// <summary>A small square in this colour, for menus and lists.</summary>
    internal static Bitmap Square(Color colour, int size)
    {
        var picture = new Bitmap(size, size);
        using var g = Graphics.FromImage(picture);
        using var brush = new SolidBrush(colour);
        int edge = Math.Max(1, size / 9);
        g.FillRectangle(brush, edge, edge, size - 2 * edge - 1, size - 2 * edge - 1);
        g.DrawRectangle(Pens.DimGray, edge, edge, size - 2 * edge - 1, size - 2 * edge - 1);
        return picture;
    }

    internal static TabPage Tab(this TabControl tabs, string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(4), UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        tabs.TabPages.Add(page);
        return page;
    }

    internal static DataGridView Grid(params string[] headers)
    {
        var g = new DataGridView { Dock = DockStyle.Fill, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.Fixed3D, GridColor = SystemColors.ControlLight, CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
            RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect, AllowUserToResizeRows = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            EditMode = DataGridViewEditMode.EditOnEnter, ShowCellToolTips = true };
        foreach (var header in headers)
        {
            DataGridViewColumn c = (header.Length == 0 ? ' ' : header[0]) switch
            {
                '?' => new DataGridViewCheckBoxColumn(),
                '>' => new DataGridViewComboBoxColumn { FlatStyle = FlatStyle.Standard, DisplayStyleForCurrentCellOnly = true },
                _ => new DataGridViewTextBoxColumn { ReadOnly = !header.StartsWith('+') }
            };
            c.HeaderText = header.TrimStart('?', '>', '+');
            c.Name = "col" + g.ColumnCount;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.MinimumWidth = 36;
            g.Columns.Add(c);
        }
        g.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (g.IsCurrentCellDirty && g.CurrentCell is DataGridViewCheckBoxCell or DataGridViewComboBoxCell)
                g.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        g.DataError += (_, e) => e.ThrowException = false;
        return g;
    }

    /// <summary>With one decimal, such as +5.8%.</summary>
    internal static string Diff(double d) => Math.Abs(d) < .0005 ? "0%" : (d > 0 ? "+" : "−") + Math.Abs(d * 100).ToString("0.0") + "%";

    private const string Units = "KMBTQ";
    internal static string Number(double d)
    {
        int unit = 0;
        while (Math.Abs(d) >= 1000 && unit < Units.Length) { d /= 1000; unit++; }
        return unit == 0 ? d.ToString("0.##") :
            d.ToString(Math.Abs(d) >= 100 ? "0" : Math.Abs(d) >= 10 ? "0.#" : "0.##") + Units[unit - 1];
    }

    internal static string Value(double d, string format, bool full = false)
    {
        string number = full ? d.ToString("G") : Number(d);
        return format.ToLowerInvariant() switch
        {
            "percent" or "pct" or "%" => (d * 100).ToString(full ? "G" : "0.##") + "%",
            "multiplier" or "mul" or "x" => "×" + (full ? number : d.ToString("0.##")),
            "seconds" => full ? number : d.ToString("0.#"),
            _ => number
        };
    }

    internal static bool Parse(object? input, out double value)
    {
        string text = input?.ToString()?.Trim().TrimEnd('%').TrimStart('×', 'x') ?? "";
        int unit = text.Length == 0 ? -1 : Units.IndexOf(char.ToUpperInvariant(text[^1]));
        return Decimal(unit < 0 ? text : text[..^1], out value) && Scaled(ref value, unit);
    }

    /// <summary>The comma or point of this Windows first, then the point of the game and of the wiki. Grouped digits come last,
    /// else "1.5" would be 15 where the point groups digits.</summary>
    internal static bool Decimal(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
        double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);

    private static bool Scaled(ref double value, int unit)
    {
        if (unit >= 0) value *= Math.Pow(1000, unit + 1);
        return double.IsFinite(value);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, string text);

    internal static TextBox SearchBox(string cue)
    {
        var box = new TextBox { Dock = DockStyle.Fill, AccessibleName = cue };
        box.HandleCreated += (_, _) => SendMessage(box.Handle, 0x1501, 1, cue); // EM_SETCUEBANNER
        return box;
    }

    internal static string Amount(double value, EffectOp op) => Value(value, op.ToString());
    internal static string Description(Effect e) => $"{Amount(e.Value, e.Op)} {e.Stat}" +
        (e.PerStack ? " per stack" : "") + (string.IsNullOrEmpty(e.Cond) ? "" : $" ({e.Cond})");

    internal static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
    internal static string Readable(string id) =>
        System.Text.RegularExpressions.Regex.Replace(id, @"(?<=[a-z])(?=[A-Z])", " ");
}

/// <summary>A panel whose children are placed by one function of its size.</summary>
internal sealed class Arranged(Action<Arranged> arrange) : Panel
{
    private bool busy;
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (busy || ClientSize.Width < 10 || ClientSize.Height < 10) return;
        busy = true;
        SuspendLayout();
        try { arrange(this); }
        finally { ResumeLayout(false); busy = false; }
    }

    /// <summary>Docking or its own size would move a child back at every layout.</summary>
    protected override void OnControlAdded(ControlEventArgs e)
    {
        if (e.Control is { } child) (child.Dock, child.AutoSize) = (DockStyle.None, false);
        base.OnControlAdded(e);
    }
}
