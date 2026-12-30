using System.Text.Json;

namespace HiveCalc.Core;

internal sealed partial class Calculation
{
    private readonly Dictionary<string, BuffState> byName = new(StringComparer.OrdinalIgnoreCase);


    private void Buffs()
    {
        var choices = new Dictionary<string, BuffChoice>(layout.Buffs, StringComparer.OrdinalIgnoreCase);
        if (choices.GetValueOrDefault("tabby_love") is { On: true, Amount: >= 1000 } &&
            data.Buffs.ContainsKey("tabby_blessing") && result.Bees.Any(b => b.Bee == "Tabby"))
            choices.TryAdd("tabby_blessing", new() { Auto = true });
        // One switch covers all morphs. A gifted Bear adds the two rare ones.
        if (choices.GetValueOrDefault("black_bear_morph") is { On: true, Auto: true })
            foreach (var bear in result.Bees.Where(b => b.Bee == "Bear"))
                foreach (string id in HoneyModel.Morphs(layout.Slots[bear.SlotIndex].Gifted))
                    if (data.Buffs.ContainsKey(id)) choices.TryAdd(id, new() { Auto = true });
        if (data.Buffs.ContainsKey("reindeer_guidance") &&
            result.Bees.Any(b => b.Bee == "Puppy" && layout.Slots[b.SlotIndex].Beequip?.Id == "Reindeer Antlers"))
            choices.TryAdd("reindeer_guidance", new() { Auto = true });
        double clouds = Math.Clamp(layout.Scenario.CloudShare, 0, 1);
        if (clouds > 0)
        {
            bool gifted = result.Bees.Any(b => b.Bee == "Windy" && layout.Slots[b.SlotIndex].Gifted);
            choices.Remove(gifted ? "cloud_boost" : "cloud_boost_gifted");
            choices[gifted ? "cloud_boost_gifted" : "cloud_boost"] = new() { Uptime = clouds };
        }
        if (layout.Stickers.Count > 0) choices.TryAdd("sticker_stack_base", new());
        // The editor needs the modified limits even before a buff has been enabled.
        foreach (var definition in data.Buffs.Values)
            if (definition.ComboModifiers.Length > 0 && !choices.ContainsKey(definition.Id))
                choices[definition.Id] = new BuffChoice { On = false, Amount = 0 };
        choices.Remove("all_drives_bonus"); // A legacy switch cannot disable or grant the derived bonus.
        if (result.Bees.Any(b => b.Bee == "Digital") && HoneyModel.AllDrivesInstalled(layout))
        {
            const string source = "Digital Bee with all 2,000 drives";
            pending.Add(new(new Effect { Stat = "Bee Movespeed", Scope = "bee:Digital", Op = EffectOp.Add, Value = 10 }, source, "Bee"));
            pending.Add(new(new Effect { Stat = "Ability Duplication Chance", Op = EffectOp.Pct, Value = .005 }, source, "Bee"));
        }
        Honeyday.ResolveOverlap(choices);
        var suppressed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, c) in choices)
            if (c.On && c.Amount > 0 && data.Buffs.TryGetValue(id, out var buff) && omit != buff.Name)
                foreach (var other in buff.ExclusiveWith) suppressed[other] = buff.Name;

        foreach (var (id, c) in choices)
        {
            if (!data.Buffs.TryGetValue(id, out var b)) { result.Warnings.Add($"Unknown buff: {id}"); continue; }
            bool auto = c.Auto && HoneyModel.SupportsAuto(id);
            string? reason = !c.On || !auto && c.Amount <= 0 || b.Name == omit ? "Disabled" :
                suppressed.TryGetValue(id, out var other) ? $"Replaced by {other}" : null;
            if (id.EndsWith("_passive")) reason = "Included only from the equipped amulet";
            bool bloom = data.Blooms.TryGetValue(id, out var petals);
            if (petals != null && petals.In(layout.Scenario.Field) == null) reason ??= $"Does not grow in {layout.Scenario.Field}";
            if (id.EndsWith("_drive_bee") && !result.Bees.Any(x => x.Bee == "Digital")) reason = "Requires Digital Bee";
            if (id == "tabby_blessing" && (!choices.TryGetValue("tabby_love", out var love) || !love.On ||
                love.Amount < 1000 || !result.Bees.Any(bee => bee.Bee == "Tabby")))
                reason = "Requires Tabby Bee and 1000 Tabby Love";
            if (reason == null && !layout.Allows(b)) result.Warnings.Add($"{b.Name} is on but requires {Equipped.Needs(b, data)}.");

            bool colorBoost = b.Name is "Blue Boost" or "Red Boost" or "White Boost";
            double extra = result.Value($"Max {b.Name} Stacks") + (colorBoost ? result.Value("Max Color Boost Stacks") : 0);
            double? max = b.MaxStacks + extra;
            double? seconds = b.DurationSec * result.Value(b.Name + " Duration") * (colorBoost ? result.Value("Color Boost Duration") : 1);
            if (b.Name is "Pollen Mark" or "Honey Mark") seconds *= result.Value("Mark Duration");
            double lo = 0;
            if (b.Inputs.ValueKind == JsonValueKind.Object)
            {
                if (b.Inputs.TryGetProperty("slider", out var slider)) { lo = slider[0].GetDouble(); max = slider[1].GetDouble(); }
                if (b.Inputs.TryGetProperty("select", out var select)) max = select.GetArrayLength() - 1;
            }
            double amount = Math.Clamp(c.Amount, lo, max ?? double.MaxValue);
            bool useUptime = layout.Scenario.TimeAveraged || bloom || clouds > 0 && id is "cloud_boost" or "cloud_boost_gifted";
            double uptime = !auto && useUptime ? Math.Clamp(c.Uptime, 0, 1) : 1;
            if (uptime == 0) reason = "0% uptime";
            var state = new BuffState(reason == null, amount, max, seconds, uptime, reason) { Auto = auto };
            byName[b.Name] = result.BuffStates[id] = state;
            if (id == "x2_convert_speed") continue; // Hive throughput only, outside the displayed Convert Rate.
            if (!layout.Buffs.ContainsKey(id) && !c.On) continue;
            if (id == "tabby_love" && data.Bees.GetValueOrDefault("Tabby")?.Passives.Any(p => p.Name == "Tabby Love") == true)
                continue; // Exact holder bonuses are supplied by the passive, not the duplicate summary row.
            if (b.Effects.Length == 0 && state.Active && b.Description != null) result.Procs.Add((b.Name, b.Description));
            foreach (var e in b.Effects)
            {
                string stat = e.Stat.Replace("{Field}", layout.Scenario.Field);
                if (id == "honey_mark" && stat == "Convert Rate") stat = "Field Convert Rate";
                if (stat == "Bee Gather Amount") stat = "Gather Amount";
                double v = e.Value;
                try
                {
                    if (e.Formula != null)
                    {
                        v = BuffFormula.Evaluate(e.Formula, amount);
                        if (id.EndsWith("_nectar")) v = Math.Round(v, 3, MidpointRounding.AwayFromZero);
                    }
                    if (e.Tiers is { Length: > 0 }) v = e.Tiers[Math.Clamp((int)amount - 1, 0, e.Tiers.Length - 1)];
                }
                catch (FormatException ex) { result.Warnings.Add($"{b.Name}: {ex.Message}"); continue; }
                pending.Add(new(e with { Stat = stat, Value = v }, b.Name, "Buff", Reason: reason, Buff: id));
            }
        }
        if (result.BuffStates.TryGetValue("sticker_stack_base", out var stack))
            foreach (string name in layout.Stickers.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!data.Stickers.TryGetValue(name, out var sticker)) { result.Warnings.Add($"Unknown sticker: {name}"); continue; }
                foreach (var e in sticker.Effects)
                    pending.Add(new(e, $"Sticker: {name}", "Sticker", Reason: stack.Note, Buff: "sticker_stack_base"));
            }
    }

    private BuffState? Condition(string name)
    {
        if (byName.TryGetValue(name, out var state) || result.BuffStates.TryGetValue(name, out state)) return state;
        if (name == "Bear Morph") return HoneyModel.AnyMorph(result.BuffStates);
        return null;
    }

    private void Apply(Pending p)
    {
        if (p.Source == omit) return;
        var e = p.Effect;
        string? reason = p.Reason;
        string? cond = e.StackOf ?? e.Cond;
        var state = p.Buff != null ? result.BuffStates[p.Buff] : null;
        double amount = state?.Amount ?? 1, uptime = state?.Uptime ?? 1;
        if (state is { Auto: true, Active: false }) reason ??= state.Note;
        if (state is { Auto: true } && e.PerStack) uptime = 1; // amount already includes zero-stack time
        if (cond == "Color Boost (Red, Blue or White)")
        {
            foreach (string color in StatRules.Colors)
                Apply(p with { Effect = e with { Cond = color + " Boost" } });
            return;
        }
        if (cond != null)
        {
            if (cond == "converting from Balloons") e = e with { Stat = "Balloon Convert Amount" };
            else if (cond == "gifted Tabby Bee")
            {
                if (!result.Bees.Any(b => b.Bee == "Tabby" && layout.Slots[b.SlotIndex].Gifted)) reason ??= "Requires gifted Tabby Bee";
            }
            else if (cond.Contains("field", StringComparison.OrdinalIgnoreCase) && Condition(cond) == null)
            {
                var field = layout.Scenario.Field;
                var text = cond.ToLowerInvariant().TrimEnd('s');
                if (text.StartsWith("in ")) text = text[3..];
                if (text != field.ToLowerInvariant() && text != StatRules.FieldColor(field, data).ToLowerInvariant() + " field")
                    reason ??= $"Only {cond}";
            }
            else if (cond is not ("honey converted at the hive by this bee" or "added to the base 10%" or "fighting mobs"))
            {
                state = Condition(cond);
                if (state?.Active != true) reason ??= $"Requires {cond}";
                amount = state?.Amount ?? 1;
                if (state?.Auto != true || !e.PerStack) uptime *= state?.Uptime ?? 1;
            }
        }
        double v = state?.Auto == true && p.Buff == "pop_star_aura" && e.Formula != null
            ? BuffFormula.Evaluate(e.Formula, amount) : e.Value;
        if (e.Min.HasValue && e.Max.HasValue && e.Formula == null && e.Tiers == null && p.Kind == "Passive")
            v = e.Min.Value + (e.Max.Value - e.Min.Value) * Math.Clamp(amount / (state?.MaxStacks ?? 1), 0, 1);
        double neutral = e.Op == EffectOp.Mul ? 1 : 0;
        if (e.PerStack)
        {
            if (state?.MaxStacks == null && e.MaxStacks.HasValue) amount = Math.Min(amount, e.MaxStacks.Value);
            if (p.Buff == "field_boost" && !layout.Scenario.FieldBoostIncludesBase) amount = Math.Max(0, amount - 1);
            v = neutral + (v - neutral) * amount;
        }
        v = neutral + (v - neutral) * uptime;
        string? note = reason ?? (state?.Auto == true ? state.Note : uptime < 1 ? $"Uptime {uptime:P1}" : cond);
        var c = new Contribution(p.Source, p.Kind, e.Op, v, reason == null, note);
        if (e.Scope is "player" or "hive" or "")
        {
            StatRules.Add(StatRules.Get(result.Stats, e.Stat), c);
            return;
        }
        bool found = false;
        foreach (var target in result.Bees)
        {
            var bee = data.Bees[target.Bee];
            if (!(e.Scope == "bee" && p.Holder == target.SlotIndex || e.Scope == "bee:" + bee.Id ||
                e.Scope == "rarity:" + bee.Rarity || e.Scope == "color:" + bee.Color)) continue;
            found = true;
            if (!target.Contributions.TryGetValue(e.Stat, out var list)) target.Contributions[e.Stat] = list = [];
            list.Add(c);
        }
        if (e.Scope != "bee")
        {
            string name = e.Stat.StartsWith(e.Scope.Split(':').Last() + " Bee ") ? e.Stat : $"{e.Stat} ({e.Scope})";
            var total = StatRules.Get(result.Stats, name);
            StatRules.Add(total, found ? c : c with { Active = false, Note = "No matching bee" });
        }
    }
}
