namespace HiveCalc.Core;

/// <summary>Scores one hive under several settings: every Honeyday choice with every Token Link strength.
/// An empty list keeps the layout's own setting.</summary>
public static class ScenarioScore
{
    public static HiveLayout[] Variants(HiveLayout layout, IReadOnlyCollection<HoneydayBonus> honeydays, IReadOnlyCollection<double> linkShares)
    {
        if (linkShares.Any(s => s is not (>= 0 and <= 1))) throw new ArgumentException("Token Link strength must be from 0 to 1.");
        HoneydayBonus?[] bonuses = honeydays.Count == 0 ? [null] : honeydays.Select(b => (HoneydayBonus?)b).ToArray();
        double?[] shares = linkShares.Count == 0 ? [null] : linkShares.Select(s => (double?)s).ToArray();
        return bonuses.SelectMany(bonus => shares.Select(share =>
        {
            var copy = LayoutStore.Clone(layout);
            if (bonus is { } b) Honeyday.Set(copy, b);
            if (share is { } s) copy.Scenario.LinkShare = s;
            return copy;
        })).ToArray();
    }

    /// <summary>Geometric mean over the variants, which must hold the same bees. The result is that of the first
    /// variant. It carries the combos, which none of these settings change.</summary>
    internal static (CalcResult Result, double Score) Score(HiveLayout[] variants, GameData data, string metric)
    {
        bool scoreOnly = metric is "robust" or "honeyIndex";
        var first = new Calculation(variants[0], data).Run(scoreOnly, metric == "honeyIndex");
        double score = HoneyAnalysis.Value(first, metric);
        if (variants.Length == 1) return (first, score);
        double log = Math.Log(score);
        foreach (var variant in variants.Skip(1))
            log += Math.Log(HoneyAnalysis.Value(new Calculation(variant, data).Run(scoreOnly, metric == "honeyIndex"), metric));
        return (first, Math.Exp(log / variants.Length));
    }
}
