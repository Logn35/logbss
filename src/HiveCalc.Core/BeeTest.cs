namespace HiveCalc.Core;

public sealed record BeeTestRow(string Bee, string Name, string? Mutation, double MutationValue, double Value, double Fraction,
    double LinksOff, double LinksOwn, double LinksFull, string Note);

/// <summary>Puts every bee type in one slot at the same level and gifted state, without beequip, each with its best mutation.
/// Also gives the change at Token Link strength 0, the layout's own and 1, with that same mutation.</summary>
public static class BeeTest
{
    public static List<BeeTestRow> Run(HiveLayout layout, GameData data, int slot, string metric = "honeyIndex",
        CancellationToken cancellationToken = default, HoneydayBonus[]? honeydays = null, double[]? linkShares = null)
    {
        if (slot < 0 || slot >= ComboFinder.Open(layout)) throw new ArgumentOutOfRangeException(nameof(slot), "Choose an open slot.");
        if (layout.Slots[slot].Bee == null) throw new ArgumentException("Choose a slot with a bee.");
        var (before, current) = ScenarioScore.Score(ScenarioScore.Variants(layout, honeydays ?? [], linkShares ?? []), data, metric);
        double[] strengths = [0, Math.Clamp(layout.Scenario.LinkShare, 0, 1), 1];
        double[] AtStrengths(HiveLayout hive) => strengths.Select(s =>
            ScenarioScore.Score(ScenarioScore.Variants(hive, honeydays ?? [], [s]), data, metric).Score).ToArray();
        double[] now = AtStrengths(layout);
        var others = layout.Slots.Take(ComboFinder.Open(layout)).Where((_, i) => i != slot).Select(s => s.Bee).ToHashSet();
        var rows = new BeeTestRow[data.Bees.Count];
        Parallel.ForEach(data.Bees.Values.Select((b, i) => (b, i)), new ParallelOptions { CancellationToken = cancellationToken }, item =>
        {
            var (bee, index) = item;
            var work = LayoutStore.Clone(layout);
            var s = work.Slots[slot];
            (s.Bee, s.Beequip) = (bee.Id, null);
            var variants = ScenarioScore.Variants(work, honeydays ?? [], linkShares ?? []);
            var (mutation, value, result, after) = BestMutation(variants, data, slot, metric);
            s = work.Slots[slot] = variants[0].Slots[slot];
            double[] links = AtStrengths(work).Select((x, i) => now[i] == 0 ? 0 : x / now[i] - 1).ToArray();
            var notes = new List<string>();
            if ((bee.EventUnique || bee.Rarity == "Event") && others.Contains(bee.Id)) notes.Add("Only one allowed, already in the hive");
            var lost = before.Combos.Select(c => c.Name).Except(result.Combos.Select(c => c.Name)).ToArray();
            var gained = result.Combos.Select(c => c.Name).Except(before.Combos.Select(c => c.Name)).ToArray();
            if (lost.Length > 0) notes.Add("Loses " + string.Join(", ", lost));
            if (gained.Length > 0) notes.Add("Gains " + string.Join(", ", gained));
            var uncounted = HoneyModel.Uncounted(bee, s.Gifted, null, data).Where(u => !u.Partial).Select(u => u.Ability).ToArray();
            if (uncounted.Length > 0) notes.Add("Not counted: " + string.Join(", ", uncounted));
            rows[index] = new(bee.Id, bee.Name, mutation, value, after, current == 0 ? 0 : after / current - 1, links[0], links[1], links[2], string.Join(". ", notes));
        });
        return rows.OrderByDescending(r => r.Value).ToList();
    }

    public static bool Allowed(HiveLayout layout, GameData data, int slot, BeeTestRow row)
    {
        var bee = data.Bees[row.Bee];
        return !(bee.EventUnique || bee.Rarity == "Event") ||
            !layout.Slots.Take(layout.SlotCount).Where((_, i) => i != slot).Any(s => s.Bee == row.Bee);
    }

    /// <summary>Tries no mutation and the best roll of each. Leaves the winner in the slot.</summary>
    internal static (string? Mutation, double Value, CalcResult Result, double Score) BestMutation(HiveLayout[] variants, GameData data, int slot, string metric)
    {
        var s = variants[0].Slots[slot];
        foreach (var variant in variants) variant.Slots[slot] = s;
        (string? Id, double Value, CalcResult Result, double Score) best = default;
        double high = double.NegativeInfinity;
        var original = s.Beequip;
        // A weekend swap may keep a beequip only for some of the trial mutations.
        void CheckBeequip()
        {
            if (original != null)
                s.Beequip = data.Beequips.GetValueOrDefault(original.Id)?.Requires.Unmet(data.Bees[s.Bee!], s, data).Any() == false
                    ? original : null;
        }
        foreach (var (id, value) in data.Mutations.Values.Select(m => ((string?)m.Id, m.Range(s.Level).Max)).Prepend((null, 0)))
        {
            (s.Mutation, s.MutationValue) = (id, value);
            CheckBeequip();
            var (result, score) = ScenarioScore.Score(variants, data, metric);
            if (score > high) (high, best) = (score, (id, value, result, score));
        }
        (s.Mutation, s.MutationValue) = (best.Id, best.Value);
        CheckBeequip();
        return best;
    }
}
