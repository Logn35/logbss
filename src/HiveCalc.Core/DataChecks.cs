namespace HiveCalc.Core;

public static class DataChecks
{
    public static IReadOnlySet<string> KnownStats { get; } = ReadNames();
    private static HashSet<string> ReadNames()
    {
        using var reader = new StreamReader(typeof(GameData).Assembly.GetManifestResourceStream("HiveCalc.Core.StatNames.txt")!);
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    public static List<string> Validate(GameData data)
    {
        var errors = new List<string>(data.LoadProblems);
        void Stat(string id, string name, double? min = null, double? max = null)
        {
            if (!KnownStats.Contains(name)) errors.Add($"{id}: unknown stat '{name}'.");
            if (min > max) errors.Add($"{id}: {name} minimum {min} exceeds maximum {max}.");
        }
        void Check(string id, IEnumerable<Effect> effects)
        {
            foreach (var e in effects)
            {
                Stat(id, e.Stat, e.Min, e.Max);
                if (!Enum.IsDefined(e.Op)) errors.Add($"{id}: invalid operation for {e.Stat}.");
            }
        }
        foreach (var b in data.Bees.Values)
            Check(b.Id, b.GiftedEffects.Concat(b.Passives.SelectMany(p => p.Effects)));
        foreach (var m in data.Mutations.Values)
        {
            foreach (var level in new[] { 1, 25 })
            {
                var range = m.Range(level);
                Stat(m.Id, m.Stat, range.Min, range.Max);
            }
        }
        foreach (var q in data.Beequips.Values)
        {
            foreach (var problem in BeequipBudget.Calculate(BeequipBudget.GoodRoll(q), q).Problems)
                errors.Add($"{q.Id} good roll: {problem}");
            foreach (var s in q.Stats.Where(s => !s.Token)) Stat(q.Id, s.Stat, s.BaseMin, s.BaseMax);
            foreach (var duplicate in q.Stats.GroupBy(s => s.Key).Where(g => g.Count() > 1))
                errors.Add($"{q.Id}: duplicate beequip stat {duplicate.Key}.");
        }
        foreach (var c in data.Combos.Values)
        {
            Check(c.Code, c.Effects);
            foreach (var s in c.Slots)
                if (!data.Bees.ContainsKey(s.Bee)) errors.Add($"{c.Code}: unknown bee '{s.Bee}'.");
            if (c.Mutation != null && !data.Mutations.Values.Any(m => m.Group == c.Mutation))
                errors.Add($"{c.Code}: unknown mutation group {c.Mutation}.");
            if (!ComboFinder.Placements(c).Any()) errors.Add($"{c.Code}: no valid placement.");
        }
        foreach (var g in data.Gear.Values) Check(g.Id, g.Effects);
        foreach (var a in data.Amulets.Values)
        {
            Check(a.Id, a.Guaranteed.Concat(a.Pool));
            if (a.RollCount.Min > a.RollCount.Max || a.PassiveCount.Min > a.PassiveCount.Max)
                errors.Add($"{a.Id}: invalid roll or passive count.");
            foreach (var e in a.Pool.Where(e => a.Groups.All(g => g.Group != e.Group))) errors.Add($"{a.Id}: {e.Stat} is in no roll group.");
            foreach (string stat in a.UnconfirmedStats.Where(s => a.Pool.All(e => e.Stat != s))) errors.Add($"{a.Id}: unconfirmed stat '{stat}' is not in its pool.");
        }
        foreach (var p in data.StarPassives.Values) Check(p.Name, p.Permanent.Concat(p.Active));
        foreach (var b in data.Buffs.Values)
        {
            Check(b.Id, b.Effects);
            foreach (string id in b.RequiresGear.Where(id => !data.Gear.ContainsKey(id))) errors.Add($"{b.Id}: needs unknown gear '{id}'.");
            if (b.RequiresPassive != null && !data.StarPassives.ContainsKey(b.RequiresPassive)) errors.Add($"{b.Id}: needs unknown passive '{b.RequiresPassive}'.");
            foreach (var e in b.Effects.Where(e => e.Formula != null))
            {
                try { BuffFormula.Evaluate(e.Formula!, 1); }
                catch (FormatException ex) { errors.Add($"{b.Id}: {ex.Message}"); }
            }
        }
        foreach (var b in data.Blooms.Values)
        {
            if (!data.Buffs.ContainsKey(b.Buff)) errors.Add($"{b.Buff}: bloom without a buff.");
            if (b.Fields.Length == 0) errors.Add($"{b.Buff}: grows nowhere.");
            foreach (var f in b.Fields)
            {
                if (!data.Fields.ContainsKey(f.Field) && f.Field != "Hub Field") errors.Add($"{b.Buff}: unknown field '{f.Field}'.");
                if (!BloomDef.Kinds.Contains(f.How)) errors.Add($"{b.Buff}: unknown frequency '{f.How}'.");
            }
            foreach (var f in b.Fields.GroupBy(f => f.Field).Where(g => g.Count() > 1)) errors.Add($"{b.Buff}: {f.Key} is listed twice.");
        }
        foreach (string id in data.Buffs.Keys.Where(id => id.StartsWith("bloom_") && !data.Blooms.ContainsKey(id))) errors.Add($"{id}: no fields in blooms.json.");
        foreach (var s in data.Stickers.Values) Check(s.Name, s.Effects);
        foreach (var t in data.Tokens.Values)
            if (t.Use <= 0 || t.Try < 0 || t.Success is <= 0 or > 1 || t.Lifespan < 0)
                errors.Add($"{t.Name}: invalid token timing.");
        foreach (var f in data.Fields.Values.Where(f => f.Colour != null && !StatRules.Colors.Contains(f.Colour))) errors.Add($"{f.Name}: colour must be Blue, Red or White.");
        foreach (var f in data.Fields.Values)
        {
            if (f.FlowerCount <= 0) errors.Add($"{f.Name}: missing flower count.");
            // Row 73 in PineCheese's sheet accounts for 99.83165% of Cactus Field.
            double sum = f.Red + f.White + f.Blue;
            bool published = f.Name == "Cactus Field" && Math.Abs(sum - 0.99831649822) < 1e-8;
            if (!published && Math.Abs(sum - 1) > 1e-6 || Math.Min(f.Red, Math.Min(f.White, f.Blue)) < 0)
                errors.Add($"{f.Name}: invalid flower shares.");
        }
        errors.AddRange(HoneyModel.CoverageProblems(data));
        return errors;
    }
}
