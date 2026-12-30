using System.Globalization;
using System.Text.Json;

namespace HiveCalc.Core;

public static partial class HoneyModel
{
    private const double BubbleFlowers = 29, GiftedBlueBonus = 0.15, BubbleLevelBonus = 0.05;
    private const double BombFlowers = 13, PlusBombFlowers = 29, BuzzTake = 7, ColorTake = 10;

    private readonly record struct Pollen(double Gather, double Bubbles, double Bombs, double Tool, double Tornado,
        double Abilities, double Instant, double BlueStored, double BlueInstant, double RedGross, double Guaranteed, IReadOnlyDictionary<string, double> ByAbility)
    {
        public double Total => Gather + Bubbles + Bombs + Tool + Tornado + Abilities;
        public double InstantShare => Total > 0 ? Math.Clamp(Instant / Total, 0, 1) : 0;
        /// <summary>Blue part of the pollen that is stored, that is not instantly converted.</summary>
        public double BlueShare => Total - Instant > 0 ? Math.Clamp(BlueStored / (Total - Instant), 0, 1) : 0;
    }

    private static double ToolPerSecond(GearDef? gear, string color)
    {
        if (gear?.Tool is not { ValueKind: JsonValueKind.Object } tool ||
            !tool.TryGetProperty("collects", out var collects) || !collects.TryGetProperty(color.ToLowerInvariant(), out var take) ||
            !tool.TryGetProperty("swingSeconds", out var swing) || swing.GetDouble() <= 0 ||
            !tool.TryGetProperty("patternOrArea", out var pattern) || !pattern.TryGetProperty("patches", out var patches)) return 0;
        double count;
        if (patches.ValueKind == JsonValueKind.Number) count = patches.GetDouble();
        else
        {
            var range = patches.ToString().Split('-');
            if (range.Length != 2 || !double.TryParse(range[0], CultureInfo.InvariantCulture, out double low) ||
                !double.TryParse(range[1], CultureInfo.InvariantCulture, out double high)) return 0;
            count = (low + high) / 2;
        }
        return count * take.GetDouble() / swing.GetDouble();
    }

