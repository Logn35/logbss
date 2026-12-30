namespace HiveCalc.Core;

public sealed record ArrangeResult(HiveLayout Layout, List<ComboMatch> Combos, double Score, int Iterations);

public static class ComboArranger
{
    public static ArrangeResult Arrange(HiveLayout layout, GameData data, IEnumerable<string> comboCodes,
        IEnumerable<int>? pinned = null, int seed = 1, int iterations = 20000,
        CancellationToken cancellationToken = default, IProgress<double>? progress = null,
        Func<CalcResult, double>? score = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var work = LayoutStore.Clone(layout);
        int open = ComboFinder.Open(work);
        var locked = (pinned ?? []).ToHashSet();
        var free = Enumerable.Range(0, open).Where(i => !locked.Contains(i)).ToArray();
        var random = new Random(seed);
        var goals = comboCodes.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(code => data.Combos.TryGetValue(code, out var combo)
                ? combo : throw new ArgumentException($"Unknown combo '{code}'."))
            .OrderByDescending(c => c.Mutation != null).ThenByDescending(c => c.Slots.Count(s => s.Gifted))
            .ThenByDescending(c => c.Slots.Length).ToArray();
        var targets = goals.Select(c => c.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var best = (HiveSlot[])work.Slots.Clone();
        var bestCombos = ComboFinder.Active(work, data);
        int Count(List<ComboMatch> active) => targets.Count == 0 ? active.Count : active.Count(m => targets.Contains(m.Code));
        double bestScore = score == null ? Count(bestCombos) : score(Calculator.Calculate(work, data));
        int steps = 0;

        void Report()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++steps % 100 == 0) progress?.Report((double)steps / iterations);
        }

        void Keep(double value, List<ComboMatch> active)
        {
            if (value <= bestScore) return;
            bestScore = value;
            bestCombos = active;
            best = (HiveSlot[])work.Slots.Clone();
        }

        // Reserve completed placements. Backtracking frees the entire shape.
        void Search(int depth, HashSet<int> reserved)
        {
            if (depth == goals.Length || bestScore == goals.Length || steps >= iterations) return;
            var combo = goals[depth];
            bool Fits(int i, int j) => ComboFinder.Matches(work.Slots[i], combo.Slots[j], combo.Mutation, data);
            int Distance(int[] p) => p.Where((i, j) => !Fits(i, j)).Count();
            var positions = ComboFinder.Candidates(combo, open).OrderBy(Distance).ThenBy(_ => random.Next()).ToArray();
            var order = Enumerable.Range(0, combo.Slots.Length).OrderByDescending(j => combo.Slots[j].Gifted).ToArray();
            foreach (var p in positions)
            {
                if (steps >= iterations || bestScore == goals.Length) return;
                Report();
                if (!ComboFinder.AllowOverlap && p.Any(reserved.Contains)) continue;
                var original = work.Slots;
                work.Slots = (HiveSlot[])original.Clone();
                var taken = new HashSet<int>(reserved);
                bool possible = true;
                foreach (int j in order)
                {
                    int i = p[j];
                    if (!Fits(i, j))
                    {
                        if (locked.Contains(i) || taken.Contains(i)) { possible = false; break; }
                        // Prefer an ordinary donor and avoid disturbing already correct cells.
                        bool AlreadyCorrect(int k)
                        {
                            int index = Array.IndexOf(p, k);
                            return index >= 0 && Fits(k, index);
                        }
                        int donor = free.Where(k => !taken.Contains(k) && Fits(k, j))
                            .OrderBy(AlreadyCorrect)
                            .ThenBy(k => work.Slots[k].Gifted).ThenBy(k => work.Slots[k].Mutation != null)
                            .FirstOrDefault(-1);
                        if (donor < 0) { possible = false; break; }
                        Swap(work, i, donor);
                    }
                    taken.Add(i);
                }
                if (possible)
                {
                    var active = ComboFinder.Active(work, data);
                    Keep(Count(active), active);
                    Search(depth + 1, taken);
                }
                work.Slots = original;
            }
            Search(depth + 1, reserved);
        }

        if (score == null && goals.Length > 0)
            Search(0, []);
        else if (free.Length > 1)
        {
            // A caller-provided objective can optimise any metric or weighted combination of combos.
            double current = bestScore;
            double startTemperature = Math.Max(1, Math.Abs(current) * 0.1);
            while (steps < iterations)
            {
                Report();
                int a = random.Next(free.Length), b = random.Next(free.Length - 1);
                int i = free[a], j = free[b >= a ? b + 1 : b];
                Swap(work, i, j);
                var result = score == null ? null : Calculator.Calculate(work, data);
                var active = result?.Combos ?? ComboFinder.Active(work, data);
                double next = result == null ? active.Count : score!(result);
                Keep(next, active);
                double temperature = startTemperature * Math.Pow(0.001, (double)steps / iterations);
                if (next >= current || random.NextDouble() < Math.Exp((next - current) / temperature)) current = next;
                else Swap(work, i, j);
            }
        }
        work.Slots = best;
        progress?.Report(1);
        return new(work, bestCombos, bestScore, steps);
    }

    private static void Swap(HiveLayout layout, int i, int j) =>
        (layout.Slots[i], layout.Slots[j]) = (layout.Slots[j], layout.Slots[i]);
}
