namespace HiveCalc.Core;

public static class Beesmas
{
    public const string Hint = "Beesmas is on. Check Festive Nymph, Robo Party and Snowflake (Cool Breeze) uptime.";
    private static readonly (string Id, double Max)[] Buffs =
        [("festive_nymph_blessing", 250), ("robo_party_blessing", 100), ("cool_breeze", 15)];

    public static bool IsOn(HiveLayout layout) => Buffs.All(b =>
        layout.Buffs.GetValueOrDefault(b.Id) is { On: true, Amount: > 0 });

    public static void Set(HiveLayout layout, bool on)
    {
        foreach (var (id, max) in Buffs)
            if (on) layout.Buffs[id] = new() { Amount = max };
            else if (layout.Buffs.TryGetValue(id, out var buff)) buff.On = false;
    }
}