    private static Pollen Fill(CalcResult r, HiveLayout layout, GameData data, TokenRates rates)
    {
        var field = FieldDef.Resolve(layout.Scenario, data);
        var collector = data.Gear.GetValueOrDefault(layout.Gear.GetValueOrDefault("collector") ?? "");
        int blues = r.Bees.Where(b => data.Bees[b.Bee].Color == "Blue" && layout.Slots[b.SlotIndex].Gifted)
            .Select(b => b.Bee).Distinct().Count();
        double baseBubble = 1 + GiftedBlueBonus * blues;
        double averageLevel = r.Bees.Count > 0 ? r.Bees.Average(b => layout.Slots[b.SlotIndex].Level) : 0;
        var boost = r.BuffStates.GetValueOrDefault("field_boost");
        double gold = r.Value("Gold Bubble Pollen") * (boost is { Active: true } ? Math.Max(1, boost.Amount) : 1);
        double crit = BeeMath.ExpectedCrit(r.Value("Critical Chance"), r.Value("Critical Power"), r.Value("Super-Crit Chance"), r.Value("Super-Crit Power"));
        double general = r.Value("Pollen") * r.Value(field.Name + " Pollen");
        double basicIc = StatRules.Combine(r.Value("Instant Conversion"), r.Value("Unique Instant Conversion"));
        double gather = 0, bombs = 0, bubbles = 0, tool = 0, tornado = 0, abilities = 0, instant = 0, blueStored = 0;
        double blueInstant = 0, redGross = 0, guaranteed = 0;
        double Stored() => gather + bubbles + bombs + tool + tornado + abilities - instant;
        var byAbility = new Dictionary<string, double>();
        // A pulse hops once to every awake bee of its colour and gets stronger with each hop.
        double Hops(string color)
        {
            double awake = r.Bees.Where(b => data.Bees[b.Bee].Color == color).Sum(b => b.Stats["Awake Share"]);
            return awake + PulseGrowth * awake * Math.Max(0, awake - 1) / 2;
        }
        double blueHops = Hops("Blue"), redHops = Hops("Red");
        bool bothPulses = r.Bees.Any(b => b.Bee == "Cobalt") && r.Bees.Any(b => b.Bee == "Crimson");
        double honeyMarks = rates.MarkedFlowers > 0 ? rates.HoneyMarkedFlowers / rates.MarkedFlowers : 0;
        foreach (string color in StatRules.Colors)
        {
            double common = field.Share(color) * general * r.Value(color + " Pollen");
            if (common <= 0) continue;
            double storedBefore = Stored(), instantBefore = instant;
            double colorIc = StatRules.Combine(r.Value($"Instant {field.Name} Conversion"), r.Value($"Instant {color} Conversion"),
                r.Value($"Unique Instant {color} Conversion"));
            double swept = common * r.Value("Tornado Pollen") * TornadoFlowers * rates.Storm.PerFlower *
                rates.Storm.Multiplier * rates.TornadoUptime;
            tornado += swept;
            instant += swept * StatRules.Combine(basicIc, colorIc);
            double swing = common * crit * ToolPerSecond(collector, color) * r.Value("Tool Pollen") * r.Value("Tool Swing Speed");
            tool += swing;
            instant += swing * StatRules.Combine(basicIc, colorIc, r.Value("Instant Tool Conversion"));
            double rawBubble = (color switch { "Blue" => 8, "Red" => 4, _ => 6 }) * BubbleFlowers;
            double burst = (rates.MaskRate + rates.PopRate * PopStarBurst) * rawBubble * r.Value("Bubble Pollen") * common * crit *
                (baseBubble + BubbleLevelBonus * averageLevel);
            bubbles += burst;
            instant += burst * StatRules.Combine(basicIc, colorIc);
            double bombPower = r.Value("Bomb Power");
            double bombIc = StatRules.Combine(r.Value("Instant Bomb Conversion"), r.Value("Unique Instant Bomb Conversion"));

            foreach (var bee in r.Bees)
            {
                var s = bee.Stats;
                double beeCrit = BeeMath.ExpectedCrit(s["Critical Chance"], s["Critical Power"], s["Super-Crit Chance"], s["Super-Crit Power"]);
                double pollen = common * s["Class Pollen"] * beeCrit;
                double gathered = s[color + " Gather"] * s["Gathers Per Second"] * pollen * r.Value("Bee Gather Pollen");
                gather += gathered;
                instant += gathered * StatRules.Combine(colorIc, s["Gather Instant Conversion"], r.Value("Instant Bee Conversion"));
                double Factor(string name) => s.TryGetValue(name, out double personal) ? personal : r.Value(name);
                double ability = pollen * Factor("Bee Ability Pollen");
                if (data.Bees[bee.Bee].Rarity == "Event") ability *= r.Value("Event Bee Ability Pollen");
                double abilityIc = StatRules.Combine(colorIc, s["Instant Conversion"], r.Value("Instant Bee Conversion"),
                    r.Value("Instant Bee Ability Conversion"));
                if (s["Bubbles Per Second"] > 0)
                {
                    double perBubble = rawBubble * Factor("Bubble Pollen") * ability * (baseBubble + BubbleLevelBonus * layout.Slots[bee.SlotIndex].Level);
                    double normal = (s["Bubbles Per Second"] - s["Gold Bubbles Per Second"]) * perBubble;
                    double golden = s["Gold Bubbles Per Second"] * perBubble * gold;
                    bubbles += normal + golden;
                    instant += normal * abilityIc + golden;
                }
                void Bomb(string kind, double raw)
                {
                    double Flowers(string key) => BombFlowers * s.GetValueOrDefault(key + " Bomb Per Second") +
                        PlusBombFlowers * s.GetValueOrDefault(key + " Bomb+ Per Second");
                    double flowers = Flowers(kind), lob = Flowers("Lob " + kind) * r.Value("Lob Pollen");
                    if (flowers + lob == 0) return;
                    double amount = (flowers + lob) * raw * s["Ability Level Multiplier"] * ability * bombPower * Factor("Bomb Pollen") * Factor(kind + " Bomb Pollen");
                    bombs += amount;
                    instant += amount * StatRules.Combine(abilityIc, bombIc, r.Value($"Instant {kind} Bomb Conversion"),
                        r.Value($"Unique Instant {kind} Bomb Conversion"), lob / (flowers + lob) * r.Value("Unique Lob Instant Conversion"));
                }
                Bomb("Buzz", BuzzTake);
                int level = Math.Clamp(layout.Slots[bee.SlotIndex].Level, 1, 25);
                bool gifted = layout.Slots[bee.SlotIndex].Gifted;
                void Ability(string name, double perToken, double extraInstant = 0)
                {
                    if (!s.TryGetValue(name + " Per Second", out double rate) || rate <= 0) return;
                    double amount = rate * perToken * ability;
                    abilities += amount;
                    if (extraInstant == 1) guaranteed += amount;
                    instant += amount * StatRules.Combine(abilityIc, extraInstant);
                    byAbility[name] = byAbility.GetValueOrDefault(name) + amount;
                }
                double sureCrit = gifted ? BeeMath.ExpectedCrit(1, s["Critical Power"], s["Super-Crit Chance"], s["Super-Crit Power"]) / beeCrit : 1;
                Ability("Scratch", ScratchFlowers * (ScratchTake + level) * s.GetValueOrDefault("Scratch Pollen", 1) * sureCrit);
                Ability("Beamstorm", (25 + 2 * level) * BeamstormTake * (gifted && color == "White" ? 3 : 2), gifted ? 1 : 0);
                Ability("Triangulate", TriangleFlowers * (10 + 2 * level));
                Ability("Mark Surge", SurgeTake * (1 + 0.1 * level) * rates.MarkedFlowers, honeyMarks);
                Ability("Fetch", FetchFlowers * FetchTake * (2 + 0.15 * level));
                double pulse = PulseFlowers * PulseTake * (1 + 0.1 * level);
                Ability("Blue Pulse", pulse * (blueHops + (bothPulses ? redHops : 0)));
                Ability("Red Pulse", pulse * (redHops + (bothPulses ? blueHops : 0)));
                // Fuzz balls scale like a Buzz Bomb+ but do not count as bombs.
                double fuzz = s["Ability Level Multiplier"] * bombPower * Factor("Bomb Pollen") * Factor("Buzz Bomb Pollen");
                Ability("Fuzz Ball", PlusBombFlowers * BuzzTake * fuzz, StatRules.Combine(bombIc,
                    r.Value("Instant Buzz Bomb Conversion"), r.Value("Unique Instant Buzz Bomb Conversion")));
                if (color != "White") Bomb(color, ColorTake);
            }
            if (color == "Blue")
            {
                blueStored = Stored() - storedBefore;
                blueInstant = instant - instantBefore;
            }
            if (color == "Red") redGross = Stored() - storedBefore + instant - instantBefore;
        }
        return new(gather, bubbles, bombs, tool, tornado, abilities, instant, blueStored, blueInstant, redGross, guaranteed, byAbility);
    }
}
