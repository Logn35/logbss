using System.Runtime.CompilerServices;

namespace HiveCalc.Core;

public static class ComboFinder
{
    public const bool AllowOverlap = false;

    private static readonly ConditionalWeakTable<ComboDef, int[][]> Shapes = new();
    internal static int Open(HiveLayout layout) => Math.Clamp(layout.SlotCount, 0, Math.Min(50, layout.Slots.Length));

    internal static IEnumerable<int[]> Candidates(ComboDef combo, int slotCount)
    {
        foreach (var placement in Shapes.GetValue(combo, Build))
            if (slotCount >= 50 || Array.TrueForAll(placement, i => i < slotCount)) yield return placement;
    }

    public static IEnumerable<int[]> Placements(ComboDef combo, int slotCount = 50) =>
        Candidates(combo, slotCount).Select(p => (int[])p.Clone());

    private static int[][] Build(ComboDef combo)
    {
        if (combo.Slots.Length == 0) return [];
        static int Height(ComboSlot s) => 2 * s.Row + (s.Col % 2 == 0 ? 1 : 0);
        var first = combo.Slots[0];
        List<int[]> positions = [];
        for (int anchor = 0; anchor < 50; anchor++)
        {
            int dc = anchor % 5 - first.Col;
            int dh = 2 * (anchor / 5) + anchor % 5 % 2 - Height(first);
            var position = new int[combo.Slots.Length];
            int j = 0;
            foreach (var slot in combo.Slots)
            {
                int col = slot.Col + dc;
                int height = Height(slot) + dh;
                if (col is < 0 or >= 5 || height is < 0 or >= 20 || height % 2 != col % 2) break;
                position[j++] = height / 2 * 5 + col;
            }
            if (j == position.Length && position.Distinct().Count() == j) positions.Add(position);
        }
        return positions.OrderByDescending(p => p[0] / 5).ThenBy(p => p[0] % 5).ToArray();
    }

    internal static bool Matches(HiveSlot slot, ComboSlot need, string? mutation, GameData data) =>
        string.Equals(slot.Bee, need.Bee, StringComparison.OrdinalIgnoreCase) &&
        (!need.Gifted || slot.Gifted) && MutationMatches(slot, mutation, data);

    private static bool MutationMatches(HiveSlot slot, string? mutation, GameData data) =>
        string.IsNullOrEmpty(mutation) || slot.Mutation != null &&
        (data.Mutations.GetValueOrDefault(slot.Mutation)?.Group ?? slot.Mutation)
            .Equals(mutation, StringComparison.OrdinalIgnoreCase);

    public static List<ComboMatch> Active(HiveLayout layout, GameData data, Func<ComboDef, double>? weight = null) =>
        Find(layout, data, weight: weight).Where(m => m.IsActive).ToList();
    public static List<ComboMatch> NearlyComplete(HiveLayout layout, GameData data, int maxMissing = 2) =>
        Find(layout, data, maxMissing).Where(m => m.Missing > 0).ToList();

    public static List<ComboMatch> Find(HiveLayout layout, GameData data, int maxMissing = 0,
        Func<ComboDef, double>? weight = null, string? exclude = null)
    {
        List<ComboMatch> matches = [];
        foreach (var combo in data.Combos.Values.OrderByDescending(c => c.Slots.Length))
        {
            if (combo.Code == exclude || layout.AllowedCombos?.Contains(combo.Code) == false) continue;
            foreach (int[] position in Candidates(combo, Open(layout)))
            {
                int missing = 0;
                for (int j = 0; j < position.Length; j++)
                {
                    if (!Matches(layout.Slots[position[j]], combo.Slots[j], combo.Mutation, data) &&
                        ++missing > maxMissing) break;
                }
                if (missing > maxMissing) continue;
                var match = new ComboMatch(combo.Code, combo.Name, (int[])position.Clone(), missing);
                matches.Add(match);
                if (missing == 0) continue;
                for (int j = 0; j < position.Length; j++)
                {
                    var need = combo.Slots[j];
                    var actual = layout.Slots[position[j]];
                    List<string> reasons = [];
                    if (!string.Equals(actual.Bee, need.Bee, StringComparison.OrdinalIgnoreCase)) reasons.Add(need.Bee + " Bee");
                    if (need.Gifted && !actual.Gifted) reasons.Add("gifted");
                    if (!MutationMatches(actual, combo.Mutation, data)) reasons.Add(combo.Mutation + " mutation");
                    if (reasons.Count > 0)
                        match.Requirements.Add(new(position[j], need.Bee, need.Gifted, combo.Mutation, string.Join(", ", reasons)));
                }
            }
        }
        if (matches.Count > 0) Resolve(matches, data, weight);
        return matches;
    }

    // One branch per distinct code. The first equally good solution wins, so traversal order
    // also resolves ties (largest shapes, then file order, then top-left anchor).
    private static void Resolve(List<ComboMatch> matches, GameData data, Func<ComboDef, double>? weight)
    {
        var groups = matches.Where(m => m.Missing == 0).GroupBy(m => m.Code)
            .Select(g => (Weight: weight?.Invoke(data.Combos[g.Key]) ?? g.First().SlotIndexes.Length,
                Positions: g.Select(m => (Match: m, Mask: m.SlotIndexes.Aggregate(0UL, (bits, i) => bits | (1UL << i)))).ToArray()))
            .ToArray();
        if (groups.Length == 0) return;
        double[] bound = new double[groups.Length + 1];
        for (int i = groups.Length - 1; i >= 0; i--) bound[i] = bound[i + 1] + Math.Max(0, groups[i].Weight);
        double best = double.NegativeInfinity;
        List<ComboMatch> path = [], selected = [];
        void Search(int group, ulong used, double total)
        {
            if (total + bound[group] <= best) return;
            if (group == groups.Length)
            {
                best = total;
                selected = [.. path];
                return;
            }
            foreach (var (match, mask) in groups[group].Positions)
            {
                if ((used & mask) != 0) continue;
                path.Add(match);
                Search(group + 1, used | mask, total + groups[group].Weight);
                path.RemoveAt(path.Count - 1);
            }
            Search(group + 1, used, total);
        }
        Search(0, 0, 0);
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.Missing != 0 || selected.Contains(m)) continue;
            var blockers = selected.Where(s => s.Code == m.Code || s.SlotIndexes.Intersect(m.SlotIndexes).Any())
                .Select(s => $"{s.Code} {s.Name}");
            matches[i] = m with { BlockedBy = string.Join(", ", blockers.DefaultIfEmpty("weight")) };
        }
    }
}
