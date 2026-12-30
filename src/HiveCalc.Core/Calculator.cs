using System.Text.Json;

namespace HiveCalc.Core;

public static class Calculator
{
    public static CalcResult Calculate(HiveLayout layout, GameData data) => new Calculation(layout, data).Run();
    public static BeequipBudget BeequipBudget(BeequipChoice choice, BeequipDef def) =>
        HiveCalc.Core.BeequipBudget.Calculate(choice, def);
}

internal sealed partial class Calculation(HiveLayout layout, GameData data, string? omit = null, string? excludeCombo = null)
{
    private readonly CalcResult result = new();
    private readonly List<Pending> pending = [];
    private readonly HashSet<string> passives = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Pending(Effect Effect, string Source, string Kind, int Holder = -1, string? Reason = null, string? Buff = null);

    internal CalcResult Run(bool scoreOnly = false, bool hourlyOnly = false)
    {
        result.Warnings.AddRange(data.LoadProblems);
        if (layout.Notes?.EndsWith(LayoutStore.TuningReset, StringComparison.Ordinal) == true)
            result.Warnings.Add(LayoutStore.TuningReset);
        if (Honeyday.EnteredTwice(layout)) result.Warnings.Add("Honeyday is on and also entered under Custom effects. It counts twice.");
        else if (layout.Custom.Any(c => c.On && c.Source.Contains("Honeyday", StringComparison.OrdinalIgnoreCase)))
            result.Warnings.Add("Honeyday is on through custom effects. The Field setting alone cannot turn it off.");
        foreach (var match in ComboFinder.Find(layout, data, exclude: excludeCombo))
        {
            if (match.IsActive) result.Combos.Add(match);
            else result.BlockedCombos.Add(match);
            var combo = data.Combos[match.Code];
            var source = $"Combo: {combo.Name}";
            string? reason = match.IsActive ? null : $"Blocked by {match.BlockedBy}";
            foreach (var e in combo.Effects) pending.Add(new(e, source, "Combo", Reason: reason));
            if (match.IsActive)
                foreach (var proc in combo.Procs) result.Procs.Add((source, proc.Text));
        }
        Equipment();
        Bees();
        foreach (var c in layout.Custom)
            pending.Add(new(new Effect { Stat = c.Stat, Op = c.Op, Value = c.Value }, c.Source, "Custom", Reason: c.On ? null : "Disabled"));

        // Resolve cap and duration changes before using the stack counts they modify.
        static bool Modifier(Pending p) => p.Effect.Stat.StartsWith("Max ") || p.Effect.Stat.EndsWith(" Duration");
        foreach (var p in pending.Where(Modifier)) Apply(p);
        int beforeBuffs = pending.Count;
        Buffs();
        // Token generation is upstream of time-averaged buffs, including conditional combo stats.
        static bool Production(Pending p) => p.Effect.Stat is "Bee Ability Rate" or "Bee Energy" or
            "Bee Gather Speed" or "Gathering Bubbles Chance" or "Ability Token Lifespan" or "Ability Duplication Chance"
            || p.Effect.Stat == "Player Movespeed" && p.Buff != "haste";
        foreach (var p in pending.Where(Production)) Apply(p);
        foreach (var bee in result.Bees)
            BeeMath.Calculate(bee, layout.Slots[bee.SlotIndex], data.Bees[bee.Bee], result, layout.Scenario, ratesOnly: true);
        var rates = new HoneyModel.TokenRates(result, layout, data, passives.Contains("Pop Star"));
        foreach (var (id, state) in result.BuffStates)
            if (state.Auto && state.Active)
            {
                var def = data.Buffs[id];
                byName[def.Name] = result.BuffStates[id] = rates.Estimate(def, state);
            }
        for (int i = 0; i < pending.Count; i++)
            if (!Production(pending[i]) && (i >= beforeBuffs || !Modifier(pending[i]))) Apply(pending[i]);
        foreach (var bee in result.Bees)
            BeeMath.Calculate(bee, layout.Slots[bee.SlotIndex], data.Bees[bee.Bee], result, layout.Scenario);
        Metrics.Calculate(result, layout, data);
        HoneyModel.Calculate(result, layout, data, rates, scoreOnly, hourlyOnly);
        if (Blooms.Warning(layout, data) is { } twice) result.Warnings.Add(twice);
        return result;
    }

    private void Equipment()
    {
        foreach (var (slot, id) in layout.Gear)
        {
            if (!data.Gear.TryGetValue(id, out var item)) { result.Warnings.Add($"Unknown {slot}: {id}"); continue; }
            foreach (var e in item.Effects) pending.Add(new(e, item.Name, "Gear"));
            if (item.Passive.ValueKind == JsonValueKind.String) result.Procs.Add((item.Name, item.Passive.GetString()!));
        }
        foreach (var (slot, choice) in layout.Amulets)
        {
            if (!data.Amulets.TryGetValue(choice.Id, out var def)) { result.Warnings.Add($"Unknown {slot} amulet: {choice.Id}"); continue; }
            var stats = choice.Stats.ToList();
            foreach (var required in def.Guaranteed)
                if (!stats.Any(s => s.Stat == required.Stat && s.Op == required.Op))
                    stats.Add(required with { Value = required.Min ?? required.Value });
            foreach (var e in stats)
            {
                var options = def.Guaranteed.Concat(def.Pool).Where(s => s.Stat == e.Stat && s.Op == e.Op);
                if (!options.Any(s => e.Value >= (s.Min ?? s.Value) - 1e-8 && e.Value <= (s.Max ?? s.Value) + 1e-8))
                    result.Warnings.Add($"{def.Name}: {e.Stat} value {e.Value:G5} is out of range.");
                if (def.Id == "king_beetle" && e.Stat == "Max Blue Boost Stacks")
                {
                    result.Warnings.Add("King Beetle +1 Max Blue Boost Stack is unconfirmed (one source).");
                    pending.Add(new(e with { Cond = null }, def.Name, "Amulet"));
                }
                else pending.Add(new(e, def.Name, "Amulet"));
            }
            if (choice.Passives.Count > def.PassiveCount.Max || choice.Passives.Count < def.PassiveCount.Min)
                result.Warnings.Add($"{def.Name}: expected {def.PassiveCount.Min} to {def.PassiveCount.Max} passives.");
            foreach (var name in choice.Passives)
            {
                if (!def.Passives.Contains(name) || !data.StarPassives.TryGetValue(name, out var passive))
                { result.Warnings.Add($"{def.Name}: invalid passive {name}."); continue; }
                if (!passives.Add(name)) continue;
                foreach (var e in passive.Permanent) pending.Add(new(e, $"{def.Name} ({name})", "Amulet"));
                result.Procs.Add((name, passive.Trigger));
            }
        }
    }

