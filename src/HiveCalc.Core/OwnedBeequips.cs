using System.Text.Json;

namespace HiveCalc.Core;

/// <summary>Each copy is independent, even when two items have the same roll.</summary>
public sealed record OwnedBeequip(BeequipChoice Item, string Roll)
{
    public static OwnedBeequip New(BeequipDef def, string roll = "Average")
    {
        var item = BeequipBudget.Preset(def, roll);
        item.OwnedId = Guid.NewGuid().ToString("N");
        return new(item, roll);
    }

    /// <summary>A list of a player who has not added anything yet is empty.</summary>
    public static List<OwnedBeequip> Load(string path,GameData data)
    {
        if (!File.Exists(path)) return [];
        var result = JsonSerializer.Deserialize<List<OwnedBeequip>>(File.ReadAllText(path),GameData.Json)
            ?? throw new InvalidDataException("Empty beequip file.");
        Validate(result,data);
        // Older files assumed rare tokens for copies whose real stats were never typed in.
        foreach (var (item,roll) in result)
            if (roll!="Real")
                foreach (var stat in (data.Beequips.GetValueOrDefault(item.Id)?.Stats ?? []).Where(s=>s.RareToken)) item.Values.Remove(stat.Key);
        return result;
    }

    private static void Validate(IReadOnlyList<OwnedBeequip> items, GameData data)
    {
        var ids = new HashSet<string>();
        foreach (var entry in items)
        {
            if (entry?.Item is not { OwnedId: { Length: >0 } id, Values: not null } q || !ids.Add(id) ||
                string.IsNullOrWhiteSpace(q.Id) ||
                // An item of a newer data version stays in the list as it is.
                data.Beequips.TryGetValue(q.Id,out var def) && !BeequipBudget.Calculate(q,def).Valid ||
                q.Potential is double stars && (stars<0 || stars>5 || stars*2!=Math.Round(stars*2)))
                throw new InvalidDataException("Check each beequip's name, stats, stars and copy number.");
        }
    }
    public static void Save(string path, List<OwnedBeequip> items, GameData data)
    {
        Validate(items,data);
        SafeFile.Write(path,JsonSerializer.SerializeToUtf8Bytes(items,GameData.Json),backup:true);
    }

    // Reserve explicit links before matching older layouts by their exact stats.
    public static Dictionary<int,OwnedBeequip> Worn(HiveLayout hive, IReadOnlyList<OwnedBeequip> items)
    {
        var used=new Dictionary<int,OwnedBeequip>();
        var free=items.ToList();
        foreach(int i in Enumerable.Range(0,hive.SlotCount).OrderBy(i=>hive.Slots[i].Beequip?.OwnedId==null))
        {
            if (hive.Slots[i].Beequip is not {} q) continue;
            var item=free.FirstOrDefault(x=>x.Item.Id==q.Id && (q.OwnedId!=null ? q.OwnedId==x.Item.OwnedId :
                q.Potential==x.Item.Potential && q.Values.Count==x.Item.Values.Count &&
                q.Values.All(kv=>x.Item.Values.TryGetValue(kv.Key,out double value) && kv.Value==value)));
            if (item!=null) {used[i]=item;free.Remove(item);}
        }
        return used;
    }
}
