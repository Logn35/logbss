namespace HiveCalc.Core;

public sealed record HoneyChange(string Name, string Group, double Before, double After)
{
    public double Delta => After - Before;
    public double Fraction => Before == 0 ? 0 : Delta / Before;
}

public static class HoneyAnalysis
{
    internal static double Value(CalcResult result, string metric) =>
        result.Metrics.FirstOrDefault(m => m.Id == metric)?.Value ??
        throw new ArgumentException($"Unknown metric '{metric}'.");

    /// <summary>Honey per hour alone, the same number as in the full result but faster.</summary>
    public static double Honey(HiveLayout layout, GameData data) => Quick(layout, data).Honey;
    public static (double Honey, List<ComboMatch> Combos) Quick(HiveLayout layout, GameData data)
    {
        var result = new Calculation(layout, data).Run(scoreOnly: true, hourlyOnly: true);
        return (Value(result, "honeyIndex"), result.Combos);
    }

    // Gain is relative to the hive without the rule. Re-resolve overlaps each time.
    public static List<HoneyChange> ComboGains(HiveLayout layout, GameData data, string metric = "honeyIndex",
        CancellationToken cancellationToken = default)
    {
        var full = Calculator.Calculate(layout, data);
        double after = Value(full, metric);
        List<HoneyChange> changes = [];
        foreach (var combo in full.Combos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var without = new Calculation(layout, data, excludeCombo: combo.Code).Run();
            changes.Add(new(combo.Name, combo.Code, Value(without, metric), after));
        }
        return changes;
    }

    // Each row is an independent change to the original hive. Keep all other rolls fixed.
    public static List<HoneyChange> WhatMattersMost(HiveLayout layout, GameData data, string metric = "honeyIndex",
        CancellationToken cancellationToken = default)
    {
        var baseline = Calculator.Calculate(layout, data);
        double before = Value(baseline, metric);
        var work = LayoutStore.Clone(layout);
        var slots = work.Slots;
        int[] bees = baseline.Bees.Select(b => b.SlotIndex).ToArray();
        List<HoneyChange> rows = [];
        void Measure(string group, string name, IEnumerable<int> indices, Action<HiveSlot> change)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int[] selected = indices.ToArray();
            if (selected.Length == 0) return;
            foreach (int i in selected)
            {
                slots[i] = layout.Slots[i].Copy();
                change(slots[i]);
            }
            double after = Value(Calculator.Calculate(work, data), metric);
            rows.Add(new(name, group, before, after));
            foreach (int i in selected) slots[i] = layout.Slots[i];
        }

        foreach (var items in bees.Where(i => slots[i].Beequip != null).GroupBy(i => slots[i].Beequip!.Id))
            Measure("Remove beequip", items.Key, items, s => s.Beequip = null);

        void NoMutation(string name, IEnumerable<int> subset) =>
            Measure("Remove mutations", name, subset, s => (s.Mutation, s.MutationValue) = (null, 0));
        var mutated = bees.Where(i => slots[i].Mutation != null).ToArray();
        NoMutation("All", mutated);
        var comboSlots = new HashSet<int>();
        foreach (var combo in baseline.Combos.Where(c => data.Combos[c.Code].Mutation != null))
        {
            NoMutation(combo.Name, combo.SlotIndexes);
            comboSlots.UnionWith(combo.SlotIndexes);
        }
        foreach (var group in mutated.GroupBy(i => data.Mutations.GetValueOrDefault(slots[i].Mutation!)?.Group ?? slots[i].Mutation!))
            NoMutation(group.Key, group);
        foreach (string type in new[] { "Diamond", "Buoyant" })
            NoMutation(type + " bees", mutated.Where(i => slots[i].Bee == type));
        NoMutation("Other bees", mutated.Where(i => !comboSlots.Contains(i) && slots[i].Bee is not ("Diamond" or "Buoyant")));

        void Ungift(string name, IEnumerable<int> subset) =>
            Measure("Remove gifted", name, subset, s => s.Gifted = false);
        var gifted = bees.Where(i => slots[i].Gifted).ToArray();
        Ungift("All", gifted);
        Ungift("Extra Music and Diamond copies", gifted.Where(i => slots[i].Bee is "Music" or "Diamond")
            .GroupBy(i => slots[i].Bee).SelectMany(g => g.Skip(1)));
        foreach (var group in gifted.GroupBy(i => slots[i].Bee!)) Ungift(group.Key, group);

        foreach (var group in bees.GroupBy(i => slots[i].Bee!).Where(g => g.Count() == 1 && g.Key != "Diamond"))
            Measure("Replace with Diamond", group.Key, group, s =>
            {
                s.Bee = "Diamond";
                s.Beequip = null;
                s.Mutation = "ConvRateMul";
                s.MutationValue = data.Mutations[s.Mutation].Range(s.Level).Max;
            });
        return rows.OrderBy(row => row.Delta).ToList();
    }
}
