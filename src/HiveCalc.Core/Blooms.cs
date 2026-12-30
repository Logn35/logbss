namespace HiveCalc.Core;

public sealed record BloomField(string Field, string How);
/// <summary>Where blooms of one colour grow. Buff is the id of their petals in buffs.json.</summary>
public sealed record BloomDef(string Buff, string Name, BloomField[] Fields, string? Note = null)
{
    public static readonly string[] Kinds = ["common", "sometimes", "uncommon", "rare", "very rare"];
    public BloomField? In(string field) => Fields.FirstOrDefault(f => f.Field.Equals(field, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Honey per hour without a colour, and with it for each of the shares of the hour in <see cref="Blooms.Shares"/>.</summary>
public sealed record BloomRange(double Without, double[] With);

/// <summary>Petals count only as far as the user says. How often blooms appear or are collected is not published.</summary>
public static class Blooms
{
    /// <summary>Round numbers for "what if". Not estimates.</summary>
    public static readonly double[] Shares = [0.10, 0.25, 0.50];
    public const double Petals = 5;
    /// <summary>All reports behind the default tuning are from here (LinkCalibration.Fitted.cs).</summary>
    public const string TunedField = "Pine Tree Forest";

    public static BloomDef[] In(string field, GameData data) =>
        [.. data.Blooms.Values.Where(b => b.In(field) != null).OrderBy(b => Array.IndexOf(BloomDef.Kinds, b.In(field)!.How))];

    /// <summary>The colours that count now.</summary>
    public static BloomDef[] Counted(HiveLayout h, GameData data) => [.. In(h.Scenario.Field, data).Where(b =>
        h.Buffs.GetValueOrDefault(b.Buff) is { On: true, Amount: > 0, Uptime: > 0 })];

    public static bool AlreadyTuned(HiveLayout h) => h.Scenario.Field.Equals(TunedField, StringComparison.OrdinalIgnoreCase);

    public static string? Warning(HiveLayout h, GameData data) => !AlreadyTuned(h) || Counted(h, data).Length == 0 ? null :
        $"Blooms may count twice. The calculator is calibrated with recorded hours from {TunedField}, which already include the usual blooms.";

    public static BloomRange WhatIf(HiveLayout h, GameData data, string buff, CancellationToken token = default)
    {
        var copy = LayoutStore.Clone(h);
        double Honey(double share)
        {
            token.ThrowIfCancellationRequested();
            copy.Buffs[buff] = new() { On = share > 0, Amount = Petals, Uptime = share };
            return HoneyAnalysis.Value(Calculator.Calculate(copy, data), "honeyIndex");
        }
        return new(Honey(0), [.. Shares.Select(Honey)]);
    }
}
