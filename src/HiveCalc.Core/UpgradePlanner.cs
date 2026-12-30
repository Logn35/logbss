using System.Text.Json;

namespace HiveCalc.Core;

/// <param name="Kind">Combo, Bee, Gift, Mutation, Beequip, Gear, Amulet or Drives.</param>
/// <param name="RequiredBy">Combo that does not work without this step.</param>
/// <param name="ComboFraction">Honey this combo adds once all its steps are done, as a share. Zero if not measured.</param>
/// <param name="Note">Why this step matters, or what to keep in mind.</param>
/// <param name="Uncertain">Rests on a value that is assumed or on a loss that is not counted.</param>
public sealed record UpgradeStep(string Kind, string Name, double Before, double After, HiveLayout Layout,
    string? RequiredBy = null, double ComboFraction = 0, string Note = "", int Slot = -1, bool Uncertain = false)
{
    public double Gain => After - Before;
    public double Fraction => Before == 0 ? 0 : Gain / Before;
    /// <summary>A mutation often pays only with the rest of its combo, so it ranks by its share of that too.</summary>
    internal double Rank { get; init; }
}

/// <summary>Compares single steps, each made on its own from the current hive. The target gives the bees and gifts to aim for,
/// not field conditions or levels. New mutations and amulet stats count with the middle of their range, because a best roll is rare.
/// Uncertain steps come after all others.</summary>
public static class UpgradePlanner
{
    public static List<UpgradeStep> Rank(HiveLayout current, HiveLayout target, GameData data,
        IReadOnlyList<OwnedBeequip> inventory, CancellationToken token = default, bool unreleased = false)
    {
        var plan = new Plan(LayoutStore.Clone(current), target, data, token);
        plan.Combos();
        plan.Bees();
        plan.Mutations();
        plan.Beequips(inventory, unreleased);
        plan.Gear();
        plan.Amulets();
        plan.Drives();
        return plan.Steps.Values.OrderBy(s => s.Uncertain).ThenByDescending(s => s.Rank).ThenByDescending(s => s.Gain).ToList();
    }

    private sealed class Plan
    {
        private readonly HiveLayout h, target;
        private readonly GameData data;
        private readonly CancellationToken token;
        private readonly double before;
        private readonly int[] slots;
        private readonly CalcResult result;
        private readonly Dictionary<int, int> matched = [];
        private readonly List<int> spare;
        private readonly HashSet<string> needed = [];
        private readonly Dictionary<int, ComboDef> goals;
        private readonly List<InactiveCombo> broken;
        private readonly Dictionary<string, double> worth = [];
        internal readonly Dictionary<string, UpgradeStep> Steps = [];

        internal Plan(HiveLayout current, HiveLayout target, GameData data, CancellationToken token)
        {
            (h, this.target, this.data, this.token) = (current, target, data, token);
            result = Calculator.Calculate(h, data);
            before = HoneyAnalysis.Value(result, "honeyIndex");
            slots = Enumerable.Range(0, h.SlotCount).Where(i => i < h.Slots.Length).ToArray();
            broken = ComboReasons.Inactive(h, data, result.Combos).Where(c => !c.SlotIndexes.Intersect(result.Combos.SelectMany(a => a.SlotIndexes)).Any()).ToList();
            goals = Calculator.Calculate(target, data).Combos.SelectMany(c => c.SlotIndexes.Select(i => (i, c.Code)))
                .ToDictionary(x => x.i, x => data.Combos[x.Code]);
            foreach (var gain in HoneyAnalysis.ComboGains(target, data, cancellationToken: token)) worth[gain.Group] = gain.Fraction;
            // Match every bee of the target with one owned bee. Gifted places and combo places choose first.
            spare = slots.ToList();
            foreach (int j in Enumerable.Range(0, target.SlotCount).Where(j => target.Slots[j].Bee != null)
                .OrderByDescending(j => target.Slots[j].Gifted).ThenByDescending(j => goals.GetValueOrDefault(j)?.Mutation != null).ThenByDescending(goals.ContainsKey))
            {
                var wanted = target.Slots[j];
                int i = spare.Where(i => h.Slots[i].Bee == wanted.Bee)
                    .OrderByDescending(i => h.Slots[i].Gifted == wanted.Gifted)
                    .ThenByDescending(i => Group(h.Slots[i]) == ComboReasons.Group(wanted.Mutation, data))
                    .ThenByDescending(i => i == j).FirstOrDefault(-1);
                if (i < 0) { needed.Add(wanted.Bee!); continue; }
                matched[i] = j;
                spare.Remove(i);
            }
            // A combo that already works in this hive needs nothing more, wherever the target has it.
            foreach (int j in goals.Where(g => result.Combos.Any(c => c.Code == g.Value.Code)).Select(g => g.Key).ToArray()) goals.Remove(j);
        }

