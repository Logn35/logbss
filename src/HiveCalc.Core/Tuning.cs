namespace HiveCalc.Core;

/// <summary>What the numbers rest on, in words for the player.</summary>
public static class Tuning
{
    public const string Default = "Calibrated with recorded hours from two macro hives in Pine Tree Forest.";
    public const string Own = "Calibrated from your hourly reports.";
    public const string NotChecked = "Not verified with recorded hours for this type of hive.";

    public static string Basis(Scenario scenario)
    {
        var (field, adjustment) = scenario.ActiveAdjustment();
        if (field == null) return Default;
        if (scenario.OwnAdjustment == null) return $"Calibrated in {field}, not verified in {scenario.Field}.";
        return adjustment.Hours == 0 ? $"Manual calibration for {field}." : Own;
    }

    public static string Source(Scenario scenario)
    {
        var (field, _) = scenario.ActiveAdjustment();
        if (field == null) return Default;
        return scenario.OwnAdjustment == null
            ? $"Using the calibration from {field} for {scenario.Field}."
            : $"Calibration for {field} ({(scenario.OwnAdjustment.Hours == 0 ? "manual" : "hourly reports")}).";
    }

    /// <summary>Short warning beside the hourly estimate on every tab.</summary>
    public static string Warning(HiveLayout hive, GameData data)
    {
        if (Checked(hive, data)) return "";
        var s = hive.Scenario;
        if (s.OwnAdjustment == null && s.ActiveAdjustment().Field != null) return Basis(s);
        return s.Field == Blooms.TunedField ? NotChecked : $"Not verified in {s.Field}.";
    }

    /// <summary>True for a mostly blue hive in the field of the real hours, or when the player adjusted it to reports of their own.</summary>
    public static bool Checked(HiveLayout hive, GameData data)
    {
        var (field, adjustment) = hive.Scenario.ActiveAdjustment();
        if (field != null) return hive.Scenario.OwnAdjustment != null && adjustment.Hours != 0;
        if (!string.Equals(hive.Scenario.Field, Blooms.TunedField, StringComparison.OrdinalIgnoreCase)) return false;
        var colours = hive.Slots.Take(hive.SlotCount).Where(s => s.Bee != null).Select(s => data.Bees.GetValueOrDefault(s.Bee!)?.Color ?? "").ToArray();
        if (colours.Length == 0) return true;
        int blue = colours.Count(c => c == "Blue"), other = colours.Count(c => c == "Red");
        return blue > 0 && blue >= 2 * other;
    }
}
