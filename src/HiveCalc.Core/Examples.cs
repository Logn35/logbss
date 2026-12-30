using System.Text.Json;

namespace HiveCalc.Core;

/// <summary>A hive that comes with the program. Only its entry in the list makes it an example, never its name.</summary>
public sealed record ExampleHive
{
    public string File { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Colour { get; init; } = "";
    public string About { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Path { get; init; } = "";
}

public sealed class ExampleList
{
    public const string FileName = "examples.json";
    public List<ExampleHive> Hives { get; init; } = [];
    /// <summary>SHA-256 of hives that earlier versions put among the player's files.</summary>
    public List<string> Earlier { get; init; } = [];

    public static ExampleList Load(string folder)
    {
        string path = System.IO.Path.Combine(folder, FileName);
        if (!System.IO.File.Exists(path)) return new();
        try
        {
            var list = JsonSerializer.Deserialize<ExampleList>(System.IO.File.ReadAllText(path), GameData.Json) ?? new();
            return new()
            {
                Earlier = list.Earlier,
                Hives = [.. list.Hives.Select(h => h with { Path = System.IO.Path.Combine(folder, h.File) }).Where(h => System.IO.File.Exists(h.Path))]
            };
        }
        catch (JsonException ex) { throw new InvalidDataException($"{FileName}, line {1 + ex.LineNumber}: {ex.Message}", ex); }
    }
}