        private string? Group(HiveSlot s) => ComboReasons.Group(s.Mutation, data);
        private string BeeName(string? id) => id == null ? "empty slot" : (data.Bees.GetValueOrDefault(id)?.Name ?? id).Replace(" Bee", "");
        private string Roll(string group, HiveSlot s) => group + " " + data.Mutations.GetValueOrDefault(s.Mutation!)?.Op switch
        {
            EffectOp.Mul => $"×{s.MutationValue:0.##}", EffectOp.Pct => $"{s.MutationValue:0.#%}", _ => $"+{s.MutationValue:0.##}"
        };
        private static string At(int i) => $"slot {i + 1}";
        private bool Fits(HiveSlot s, BeequipChoice item) => s.Bee != null && data.Bees.ContainsKey(s.Bee) && data.Beequips.TryGetValue(item.Id, out var d) &&
            !d.Requires.Unmet(data.Bees[s.Bee], s, data).Any();

        /// <summary>Keep the best variant per key. Steps that lose honey now stay only when the target needs them.</summary>
        private void Test(string key, string kind, string name, string? required = null, double combo = 0, int parts = 1,
            bool keep = false, string note = "", int slot = -1, bool uncertain = false)
        {
            token.ThrowIfCancellationRequested();
            double after = HoneyAnalysis.Value(Calculator.Calculate(h, data), "honeyIndex");
            if (uncertain) key += ":uncertain";
            if (after <= before * 1.00005 && required == null && !keep || Steps.TryGetValue(key, out var old) && after <= old.After) return;
            Steps[key] = new(kind, name, before, after, LayoutStore.Clone(h), required, combo, note, slot, uncertain)
                { Rank = Math.Max(after - before, required == null ? double.MinValue : before * combo / parts) };
        }

        private double Middle(MutationDef m, int level)
        {
            var (low, high) = m.Range(level);
            double middle = (low + high) / 2;
            return m.Step > 0 ? low + Math.Round((middle - low) / m.Step, MidpointRounding.AwayFromZero) * m.Step : middle;
        }

        private bool Mutate(HiveSlot s, MutationDef m)
        {
            (s.Mutation, s.MutationValue) = (m.Id, Middle(m, s.Level));
            return s.Beequip is not { } item || Fits(s, item);
        }

        /// <summary>The best roll of a group for one bee, judged with everything else as it is now in the hive.</summary>
        private void MutateFor(int i, string group)
        {
            double high = double.NegativeInfinity;
            HiveSlot? best = null;
            var old = h.Slots[i];
            foreach (var m in data.Mutations.Values.Where(m => m.Group == group))
            {
                var next = old.Copy();
                if (!Mutate(next, m)) next.Beequip = null;
                h.Slots[i] = next;
                double honey = HoneyAnalysis.Value(Calculator.Calculate(h, data), "honeyIndex");
                if (honey > high) (high, best) = (honey, next);
            }
            h.Slots[i] = best ?? old;
        }