    private void Bees()
    {
        HashSet<string> gifted = [], events = [];
        Dictionary<string, int> counts = [];
        int items = 0;
        if (layout.SlotCount is < 25 or > 50) result.Warnings.Add("Unlocked slot count should be 25 to 50.");
        if (layout.BeequipLimit is < 11 or > 15) result.Warnings.Add("Beequip limit should be 11 to 15.");
        for (int i = 0; i < layout.Slots.Length; i++)
        {
            var slot = layout.Slots[i];
            if (string.IsNullOrEmpty(slot.Bee)) continue;
            if (i >= ComboFinder.Open(layout)) { result.Warnings.Add($"Slot {i + 1} is locked and was ignored."); continue; }
            if (!data.Bees.TryGetValue(slot.Bee, out var bee)) { result.Warnings.Add($"Unknown bee in slot {i + 1}: {slot.Bee}"); continue; }
            if (slot.Level is < 1 or > 25) result.Warnings.Add($"Slot {i + 1}: level {slot.Level} is outside 1 to 25.");
            if ((bee.EventUnique || bee.Rarity == "Event") && !events.Add(bee.Id)) result.Warnings.Add($"Duplicate event bee: {bee.Name}.");
            result.Bees.Add(new BeeResult { Bee = bee.Id, SlotIndex = i });
            if (slot.Gifted && gifted.Add(bee.Id))
                foreach (var e in bee.GiftedEffects) pending.Add(new(e, "Gifted " + bee.Name, "Gifted", i));
            foreach (var p in bee.Passives)
            {
                string? reason = p.GiftedOnly && !slot.Gifted ? "Requires gifted bee" :
                    p.ReplacedWhenGifted && slot.Gifted ? "Replaced when gifted" : null;
                string source = $"{p.Name} on {bee.Name} (slot {i + 1})";
                if (reason == null && p.Text.Length > 0) result.Procs.Add((source, p.Text));
                // The permanent drive counters are represented by the corresponding buff rows.
                if (bee.Id == "Digital" && data.Buffs.ContainsKey("red_drive_bee")) continue;
                if (p.Name.StartsWith("Tabby Blessing") && data.Buffs.ContainsKey("tabby_blessing")) continue;
                foreach (var e in p.Effects)
                    pending.Add(new(e with { Value = e.Value + e.PerLevel * slot.Level }, source, "Passive", i, reason));
            }
            if (slot.Mutation != null)
            {
                if (data.Mutations.TryGetValue(slot.Mutation, out var m))
                {
                    var range = m.Range(slot.Level);
                    if (slot.MutationValue < range.Min - 1e-8 || slot.MutationValue > range.Max + 1e-8)
                        result.Warnings.Add($"Slot {i + 1}: {m.Name} mutation is outside {range.Min:G5} to {range.Max:G5}.");
                    pending.Add(new(new Effect { Stat = m.Stat, Op = m.Op, Value = slot.MutationValue, Scope = "bee" },
                        $"{m.Name} mutation (slot {i + 1})", "Mutation", i));
                }
                else result.Warnings.Add($"Slot {i + 1}: unknown mutation {slot.Mutation}.");
            }
            if (slot.Beequip is not { } choice) continue;
            items++;
            if (!data.Beequips.TryGetValue(choice.Id, out var def))
            { result.Warnings.Add($"Slot {i + 1}: unknown beequip {choice.Id}."); continue; }
            string label = $"{def.Name} on {bee.Name} (slot {i + 1})";
            counts[def.Id] = counts.GetValueOrDefault(def.Id) + 1;
            if (counts[def.Id] == def.Limit + 1) result.Warnings.Add($"{def.Name} limit exceeded ({def.Limit}).");
            foreach (var need in def.Requires.Unmet(bee, slot, data)) result.Warnings.Add($"{label} requires {need}.");
            foreach (var problem in BeequipBudget.Calculate(choice, def).Problems) result.Warnings.Add($"{label}: {problem}.");
            foreach (var s in def.Stats)
            {
                if (!choice.Values.TryGetValue(s.Key, out double v)) continue;
                if (s.Token) { if (v > 0) result.Procs.Add((label, s.Stat)); continue; }
                if (s.Bugged != null && s.MaxTotal.HasValue) v = Math.Min(v, s.MaxTotal.Value);
                pending.Add(new(new Effect { Stat = s.Stat, Op = s.Op, Value = v, Scope = s.Target == "bee" ? "bee" : "player" },
                    label, "Beequip", i));
            }
        }
        if (items > layout.BeequipLimit) result.Warnings.Add($"Total beequips {items} exceed the allowed {layout.BeequipLimit}.");
    }
}
