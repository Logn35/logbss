namespace HiveCalc.Core;

/// <summary>Changed slots that belong together: a bee and the place it came from, or bees that only pay as a combo.</summary>
public sealed record ChangeGroup(int[] Slots, string[] Combos);

/// <summary>Splits the step from one hive to another into parts that can be taken one by one.</summary>
public static class HiveChanges
{
    /// <summary>A change that adds less than this is not worth a proposal.</summary>
    public const double Least = .005;

    private static bool SameItem(BeequipChoice? a, BeequipChoice? b) => ReferenceEquals(a, b) || a != null && b != null &&
        a.Id == b.Id && a.OwnedId == b.OwnedId && a.Values.Count == b.Values.Count && a.Values.All(v => b.Values.TryGetValue(v.Key, out double x) && x == v.Value);
    private static bool Same(HiveSlot a, HiveSlot b) => a.Bee == b.Bee && a.Gifted == b.Gifted && a.Level == b.Level &&
        a.Mutation == b.Mutation && a.MutationValue == b.MutationValue && SameItem(a.Beequip, b.Beequip);

    public static int[] Slots(HiveLayout before, HiveLayout after) =>
        [.. Enumerable.Range(0, ComboFinder.Open(before)).Where(i => !Same(before.Slots[i], after.Slots[i]))];

    /// <summary>The first hive with these slots of the second one. Neither is changed. Beequips are shared, so clone the result before editing it.</summary>
    public static HiveLayout Mix(HiveLayout before, HiveLayout after, IEnumerable<int> slots)
    {
        var mix = LayoutStore.Clone(before);
        mix.AllowedCombos = after.AllowedCombos == null ? null : [.. after.AllowedCombos];
        foreach (int i in slots) mix.Slots[i] = after.Slots[i].Copy();
        return mix;
    }

    public static List<ChangeGroup> Groups(HiveLayout before, HiveLayout after, GameData data)
    {
        int[] changed = Slots(before, after);
        var top = changed.ToDictionary(i => i);
        int Find(int i) => top[i] == i ? i : top[i] = Find(top[i]);
        void Join(int a, int b) => top[Math.Max(Find(a), Find(b))] = Math.Min(Find(a), Find(b));

        // Something that leaves one slot and turns up in another has moved. Half a move would copy it.
        void Moves(Func<HiveSlot, string?> what)
        {
            var from = changed.Where(i => what(before.Slots[i]) is { } id && id != what(after.Slots[i])).GroupBy(i => what(before.Slots[i])!)
                .ToDictionary(g => g.Key, g => new Queue<int>(g));
            foreach (int i in changed)
                if (what(after.Slots[i]) is { } id && id != what(before.Slots[i]) && from.GetValueOrDefault(id)?.TryDequeue(out int old) == true) Join(i, old);
        }
        Moves(s => s.Bee);
        Moves(s => s.Beequip is { } q ? q.OwnedId ?? q.Id : null);

        var old = ComboFinder.Active(before, data).ToLookup(c => c.Code);
        var fresh = ComboFinder.Active(after, data).Where(c => !old[c.Code].Any(o => o.SlotIndexes.SequenceEqual(c.SlotIndexes))).ToArray();
        foreach (var combo in fresh)
        {
            var own = combo.SlotIndexes.Where(top.ContainsKey).ToArray();
            foreach (int i in own.Skip(1)) Join(own[0], i);
        }
        return [.. changed.GroupBy(Find).OrderBy(g => g.Key).Select(g => new ChangeGroup([.. g],
            [.. fresh.Where(c => c.SlotIndexes.Count(i => g.Contains(i)) > 1).Select(c => c.Code)]))];
    }

    /// <summary>The hive with and without each part, beside the other ticked parts.</summary>
    public static (CalcResult With, CalcResult Without)[] Parts(HiveLayout before, HiveLayout after, IReadOnlyList<ChangeGroup> groups, IReadOnlyList<bool> ticked, GameData data, CancellationToken token = default)
    {
        CalcResult Of(Func<int, bool> take) => Calculator.Calculate(Mix(before, after, groups.Where((_, k) => take(k)).SelectMany(g => g.Slots)), data);
        var all = Of(k => ticked[k]);
        return [.. Enumerable.Range(0, groups.Count).AsParallel().AsOrdered().WithCancellation(token).Select(k =>
        {
            var other = Of(j => j == k ? !ticked[k] : ticked[j]);
            return ticked[k] ? (all, other) : (other, all);
        })];
    }

    /// <summary>What each part adds to the other ticked parts, as a share of the honey without it.</summary>
    public static double[] Adds(HiveLayout before, HiveLayout after, IReadOnlyList<ChangeGroup> groups, IReadOnlyList<bool> ticked, GameData data, CancellationToken token = default) =>
        [.. Parts(before, after, groups, ticked, data, token).Select(p => HoneyAnalysis.Value(p.Without, "honeyIndex") is > 0 and double old ? HoneyAnalysis.Value(p.With, "honeyIndex") / old - 1 : 0)];

    /// <summary>Takes back every part that adds too little to notice, the smallest first.</summary>
    /// <param name="allowed">False for hives that break a wish of the player, such as "at least 14 Buoyant".</param>
    public static HiveLayout Prune(HiveLayout before, HiveLayout after, GameData data, Func<HiveLayout, double> score,
        Func<HiveLayout, bool>? allowed = null, CancellationToken token = default)
    {
        while (true)
        {
            var groups = Groups(before, after, data);
            if (groups.Count == 0) return after;
            double whole = score(after);
            var (hive, honey) = groups.AsParallel().AsOrdered().WithCancellation(token)
                .Select(g => Mix(before, after, groups.Where(x => x != g).SelectMany(x => x.Slots)))
                .Where(h => allowed?.Invoke(h) != false).Select(h => (h, score(h))).ToArray().DefaultIfEmpty((after, 0)).MaxBy(x => x.Item2);
            if (whole > honey * (1 + Least)) return after;
            after = hive;
        }
    }
}
