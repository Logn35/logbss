using System.Drawing.Imaging;
using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.App;

internal sealed class Engine : IDisposable
{
    internal GameData Data { get; } = GameData.Load(Program.Data);
    private readonly Dictionary<string, Bitmap?> icons = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> colors = new(StringComparer.OrdinalIgnoreCase);

    internal Engine()
    {
        try
        {
            var path = Path.Combine(Program.Data, "bee_colors.json");
            colors = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) { Data.LoadProblems.Add("Bee face colors unavailable. " + ex.Message); }
    }

    internal string BeeName(string id) => Data.Bees.GetValueOrDefault(id)?.Name ?? Ui.Readable(id);
    internal string Rarity(string id) => Data.Bees.GetValueOrDefault(id)?.Rarity ?? "";
    internal string? MutationName(string? id) => id == null ? null : Data.Mutations.GetValueOrDefault(id)?.Group ?? id;

    internal Bitmap? Icon(string id, bool equipment = false)
    {
        string kind = equipment ? "beequips" : "bees";
        string key = kind + "/" + id;
        if (icons.TryGetValue(key, out var cached)) return cached;
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) != -1) return null;
        string path = Path.Combine(Program.Data, "images", kind, id + ".png");
        try
        {
            if (File.Exists(path))
            {
                using var image = Image.FromFile(path);
                if (equipment) return icons[key] = new Bitmap(image);
                var rgb = colors.GetValueOrDefault(id, "20,20,23").Split(',').Select(int.Parse).ToArray();
                var matrix = new ColorMatrix { Matrix00 = rgb[0] / 255f, Matrix11 = rgb[1] / 255f, Matrix22 = rgb[2] / 255f };
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(matrix);
                var tinted = new Bitmap(image.Width, image.Height);
                using var g = Graphics.FromImage(tinted);
                g.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height), 0, 0,
                    image.Width, image.Height, GraphicsUnit.Pixel, attributes);
                return icons[key] = tinted;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException) { }
        return icons[key] = null;
    }

    internal CalcResult Calculate(HiveLayout layout)
    {
        var result = Calculator.Calculate(layout, Data);
        // Keep CLI diagnostics out of every app list, metric picker and help page.
        result.Metrics.RemoveAll(m => m.Id is "honeyLow" or "honeyHigh");
        return result;
    }

    internal static HiveLayout Load(string path)
    {
        HiveLayout layout;
        try { layout = LayoutStore.Load(path); }
        catch (InvalidDataException ex) when (ex.InnerException is JsonException json)
        {
            throw new InvalidDataException($"The layout is incomplete or has invalid data near line {(json.LineNumber ?? 0) + 1}.", ex);
        }
        if (layout.SlotCount is < 25 or > 50)
            throw new InvalidDataException("A layout needs between 25 and 50 unlocked slots.");
        if (layout.Custom.Any(c => !Enum.IsDefined(c.Op)))
            throw new InvalidDataException("One of the custom effects has an unknown type.");
        return layout;
    }
    internal static void Save(string path, HiveLayout layout) => LayoutStore.Save(path, layout);

    public void Dispose()
    {
        foreach (var image in icons.Values) image?.Dispose();
    }
}
