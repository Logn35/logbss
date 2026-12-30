using System.Drawing.Drawing2D;
using System.Numerics;
using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed class HiveCanvas : Control
{
    internal const string PaletteFormat = ProgramNames.Slug + ".Bee";
    internal const string ComboFormat = ProgramNames.Slug + ".Combo";
    private const string SlotFormat = ProgramNames.Slug + ".Slot";
    private readonly Engine engine;
    private readonly bool preview;
    private readonly ToolTip tip = new() { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100 };
    private readonly record struct Cell(int Index, float X, float Y, HiveSlot Slot);
    private Cell[] cells = [];
    private Point? down;
    private int start = -1, hover = -1, drop = -1;
    private bool moves;
    private Rectangle band;
    private int[] previous = [];
    private int count;
    internal HashSet<int> Selected { get; } = [0];
    internal HashSet<int> Pins { get; } = [];
    internal Dictionary<int, int> Highlights { get; } = [];
    internal int CursorIndex { get; private set; }
    internal bool Levels = true, Equipment = true;
    internal Action? SelectionChanged;
    internal Action<int, int, bool>? MoveSlot;
    internal Action<int, string>? Assign;
    /// <summary>With a tool, a click or a drag over slots works on each of them once, and Done ends the action.</summary>
    internal bool Painting;
    /// <summary>Slots can be clicked, but bees stay where they are.</summary>
    internal bool Fixed;
    private bool placingCombo;
    private bool comboPointed;
    private int comboCursor = -1;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool PlacingCombo
    {
        get => placingCombo;
        set
        {
            if (placingCombo == value) return;
            placingCombo = value;
            comboCursor = hover = -1;
            comboPointed = false;
            tip.SetToolTip(this, "");
        }
    }
    internal Action<int, Vector2>? ComboPoint;
    internal Func<bool>? PutCombo;
    internal Action<int, bool>? Stroke;
    internal Action? Done;
    internal Action<int>? SlotHover;
    private readonly HashSet<int> stroked = [];
    private HiveSlot[] own = [];
    private HashSet<int> outline = [];
    private bool dim;
    private Color outlineColour = Color.White;
    internal Func<int, string>? Tooltip;
    /// <summary>The combo codes behind the group numbers in Highlights.</summary>
    internal Func<string[]>? Codes;
    /// <summary>The combo under the mouse, or null.</summary>
    internal Action<string?>? ComboHover;
    private string? lit;
    /// <summary>This combo stands out and the rest is dimmed.</summary>
    internal void Light(string? code) { if (lit != code) { lit = code; Invalidate(); } }
    private Bitmap? layer;
    private int layerState;

    internal HiveCanvas(Engine engine, bool preview = false)
    {
        this.engine = engine;
        this.preview = preview;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        Dock = DockStyle.Fill;
        BackColor = preview ? SystemColors.Window : HiveLook.Back;
        TabStop = AllowDrop = !preview;
        AccessibleName = Text = preview ? "Combo shape" : "Hive"; // screen readers get the text of a plain control
        if (preview) Selected.Clear();
    }

    internal void Bind(HiveLayout layout)
    {
        count = layout.SlotCount;
        Show(own = layout.Slots);
        (outline, dim) = ([], false);
        Selected.RemoveWhere(i => i >= count);
        Pins.RemoveWhere(i => i >= count);
        if (Selected.Count == 0 && !preview) Selected.Add(0);
        if (!Selected.Contains(CursorIndex)) CursorIndex = Selected.FirstOrDefault();
        hover = -1;
        Invalidate();
    }

    private void Show(HiveSlot[] slots) => cells = slots.Select((s, i) => new Cell(i, i % 5, i / 5 + i % 5 % 2 * .5f, s)).ToArray();

    /// <summary>Shows another hive for now, with a white outline around these slots. Null shows the own hive again.</summary>
    internal void Preview(HiveLayout? other, IEnumerable<int>? around = null, bool dimmed = false, bool warning = false)
    {
        Show(other?.Slots ?? own);
        (outline, dim) = ([.. around ?? []], dimmed);
        outlineColour = warning ? Color.Orange : Color.White;
        Invalidate();
    }

    /// <summary>Only what Shape was told to show, for lists.</summary>
    internal Bitmap Drawing(Size size)
    {
        var bitmap = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        PaintCells(g, size, false);
        return bitmap;
    }

    internal void Shape(IEnumerable<(int col, int row, string bee, bool gifted)> slots)
    {
        cells = slots.Select((s, i) => new Cell(i, s.col, s.row + (s.col % 2 == 0 ? .5f : 0),
            new HiveSlot { Bee = s.bee, Gifted = s.gifted })).ToArray();
        count = cells.Length;
        Invalidate();
    }

    internal Point Middle(int slot)
    {
        var center = Center(slot);
        return new((int)center.X, (int)center.Y);
    }

    internal Vector2 Center(int slot)
    {
        var measured = MeasuredBoxes(ClientSize);
        if (slot < 0 || slot >= measured.Length) return Vector2.Zero;
        var box = measured[slot];
        return new(box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    private RectangleF[] boxes = [];
    private (Size Size, Cell[] Cells) boxesFor;
    private RectangleF[] MeasuredBoxes(Size size)
    {
        if (boxesFor.Size != size || boxesFor.Cells != cells) (boxes, boxesFor) = (Measure(size), (size, cells));
        return boxes;
    }
    private IEnumerable<(Cell Cell, RectangleF Box)> Boxes(Size size) => cells.Zip(MeasuredBoxes(size));

    private RectangleF[] Measure(Size size)
    {
        if (cells.Length == 0 || size.Width < 10 || size.Height < 10) return [];
        float minX = cells.Min(c => c.X), minY = cells.Min(c => c.Y);
        float width = (cells.Max(c => c.X) - minX) * HiveLook.Step + 1;
        float height = (cells.Max(c => c.Y) - minY + 1) * HiveLook.Ratio;
        float margin = preview ? .05f : HiveLook.Margin;
        float w = Math.Min(size.Width / (width + 2 * margin), size.Height / (height + 2 * margin));
        float left = (size.Width - width * w) / 2, bottom = (size.Height + height * w) / 2, h = w * HiveLook.Ratio;
        return [.. cells.Select(c => new RectangleF(left + (c.X - minX) * HiveLook.Step * w, bottom - (c.Y - minY + 1) * h, w, h))];
    }

    private static PointF[] Hex(RectangleF r, float depth = 0) =>
        [.. HiveLook.Cell(r.Width, depth).Select(p => new PointF(p.X + r.X, p.Y + r.Y))];
    /// <summary>All cells in one shape, so that shared sides leave no seam.</summary>
    private static void FillCells(Graphics g, Color colour, IEnumerable<RectangleF> at, float depth)
    {
        using var path = new GraphicsPath(FillMode.Winding);
        foreach (var r in at) path.AddPolygon(Hex(r, depth));
        using var brush = new SolidBrush(colour);
        g.FillPath(brush, path);
    }

    internal static Color Rarity(string rarity) => ColorTranslator.FromHtml(rarity.ToLowerInvariant() switch
    {
        "common" => "#AE792F", "rare" => "#DCDDE4", "epic" => "#F5D010",
        "legendary" => "#4BF6E0", "mythic" => "#BDA4FF", "event" => "#9EEA6A", _ => "#DDDDE4"
    });

    internal static Color Mutation(string? id) => ColorTranslator.FromHtml(id?.ToLowerInvariant()
        .Replace(" ", "").Replace("_", "").Replace("-", "") switch
    {
        "convert" or "convertrate" or "convertamount" => "#FECA41", "attack" => "#E83A36",
        "gather" or "gatheramount" => "#CEFF80", "energy" => "#AC8C58", "instant" or "instantconversion" => "#F3FE1E",
        "movespeed" or "speed" => "#4FB8F0", "critchance" or "criticalchance" => "#47CF72",
        "abilityrate" or "ability" => "#B8A5ED", _ => "#FFFFFF"
    });

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width < 10 || ClientSize.Height < 10) return;
        // The hive itself changes rarely. Selection, hovering and dragging only draw over a kept picture.
        int state = State();
        if (layer == null || layer.Size != ClientSize || layerState != state)
        {
            if (layer?.Size != ClientSize) { layer?.Dispose(); layer = new Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); }
            using var g = Graphics.FromImage(layer);
            g.Clear(BackColor);
            PaintCells(g, ClientSize, true);
            layerState = state;
        }
        e.Graphics.CompositingMode = CompositingMode.SourceCopy;
        e.Graphics.DrawImageUnscaled(layer, 0, 0);
        e.Graphics.CompositingMode = CompositingMode.SourceOver;
        if (!preview) PaintMarks(e.Graphics);
        if (!band.IsEmpty) ControlPaint.DrawFocusRectangle(e.Graphics, band);
    }

    private int State()
    {
        var hash = new HashCode();
        hash.Add(count); hash.Add(Levels); hash.Add(Equipment); hash.Add(BackColor);
        foreach (var c in cells)
        {
            hash.Add(c.X); hash.Add(c.Y);
            hash.Add(c.Slot.Bee); hash.Add(c.Slot.Gifted); hash.Add(c.Slot.Level); hash.Add(c.Slot.Mutation); hash.Add(c.Slot.Beequip?.Id);
        }
        foreach (var (i, group) in Highlights) { hash.Add(i); hash.Add(group); }
        if (Highlights.Count > 0) foreach (string code in Codes?.Invoke() ?? []) hash.Add(code);
        return hash.ToHashCode();
    }

    /// <summary>For the exported file. It has the combo outlines when the View menu shows them.</summary>
    internal Bitmap Picture()
    {
        var bitmap = new Bitmap(1090, 1888);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(HiveLook.Back);
        PaintCells(g, bitmap.Size, false);
        return bitmap;
    }

    private static readonly Dictionary<int, GraphicsPath> digits = [];
    /// <summary>The number at size 100, its middle at zero.</summary>
    private static GraphicsPath Digits(int level)
    {
        if (digits.TryGetValue(level, out var known)) return known;
        var path = new GraphicsPath(FillMode.Winding);
        using (var family = new FontFamily("Segoe UI"))
            path.AddString(level.ToString(System.Globalization.CultureInfo.InvariantCulture), family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        var box = path.GetBounds();
        using var move = new Matrix(1, 0, 0, 1, -box.X - box.Width / 2, -box.Y - box.Height / 2);
        path.Transform(move);
        return digits[level] = path;
    }

    private void PaintCells(Graphics g, Size size, bool editing)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var all = Boxes(size).ToArray();
        if (all.Length == 0) return;
        float w = all[0].Box.Width, h = all[0].Box.Height;
        var open = all.Where(c => c.Cell.Index < count).ToArray();
        var bees = open.Where(c => c.Cell.Slot.Bee != null).ToArray();
        // Locked slots are only outlined, empty ones are dark, bees lie on the wall.
        using (var line = new Pen(HiveLook.WallColour, Math.Max(1, w * HiveLook.Slot)))
            foreach (var (_, r) in all.Where(c => c.Cell.Index >= count)) g.DrawPolygon(line, Hex(r));
        var empty = open.Where(c => c.Cell.Slot.Bee == null).Select(c => c.Box).ToArray();
        FillCells(g, HiveLook.EmptyLine, empty, 0);
        FillCells(g, HiveLook.EmptyFill, empty, Math.Max(HiveLook.Slot, .5f / w));
        FillCells(g, HiveLook.WallColour, bees.Select(c => c.Box), 0);
        FillCells(g, HiveLook.ShadeColour, bees.Select(c => c.Box), HiveLook.Wall);
        var gifted = bees.Where(c => c.Cell.Slot.Gifted).Select(c => c.Box).ToArray();
        FillCells(g, HiveLook.Gifted, gifted, HiveLook.Shade);
        FillCells(g, HiveLook.WallColour, gifted, HiveLook.Band);
        foreach (var kind in bees.GroupBy(c => (c.Cell.Slot.Gifted, Colour: Rarity(engine.Rarity(c.Cell.Slot.Bee!)))))
            FillCells(g, kind.Key.Colour, kind.Select(c => c.Box), kind.Key.Gifted ? HiveLook.Seam : HiveLook.Shade);

        foreach (var (cell, r) in bees)
        {
            float cx = r.X + w / 2, cy = r.Y + h / 2;
            if (HiveLook.FaceOf(cell.Slot.Bee!, engine.Data) is { } face)
            {
                float scale = HiveLook.FaceSize * w / face.Image.Width;
                var at = new RectangleF(cx - face.Middle.X * scale, cy - face.Middle.Y * scale, face.Image.Width * scale, face.Image.Height * scale);
                DrawScaled(g, face.Image, at, editing);
            }
            else
            {
                string name = engine.BeeName(cell.Slot.Bee!).Replace(" Bee", "");
                using var font = new Font(Font.FontFamily, Math.Max(4, w * Math.Min(.17f, 1.25f / Math.Max(1, name.Length))), GraphicsUnit.Pixel);
                using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(name, font, Brushes.Black, r, align);
            }
        }
        foreach (var (group, colour, _) in Groups()) DrawRibbon(g, all, group, colour);

        foreach (var (cell, r) in bees)
        {
            float cx = r.X + w / 2, cy = r.Y + h / 2;
            if (Equipment && cell.Slot.Beequip != null)
            {
                var rect = new RectangleF(cx + w * .20f - w * .135f, cy + h * .13f - w * .135f, w * .27f, w * .27f);
                if (engine.Icon(cell.Slot.Beequip.Id, true) is Image icon) DrawScaled(g, icon, rect, editing);
                else g.FillRectangle(Brushes.Black, RectangleF.Inflate(rect, -w * .075f, -w * .075f));
            }
            DrawLevel(g, cell, r, editing);
        }
    }

    private void DrawLevel(Graphics g, Cell cell, RectangleF r, bool editing)
    {
        if (!Levels || preview || cell.Slot.Bee == null) return;
        float w = r.Width, cx = r.X + w / 2, cy = r.Y + r.Height / 2;
        // On a small screen the number must stay readable, its colour is the mutation.
        float em = editing ? Math.Max(w * .21f, Math.Min(w * .28f, this.Px(12))) : w * .21f;
        var colour = Mutation(engine.MutationName(cell.Slot.Mutation));
        var middle = new PointF(cx - w * .30f, cy + r.Height * .02f);
        if (!editing) { DrawNumber(g, cell.Slot.Level, colour, em, w, middle); return; }
        if (scaledFor != ClientSize) { DropScaled(); scaledFor = ClientSize; }
        if (!numbers.TryGetValue((cell.Slot.Level, colour), out var small))
        {
            int half = (int)Math.Ceiling(em) + 3;
            small = new Bitmap(2 * half, 2 * half, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var into = Graphics.FromImage(small);
            into.SmoothingMode = SmoothingMode.AntiAlias;
            into.PixelOffsetMode = PixelOffsetMode.HighQuality;
            DrawNumber(into, cell.Slot.Level, colour, em, w, new(half, half));
            numbers[(cell.Slot.Level, colour)] = small;
        }
        g.DrawImageUnscaled(small, (int)Math.Round(middle.X) - small.Width / 2, (int)Math.Round(middle.Y) - small.Height / 2);
    }

    private static void DrawNumber(Graphics g, int level, Color colour, float em, float w, PointF middle)
    {
        using var path = (GraphicsPath)Digits(level).Clone();
        using var place = new Matrix(em / 100, 0, 0, em / 100, middle.X, middle.Y);
        path.Transform(place);
        using var stroke = new Pen(HiveLook.Ink, Math.Max(2, w * .048f)) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(colour);
        g.DrawPath(stroke, path);
        g.FillPath(fill, path);
    }

    private readonly Dictionary<(int, Color), Bitmap> numbers = [];
    private readonly Dictionary<Image, Bitmap> scaled = [];
    private Size scaledFor;
    /// <summary>Scaling well is slow, so on screen each picture is scaled once per size of the hive.</summary>
    private void DrawScaled(Graphics g, Image picture, RectangleF at, bool keep)
    {
        if (!keep) { g.DrawImage(picture, at); return; }
        if (scaledFor != ClientSize) { DropScaled(); scaledFor = ClientSize; }
        if (!scaled.TryGetValue(picture, out var small))
        {
            small = new Bitmap(Math.Max(1, (int)Math.Round(at.Width)), Math.Max(1, (int)Math.Round(at.Height)), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var into = Graphics.FromImage(small);
            into.InterpolationMode = InterpolationMode.HighQualityBicubic;
            into.PixelOffsetMode = PixelOffsetMode.HighQuality;
            into.DrawImage(picture, 0, 0, small.Width, small.Height);
            scaled[picture] = small;
        }
        g.DrawImageUnscaled(small, (int)Math.Round(at.X + (at.Width - small.Width) / 2), (int)Math.Round(at.Y + (at.Height - small.Height) / 2));
    }
    private void DropScaled() { foreach (var small in scaled.Values.Concat(numbers.Values)) small.Dispose(); scaled.Clear(); numbers.Clear(); }

    private IEnumerable<(int Group, Color Colour, string Code)> Groups()
    {
        if (Highlights.Count == 0) return [];
        var codes = Codes?.Invoke() ?? [];
        string Code(int group) => codes.ElementAtOrDefault(group) ?? group.ToString();
        var groups = Highlights.Values.Distinct().Order().ToArray();
        var colours = HiveLook.Colours(groups.Select(Code));
        return groups.Select(n => (n, colours[Code(n)], Code(n)));
    }

    private void DrawRibbon(Graphics g, (Cell Cell, RectangleF Box)[] all, int group, Color colour) =>
        DrawRibbon(g, all, i => Highlights.GetValueOrDefault(i, -1) == group, colour);
    private static void DrawRibbon(Graphics g, (Cell Cell, RectangleF Box)[] all, Func<int, bool> within, Color colour)
    {
        var own = all.Where(c => within(c.Cell.Index))
            .Select(c => (new Point((int)c.Cell.X * 3, -(int)Math.Round(c.Cell.Y * 2)), c.Box.Location)).ToArray();
        float w = all[0].Box.Width;
        using var path = HiveLook.Ribbon(own, w);
        if (path.PointCount == 0) return;
        using var dark = new Pen(HiveLook.Dark(colour), w * HiveLook.RibbonWidth) { LineJoin = LineJoin.Miter };
        using var core = new Pen(colour, w * HiveLook.RibbonCore) { LineJoin = LineJoin.Miter };
        g.DrawPath(dark, path);
        g.DrawPath(core, path);
    }

    /// <summary>What changes with every click: the lit combo, kept bees and the selection.</summary>
    private void PaintMarks(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var all = Boxes(ClientSize).ToArray();
        if (all.Length == 0) return;
        float w = all[0].Box.Width;
        if (lit != null && !dim && Groups().FirstOrDefault(x => x.Code == lit) is { Code: not null } shine)
        {
            FillCells(g, Color.FromArgb(150, HiveLook.EmptyFill), all.Where(c => Highlights.GetValueOrDefault(c.Cell.Index, -1) != shine.Group).Select(c => c.Box), 0);
            DrawRibbon(g, all, shine.Group, shine.Colour);
        }
        if (dim) FillCells(g, Color.FromArgb(150, HiveLook.Back), all.Where(c => !outline.Contains(c.Cell.Index)).Select(c => c.Box), 0);
        if (outline.Count > 0) DrawRibbon(g, all, outline.Contains, outlineColour);
        foreach (var (cell, r) in all.Where(c => outline.Contains(c.Cell.Index))) DrawLevel(g, cell, r, true);
        foreach (var (cell, r) in all)
            if (Pins.Contains(cell.Index))
            {
                var dot = new RectangleF(r.Right - .37f * w, r.Y + .10f * w, .11f * w, .11f * w);
                g.FillEllipse(Brushes.Black, dot);
                g.DrawEllipse(Pens.White, dot);
            }
        if (dim || PlacingCombo && outline.Count > 0) return;
        // White with a black edge, on the wall outside the combo ribbon.
        var chosen = all.Where(c => c.Cell.Index == drop || Selected.Contains(c.Cell.Index)).ToArray();
        float thick = Math.Max(2, w * .045f);
        using var under = new Pen(Color.Black, thick + Math.Max(2, w * .04f)) { LineJoin = LineJoin.Miter };
        using var line = new Pen(Color.White, thick) { LineJoin = LineJoin.Miter };
        foreach (var (_, r) in chosen) g.DrawPolygon(under, Hex(r, .012f));
        foreach (var (_, r) in chosen) g.DrawPolygon(line, Hex(r, .012f));
        foreach (var (cell, r) in chosen) DrawLevel(g, cell, r, true);
    }

    internal int Hit(Point p)
    {
        foreach (var (cell, box) in Boxes(ClientSize))
        {
            if (cell.Index >= count || !box.Contains(p)) continue;
            double dx = Math.Abs((p.X - box.Left) / box.Width - .5);
            double dy = Math.Abs((p.Y - box.Top) / box.Height - .5);
            // Half the height is reached where the flat side starts.
            if (dx + dy * 2 * HiveLook.Corner <= .5) return cell.Index;
        }
        return -1;
    }

    internal void SelectCells(IEnumerable<int> indices, int anchor)
    {
        var valid = indices.Where(i => i >= 0 && i < count).ToArray();
        if (valid.Length == 0) return;
        if (Selected.SetEquals(valid) && CursorIndex == (Selected.Contains(anchor) ? anchor : valid[0])) return;
        Selected.Clear();
        Selected.UnionWith(valid);
        CursorIndex = Selected.Contains(anchor) ? anchor : valid[0];
        Invalidate();
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (preview) return;
        Focus();
        int i = Hit(e.Location);
        if (PlacingCombo)
        {
            if (e.Button == MouseButtons.Left && PointCombo(i, new(e.X, e.Y))) PutCombo?.Invoke();
            return;
        }
        bool add = ModifierKeys.HasFlag(Keys.Control), range = ModifierKeys.HasFlag(Keys.Shift);
        if (Painting && e.Button == MouseButtons.Left)
        {
            stroked.Clear();
            down = e.Location;
            Touch(i);
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            previous = add || range ? Selected.ToArray() : [];
            down = e.Location;
            start = i;
            // Dragging moves the bee that was already selected. From any other place it selects.
            moves = Selected.Count == 1 && Selected.Contains(i) && !range;
        }
        if (i < 0 || e.Button == MouseButtons.Right && Selected.Contains(i)) return;
        if (range)
        {
            int first = Math.Min(CursorIndex, i);
            SelectCells(Enumerable.Range(first, Math.Abs(i - CursorIndex) + 1), CursorIndex);
        }
        else if (add && Selected.Contains(i)) SelectCells(Selected.Except([i]), i);
        else SelectCells(add ? Selected.Append(i) : [i], i);
    }

    private void Touch(int slot)
    {
        if (slot >= 0 && stroked.Add(slot)) Stroke?.Invoke(slot, stroked.Count == 1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (preview) return;
        if (PlacingCombo)
        {
            PointCombo(Hit(e.Location), new(e.X, e.Y));
            return;
        }
        if (e.Button != MouseButtons.Left || down == null)
        {
            int index = Hit(e.Location);
            if (index != hover)
            {
                hover = index;
                tip.SetToolTip(this, index < 0 ? "" : Tooltip?.Invoke(index) ?? "");
                ComboHover?.Invoke(ComboAt(index));
                SlotHover?.Invoke(index);
            }
            return;
        }
        if (Fixed) return;
        Point p = down.Value;
        if (Painting) { Touch(Hit(e.Location)); return; }
        if (Math.Abs(e.X - p.X) + Math.Abs(e.Y - p.Y) < SystemInformation.DragSize.Width) return;
        if (moves && start >= 0 && cells[start].Slot.Bee != null)
        {
            down = null;
            var data = new DataObject();
            data.SetData(SlotFormat, start);
            DoDragDrop(data, DragDropEffects.Move | DragDropEffects.Copy);
            drop = -1;
            Invalidate();
            return;
        }
        band = Rectangle.FromLTRB(Math.Min(p.X, e.X), Math.Min(p.Y, e.Y), Math.Max(p.X, e.X), Math.Max(p.Y, e.Y));
        var covered = Boxes(ClientSize).Where(x => x.Cell.Index == start ||
            RectangleF.Inflate(x.Box, -x.Box.Width / 4, -x.Box.Height / 4).IntersectsWith(band)).Select(x => x.Cell.Index);
        SelectCells(previous.Concat(covered), start);
        Invalidate();
    }

    internal string? ComboAt(int slot) => Highlights.TryGetValue(slot, out int group) ? Codes?.Invoke().ElementAtOrDefault(group) : null;

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = -1;
        if (preview) return;
        if (PlacingCombo) PointCombo(-1, default);
        ComboHover?.Invoke(null);
        SlotHover?.Invoke(-1);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        down = null;
        band = Rectangle.Empty;
        Invalidate();
        if (stroked.Count > 0) { stroked.Clear(); Done?.Invoke(); }
        base.OnMouseUp(e);
    }

    protected override void OnDragEnter(DragEventArgs e) => OnDragOver(e);
    protected override void OnDragOver(DragEventArgs e)
    {
        var point = PointToClient(new Point(e.X, e.Y));
        int i = Hit(point);
        if (e.Data?.GetDataPresent(ComboFormat) == true)
        {
            e.Effect = PlacingCombo && PointCombo(i, new(point.X, point.Y)) ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        if (drop != i) { drop = i; Invalidate(); }
        e.Effect = i < 0 ? DragDropEffects.None :
            e.Data?.GetDataPresent(PaletteFormat) == true ? DragDropEffects.Copy :
            e.Data?.GetDataPresent(SlotFormat) == true ?
                ((e.KeyState & 8) != 0 ? DragDropEffects.Copy : DragDropEffects.Move) : DragDropEffects.None;
    }

    protected override void OnDragLeave(EventArgs e)
    {
        if (PlacingCombo) PointCombo(-1, default);
        if (drop >= 0) { drop = -1; Invalidate(); }
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        var point = PointToClient(new Point(e.X, e.Y));
        int i = Hit(point);
        drop = -1;
        if (e.Data?.GetDataPresent(ComboFormat) == true)
        {
            if (PlacingCombo && PointCombo(i, new(point.X, point.Y)) && PutCombo?.Invoke() != true)
                PointCombo(-1, default);
            return;
        }
        if (i < 0) return;
        if (e.Data?.GetData(PaletteFormat) is string bee) Assign?.Invoke(i, bee);
        else if (e.Data?.GetData(SlotFormat) is int from && from != i)
            MoveSlot?.Invoke(from, i, (e.KeyState & 8) != 0);
        SelectCells([i], i);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right ||
        PlacingCombo && (keyData & Keys.KeyCode) is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    private bool PointCombo(int slot, Vector2 point)
    {
        comboPointed = slot >= 0;
        if (slot >= 0) comboCursor = slot;
        ComboPoint?.Invoke(slot, point);
        return slot >= 0;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int i = PlacingCombo && comboCursor >= 0 ? comboCursor : CursorIndex;
        int next = e.KeyCode switch
        {
            Keys.Left when i % 5 > 0 => i - 1, Keys.Right when i % 5 < 4 => i + 1,
            Keys.Up => i + 5, Keys.Down => i - 5, _ => i
        };
        if (PlacingCombo)
        {
            if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
            {
                int at = next >= 0 && next < count ? next : i;
                PointCombo(at, Center(at));
                e.Handled = true;
            }
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                if (!comboPointed) PointCombo(i, Center(i));
                PutCombo?.Invoke();
                e.Handled = true;
            }
            return;
        }
        if (e.KeyCode is Keys.Space or Keys.Enter && Painting) { Stroke?.Invoke(i, true); Done?.Invoke(); e.Handled = true; return; }
        if (next != i) SelectCells(e.Shift ? Selected.Append(next) : [next], next);
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tip.Dispose(); layer?.Dispose(); DropScaled(); }
        base.Dispose(disposing);
    }
}
