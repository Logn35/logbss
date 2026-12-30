using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HiveCalc.Core;

namespace HiveCalc.App;

/// <summary>Shapes and colours of the hive, chosen by the user in research/editor16/LOOK.md. Measures are shares of the cell width.</summary>
internal static class HiveLook
{
    internal const float Ratio = .692f, Corner = .266f, Step = 1 - Corner, Margin = .3f;
    internal const float Wall = .0198f, Shade = .0278f, Band = .0678f, Seam = .0748f, Slot = .011f;
    internal const float RibbonMiddle = .088f, RibbonWidth = .080f, RibbonCore = .052f, FaceSize = .52f;
    internal static readonly Color Back = Hex("#BD9A26"), WallColour = Hex("#8A6518"), ShadeColour = Hex("#6B4C10"),
        Gifted = Hex("#FFE61A"), EmptyFill = Hex("#7E6A22"), EmptyLine = Hex("#C9A73A"), Ink = Hex("#1A1A1A");

    private static Color Hex(string s) => ColorTranslator.FromHtml(s);

    /// <summary>Corner points in whole numbers: columns of corners across, half cells down. Left, then clockwise.</summary>
    internal static readonly Point[] Corners = [new(0, 1), new(1, 0), new(3, 0), new(4, 1), new(3, 2), new(1, 2)];

    /// <summary>One cell with every side moved inward by this share of the width. Its box starts at zero.</summary>
    internal static PointF[] Cell(float w, float depth)
    {
        float h = Ratio * w, d = depth * w;
        double slope = Math.Sqrt(Corner * w * Corner * w + h * h / 4);
        float side = (float)(d * slope / (h / 2)), corner = (float)(d * (slope - Corner * w) / (h / 2));
        // Along the flat side a mitred corner moves by d * tan(half the turn).
        return [new(side, h / 2), new(Corner * w + corner, d), new(Step * w - corner, d),
            new(w - side, h / 2), new(Step * w - corner, h - d), new(Corner * w + corner, h - d)];
    }

    /// <summary>The closed ribbon of one combo. Between two of its own cells it goes straight across the wall, as in the game.</summary>
    internal static GraphicsPath Ribbon(IReadOnlyCollection<(Point Lattice, PointF At)> cells, float w)
    {
        var inner = Cell(w, RibbonMiddle);
        Dictionary<(Point, Point), (PointF, PointF)> sides = [];
        foreach (var (lattice, at) in cells)
            for (int j = 0; j < 6; j++)
            {
                Point a = Corners[j], b = Corners[(j + 1) % 6];
                a.Offset(lattice); b.Offset(lattice);
                // A side shared by two cells of the combo runs both ways and drops out.
                if (!sides.Remove((b, a))) sides[(a, b)] = (Add(inner[j], at), Add(inner[(j + 1) % 6], at));
            }
        var next = sides.ToDictionary(s => s.Key.Item1, s => (To: s.Key.Item2, s.Value));
        var path = new GraphicsPath();
        while (next.Count > 0)
        {
            List<PointF> line = [];
            var corner = next.Keys.First();
            while (next.Remove(corner, out var side))
            {
                foreach (var p in new[] { side.Value.Item1, side.Value.Item2 })
                    if (line.Count == 0 || Far(line[^1], p)) line.Add(p);
                corner = side.To;
            }
            if (line.Count > 1 && !Far(line[0], line[^1])) line.RemoveAt(line.Count - 1);
            if (line.Count > 2) path.AddPolygon(line.ToArray());
        }
        return path;
    }
    private static bool Far(PointF a, PointF b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > .01f;
    private static PointF Add(PointF a, PointF b) => new(a.X + b.X, a.Y + b.Y);

    private static readonly Dictionary<string, string> Named = new()
    {
        ["HC463"] = "#FF5E92", ["HC480"] = "#957FFF", ["HC309"] = "#1FC9C0", ["HC486"] = "#5BE04E", ["HC388"] = "#FFE27F", ["HC391"] = "#EE4FE8"
    };
    private static readonly string[] Others = ["#FF8A3D", "#4FA3FF", "#FFFFFF", "#F2463A", "#1FC9C0", "#EE4FE8", "#5BE04E", "#957FFF", "#FF5E92", "#FFE27F"];

    /// <summary>A colour for each combo in the hive, the same one for the same set of combos, and none twice while there are enough.</summary>
    internal static Dictionary<string, Color> Colours(IEnumerable<string> codes)
    {
        var all = codes.Distinct().Order(StringComparer.Ordinal).ToArray();
        var used = all.Where(Named.ContainsKey).Select(c => Named[c]).ToHashSet();
        Dictionary<string, Color> result = [];
        int n = 0;
        foreach (string code in all)
        {
            string colour = Named.GetValueOrDefault(code) ?? Others.FirstOrDefault(c => !used.Contains(c)) ?? Others[n++ % Others.Length];
            used.Add(colour);
            result[code] = Hex(colour);
        }
        return result;
    }
    internal static Color Dark(Color c) => Color.FromArgb((int)(c.R * .28), (int)(c.G * .28), (int)(c.B * .28));

    internal sealed record Face(Bitmap Image, PointF Middle);
    private static readonly Dictionary<string, Face?> faces = new(StringComparer.OrdinalIgnoreCase);
    // Pictures whose own middle is right, because hair, stripes or a pencil hang from one side.
    private static readonly HashSet<string> KeepX = ["Commander", "Tabby", "Carpenter", "Puppy"], KeepY = ["Commander", "Tabby"], OwnColours = ["Shy", "Looker", "Carpenter"];

    internal static Face? FaceOf(string id, GameData data)
    {
        if (faces.TryGetValue(id, out var known)) return known;
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return faces[id] = null;
        string file = Path.Combine(Program.Data, "images", "bees", id + ".png");
        try
        {
            if (!File.Exists(file)) return faces[id] = null;
            using var source = Image.FromFile(file);
            var picture = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(picture)) g.DrawImage(source, 0, 0, source.Width, source.Height);
            var ink = Hex(data.Bees.GetValueOrDefault(id)?.Color.ToLowerInvariant() switch { "blue" => "#3B8ED1", "red" => "#F3492D", _ => "#141414" });
            var box = new Rectangle(0, 0, picture.Width, picture.Height);
            var bits = picture.LockBits(box, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var pixels = new int[picture.Width * picture.Height];
            System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
            int left = int.MaxValue, top = int.MaxValue, right = 0, bottom = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = Color.FromArgb(pixels[i]);
                if (c.A > 40)
                {
                    int x = i % picture.Width, y = i / picture.Width;
                    left = Math.Min(left, x); right = Math.Max(right, x + 1); top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
                }
                int most = Math.Max(c.R, Math.Max(c.G, c.B)), least = Math.Min(c.R, Math.Min(c.G, c.B));
                bool pink = id == "Baby" && most > 0 && (most - least) * 255 / most > 60;
                if (!OwnColours.Contains(id) && !pink) pixels[i] = Color.FromArgb(c.A, ink).ToArgb();
            }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
            picture.UnlockBits(bits);
            float mx = KeepX.Contains(id) || right == 0 ? picture.Width / 2f : (left + right) / 2f;
            float my = KeepY.Contains(id) || bottom == 0 ? picture.Height / 2f : (top + bottom) / 2f;
            return faces[id] = new(picture, new(mx, my));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException) { return faces[id] = null; }
    }
}