        /// <summary>Combos that lie in the hive but do not work: all missing steps at once.</summary>
        internal void Combos()
        {
            foreach (var c in broken)
            {
                var def = data.Combos[c.Code];
                var old = c.SlotIndexes.Select(i => h.Slots[i]).ToArray();
                List<string> todo = [];
                for (int j = 0; j < c.SlotIndexes.Length; j++)
                {
                    int i = c.SlotIndexes[j];
                    if (ComboReasons.Problem(old[j], def.Slots[j], def, data) == null) continue;
                    h.Slots[i] = old[j].Copy();
                    string what = BeeName(old[j].Bee);
                    if (def.Slots[j].Gifted && !old[j].Gifted) { h.Slots[i].Gifted = true; what = "gifted " + what; }
                    if (def.Mutation != null && Group(old[j]) != def.Mutation) { MutateFor(i, def.Mutation); what += " with " + def.Mutation; }
                    todo.Add(what);
                }
                double after = HoneyAnalysis.Value(Calculator.Calculate(h, data), "honeyIndex");
                worth[c.Code] = before > 0 ? after / before - 1 : 0;
                if (todo.Count > 0) Test("combo:" + c.Code, "Combo", $"Complete {c.Name}: {string.Join(", ", todo)}", c.Name, worth[c.Code],
                    note: "The bees are already in the right positions");
                foreach (var (j, i) in c.SlotIndexes.Index()) h.Slots[i] = old[j];
            }
        }

        internal void Bees()
        {
            foreach (var id in needed)
            {
                if (!data.Bees.TryGetValue(id, out var bee) || bee.Rarity == "Event" && slots.Any(i => h.Slots[i].Bee == id)) continue;
                var combo = goals.Where(g => target.Slots[g.Key].Bee == id).Select(g => g.Value).FirstOrDefault();
                foreach (int i in spare)
                {
                    var old = h.Slots[i];
                    var next = new HiveSlot { Bee = id, Level = old.Bee == null ? h.Slots.Max(s => s.Level) : old.Level };
                    if (old.Beequip is { } q && Fits(next, q)) next.Beequip = q;
                    h.Slots[i] = next;
                    Test("bee:" + id, "Bee", $"{BeeName(id)} in {At(i)}, replacing {BeeName(old.Bee)}", combo?.Name, combo == null ? 0 : worth.GetValueOrDefault(combo.Code),
                        combo?.Slots.Length ?? 1, note: combo?.Mutation == null ? "Calculated ungifted and without a mutation" : $"Will also need {ComboReasons.Article(combo.Mutation)} {combo.Mutation} mutation", slot: i);
                    h.Slots[i] = old;
                }
            }
            foreach (var (i, j) in matched)
            {
                var old = h.Slots[i];
                if (!target.Slots[j].Gifted || old.Gifted) continue;
                var combo = goals.GetValueOrDefault(j);
                bool must = combo?.Slots.Any(s => s.Bee == old.Bee && s.Gifted) == true;
                h.Slots[i] = old.Copy();
                h.Slots[i].Gifted = true;
                Test("gift:" + i, "Gift", $"Make {BeeName(old.Bee)} in {At(i)} gifted", must ? combo!.Name : null,
                    must ? worth.GetValueOrDefault(combo!.Code) : 0, combo?.Slots.Length ?? 1, keep: true, slot: i);
                h.Slots[i] = old;
            }
        }

        internal void Mutations()
        {
            var active = result.Combos.SelectMany(c => c.SlotIndexes.Select(i => (i, c.Code))).ToDictionary(x => x.i, x => data.Combos[x.Code]);
            var unfinished = broken.Where(c => data.Combos[c.Code].Mutation != null).SelectMany(c => c.SlotIndexes.Select(i => (i, c)))
                .GroupBy(x => x.i).ToDictionary(g => g.Key, g => data.Combos[g.MaxBy(x => worth.GetValueOrDefault(x.c.Code)).c.Code]);
            foreach (int i in slots)
            {
                var old = h.Slots[i];
                if (old.Bee == null) continue;
                var now = active.GetValueOrDefault(i);
                // A working combo keeps its mutation. Otherwise a combo in the hive goes before one of the target.
                var combo = now?.Mutation != null ? now : unfinished.GetValueOrDefault(i) ??
                    (matched.TryGetValue(i, out int j) && goals.GetValueOrDefault(j) is { Mutation: not null } goal ? goal : null);
                bool missing = combo != null && Group(old) != combo.Mutation;
                string has = Group(old) is string g ? $"currently {Roll(g, old)}" : "currently none";
                int parts = combo == null ? 1 : Math.Max(1, combo.Slots.Count(s => slots.All(k => h.Slots[k].Bee != s.Bee || Group(h.Slots[k]) != combo.Mutation)));
                foreach (var m in data.Mutations.Values)
                {
                    if (combo != null && m.Group != combo.Mutation) continue;
                    var next = old.Copy();
                    if (!Mutate(next, m)) continue;
                    if (next.Mutation == old.Mutation && next.MutationValue <= old.MutationValue) continue;
                    h.Slots[i] = next;
                    Test("mutation:" + i, "Mutation", $"{BeeName(old.Bee)} in {At(i)}: {Roll(m.Group, next)}, {has}", missing ? combo!.Name : null,
                        missing ? worth.GetValueOrDefault(combo!.Code) : 0, parts,
                        note: combo != null && !missing ? $"Must stay {combo.Mutation} to keep {combo.Name}" : "", slot: i);
                    h.Slots[i] = old;
                }
            }
        }

