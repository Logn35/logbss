namespace HiveCalc.Core;

/// <summary>A combo whose bees all lie in the right shape, but which does not work.</summary>
public sealed record InactiveCombo(string Code, string Name, int[] SlotIndexes, List<string> Problems)
{
    public string Reason => string.Join(". ", Problems);
    public override string ToString() => $"{Name}: {Reason}.";
}

public static class ComboReasons
{
    /// <summary>Combos with the right bee types in place that are not active, each with its best position and the reasons in plain words.</summary>
    public static List<InactiveCombo> Inactive(HiveLayout layout, GameData data, IReadOnlyList<ComboMatch>? active = null)
    {
        active ??= ComboFinder.Active(layout, data);
        var working = active.Select(c => c.Code).ToHashSet();
        var owner = active.SelectMany(c => c.SlotIndexes.Select(i => (i, c.Name))).ToDictionary(x => x.i, x => x.Name);
        List<InactiveCombo> found = [];
        foreach (var combo in data.Combos.Values)
        {
            if (working.Contains(combo.Code) || layout.AllowedCombos?.Contains(combo.Code) == false) continue;
            var best = ComboFinder.Candidates(combo, ComboFinder.Open(layout))
                .Where(p => p.Select((i, j) => (i, j)).All(x => layout.Slots[x.i].Bee == combo.Slots[x.j].Bee))
                .Select(p => (Position: p, Problems: Problems(layout, data, combo, p, owner)))
                .OrderBy(x => x.Position.Count(owner.ContainsKey)).ThenBy(x => x.Problems.Count).FirstOrDefault();
            if (best.Position != null) found.Add(new(combo.Code, combo.Name, [.. best.Position], best.Problems));
        }
        return found.OrderBy(c => c.SlotIndexes.Count(owner.ContainsKey)).ThenBy(c => c.Problems.Count).ThenBy(c => c.Name).ToList();
    }

    private static List<string> Problems(HiveLayout layout, GameData data, ComboDef combo, int[] position, Dictionary<int, string> owner)
    {
        List<string> problems = [];
        for (int j = 0; j < position.Length; j++)
            if (Problem(layout.Slots[position[j]], combo.Slots[j], combo, data) is string problem)
            {
                string bee = Name(combo.Slots[j].Bee, data);
                bool twice = combo.Slots.Count(s => s.Bee == combo.Slots[j].Bee) > 1;
                problems.Add(twice ? $"{bee} in slot {position[j] + 1}{problem[bee.Length..]}" : problem);
            }
        // Name the other combo once, with the bees they share.
        foreach (var other in position.Where(owner.ContainsKey).GroupBy(i => owner[i]))
            problems.Add($"{string.Join(" and ", other.Select(i => Name(layout.Slots[i].Bee!, data)).Distinct())} " +
                $"{(other.Select(i => layout.Slots[i].Bee).Distinct().Count() > 1 ? "are" : "is")} already used in {other.Key}");
        return problems;
    }

    /// <summary>What this slot still lacks for its place in the combo, or null. For example
    /// "Festive needs a Convert Rate mutation (has Gather Amount)".</summary>
    public static string? Problem(HiveSlot slot, ComboSlot need, ComboDef combo, GameData data)
    {
        string bee = Name(need.Bee, data);
        if (slot.Bee != need.Bee) return slot.Bee == null ? $"{bee} is missing" : $"{bee} is missing ({Name(slot.Bee, data)} is in its slot)";
        List<string> wants = [];
        string? group = Group(slot.Mutation, data);
        if (combo.Mutation != null && group != combo.Mutation)
            wants.Add($"needs {Article(combo.Mutation)} {combo.Mutation} mutation (has {group ?? "none"})");
        if (need.Gifted && !slot.Gifted) wants.Add("must be gifted");
        return wants.Count == 0 ? null : bee + " " + string.Join(" and ", wants);
    }

    public static string? Group(string? mutation, GameData data) =>
        mutation == null ? null : data.Mutations.GetValueOrDefault(mutation)?.Group ?? mutation;
    internal static string Article(string word) => "AEIOU".Contains(word[0]) ? "an" : "a";
    private static string Name(string id, GameData data) => (data.Bees.GetValueOrDefault(id)?.Name ?? id).Replace(" Bee", "");
}
