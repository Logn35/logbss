using System.Buffers.Binary;
using System.IO.Compression;

namespace HiveCalc.Core;

public readonly record struct Rgb(int R, int G, int B)
{
    public int Max => Math.Max(R, Math.Max(G, B));
    public int Min => Math.Min(R, Math.Min(G, B));
}

/// <summary>Plain pixels, three bytes each, top row first.</summary>
public sealed class Picture
{
    public const int MaxPixels = 40_000_000;

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public Picture(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels || pixels.Length != width * height * 3)
            throw new ArgumentException("Wrong picture size.");
        (Width, Height, Pixels) = (width, height, pixels);
    }

    /// <summary>Pixels outside the picture are black.</summary>
    public Rgb this[int x, int y]
    {
        get
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return default;
            int i = (y * Width + x) * 3;
            return new(Pixels[i], Pixels[i + 1], Pixels[i + 2]);
        }
    }

    public Picture Resize(int width, int height)
    {
        if (width == Width && height == Height) return this;
        // First across, then down. Shrinking averages all covered pixels, growing uses a cubic curve.
        var across = Weights(Width, width);
        var down = Weights(Height, height);
        var middle = new float[width * Height * 3];
        Parallel.For(0, Height, y =>
        {
            for (int x = 0; x < width; x++)
                foreach (var (from, weight) in across[x])
                    for (int c = 0; c < 3; c++)
                        middle[(y * width + x) * 3 + c] += weight * Pixels[(y * Width + from) * 3 + c];
        });
        var result = new byte[width * height * 3];
        Parallel.For(0, height, y =>
        {
            for (int i = 0; i < width * 3; i++)
            {
                float sum = 0;
                foreach (var (from, weight) in down[y]) sum += weight * middle[from * width * 3 + i];
                result[y * width * 3 + i] = (byte)Math.Clamp(sum + .5f, 0, 255);
            }
        });
        return new(width, height, result);
    }

    private static (int From, float Weight)[][] Weights(int source, int target)
    {
        double ratio = (double)source / target, reach = Math.Max(1, ratio);
        return Enumerable.Range(0, target).Select(i =>
        {
            double centre = (i + .5) * ratio - .5;
            var parts = new List<(int, double)>();
            for (int s = (int)Math.Ceiling(centre - 2 * reach); s <= centre + 2 * reach; s++)
                parts.Add((Math.Clamp(s, 0, source - 1), Cubic((s - centre) / reach)));
            double total = parts.Sum(p => p.Item2);
            return parts.Select(p => (p.Item1, (float)(p.Item2 / total))).ToArray();
        }).ToArray();
    }

    private static double Cubic(double x)
    {
        x = Math.Abs(x);
        return x < 1 ? (1.5 * x - 2.5) * x * x + 1 : x < 2 ? ((-.5 * x + 2.5) * x - 4) * x + 2 : 0;
    }

    /// <summary>Reads the usual PNG kinds: 8 bits a channel, gray, colour or palette, not interlaced.</summary>
    public static Picture ReadPng(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        ReadOnlySpan<byte> data = copy.GetBuffer().AsSpan(0, (int)copy.Length);
        if (data.Length < 33 || !data[..8].SequenceEqual((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) throw new InvalidDataException("Not a PNG picture.");
        int width = 0, height = 0, channels = 0;
        byte[] palette = [];
        using var packed = new MemoryStream();
        for (int at = 8; at + 12 <= data.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(data[at..]);
            if (length < 0 || length > data.Length - at - 12) throw new InvalidDataException("The PNG picture is damaged.");
            var type = data.Slice(at + 4, 4);
            var body = data.Slice(at + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                (width, height) = (BinaryPrimitives.ReadInt32BigEndian(body), BinaryPrimitives.ReadInt32BigEndian(body[4..]));
                channels = body[9] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
                if (width <= 0 || height <= 0 || (long)width * height > MaxPixels || body[8] != 8 || channels == 0 || body[12] != 0)
                    throw new InvalidDataException("This kind of PNG picture is not supported.");
                if (body[9] == 3) palette = [0];
            }
            else if (type.SequenceEqual("PLTE"u8) && palette.Length > 0) palette = body.ToArray();
            else if (type.SequenceEqual("IDAT"u8)) packed.Write(body);
            at += length + 12;
        }
        if (width == 0) throw new InvalidDataException("The PNG picture is damaged.");
        packed.Position = 0;
        using var inflate = new ZLibStream(packed, CompressionMode.Decompress);
        int stride = width * channels;
        byte[] row = new byte[stride], above = new byte[stride], result = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            int filter = inflate.ReadByte();
            try { inflate.ReadExactly(row); }
            catch (EndOfStreamException ex) { throw new InvalidDataException("The PNG picture is damaged.", ex); }
            for (int i = 0; i < stride; i++)
            {
                int left = i >= channels ? row[i - channels] : 0, up = above[i], corner = i >= channels ? above[i - channels] : 0;
                row[i] += (byte)(filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, 4 => Paeth(left, up, corner), _ => 0 });
            }
            for (int x = 0; x < width; x++)
                for (int c = 0; c < 3; c++)
                {
                    int value = row[x * channels + (channels >= 3 ? c : 0)];
                    result[(y * width + x) * 3 + c] = palette.Length == 0 ? (byte)value : value * 3 + c < palette.Length ? palette[value * 3 + c] : (byte)0;
                }
            (row, above) = (above, row);
        }
        return new(width, height, result);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
