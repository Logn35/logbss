namespace HiveCalc.Core;

/// <summary>A combo tried at one place of a hive.</summary>
public sealed record ComboPlace(int[] Slots, HiveLayout Hive, double Honey, string[] Lost);

public static class ComboPlaces
{
    /// <summary>Puts the bees of the combo at this place. A new bee keeps the mutation of its slot, and the beequip if it may wear it.
    /// An event bee that is somewhere else in the hive comes over in a swap.</summary>
    /// <returns>Why it does not work, or null.</returns>
    public static string? Put(HiveLayout hive, GameData data, ComboDef combo, int[] place, bool gifted, int level)
    {
        if (hive.AllowedCombos?.Contains(combo.Code) == false) return "Switched off in this hive";
        foreach (var (j, i) in place.Index())
        {
            var need = combo.Slots[j];
            if (hive.Slots[i].Bee != need.Bee)
            {
                bool single = data.Bees.TryGetValue(need.Bee, out var kind) && (kind.EventUnique || kind.Rarity == "Event");
                int other = single ? Array.FindIndex(hive.Slots, 0, ComboFinder.Open(hive), s => s.Bee == need.Bee) : -1;
                if (other >= 0) (hive.Slots[i], hive.Slots[other]) = (hive.Slots[other], hive.Slots[i]);
                else
                {
                    var slot = hive.Slots[i] = hive.Slots[i].Copy();
                    (slot.Bee, slot.Gifted, slot.Level) = (need.Bee, gifted, level);
                    if (slot.Mutation != null) SetMutation(slot, data, slot.Mutation, slot.MutationValue);
                }
            }
            var s = hive.Slots[i] = hive.Slots[i].Copy();
            s.Gifted |= need.Gifted;
            if (combo.Mutation != null && ComboReasons.Group(s.Mutation, data) != combo.Mutation)
                SetMutation(s, data, data.Mutations.Values.Where(m => m.Group == combo.Mutation).OrderByDescending(m => m.Op == EffectOp.Mul).FirstOrDefault()?.Id, null);
            HiveEdits.DropUnfit(s, data);
        }
        return ComboFinder.Active(hive, data).Any(c => c.Code == combo.Code) ? null : "Blocked by another combo";
    }

    /// <summary>Gives a bee this mutation. Without a value it gets the average roll of its level.</summary>
    public static void SetMutation(HiveSlot slot, GameData data, string? id, double? value)
    {
        if (id == null || !data.Mutations.TryGetValue(id, out var m)) { (slot.Mutation, slot.MutationValue) = (null, 0); return; }
        var (low, high) = m.Range(slot.Level);
        double v = value ?? (low + high) / 2;
        if (m.Step > 0) v = low + Math.Round((v - low) / m.Step, MidpointRounding.AwayFromZero) * m.Step;
        (slot.Mutation, slot.MutationValue) = (m.Id, Math.Clamp(v, Math.Min(low, high), Math.Max(low, high)));
    }

    /// <summary>The place with the most honey, or null when it works nowhere.</summary>
    /// <param name="through">Only places that use this slot.</param>
    public static ComboPlace? Best(HiveLayout hive, GameData data, ComboDef combo, bool gifted, int level, int? through = null, CancellationToken token = default)
    {
        ComboPlace? best = null;
        var now = ComboFinder.Active(hive, data);
        foreach (int[] place in ComboFinder.Candidates(combo, ComboFinder.Open(hive)))
        {
            token.ThrowIfCancellationRequested();
            if (through is int slot && !place.Contains(slot)) continue;
            var trial = LayoutStore.Clone(hive);
            if (Put(trial, data, combo, place, gifted, level) != null) continue;
            var (honey, combos) = HoneyAnalysis.Quick(trial, data);
            if (best == null || honey > best.Honey)
                best = new([.. place], trial, honey, [.. now.Select(c => c.Code).Except(combos.Select(c => c.Code))]);
        }
        return best;
    }
}
