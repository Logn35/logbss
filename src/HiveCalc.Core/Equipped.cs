namespace HiveCalc.Core;

/// <summary>Buffs that only work with a certain item or Star Amulet passive, as listed in buffs.json.</summary>
public static class Equipped
{
    public static bool Allows(this HiveLayout h, BuffDef buff) =>
        (buff.RequiresGear.Length == 0 || h.Gear.Values.Intersect(buff.RequiresGear).Any()) &&
        (buff.RequiresPassive == null || h.Amulets.Values.Any(a => a.Passives.Contains(buff.RequiresPassive)));

    /// <summary>Changes gear or amulets and switches off the buffs that worked before and need the removed item.
    /// The replaced entries are new objects, so a layout that shares them stays as it was. Never switches a buff on.</summary>
    /// <returns>The buffs that were switched off.</returns>
    public static List<BuffDef> Swap(HiveLayout h, GameData data, Action change)
    {
        var working = h.Buffs.Where(b => b.Value.On).Select(b => data.Buffs.GetValueOrDefault(b.Key)).OfType<BuffDef>().Where(h.Allows).ToArray();
        change();
        var lost = working.Where(b => !h.Allows(b)).ToList();
        foreach (var b in lost)
        {
            var old = h.Buffs[b.Id];
            h.Buffs[b.Id] = new() { On = false, Auto = old.Auto, Amount = old.Amount, Uptime = old.Uptime };
        }
        return lost;
    }

    /// <summary>Puts on another item. Also switches on the buffs a macro keeps up with it, because the item would look weak without them.</summary>
    public static (List<BuffDef> Lost, BuffDef[] Kept) Wear(HiveLayout h, GameData data, string slot, string id)
    {
        bool changed = h.Gear.GetValueOrDefault(slot) != id;
        var lost = Swap(h, data, () => { if (id == "") h.Gear.Remove(slot); else h.Gear[slot] = id; });
        BuffDef[] kept = !changed ? [] : [.. data.Buffs.Values.Where(b => b.SustainedAmount != null && b.RequiresGear.Contains(id) &&
            h.Buffs.GetValueOrDefault(b.Id) is not { On: true })];
        foreach (var b in kept) h.Buffs[b.Id] = new() { On = true, Amount = b.SustainedAmount!.Value };
        return (lost, kept);
    }

    public static string Needs(BuffDef buff, GameData data) => buff.RequiresPassive is { } passive ? $"a Star Amulet with {passive}" :
        string.Join(" or ", buff.RequiresGear.Select(id => data.Gear.GetValueOrDefault(id)?.Name ?? id));

    /// <summary>What this item does that the result leaves out: buffs that are switched off and effects without a model.</summary>
    public static string[] LeftOut(HiveLayout h, GearDef item, GameData data) =>
    [
        .. data.Buffs.Values.Where(b => b.RequiresGear.Contains(item.Id) && !(h.Buffs.GetValueOrDefault(b.Id) is { On: true } c && (c.Auto || c.Amount > 0)))
            .Select(b => b.Name),
        .. item.Uncounted == null ? Array.Empty<string>() : [item.Uncounted]
    ];
}
