using System.Text.Json;

namespace HiveCalc.Core;

public static class LayoutStore
{
    public const int CurrentVersion = 1;
    internal const string TuningReset = "Outdated calibration removed. Using the default calibration.";
    internal const string LegacyTuningReset = "Obsolete tuning removed. Using standard report calibration.";

    public static void Save(string path, HiveLayout layout, bool backup = true)
    {
        Validate(layout);
        if (File.Exists(path) && VersionOf(path) > CurrentVersion) throw Newer(path);
        SafeFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(layout, GameData.Json), backup);
    }

    /// <summary>0 when the file is no hive.</summary>
    private static int VersionOf(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            return Version(doc.RootElement);
        }
        catch (JsonException) { return 0; }
    }

    private static int Version(JsonElement root) => root.ValueKind == JsonValueKind.Object && root.EnumerateObject()
        .FirstOrDefault(p => p.Name.Equals("formatVersion", StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.Number } p
        ? p.Value.TryGetInt32(out int version) ? version : int.MaxValue : 0;

    private static InvalidDataException Newer(string path) => new(
        $"{Path.GetFileName(path)} was created by a newer version of {ProgramNames.DisplayName}. Update the program to open it. The file was not changed.");

    public static HiveLayout Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var doc = JsonDocument.Parse(file);
            // Before anything else, as a newer format may hold what this version cannot read.
            if (Version(doc.RootElement) > CurrentVersion) throw Newer(path);
            var layout = doc.Deserialize<HiveLayout>(GameData.Json);
            Validate(layout);
            if (!doc.RootElement.EnumerateObject().Any(p => p.Name.Equals("slots", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Missing hive slots.");
            Honeyday.ResolveOverlap(layout!.Buffs);
            if (doc.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("scenario", StringComparison.OrdinalIgnoreCase)).Value is
                { ValueKind: JsonValueKind.Object } scenario && !scenario.EnumerateObject().Any(p => p.Name.Equals("legacyTiming", StringComparison.OrdinalIgnoreCase)))
                layout.Scenario.LegacyTiming = true;
            layout.Buffs.Remove("all_drives_bonus");
            if (layout.Scenario.ImportLegacyAdjustment())
                layout.Notes = (layout.Notes + "\n" + TuningReset).Trim();
            return layout;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Cannot read {Path.GetFileName(path)} at line {1 + ex.LineNumber}: {ex.Message}", ex);
        }
    }

    public static HiveLayout Clone(HiveLayout layout) =>
        JsonSerializer.Deserialize<HiveLayout>(JsonSerializer.SerializeToUtf8Bytes(layout, GameData.Json), GameData.Json)!;

    private static void Validate(HiveLayout? layout)
    {
        if (layout == null) throw new InvalidDataException("This hive file is empty.");
        if (layout.FormatVersion > CurrentVersion)
            throw new InvalidDataException($"This hive needs a newer version of {ProgramNames.DisplayName}.");
        if (layout.Slots?.Any(s => s?.Beequip?.Potential is double stars &&
            (stars is < 0 or > 5 || stars * 2 != Math.Round(stars * 2))) == true)
            throw new InvalidDataException("Beequip potential must be between 0 and 5 in half-star steps.");
        if (layout.FormatVersion < 1 || layout.Slots is not { Length: 50 } ||
            layout.Slots.Any(x => x == null || x.Beequip is { Values: null } or { Id: null }) ||
            layout.Scenario?.Field == null || layout.Gear == null || layout.Amulets == null || layout.Stickers == null ||
            layout.Stickers.Contains(null!) || layout.Scenario.FlowerShares == null ||
            layout.Scenario.FieldAdjustments?.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value == null || p.Value.Hours < 0 ||
                p.Value.OtherMinutes is < 0 or >= 60 || p.Value.LostShare is < 0 or > 1) == true ||
            layout.Buffs == null || layout.Custom == null || layout.Custom.Any(x => x?.Stat == null) ||
            layout.Amulets.Values.Any(x => x?.Id == null || x.Stats == null || x.Passives == null ||
                x.Stats.Any(s => s?.Stat == null) || x.Passives.Contains(null!)) ||
            layout.Buffs.ContainsValue(null!) || layout.Gear.ContainsValue(null!))
            throw new InvalidDataException("Invalid hive file. Expected 50 slots, scenario, gear, amulets, buffs and custom effects.");
    }
}

public sealed record StatDifference(string Stat, double Before, double After)
{
    public double Delta => After - Before;
}

public static class LayoutComparer
{
    public static List<StatDifference> Compare(CalcResult before, CalcResult after) =>
        before.Stats.Keys.Union(after.Stats.Keys, StringComparer.OrdinalIgnoreCase).Order()
            .Select(name => new StatDifference(name,
                before.Stats.GetValueOrDefault(name)?.Total ?? StatRules.Base(name),
                after.Stats.GetValueOrDefault(name)?.Total ?? StatRules.Base(name))).ToList();
}
