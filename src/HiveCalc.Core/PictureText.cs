using System.Collections.Concurrent;
using System.IO.Compression;

namespace HiveCalc.Core;

internal enum TextAlign { Left, Centre, Right }

/// <summary>Where a text of the report stands. X is its left edge, centre or right edge.</summary>
internal sealed record TextSpot(double X, double Baseline, double Size, Rgb Color, TextAlign Align = TextAlign.Centre,
    double SlackX = 1, double SlackY = 1, int Back = 50, bool Alone = true);

/// <summary>Error: 0 is a perfect match. Gap: how much worse the next best digit is, for the least certain digit.</summary>
internal sealed record TextMatch(string Text, double Error, double Gap)
{
    // Clean pictures give errors of 0.02 to 0.07 and gaps above 0.2. See research/reports/picture-reader.md.
    public bool Sure => Error < 0.22 && Gap > 0.08 && Gap > Error * 0.6;
}

/// <summary>Finds which text of a known form stands at a known place. The characters are drawn from the report's own font.</summary>
internal static class PictureText
{
    private sealed record Glyph(int Width, double Advance, byte[] Ink);
    private sealed record Drawn(int Left, int Top, int Width, int Height, float[] Ink);

    private const int Beyond = 40;
    private static readonly int em, rows, baseRow, pad;
    private static readonly Dictionary<char, Glyph> glyphs = new();
    private static readonly ConcurrentDictionary<(char, double, int, int), Drawn> drawn = new();

    static PictureText()
    {
        using var stream = typeof(PictureText).Assembly.GetManifestResourceStream("HiveCalc.Core.ReportGlyphs.bin")!;
        using var reader = new BinaryReader(new ZLibStream(stream, CompressionMode.Decompress));
        (em, rows, baseRow, pad) = (reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16());
        for (int left = reader.ReadUInt16(); left > 0; left--)
        {
            char c = (char)reader.ReadUInt16();
            int width = reader.ReadUInt16();
            glyphs[c] = new(width, reader.ReadUInt16() / 64.0, reader.ReadBytes(width * rows));
        }
    }

    /// <summary>In the patterns # stands for one digit. Everything else is fixed.</summary>
    public static TextMatch? Read(Picture picture, TextSpot spot, params IEnumerable<string> patterns)
    {
        (TextMatch Match, double X, double Y)? best = null;
        foreach (string pattern in patterns)
        {
            double length = pattern.Sum(c => Advance(c, spot.Size));
            double start = spot.Align switch { TextAlign.Left => spot.X, TextAlign.Right => spot.X - length, _ => spot.X - length / 2 };
            (TextMatch Match, double X, double Y)? own = null;
            void Try(double x, double y)
            {
                var match = Compare(picture, spot, pattern, x, y);
                if (own == null || match.Error < own.Value.Match.Error) own = (match, x, y);
            }
            for (double dx = -spot.SlackX; dx <= spot.SlackX; dx += .5)
                for (double dy = -spot.SlackY; dy <= spot.SlackY; dy += .5) Try(start + dx, spot.Baseline + dy);
            if (best != null && own!.Value.Match.Error > best.Value.Match.Error * 2) continue;
            var (_, cx, cy) = own!.Value;
            for (double dx = -.25; dx <= .25; dx += .25)
                for (double dy = -.25; dy <= .25; dy += .25) Try(cx + dx, cy + dy);
            if (best == null || own.Value.Match.Error < best.Value.Match.Error) best = own;
        }
        if (best is var (found, _, _)) ReportPicture.Log?.Invoke($"{found.Text,-36} error {found.Error:0.000}, gap {(found.Gap < 100 ? found.Gap : 0):0.000}{(found.Sure ? "" : "  (not sure)")}");
        return best?.Match;
    }

    private static double Advance(char c, double size) => glyphs[c == '#' ? '0' : c].Advance * size / em;

