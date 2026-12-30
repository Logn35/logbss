namespace HiveCalc.Core;

/// <summary>What the numbers rest on, in words for the player.</summary>
public static class Tuning
{
    public const string Default = "Matched to real hours of two macro hives in Pine Tree Forest.";
    public const string Own = "Adjusted to your own hourly reports.";
    public const string NotChecked = "Not checked against real hours for this kind of hive.";

    public static string Basis(Scenario scenario)
    {
        var now = LayoutCorrections.Of(scenario);
        return now == LayoutCorrections.None ? Default : Own;
    }

    /// <summary>True for a mostly blue hive in the field of the real hours, or when the player adjusted it to reports of their own.</summary>
    public static bool Checked(HiveLayout hive, GameData data)
    {
        if (Basis(hive.Scenario) == Own) return true;
        var colours = hive.Slots.Take(hive.SlotCount).Where(s => s.Bee != null).Select(s => data.Bees.GetValueOrDefault(s.Bee!)?.Color ?? "").ToArray();
        if (colours.Length == 0) return true;
        int blue = colours.Count(c => c == "Blue"), other = colours.Count(c => c == "Red");
        return hive.Scenario.Field == Blooms.TunedField && blue > 0 && blue >= 2 * other;
    }
}
