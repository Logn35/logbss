namespace HiveCalc.Core;

public static partial class HiveOptimizer
{
    private sealed partial class Search
    {
        private static T Pick<T>(T[] items, Random random) => items[random.Next(items.Length)];

        private static HiveSlot Mutate(HiveSlot original, MutationDef mutation)
        {
            var slot = original.Copy();
            slot.Mutation = mutation.Id;
            slot.MutationValue = mutation.Range(slot.Level).Max;
            return slot;
        }

        private HiveSlot Replace(HiveSlot original, string type)
        {
            var slot = original.Copy();
            slot.Bee = type;
            if (!opt.ChangeMutations) return slot;
            var mutation = type switch
            {
                "Diamond" => "ConvRateMul",
                "Buoyant" or "Bear" or "Tabby" or "Festive" or "Gummy" or "Digital" => "AbilityRate",
                _ => "Movespeed"
            };
            return Mutate(slot, data.Mutations[mutation]);
        }

        // Repair an out-of-bounds start before annealing. Satisfy deficits first and prefer owned bees.
        private bool Repair(HiveSlot[] slots, Random random)
        {
            var counts = Counts(slots);
            var order = free.Where(i => slots[i].Bee != null).ToArray();
            random.Shuffle(order);
            var missing = min.SelectMany(k => Enumerable.Repeat(k.Key,
                Math.Max(0, k.Value - counts.GetValueOrDefault(k.Key)))).ToList();
            foreach (int i in order.OrderByDescending(i => counts[slots[i].Bee!] > max[slots[i].Bee!])
                .ThenBy(i => slots[i].Beequip != null))
            {
                string old = slots[i].Bee!;
                if (counts[old] <= min.GetValueOrDefault(old)) continue;
                if (missing.Count == 0 && counts[old] <= max[old]) continue;
                string target;
                if (missing.Count > 0)
                {
                    target = missing[^1];
                    missing.RemoveAt(missing.Count - 1);
                }
                else
                {
                    var candidates = types.Where(t => counts.GetValueOrDefault(t) < max[t]).ToArray();
                    if (candidates.Length == 0) return false;
                    var available = candidates.Where(t => counts.GetValueOrDefault(t) < owned.GetValueOrDefault(t)).ToArray();
                    target = Pick(available.Length > 0 ? available : candidates, random);
                }
                slots[i] = Replace(slots[i], target);
                counts[old]--;
                counts[target] = counts.GetValueOrDefault(target) + 1;
            }
            return missing.Count == 0;
        }

        private bool Move(HiveSlot[] slots, List<ComboMatch> active, Random random, int restart, int iteration)
        {
            if (free.Length == 0) return false;
            // Keep one restart close to the input. Others try different complete shapes early.
            double roll = restart > 0 && iteration < 20 ? 0.9 : random.NextDouble();
            if (opt.ReassignBeequips && opt.OwnedBeequips != null && (roll < .10 || random.NextDouble()<.15))
                return TryOwned(slots,random,false);
            if (roll >= 0.62)
            {
                if (!opt.ChangeCombos || combos.Length == 0) return false;
                if (opt.Rearrange && roll < 0.68 && active.Count > 0)
                {
                    var remove = active[random.Next(active.Count)];
                    foreach (int i in remove.SlotIndexes.Except(opt.Pinned))
                    {
                        if (data.Combos[remove.Code].Mutation != null) slots[i] = Replace(slots[i], slots[i].Bee!);
                        int other = Pick(free, random);
                        (slots[i], slots[other]) = (slots[other], slots[i]);
                    }
                    return true;
                }
                var pool = priority.Length > 0 && random.NextDouble() < 0.8 ? priority : combos;
                var combo = roll < 0.76 && active.Count > 0 ? data.Combos[active[random.Next(active.Count)].Code] : Pick(pool, random);
                return Insert(slots, active, combo, random);
            }

            int a = Pick(free, random), b = Pick(free, random);
            if (roll < 0.12)
            {
                if (!opt.ReassignBeequips || a == b || slots[a].Beequip == slots[b].Beequip) return false;
                slots[a] = slots[a].Copy();
                slots[b] = slots[b].Copy();
                (slots[a].Beequip, slots[b].Beequip) = (slots[b].Beequip, slots[a].Beequip);
                return Fits(slots[a]) && Fits(slots[b]);
            }
            var open = free.Where(i => !active.Any(c => c.SlotIndexes.Contains(i))).ToArray();
            if (open.Length == 0) return false;
            a = Pick(open, random);
            if (roll < 0.35)
            {
                b = Pick(open, random);
                if (!opt.Rearrange || a == b) return false;
                (slots[a], slots[b]) = (slots[b], slots[a]);
            }
            else if (slots[a].Bee is not string old) return false;
            else if (roll < 0.45)
            {
                var mutation = random.Next(4) switch
                {
                    0 => "ConvRateMul", 1 => "Movespeed", 2 => "AbilityRate", _ => "CriticalChance"
                };
                if (!opt.ChangeMutations || slots[a].Mutation == mutation) return false;
                slots[a] = Mutate(slots[a], data.Mutations[mutation]);
            }
            else
            {
                if (!opt.ChangeBees) return false;
                // Explore all legal types and also try another copy of a bee already doing well.
                string type = random.NextDouble() < .4 && slots[Pick(free, random)].Bee is string existing
                    ? existing : Pick(types, random);
                if (type == old) return false;
                slots[a] = Replace(slots[a], type);
            }
            return true;
        }