        internal void Beequips(IReadOnlyList<OwnedBeequip> inventory, bool unreleased)
        {
            int count = slots.Count(i => h.Slots[i].Beequip != null);
            var worn = OwnedBeequip.Worn(h, inventory).Values.ToHashSet();
            var items = inventory.Where(x => !worn.Contains(x)).Select(x => (q: x.Item, mine: true, assumed: x.Roll != "Real", x.Roll))
                .Concat(target.Slots.Take(target.SlotCount).Select(s => s.Beequip).OfType<BeequipChoice>()
                    .Where(q => inventory.All(x => x.Item.Id != q.Id)).Select(q => (q: new BeequipChoice
                        { Id = q.Id, Potential = q.Potential, Values = q.Values }, mine: false, assumed: false, Roll: "")));
            // Two copies with the same stats: keep the one whose stats are known.
            foreach (var (q, mine, assumed, roll) in items.OrderBy(x => x.assumed).DistinctBy(x => (x.q.Id, JsonSerializer.Serialize(x.q.Values))))
            {
                if (!data.Beequips.TryGetValue(q.Id, out var def) || !mine && !def.Released && !unreleased) continue;
                foreach (int i in slots)
                {
                    var old = h.Slots[i];
                    if (!Fits(old, q) || old.Beequip == null && count >= h.BeequipLimit ||
                        def.Limit is int max && slots.Count(k => k != i && h.Slots[k].Beequip?.Id == q.Id) >= max) continue;
                    bool same = old.Beequip?.Id == q.Id;
                    // Guessed stats say nothing about whether another copy is better than the one on the bee.
                    if (same && assumed) continue;
                    h.Slots[i] = old.Copy();
                    h.Slots[i].Beequip = q;
                    string instead = old.Beequip == null || same ? "" : $", replacing {data.Beequips.GetValueOrDefault(old.Beequip.Id)?.Name ?? old.Beequip.Id}";
                    string note = !mine ? "Used in the target hive" : assumed ? $"Owned, assumed {roll.ToLowerInvariant()} stats" : "Owned";
                    if (same) note = StatChanges(old.Beequip!, q, def) + ". " + note;
                    Test("item:" + q.Id, "Beequip", $"{(same ? "Different " : "")}{def.Name} on {BeeName(old.Bee)} in {At(i)}{instead}", note: note, slot: i, uncertain: assumed);
                    h.Slots[i] = old;
                }
            }
        }

        private static string StatChanges(BeequipChoice old, BeequipChoice next, BeequipDef def)
        {
            static string Text(EffectOp op, double value) => op switch
            {
                EffectOp.Mul => $"×{value:0.##}", EffectOp.Pct => $"{value:0.#%}", _ => $"{value:0.##}"
            };
            return string.Join(", ", def.Stats.Select(s => (s, From: old.Values.GetValueOrDefault(s.Key), To: next.Values.GetValueOrDefault(s.Key)))
                .Where(x => x.From != x.To).Select(x => $"{x.s.Stat} {Text(x.s.Op, x.From)} → {Text(x.s.Op, x.To)}"));
        }

