namespace HiveCalc.Core;

internal static class Metrics
{
    public static void Calculate(CalcResult r, HiveLayout layout, GameData data)
    {
        void Add(string id, string name, double value, string format, string group, string explanation) =>
            r.Metrics.Add(new(id, name, value, format, group, explanation));
        double Stat(string name) => r.Value(name);
        var field = FieldDef.Resolve(layout.Scenario, data);
        double colored = StatRules.Colors.Aggregate(1d, (product, c) =>
        {
            // Nominal shares for capacity only. Gathering uses flower counts.
            double share = layout.Scenario.FlowerShares.Count > 0 ? field.Share(c) : Math.Round(field.Share(c), 2);
            return product * (1 + share * (Stat(c + " Field Capacity") - 1));
        });
        double capacity = Stat("Capacity") * colored * Stat(field.Name + " Capacity");
        Add("capacity", "Capacity here", capacity, "number", "Capacity",
            $"Capacity × (product over colours of 1 + nominal share × (colour capacity − 1)) × {field.Name} capacity. Colour factor {colored:G6}.");
        Add("criticalChance", "Critical chance", Math.Clamp(Stat("Critical Chance"), 0, 1), "percent", "Critical", "Player chance, before personal bee effects.");
        Add("criticalPower", "Critical power", Stat("Critical Power"), "multiplier", "Critical", "Player critical hit multiplier.");
        double crit = BeeMath.ExpectedCrit(Stat("Critical Chance"), Stat("Critical Power"), Stat("Super-Crit Chance"), Stat("Super-Crit Power"));
        Add("expectedCrit", "Expected critical multiplier", crit, "multiplier", "Critical",
            "1 + crit chance × (crit power × (1 + super-crit chance × (super-crit power − 1)) − 1).");
        double common = Stat("Pollen") * Stat(field.Name + " Pollen");
        foreach (var color in StatRules.Colors)
        {
            string id = color.ToLowerInvariant();
            double pollen = common * Stat(color + " Pollen");
            Add(id + "Pollen", color + " pollen", pollen, "multiplier", "Pollen", $"Pollen × {field.Name} pollen × {color} pollen, before crit.");
            double ability = pollen * Stat("Bee Ability Pollen");
            Add(id + "Gather", color + " bee gather", pollen * Stat("Bee Gather Pollen"), "multiplier", "Pollen", "Colour result × Bee Gather Pollen, before bee class and crit.");
            Add(id + "Ability", color + " bee ability", ability, "multiplier", "Pollen", "Colour result × Bee Ability Pollen, before bee class and crit.");
            Add(id + "Bubble", color + " bubble", ability * Stat("Bubble Pollen"), "multiplier", "Pollen", "Bee ability result × Bubble Pollen.");
            var bomb = color == "White" ? "Buzz" : color;
            Add(id + "Bomb", color + " bomb", ability * Stat("Bomb Pollen") * Stat(bomb + " Bomb Pollen"), "multiplier", "Pollen",
                $"Bee ability result × Bomb Pollen × {bomb} Bomb Pollen, before raw Bomb Power.");
            double instant = StatRules.Combine(Stat($"Instant {color} Conversion"), Stat($"Instant {field.Name} Conversion"),
                Stat("Instant Conversion"), Stat("Unique Instant Conversion"), Stat($"Unique Instant {color} Conversion"));
            Add(id + "Instant", color + " instant conversion", instant, "percent", "Conversion",
                "Each of colour, field, general and individual unique bonuses converts its share of what remains.");
        }
        double outside = r.Bees.Sum(b => b.Stats["Field Convert Per Second"]);
        double hive = r.Bees.Sum(b => b.Stats["Hive Convert Per Second"]);
        double shimmer = hive > 0 ? r.Bees.Sum(b => b.Stats["Hive Convert Per Second"] * b.Stats["Shimmer"]) / hive : 1;
        Add("fieldConvert", "Field conversion per second", outside, "number", "Conversion", "Sum of rounded field conversion per bee divided by its conversion time.");
        string flight = $"Each bee takes its convert time plus 2 × distance / speed. Distance uses horizontal offsets 7.487, 3.744 or 0, depth 29.203, and slot height 3.818 + 3.52 × row (+1.76 for raised columns). Conversion correction of this layout ×{layout.Scenario.ConversionEfficiency:G5}. Hive speed pass factor {BeeMath.HiveSpeed(r):G5}.";
        Add("hiveConvert", "Bag conversion per second", hive, "number", "Conversion", $"Bag height {layout.Scenario.BagHeight:G6}. {flight}");
        double balloon = r.Bees.Sum(b => b.Stats["Balloon Convert Per Second"]);
        Add("balloonConvert", "Balloon conversion per second", balloon, "number", "Conversion",
            $"Balloon height {layout.Scenario.BalloonHeight:G6} (default approximates 50× blessing). Buoyant converts ×3. {flight}");
        Add("balloonShimmer", "Balloon shimmer", balloon > 0 ? r.Bees.Sum(b => b.Stats["Balloon Convert Per Second"] * b.Stats["Shimmer"]) / balloon : 1,
            "multiplier", "Honey", "Shimmering Honey weighted by each bee's balloon conversion per second.");
        Add("bagSeconds", "Full bag conversion (s)", hive > 0 ? capacity / hive : 0, "number", "Conversion",
            hive > 0 ? "Capacity here divided by bag conversion per second, including flight time." : "Unavailable without converting bees.");
        Add("honeyPerPollen", "Honey per pollen", Stat("Honey Per Pollen"), "multiplier", "Honey", "Honey Per Pollen before conversion bonuses.");
        Add("shimmer", "Bag shimmer", shimmer, "multiplier", "Honey", "Mean Shimmering Honey weighted by each bee's bag conversion per second at the hive.");
        Add("honeyAtHive", "Honey per bag pollen at hive", Stat("Honey Per Pollen") * Stat("Honey At Hive") * shimmer,
            "multiplier", "Honey", "Honey Per Pollen × Honey At Hive × conversion-weighted shimmer.");
        Add("attack", "Total bee attack", r.Bees.Sum(b => b.Stats["Attack"]), "number", "Attack", "Sum of attack per bee before crits.");
        double expected = r.Bees.Sum(b => b.Stats["Attack"] * BeeMath.ExpectedCrit(b.Stats["Critical Chance"], b.Stats["Critical Power"],
            b.Stats["Super-Crit Chance"], b.Stats["Super-Crit Power"], true));
        Add("critAttack", "Expected attack per swarm hit", expected, "number", "Attack",
            "Sum of each bee's attack × expected crit factor, using 33% of extra super-crit power. Assumes all attacks hit.");
    }
}