    private static TextMatch Compare(Picture picture, TextSpot spot, string pattern, double x, double y)
    {
        double size = spot.Size;
        bool descends = pattern.AsSpan().IndexOfAny("(),gjpqyQ") >= 0;
        // Capitals reach 0.71 em. Lines and icons stand close, so look no further than the text itself.
        int top = (int)Math.Floor(y - .76 * size), bottom = (int)Math.Ceiling(y + (descends ? .24 : .03) * size);
        double length = pattern.Sum(c => Advance(c, size));
        int left = (int)Math.Floor(x - 2), right = (int)Math.Ceiling(x + length + 2);
        int width = right - left, height = bottom - top;
        var ink = new float[width * height];
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
                ink[row * width + column] = Ink(picture[left + column, top + row], spot);
        var page = new float[width * height];
        void Draw(Drawn g, float sign)
        {
            for (int row = 0; row < g.Height; row++)
            {
                int to = g.Top + row - top;
                if (to < 0 || to >= height) continue;
                for (int column = 0; column < g.Width; column++)
                {
                    int at = g.Left + column - left;
                    if (at >= 0 && at < width) page[to * width + at] += sign * g.Ink[row * g.Width + column];
                }
            }
        }
        double Error(int from, int to)
        {
            double sum = 0;
            for (int row = 0; row < height; row++)
                for (int column = Math.Max(0, from - left); column < Math.Min(width, to - left); column++)
                {
                    double d = ink[row * width + column] - page[row * width + column];
                    sum += d * d;
                }
            return sum;
        }

        // The fixed characters and all digit places are known, so each digit can be chosen by itself.
        var text = pattern.ToCharArray();
        double at = x;
        List<(int Index, double X)> digits = [];
        for (int i = 0; i < text.Length; at += Advance(text[i++], size))
            if (text[i] == '#') digits.Add((i, at));
            else if (text[i] != ' ') Draw(Render(text[i], size, at, y), 1);
        double gap = double.MaxValue;
        foreach (var (index, place) in digits)
        {
            int from = (int)Math.Floor(place), to = (int)Math.Ceiling(place + Advance('#', size));
            double first = double.MaxValue, second = double.MaxValue;
            for (char digit = '0'; digit <= '9'; digit++)
            {
                var g = Render(digit, size, place, y);
                Draw(g, 1);
                double error = Error(from, to) / Math.Max(1e-6, g.Ink.Sum(v => v * v));
                Draw(g, -1);
                if (error < first) (first, second, text[index]) = (error, first, digit);
                else if (error < second) second = error;
            }
            gap = Math.Min(gap, second - first);
            Draw(Render(text[index], size, place, y), 1);
        }
        // "322" also fits the start of "322.6 B". Text of the same colour further on counts as not explained.
        double beyond = 0;
        if (spot.Alone && spot.Align != TextAlign.Centre)
            for (int step = 0; step < Beyond; step++)
                for (int row = top; row < bottom; row++)
                {
                    var (along, off) = Split(picture[spot.Align == TextAlign.Left ? right + step : left - 1 - step, row], spot);
                    // The coloured arrows and percentages behind the numbers are not part of them.
                    if (along > .25 && off < .15) beyond += along * along;
                }
        return new(new(text), (Error(left, right) + beyond) / Math.Max(1e-6, page.Sum(v => (double)v * v)), gap);
    }

    /// <summary>0 for the background, 1 for the colour of the text. Any other colour counts as wrong.</summary>
    private static float Ink(Rgb p, TextSpot spot)
    {
        var (along, off) = Split(p, spot);
        return (float)(Math.Clamp(along, -.5, 1.2) + (off > .3 ? off : 0));
    }

    private static (double Along, double Off) Split(Rgb p, TextSpot spot)
    {
        double r = spot.Color.R - spot.Back, g = spot.Color.G - spot.Back, b = spot.Color.B - spot.Back;
        double pr = p.R - spot.Back, pg = p.G - spot.Back, pb = p.B - spot.Back;
        double square = r * r + g * g + b * b, along = (pr * r + pg * g + pb * b) / square;
        return (along, Math.Sqrt(Math.Max(0, (pr * pr + pg * pg + pb * pb) / square - along * along)));
    }

    /// <summary>One character with its ink averaged over the pixels it covers.</summary>
    private static Drawn Render(char c, double size, double x, double y)
    {
        int eighth = (int)Math.Round((x - Math.Floor(x)) * 8), quarter = (int)Math.Round((y - Math.Floor(y)) * 4);
        var shape = drawn.GetOrAdd((c, size, eighth, quarter), key =>
        {
            var glyph = glyphs[key.Item1];
            double scale = key.Item2 / em, sx = key.Item3 / 8.0 - pad * scale, sy = key.Item4 / 4.0 - baseRow * scale;
            int left = (int)Math.Floor(sx), top = (int)Math.Floor(sy);
            int width = (int)Math.Ceiling(sx + glyph.Width * scale) - left, height = (int)Math.Ceiling(sy + rows * scale) - top;
            var ink = new float[width * height];
            for (int row = 0; row < rows; row++)
                for (int column = 0; column < glyph.Width; column++)
                {
                    int value = glyph.Ink[row * glyph.Width + column];
                    if (value == 0) continue;
                    double x0 = sx + column * scale - left, y0 = sy + row * scale - top;
                    for (int py = (int)y0; py < y0 + scale; py++)
                        for (int px = (int)x0; px < x0 + scale; px++)
                        {
                            double w = Math.Min(px + 1, x0 + scale) - Math.Max(px, x0), h = Math.Min(py + 1, y0 + scale) - Math.Max(py, y0);
                            if (w > 0 && h > 0 && px < width && py < height) ink[py * width + px] += (float)(w * h * value / 255);
                        }
                }
            return new(left, top, width, height, ink);
        });
        return shape with { Left = shape.Left + (int)Math.Floor(x), Top = shape.Top + (int)Math.Floor(y) };
    }
}
