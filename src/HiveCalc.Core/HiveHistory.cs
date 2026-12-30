using System.Text.Json;

namespace HiveCalc.Core;

/// <summary>Undo and redo as whole hives, so one action is one step however many bees it changed.</summary>
public sealed class HiveHistory
{
    private readonly Stack<(string Hive, string Name)> back = new(), forward = new();
    public string Current { get; private set; } = "";
    public string? UndoName => back.TryPeek(out var step) ? step.Name : null;
    public string? RedoName => forward.TryPeek(out var step) ? step.Name : null;

    public static string Write(HiveLayout hive) => JsonSerializer.Serialize(hive);
    public static HiveLayout Read(string hive) => JsonSerializer.Deserialize<HiveLayout>(hive)!;

    public void Reset(HiveLayout hive)
    {
        back.Clear();
        forward.Clear();
        Current = Write(hive);
    }

    /// <summary>False when the hive is still the same. Then there is no step.</summary>
    public bool Commit(HiveLayout hive, Func<HiveLayout, string> name)
    {
        string next = Write(hive);
        if (next == Current) return false;
        back.Push((Current, name(Read(Current))));
        forward.Clear();
        Current = next;
        return true;
    }

    public HiveLayout? Undo() => Move(back, forward);
    public HiveLayout? Redo() => Move(forward, back);
    private HiveLayout? Move(Stack<(string Hive, string Name)> from, Stack<(string, string)> to)
    {
        if (!from.TryPop(out var step)) return null;
        to.Push((Current, step.Name));
        Current = step.Hive;
        return Read(Current);
    }
}

/// <summary>Changes to one or more slots at once.</summary>
public static class HiveEdits
{
    private static IEnumerable<HiveSlot> Bees(HiveLayout hive, IEnumerable<int> slots) => slots.Select(i => hive.Slots[i]).Where(s => s.Bee != null);

    public static void Gift(HiveLayout hive, IEnumerable<int> slots, bool gifted)
    {
        foreach (var s in Bees(hive, slots)) s.Gifted = gifted;
    }
    public static void Level(HiveLayout hive, GameData data, IEnumerable<int> slots, int level)
    {
        foreach (var s in Bees(hive, slots))
        {
            s.Level = level;
            if (s.Mutation != null && data.Mutations.ContainsKey(s.Mutation)) ComboPlaces.SetMutation(s, data, s.Mutation, s.MutationValue);
        }
    }
    /// <summary>Without a value every bee gets the average roll of its level.</summary>
    public static void Mutate(HiveLayout hive, GameData data, IEnumerable<int> slots, string? id, double? value = null)
    {
        foreach (var s in Bees(hive, slots)) { ComboPlaces.SetMutation(s, data, id, value); DropUnfit(s, data); }
    }
    public static void Remove(HiveLayout hive, IEnumerable<int> slots)
    {
        foreach (int i in slots) hive.Slots[i] = new() { Level = hive.Slots[i].Level };
    }
    /// <summary>The new bee keeps the mutation of the slot, and the beequip if it may wear it.</summary>
    public static void Place(HiveLayout hive, GameData data, IEnumerable<int> slots, string bee, bool gifted, int level)
    {
        foreach (int i in slots) hive.Slots[i].Bee = bee;
        Gift(hive, slots, gifted);
        Level(hive, data, slots, level);
        foreach (int i in slots) DropUnfit(hive.Slots[i], data);
    }

    public static void DropUnfit(HiveSlot slot, GameData data)
    {
        // What this version does not know it does not judge.
        if (slot.Beequip is { } item && slot.Bee != null && data.Beequips.TryGetValue(item.Id, out var def) &&
            data.Bees.TryGetValue(slot.Bee, out var bee) && def.Requires.Unmet(bee, slot, data).Any()) slot.Beequip = null;
    }
}