        // Reserve matching cells, then borrow donors or replace surplus bees in one atomic proposal.
        private bool Insert(HiveSlot[] slots, List<ComboMatch> active, ComboDef combo, Random random)
        {
            int[] shape = Pick(positions[combo.Code], random);
            var used = active.Where(c => c.Code != combo.Code && !c.SlotIndexes.Any(shape.Contains))
                .SelectMany(c => c.SlotIndexes).ToHashSet();
            foreach (var (j, i) in shape.Index())
                if (slots[i].Bee == combo.Slots[j].Bee && (!combo.Slots[j].Gifted || slots[i].Gifted)) used.Add(i);
            foreach (var (j, i) in shape.Index())
            {
                if (opt.Pinned.Contains(i)) continue; // verified when building positions
                var need = combo.Slots[j];
                if (slots[i].Bee != need.Bee || need.Gifted && !slots[i].Gifted)
                {
                    if (!opt.Rearrange)
                    {
                        if (!opt.ChangeBees || slots[i].Bee == null || need.Gifted && !slots[i].Gifted) return false;
                        slots[i] = Replace(slots[i], need.Bee);
                    }
                    else
                    {
                        var donors = free.Where(k => !used.Contains(k) && slots[k].Bee == need.Bee &&
                            (!need.Gifted || slots[k].Gifted)).ToArray();
                        if (donors.Length == 0)
                        {
                            if (!opt.ChangeBees) return false;
                            var counts = Counts(slots);
                            if (counts.GetValueOrDefault(need.Bee) >= max[need.Bee]) return false;
                            var spare = free.Where(k => !used.Contains(k) && (!need.Gifted || slots[k].Gifted) && slots[k].Bee is string id &&
                                counts[id] > min.GetValueOrDefault(id)).ToArray();
                            if (spare.Length == 0) return false;
                            var many = spare.Where(k => counts[slots[k].Bee!] > 1).ToArray();
                            int replace = Pick(many.Length > 0 && random.NextDouble() < 0.85 ? many : spare, random);
                            slots[replace] = Replace(slots[replace], need.Bee);
                            donors = [replace];
                        }
                        int donor = Pick(donors, random);
                        (slots[i], slots[donor]) = (slots[donor], slots[i]);
                    }
                }
                used.Add(i);
                if (combo.Mutation != null && opt.ChangeMutations) slots[i] = Mutate(slots[i], mutations[combo.Mutation]);
                if (!ComboFinder.Matches(slots[i], need, combo.Mutation, data)) return false;
            }
            return true;
        }

        private bool TryOwned(HiveSlot[] slots,Random random,bool fill)
        {
            var used=slots.Take(start.SlotCount).Select(s=>s.Beequip).OfType<BeequipChoice>().ToArray();
            if(fill && used.Length>=start.BeequipLimit) return false;
            var worn=free.Where(i=>slots[i].Beequip!=null).ToArray();
            int drop=fill || worn.Length==0 || used.Length<start.BeequipLimit && random.Next(2)==0 ? -1 : Pick(worn,random);
            var unused=opt.OwnedBeequips!.Select(x=>x.Item).Where(q=>used.All(u=>u.OwnedId!=q.OwnedId)
                && used.Count(u=>u.Id==q.Id && u!= (drop<0 ? null : slots[drop].Beequip)) < (data.Beequips[q.Id].Limit??int.MaxValue))
                .OrderBy(_=>random.Next());
            if (drop<0 && used.Length>=start.BeequipLimit) return false;
            foreach(var item in unused)
            {
                var legal=free.Where(i=>(slots[i].Beequip==null || i==drop) && CanWear(slots[i],item)).ToArray();
                if(legal.Length==0) continue;
                int target=Pick(legal,random);
                if(drop>=0) { slots[drop]=slots[drop].Copy(); slots[drop].Beequip=null; }
                slots[target]=slots[target].Copy();
                slots[target].Beequip=item;
                return true;
            }
            return false;
        }

        private bool Fits(HiveSlot slot) => slot.Beequip == null || CanWear(slot, slot.Beequip);
        private bool CanWear(HiveSlot slot, BeequipChoice item) => slot.Bee != null &&
            !data.Beequips[item.Id].Requires.Unmet(data.Bees[slot.Bee], slot, data).Any();

        // Augment the existing assignment so a flexible item can yield to a restricted one.
        private bool Equip(HiveSlot[] slots)
        {
            foreach (int i in opt.Pinned) if (!Fits(slots[i])) return false;
            foreach (int i in free)
            {
                if (Fits(slots[i])) continue;
                if (!opt.ReassignBeequips) return false;
                var item = slots[i].Beequip!;
                slots[i] = slots[i].Copy();
                slots[i].Beequip = null;
                if (!Place(item, [])) return false;
            }
            return true;

            bool Place(BeequipChoice item, HashSet<int> seen)
            {
                foreach (int i in free.OrderBy(i => slots[i].Beequip != null))
                {
                    if (seen.Contains(i) || !CanWear(slots[i], item)) continue;
                    seen.Add(i);
                    if (slots[i].Beequip is { } other && !Place(other, seen)) continue;
                    slots[i] = slots[i].Copy();
                    slots[i].Beequip = item;
                    return true;
                }
                return false;
            }
        }
    }
}
