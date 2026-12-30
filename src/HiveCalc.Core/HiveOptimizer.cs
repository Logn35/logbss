namespace HiveCalc.Core;

public sealed class OptimizerOptions
{
    public Dictionary<string, int> Minimum { get; init; } = [];
    public Dictionary<string, int> Maximum { get; init; } = [];
    public HashSet<int> Pinned { get; init; } = [];
    public HashSet<string>? AllowedBees { get; init; }
    public HashSet<string>? AllowedCombos { get; init; }
    public bool ChangeBees { get; init; } = true;
    public bool ChangeMutations { get; init; } = true;
    public bool ReassignBeequips { get; init; } = true;
    public IReadOnlyList<OwnedBeequip>? OwnedBeequips { get; init; }
    public bool Rearrange { get; init; } = true;
    /// <summary>Every bee stays in its slot. Each slot with another bee counts as a new bee.</summary>
    public bool KeepPlaces { get; init; }
    public bool ChangeCombos { get; init; } = true;
    public int MaxNewBees { get; init; } = 50;
    public int Seed { get; init; } = 1;
    public int Restarts { get; init; } = 12;
    public int Threads { get; init; } = Environment.ProcessorCount;
    public int Iterations { get; init; } = 3000;
    public string Metric { get; init; } = "robust";
    /// <summary>Score the geometric mean over these Honeyday settings instead of the layout's own.</summary>
    public HoneydayBonus[] Scenarios { get; init; } = [];
    /// <summary>Also score each of these Token Link strengths (0 to 1). Every combination counts equally.</summary>
    public double[] LinkShares { get; init; } = [];
}

public sealed record OptimizerProgress(double Fraction, double BestScore);
public sealed record OptimizationResult(HiveLayout Layout, CalcResult Result, double Score, double StartScore, int NewBees);

public static partial class HiveOptimizer
{
    public static OptimizationResult Optimize(HiveLayout layout, GameData data, OptimizerOptions? options = null,
        CancellationToken cancellationToken = default, IProgress<OptimizerProgress>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var opt = options ?? new();
        if (opt.Restarts < 1 || opt.Threads < 1 || opt.Iterations < 1 || opt.MaxNewBees < 0)
            throw new ArgumentException("Use positive restarts, threads and iterations and a nonnegative new bee limit.");
        var start = LayoutStore.Clone(layout);
        if (opt.AllowedCombos != null) start.AllowedCombos = [.. opt.AllowedCombos];
        if (start.AllowedCombos != null)
            start.AllowedCombos = start.AllowedCombos.Select(id => data.Combos.TryGetValue(id, out var c)
                ? c.Code : throw new ArgumentException($"Unknown combo '{id}'.")).ToHashSet();
        double initial = Score(start, data, opt);
        if (opt.OwnedBeequips is {} items)
        {
            var worn=OwnedBeequip.Worn(start,items);
            foreach(int i in Enumerable.Range(0,start.SlotCount))
            {
                if (start.Slots[i].Beequip==null) continue;
                if(!worn.ContainsKey(i) && opt.Pinned.Contains(i))
                    throw new ArgumentException($"Slot {i+1} is pinned with a beequip outside My beequips.");
                start.Slots[i].Beequip=worn.GetValueOrDefault(i)?.Item;
            }
        }
        // An entirely empty start has no donors for swaps. Seed legal open slots,
        // preserving the original zero inventory when charging new bees.
        var rules = new Search(start, data, opt);
        var results = new (HiveSlot[]? Slots, double Score)[opt.Restarts];
        var gate = new Lock();
        long completed = 0;
        double best = 0;
        void Report(int count, double score)
        {
            if (progress == null) return;
            lock (gate)
            {
                completed += count;
                best = Math.Max(best, score);
                progress.Report(new((double)completed / opt.Restarts / opt.Iterations, best));
            }
        }

        Parallel.For(0, opt.Restarts, new ParallelOptions
        {
            MaxDegreeOfParallelism = opt.Threads, CancellationToken = cancellationToken
        }, i => results[i] = rules.Run(i, cancellationToken, Report));
        cancellationToken.ThrowIfCancellationRequested();
        // Resolve ties by restart index, independently of worker completion order.
        var winner = results.MaxBy(x => x.Score);
        if (winner.Slots == null) throw new ArgumentException("No legal hive found. Check bee limits, pins and beequip requirements.");
        start.Slots = winner.Slots;
        start.Name = "Optimized - " + layout.Name;
        start.Notes = $"Optimized for {opt.Metric}{(opt.Scenarios.Length == 0 ? "" : " over Honeyday " + string.Join(", ", opt.Scenarios))}{(opt.LinkShares.Length == 0 ? "" : " at Token Link strength " + string.Join(", ", opt.LinkShares.Select(s => s.ToString("P0"))))} from {layout.Name} (seed {opt.Seed}).";
        var result = Calculator.Calculate(start, data);
        return new(LayoutStore.Clone(start), result, winner.Score, initial, rules.NewBees(winner.Slots));
    }