        internal void Gear()
        {
            foreach (var gear in data.Gear.Values)
            {
                var old = h.Gear.GetValueOrDefault(gear.Slot);
                if (old == gear.Id || gear.Unobtainable) continue;
                var now = data.Gear.GetValueOrDefault(old ?? "");
                var buffs = h.Buffs;
                h.Buffs = new(buffs);
                string[] gone = now == null ? [] : Equipped.LeftOut(h, now, data);
                var lost = Equipped.Swap(h, data, () => h.Gear[gear.Slot] = gear.Id);
                var kept = data.Buffs.Values.Where(b => b.SustainedAmount != null && b.RequiresGear.Contains(gear.Id) &&
                    h.Buffs.GetValueOrDefault(b.Id) is not { On: true }).ToArray();
                foreach (var b in kept) h.Buffs[b.Id] = new() { On = true, Amount = b.SustainedAmount!.Value };
                string[] extra = Equipped.LeftOut(h, gear, data);
                // The same buff from both items changes nothing.
                (gone, extra) = ([.. gone.Except(extra)], [.. extra.Except(gone)]);
                List<string> notes = [];
                if (gear.Assumed != null) notes.Add("Assumed: " + gear.Assumed);
                if (kept.Length > 0) notes.Add($"Assumes full {string.Join(", ", kept.Select(b => b.Name))}, reached after a few hours of macroing");
                if (gone.Length > 0) notes.Add($"Not included: you would lose {string.Join(", ", gone)} from {now!.Name}");
                if (extra.Length > 0) notes.Add($"Not included: {gear.Name} also gives {string.Join(", ", extra)}");
                if (lost.Count > 0) notes.Add($"You would lose {string.Join(", ", lost.Select(b => b.Name))} (included in the estimate)");
                Test("gear:" + gear.Slot, "Gear", gear.Name + (now != null ? $", replacing {now.Name}" : ""), note: string.Join(". ", notes),
                    uncertain: gear.Assumed != null || gone.Length > 0);
                h.Buffs = buffs;
                if (old == null) h.Gear.Remove(gear.Slot); else h.Gear[gear.Slot] = old;
            }
        }

        internal void Amulets()
        {
            foreach (var (key, old) in h.Amulets.ToArray())
            {
                if (!data.Amulets.TryGetValue(old.Id, out var def)) continue;
                int GroupOf(Effect e) => def.Pool.FirstOrDefault(p => p.Stat == e.Stat && p.Op == e.Op)?.Group ?? 0;
                foreach (var e in def.Pool.Where(e => !old.Stats.Any(s => s.Stat == e.Stat && s.Op == e.Op)))
                {
                    void Reroll(List<Effect> stats, string name)
                    {
                        h.Amulets[key] = new() { Id = old.Id, Passives = old.Passives, Stats = stats };
                        Test("amulet:" + key, "Amulet", name, note: "A reroll changes all stats. Only this one is included");
                        h.Amulets[key] = old;
                    }
                    var roll = e with { Value = ((e.Min ?? e.Value) + (e.Max ?? e.Value)) / 2, Group = 0 };
                    // The game rolls a fixed number of stats from each group, so only a stat of the same group can make room.
                    var same = old.Stats.Index().Where(s => s.Item.Stat.Length > 0 && GroupOf(s.Item) == e.Group).ToArray();
                    if (same.Length < (def.Groups.FirstOrDefault(g => g.Group == e.Group)?.Select ?? 0))
                        Reroll([.. old.Stats, roll], $"{def.Name} with added {e.Stat}");
                    else foreach (var (index, stat) in same)
                    {
                        List<Effect> stats = [.. old.Stats];
                        stats[index] = roll;
                        Reroll(stats, $"{def.Name} with {e.Stat}, replacing {stat.Stat}");
                    }
                }
            }
        }

        internal void Drives()
        {
            if (!slots.Any(i => h.Slots[i].Bee == "Digital")) return;
            foreach (string color in new[] { "Red", "Blue", "White", "Glitched" })
            {
                string key = color.ToLowerInvariant() + "_drive_bee";
                var old = h.Buffs.GetValueOrDefault(key);
                int n = old is { On: true } ? (int)old.Amount : 0, next = Math.Min(n + 10, HoneyModel.DriveLimit);
                if (n >= next) continue;
                h.Buffs[key] = new() { Amount = next };
                Test(key, "Drives", $"{next - n} more {color.ToLowerInvariant()} drives ({n} to {next})");
                if (old == null) h.Buffs.Remove(key); else h.Buffs[key] = old;
            }
        }
    }
}
