namespace HiveCalc.Core;

public sealed record AnalysisRow(string Name, string Change, double HoneyDelta, double MetricDelta,
    double HoneyIndex, double MetricValue);

public static class Sensitivity
{
    public static List<AnalysisRow> Analyze(HiveLayout layout, GameData data, string metricId = "honeyIndex",
        CancellationToken cancellationToken = default, bool includeUnused = false)
    {
        var baseline = Calculator.Calculate(layout, data);
        var work = LayoutStore.Clone(layout);
        List<AnalysisRow> rows = [];
        void Measure(string name, string change, string? omit = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = new Calculation(work, data, omit).Run();
            rows.Add(Compare(name, change, metricId, baseline, next));
        }
        var names = baseline.Stats.Keys.Concat(DataChecks.KnownStats.Where(s => !s.Contains('{')))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order();
        foreach (var name in names)
        {
            bool flat = StatRules.Base(name) == 0 && !StatRules.Chance(name) && name != "Capacity" || name is "Player Movespeed" or "Jump Power";
            work.Custom.Add(new CustomEffect { Stat = name, Op = flat ? EffectOp.Add : EffectOp.Pct, Value = flat ? 1 : 0.1 });
            Measure(name, flat ? "+1" : "+10%");
            work.Custom.RemoveAt(work.Custom.Count - 1);
        }
        var all = baseline.Stats.Values.SelectMany(s => s.Contributions)
            .Concat(baseline.Bees.SelectMany(b => b.Contributions.Values.SelectMany(v => v)));
        foreach (var name in all.Where(c => c.Active && c.SourceKind is not ("Buff" or "Custom")).Select(c => c.Source).Distinct())
            Measure(name, "Remove", name);
        foreach (var effect in work.Custom)
        {
            effect.On = !effect.On;
            Measure(effect.Source, effect.On ? "Add" : "Remove");
            effect.On = !effect.On;
        }
        foreach (var b in data.Buffs.Values)
        {
            bool exists = work.Buffs.TryGetValue(b.Id, out var choice);
            if (!exists && !includeUnused) continue;
            choice ??= new BuffChoice { On = false };
            work.Buffs[b.Id] = choice;
            choice.On = !choice.On;
            Measure(b.Name, choice.On ? "Add" : "Remove");
            choice.On = !choice.On;
            if (!exists) work.Buffs.Remove(b.Id);
        }
        return rows;
    }

    internal static AnalysisRow Compare(string name, string change, string id, CalcResult before, CalcResult after)
    {
        static double Value(CalcResult r, string key) => r.Metrics.FirstOrDefault(m => m.Id.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value
            ?? (r.Stats.ContainsKey(key) || DataChecks.KnownStats.Contains(key) ? r.Value(key) : throw new ArgumentException($"Unknown metric '{key}'."));
        double honey = Value(after, "honeyIndex"), value = Value(after, id);
        return new(name, change, honey - Value(before, "honeyIndex"), value - Value(before, id), honey, value);
    }
}

public static class SwapAnalysis
{
    public static List<AnalysisRow> Analyze(HiveLayout layout, GameData data, int slotIndex, string metricId = "honeyIndex",
        CancellationToken cancellationToken = default)
    {
        if (slotIndex < 0 || slotIndex >= ComboFinder.Open(layout)) throw new ArgumentOutOfRangeException(nameof(slotIndex));
        var baseline = Calculator.Calculate(layout, data);
        var work = LayoutStore.Clone(layout);
        List<AnalysisRow> rows = [];
        foreach (var bee in data.Bees.Values.Where(b => b.Id != layout.Slots[slotIndex].Bee))
        {
            cancellationToken.ThrowIfCancellationRequested();
            work.Slots[slotIndex].Bee = bee.Id;
            var next = Calculator.Calculate(work, data);
            rows.Add(Sensitivity.Compare(bee.Name, $"Replace slot {slotIndex + 1}", metricId, baseline, next));
        }
        return rows;
    }
}