    public static double Score(HiveLayout layout, GameData data, OptimizerOptions options) =>
        ScenarioScore.Score(Variants(layout, options), data, options.Metric).Score;

    private static HiveLayout[] Variants(HiveLayout layout, OptimizerOptions options) =>
        ScenarioScore.Variants(layout, options.Scenarios, options.LinkShares);

    private sealed partial class Search
    {
        private readonly HiveLayout start;
        private readonly GameData data;
        private readonly OptimizerOptions opt;
        private readonly int[] free;
        private readonly string[] types;
        private readonly Dictionary<string, int> owned, min, max;
        private readonly Dictionary<string, MutationDef> mutations;
        private readonly ComboDef[] combos, priority;
        private readonly Dictionary<string, int[][]> positions = [];

        internal Search(HiveLayout start, GameData data, OptimizerOptions opt)
        {
            this.start = start;
            this.data = data;
            this.opt = opt;
            int open = ComboFinder.Open(start);
            if (opt.Pinned.Any(i => i < 0 || i >= open)) throw new ArgumentException("Pinned slot outside the open hive.");
            free = Enumerable.Range(0, open).Except(opt.Pinned).ToArray();
            string Id(string id) => data.Bees.TryGetValue(id, out var bee) ? bee.Id : throw new ArgumentException($"Unknown bee '{id}'.");
            foreach (var s in start.Slots.Take(open))
            {
                if (s.Bee != null) s.Bee = Id(s.Bee);
                if (s.Beequip != null && !data.Beequips.ContainsKey(s.Beequip.Id))
                    throw new ArgumentException($"Unknown beequip '{s.Beequip.Id}'.");
            }
            var inventory = start.Slots.Take(open).Select(s => s.Beequip).OfType<BeequipChoice>().ToArray();
            // Values that no known roll gives are only a warning: they can come from a real item.
            if (opt.ReassignBeequips && (inventory.Length > start.BeequipLimit ||
                inventory.GroupBy(q => q.Id).Any(g => g.Count() > data.Beequips[g.Key].Limit)))
                throw new ArgumentException("The hive wears more beequips than allowed.");
            owned = Counts(start.Slots);
            var allowed = opt.AllowedBees?.Select(Id).ToHashSet();
            min = opt.ChangeBees ? opt.Minimum.ToDictionary(x => Id(x.Key), x => x.Value) : new(owned);
            max = opt.ChangeBees ? opt.Maximum.ToDictionary(x => Id(x.Key), x => x.Value) : new(owned);
            foreach (var b in data.Bees.Values)
            {
                int limit = b.EventUnique || b.Rarity == "Event" ? 1 : open;
                if (allowed?.Contains(b.Id) == false) limit = 0;
                max[b.Id] = Math.Min(limit, max.GetValueOrDefault(b.Id, open));
                int pinned = opt.Pinned.Count(i => start.Slots[i].Bee == b.Id);
                if (min.GetValueOrDefault(b.Id) < 0 || Math.Max(min.GetValueOrDefault(b.Id), pinned) > max[b.Id])
                    throw new ArgumentException($"Incompatible bounds or pins for {b.Id}.");
            }
            if (min.Sum(k => Math.Max(0, k.Value - owned.GetValueOrDefault(k.Key))) > opt.MaxNewBees ||
                owned.Sum(k => Math.Max(0, k.Value - max[k.Key])) > opt.MaxNewBees)
                throw new ArgumentException("Bee limits require more new bees than allowed.");
            int occupied = owned.Count == 0 && opt.ChangeBees ? Math.Min(opt.MaxNewBees, free.Length) : owned.Values.Sum();
            if (min.Values.Sum() > occupied || max.Values.Sum() < occupied)
                throw new ArgumentException("Bee limits do not fit the occupied slots.");
            types = max.Where(x => x.Value > 0).Select(x => x.Key).ToArray();
            mutations = data.Mutations.Values.GroupBy(m => m.Group)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.Op == EffectOp.Mul).First());
            foreach (var c in data.Combos.Values)
            {
                if (start.AllowedCombos?.Contains(c.Code) == false ||
                    c.Slots.GroupBy(s => s.Bee).Any(g => g.Count() > max[g.Key])) continue;
                var spots = ComboFinder.Candidates(c, open).Where(p => p.Index().All(pair =>
                    !opt.Pinned.Contains(pair.Item) || ComboFinder.Matches(start.Slots[pair.Item], c.Slots[pair.Index], c.Mutation, data))).ToArray();
                if (spots.Length > 0) positions[c.Code] = spots;
            }
            combos = data.Combos.Values.Where(c => positions.ContainsKey(c.Code)).ToArray();
            priority = combos.Where(c => c.Effects.Any(e => e.Stat is "Capacity" or "Blue Field Capacity" or
                "Convert Rate At Hive" or "Bubble Pollen" or "Honey At Hive" or "Blue Pollen")).ToArray();
        }

        private Dictionary<string, int> Counts(HiveSlot[] slots) => slots.Take(ComboFinder.Open(start))
            .Where(s => s.Bee != null).CountBy(s => s.Bee!).ToDictionary();
        private int NewBees(Dictionary<string, int> counts) => counts.Sum(k => Math.Max(0, k.Value - owned.GetValueOrDefault(k.Key)));
        private int[] Replaced(HiveSlot[] slots) => [.. free.Where(i => slots[i].Bee != start.Slots[i].Bee)];
        /// <summary>Puts old bees back until the number of other bees fits again, first where the last step changed nothing.</summary>
        private void GiveBack(HiveSlot[] slots, HiveSlot[] before, Random random)
        {
            int[] other = Replaced(slots);
            if (other.Length <= opt.MaxNewBees) return;
            random.Shuffle(other);
            foreach (int i in other.OrderBy(i => slots[i].Bee != before[i].Bee).Take(other.Length - opt.MaxNewBees))
            {
                var item = slots[i].Beequip;
                slots[i] = start.Slots[i].Copy();
                slots[i].Beequip = item;
            }
        }
        internal int NewBees(HiveSlot[] slots) => NewBees(Counts(slots));

        internal (HiveSlot[]? Slots, double Score) Run(int index, CancellationToken token, Action<int, double> report)
        {
            var random = new Random(unchecked(opt.Seed + index * 7919));
            var work = Variants(start, opt);
            HiveSlot[]? best = null;
            double high = double.NegativeInfinity;
            var activeCodes = opt.ChangeCombos ? [] : ComboFinder.Active(start, data).Select(c => c.Code).ToHashSet();
            (CalcResult Result, double Score)? Evaluate(HiveSlot[] slots)
            {
                var counts = Counts(slots);
                if (counts.Any(k => k.Value > max[k.Key]) || min.Any(k => counts.GetValueOrDefault(k.Key) < k.Value)
                    || (opt.KeepPlaces ? Replaced(slots).Length : NewBees(counts)) > opt.MaxNewBees || !Equip(slots)) return null;
                foreach (var variant in work) variant.Slots = slots;
                var (result, value) = ScenarioScore.Score(work, data, opt.Metric);
                if (!opt.ChangeCombos && !activeCodes.SetEquals(result.Combos.Select(c => c.Code))) return null;
                if (value > high) (best, high) = (slots, value);
                return (result, value);
            }

            var current = work[0].Slots;
            if (owned.Count == 0 && opt.ChangeBees)
            {
                var pool = min.SelectMany(k => Enumerable.Repeat(k.Key, k.Value)).ToList();
                while (pool.Count < Math.Min(opt.MaxNewBees, free.Length))
                    pool.Add(Pick(types.Where(t => pool.Count(b => b == t) < max[t]).ToArray(), random));
                foreach (var (i, type) in pool.Index()) current[free[i]] = Replace(current[free[i]], type);
            }
            var active = Evaluate(current);
            if (opt.OwnedBeequips != null && opt.ReassignBeequips && active!=null)
            {
                var equipped=(HiveSlot[])current.Clone();
                for(int n=0;n<start.BeequipLimit && TryOwned(equipped,random,true);n++) { }
                if(Evaluate(equipped) is {} seed && seed.Score>=active.Value.Score) (current,active)=(equipped,seed);
            }
            for (int i = 0; i < opt.Iterations; i++)
            {
                token.ThrowIfCancellationRequested();
                var next = (HiveSlot[])current.Clone();
                bool changed = active == null ? Repair(next, random) :
                    Move(next, active.Value.Result.Combos, random, index, i);
                if (changed && opt.KeepPlaces) GiveBack(next, current, random);
                if (changed && Evaluate(next) is { } candidate)
                {
                    double temperature = 0.012 * Math.Pow(0.005, (double)i / opt.Iterations);
                    double score = candidate.Score, previous = active?.Score ?? double.NegativeInfinity;
                    if (score >= previous || random.NextDouble() < Math.Exp((score - previous) / (Math.Abs(previous) * temperature + 1e-20)))
                        (current, active) = (next, candidate);
                }
                if ((i + 1) % 100 == 0 || i + 1 == opt.Iterations) report(i % 100 + 1, high);
            }
            return (best, high);
        }
    }
}
