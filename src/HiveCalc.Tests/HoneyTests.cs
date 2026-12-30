using HiveCalc.Core;

namespace HiveCalc.Tests;

public class HoneyTests
{
    internal static GameData Data => EngineTests.Data;
    /// <summary>What ships with the program, and hives of a real player that only the checks may use.</summary>
    internal static readonly string Examples = Path.Combine(EngineTests.Folder, "..", "examples"), Real = Path.Combine(AppContext.BaseDirectory, "Layouts");
    internal static string[] Hives() => [.. new[] { Examples, Real }.Where(Directory.Exists).SelectMany(f => Directory.GetFiles(f, "*.hive.json"))
        .Where(p => !Path.GetFileName(p).StartsWith("new hive"))];
    internal static string HiveFile(string prefix) => Hives().Single(p => Path.GetFileName(p).StartsWith(prefix));
    /// <summary>The list of a real player, all with average stats.</summary>
    internal static List<OwnedBeequip> SomeBeequips()
    {
        (string Id, int Count)[] owned = [("Toy Drum", 3), ("Camphor Lip Balm", 2), ("Kazoo", 1), ("Horn Ornament", 2),
            ("Sweatband", 3), ("Poinsettia", 2), ("Paper Angel", 4), ("Whistle", 2), ("Pinecone", 4), ("Bandage", 1),
            ("Bang Snap", 1), ("Beret", 1), ("Elf Cap", 3), ("Autumn Sunhat", 1), ("Candy Ring", 1), ("Snow Tiara", 2),
            ("Snowglobe", 2), ("Charm Bracelet", 1)];
        return [.. owned.SelectMany(x => Enumerable.Range(0, x.Count).Select(_ => OwnedBeequip.New(Data.Beequips[x.Id])))];
    }
    internal static HiveLayout Template(string prefix, int blessing = 55)
    {
        var hive = LayoutStore.Load(HiveFile(prefix));
        hive.Buffs["balloon_blessing"].Amount = blessing;
        return hive;
    }
    internal static double Metric(CalcResult result, string id) => result.Metrics.Single(m => m.Id == id).Value;
    private readonly HiveLayout hive = new();
    private CalcResult Calculate() => Calculator.Calculate(hive, Data);

    [Fact]
    public void LinearTenMinuteLossClampsAndCompounds()
    {
        Assert.Equal(0.9667, HoneyModel.RemainingFraction(0, 10), 10);
        Assert.Equal(0.001, HoneyModel.RemainingFraction(101, 10), 10);
        Assert.Equal(Math.Sqrt(1 - 0.0333 - 0.9657 / 2), HoneyModel.RemainingFraction(50.5, 5), 10);
    }

    [Theory]
    [InlineData("HC451")]
    [InlineData("HC495")]
    public void ReplacingTokensStopsLinksAndUsesOnlyLobCatchRate(string code)
    {
        var combo = Data.Combos[code];
        foreach (var (j, i) in ComboFinder.Placements(combo).First().Index())
            hive.Slots[i] = new() { Bee = combo.Slots[j].Bee, Gifted = true, Level = 20,
                Mutation = "AbilityRate", MutationValue = 1.04 };
        hive.Gear["bag"] = "coconut-canister";
        hive.Buffs["focus"] = new() { Auto = true };
        var missed = Calculate();
        Assert.Contains(missed.Combos, c => c.Code == code);
        Assert.Equal(0, Metric(missed, "tokenLinks"));
        hive.Scenario.LobCollectShare = 0.5;
        var caught = Calculate();
        Assert.True(Metric(caught, "bombRate") > Metric(missed, "bombRate"));
        if (code == "HC451")
        {
            Assert.False(missed.BuffStates["focus"].Active);
            Assert.True(caught.BuffStates["focus"].Active);
            Assert.True(Metric(caught, "tokenLinks") > 0);
        }
        else Assert.Equal(0, Metric(caught, "tokenLinks"));
    }

    [Fact]
    public void RobustUsesTheSameTripsAtThreeFillRates()
    {
        var layout = Template("Recommended - Blue");
        double Hourly(double scale)
        {
            var copy = LayoutStore.Clone(layout);
            copy.Custom.Add(new() { Stat = "Pollen", Op = EffectOp.Mul, Value = scale });
            return Metric(Calculator.Calculate(copy, Data), "honeyIndex");
        }
        double Mean() => Math.Cbrt(Hourly(0.5) * Hourly(1) * Hourly(2));
        double Robust() => Metric(Calculator.Calculate(layout, Data), "robust");
        foreach (double factor in new[] { .5, 1, 15 })
        {
            layout.Scenario.PollinationFactor = factor;
            Assert.Equal(1, Robust() / Mean(), 9);
        }
    }

    [Fact]
    public void RemovingRuleReevaluatesUnchangedBees()
    {
        var layout = Template("Recommended - Blue");
        var gains = HoneyAnalysis.ComboGains(layout, Data);
        var gain = gains.Single(g => g.Group == "HC388");
        Assert.True(gain.Fraction > 0);
        Assert.Equal(5, ComboFinder.Active(layout, Data).Count);
        layout.AllowedCombos = Data.Combos.Keys.Except(["HC388"]).ToHashSet();
        Assert.Equal(Metric(Calculator.Calculate(layout, Data), "honeyIndex"), gain.Before);
        Assert.Equal(5, HoneyAnalysis.ComboGains(Template("Recommended - Blue"), Data).Count);
    }

    [Fact]
    public void GoodRollIsDefaultAndSavedLayoutsHaveReachableStickerBadge()
    {
        foreach (string path in Hives())
        {
            var layout = LayoutStore.Load(path);
            Assert.True(layout.Buffs["badge_sticker_stack"].Amount <= 4);
            foreach (var item in layout.Slots.Select(s => s.Beequip).OfType<BeequipChoice>())
            {
                // Older layouts keep rare tokens that a preset no longer hands out.
                var def = Data.Beequips[item.Id];
                bool mine = Path.GetFileName(path).StartsWith("Recommended - your gear");
                Assert.Equal(BeequipBudget.Preset(def, mine ? "Average" : "Good roll").Values,
                    item.Values.Where(v => mine || !def.Stats.Any(s => s.Key == v.Key && s.RareToken)).ToDictionary());
            }
        }
        var clip = BeequipBudget.GoodRoll(Data.Beequips["Paperclip"]);
        Assert.Equal(0.03, clip.Values["hive:Ability Token Lifespan:Pct"]);
        Assert.Equal(19, BeequipBudget.Calculate(clip, Data.Beequips[clip.Id]).Points);
        Assert.Null(clip.Potential);
    }

    [Fact]
    public void BeesmasTogglesThreeBuffsTogether()
    {
        Assert.False(Beesmas.IsOn(hive));
        Beesmas.Set(hive, true);
        Assert.True(Beesmas.IsOn(hive));
        Assert.Equal(350000 * 1.25, Metric(Calculate(), "capacity"));
        Beesmas.Set(hive, false);
        Assert.Equal(0, Metric(Calculate(), "capacity"));
    }

    /// <summary>Data in which no Surprise Party token appears. Parties add gold balloons and tokens of their own.</summary>
    internal static GameData WithoutParties()
    {
        var data = GameData.Load(EngineTests.Folder);
        data.Tokens["Surprise Party"] = data.Tokens["Surprise Party"] with { Success = 0 };
        return data;
    }

    [Fact]
    public void GoldBalloonsDependOnLevelGiftedAndFieldBoost()
    {
        var data = WithoutParties();
        CalcResult Calculate() => Calculator.Calculate(hive, data);
        hive.Slots[0] = new() { Bee = "Buoyant", Level = 20 };
        hive.Gear["bag"] = "coconut-canister";
        Assert.Equal(0, Metric(Calculate(), "goldBalloonShare"));
        hive.Slots[0].Gifted = true;
        var r = Calculate();
        Assert.Equal(0.15, Metric(r, "goldBalloonShare"), 9);
        // A gold balloon holds twice a blue one. The pollen bonuses reduce the field pollen needed, not the room.
        Assert.Equal(Metric(r, "balloonsPerSecond") / 6 * 1.15 / Metric(r, "balloonGain") + 1d / 480,
            Metric(r, "storageRate") / Metric(r, "capacity"), 10);
        hive.Buffs["field_boost"] = new();
        Assert.Equal(0.3, Metric(Calculate(), "goldBalloonShare"), 9);
        Assert.Contains(Calculate().Warnings, w => w.Contains("Boosted balloon size is still 1"));
        hive.Scenario.BalloonFieldBoostFactor = 1.2;
        hive.Scenario.GoldBalloonSizeFactor = 3;
        Assert.Empty(Calculate().Warnings);
        Assert.True(Metric(Calculate(), "storageRate") > Metric(r, "storageRate") * 1.2);
    }

    [Fact]
    public void PollenGrowsInBalloonsUpToTenInflations()
    {
        Assert.Equal(1, HoneyModel.InflationGain(0, 60, 1.052));
        // Compare the formula with a direct count: pollen arriving in second t meets the inflations still to come.
        foreach (double rate in new[] { 0.05, 0.35, 1.5 })
        {
            double sum = 0, last = Math.Min(60, 10 / rate);
            for (int i = 0; i < 60000; i++) sum += Math.Pow(1.052, rate * Math.Max(0, last - (i + 0.5) / 1000));
            Assert.Equal(sum / 60000, HoneyModel.InflationGain(rate, 60, 1.052), 6);
        }
        hive.Slots[0] = new() { Bee = "Buoyant", Level = 20 };
        hive.Gear["bag"] = "coconut-canister";
        hive.Scenario.Field = "Pine Tree Forest";
        var blue = Calculate();
        double inflation = HoneyModel.InflationGain(Metric(blue, "balloonsPerSecond"), 60, 1.052);
        Assert.InRange(Metric(blue, "balloonGain") / inflation, 1.1, 1.2);
        hive.Scenario.Field = "Rose Field";
        Assert.Equal(1.1 * inflation, Metric(Calculate(), "balloonGain"), 10);
    }

    [Fact]
    public void TabbyBlessingFollowsLoveTokensOnlyAtCap()
    {
        hive.Slots[0] = new() { Bee = "Tabby", Level = 20 };
        hive.Buffs["tabby_love"] = new() { Amount = 999 };
        Assert.False(Calculate().BuffStates.ContainsKey("tabby_blessing"));
        hive.Buffs["tabby_love"].Amount++;
        var r = Calculate();
        var state = r.BuffStates["tabby_blessing"];
        double pickup = 1 - Math.Exp(-LinkCalibration.For(HoneyModel.DefaultLinkShare).PickupPerSecond * 20 / HoneyModel.ReferenceMovespeed * Data.Tokens["Tabby Love"].Lifespan);
        double rate = r.Bees[0].Stats["Awake Share"] * pickup / Data.Tokens["Tabby Love"].Interval(1);
        Assert.Equal(1 - Math.Exp(-60 * rate), state.Uptime, 10);
        Assert.Equal(2 + 0.25 * state.Uptime, r.Stats["Critical Power"].Total, 10);
        Assert.Equal(0, r.Stats["Super-Crit Chance"].Total);
        hive.Slots[0].Gifted = true;
        Assert.Equal(0.01 * Calculate().BuffStates["tabby_blessing"].Uptime, Calculate().Stats["Super-Crit Chance"].Total, 10);
    }

    [Fact]
    public void HoneyMarkOnlySpeedsUpFieldConversion()
    {
        hive.Slots[0].Bee = "Buoyant";
        var before = Calculate();
        hive.Buffs["honey_mark"] = new() { Amount = 2 };
        var after = Calculate();
        Assert.Equal(1.5 * Metric(before, "fieldConvert"), Metric(after, "fieldConvert"));
        foreach (var id in new[] { "hiveConvert", "balloonConvert" })
            Assert.Equal(Metric(before, id), Metric(after, id));
    }

    [Fact]
    public void EverythingStackedUsesAuditedValues()
    {
        hive.Buffs["sticker_stack_max"] = new();
        var r = Calculate();
        Assert.Equal(325000, r.Stats["Capacity"].Flat);
        Assert.Equal(1.75, r.Stats["Convert Rate"].Pct);
    }

    [Fact]
    public void KingBeetleAmuletHasOnlyTheStatsOfTheGame()
    {
        var amulet = Data.Amulets["king_beetle"];
        Assert.Equal([("Convert Rate", 0.25, 1.0)], amulet.Guaranteed.Select(e => (e.Stat, e.Min!.Value, e.Max!.Value)));
        Assert.Equal([(1, 1), (2, 2)], amulet.Groups.Select(g => (g.Group, g.Select)));
        Assert.Equal(["Red Bee Attack", "Blue Bee Attack", "Bee Attack"], amulet.Pool.Where(e => e.Group == 1).Select(e => e.Stat));
        Assert.Equal(["Mushroom", "Blue Flower", "Clover", "Strawberry", "Bamboo"],
            amulet.Pool.Where(e => e.Group == 2).Select(e => e.Stat.Replace(" Field Pollen", "")));
        Assert.All(amulet.Pool, e => Assert.Equal(e.Group == 1 ? (0.0, 1.0) : (0.2, 1.0), (e.Min!.Value, e.Max!.Value)));
        Assert.Equal(8, amulet.Pool.Length);
    }

    [Fact]
    public void WhatMattersMeasuresEachChangeInIsolation()
    {
        var original = Template("Recommended - Blue");
        var before = System.Text.Json.JsonSerializer.Serialize(original);
        var rows = HoneyAnalysis.WhatMattersMost(original, Data);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(original));
        Assert.Equal(11, rows.Count(r => r.Group == "Remove beequip"));
        Assert.Equal(18, rows.Count(r => r.Group == "Replace with Diamond"));
        Assert.True(rows.Zip(rows.Skip(1)).All(pair => pair.First.Delta <= pair.Second.Delta));
        void Check(string name, Action<HiveSlot[]> modify)
        {
            var copy = LayoutStore.Clone(original);
            modify(copy.Slots);
            var row = rows.Single(r => r.Name == name);
            Assert.Equal(Metric(Calculator.Calculate(copy, Data), "honeyIndex"), row.After);
            Assert.Equal(row.After / row.Before - 1, row.Fraction, 10);
        }
        Check("Pinecone", slots =>
        {
            foreach (var s in slots.Where(s => s.Beequip?.Id == "Pinecone")) s.Beequip = null;
        });
        // Another Music has Energy too, but is not part of the combo.
        int[] pop = Calculator.Calculate(original, Data).Combos.Single(c => c.Name == "Hyper Pop").SlotIndexes.ToArray();
        Assert.Equal(3, pop.Length);
        Check("Hyper Pop", slots =>
        {
            foreach (var s in pop.Select(i => slots[i])) (s.Mutation, s.MutationValue) = (null, 0);
        });
        Check("Extra Music and Diamond copies", slots =>
        {
            foreach (string type in new[] { "Music", "Diamond" })
                foreach (var s in slots.Where(s => s.Bee == type).Skip(1)) s.Gifted = false;
        });
        var bear = original.Slots.Single(s => s.Bee == "Bear");
        (bear.Bee, bear.Mutation, bear.MutationValue, bear.Beequip) = ("Diamond", "ConvRateMul", 1.27, null);
        Assert.Equal(Metric(Calculator.Calculate(original, Data), "honeyIndex"),
            rows.Single(r => r.Group == "Replace with Diamond" && r.Name == "Bear").After);
    }

    [Fact]
    public void ExampleKeepsItsFiveCombos()
    {
        var r = Calculator.Calculate(Template("Recommended - Blue"), Data);
        Assert.Equal(["HC309", "HC388", "HC391", "HC463", "HC486"], r.Combos.Select(c => c.Code).Order());
    }

    [Fact]
    public void RemovingAnActiveRuleLetsTheBlockedRuleTakeOver()
    {
        var data = GameData.Load(EngineTests.Folder);
        var layout = Template("Recommended - Blue");
        var rule = data.Combos["HC388"];
        data.Combos["alternate"] = rule with { Code = "alternate" };
        var full = Calculator.Calculate(layout, data);
        Assert.Contains(full.BlockedCombos, c => c.Code == "alternate");
        var gain = HoneyAnalysis.ComboGains(layout, data).Single(g => g.Group == "HC388");
        Assert.Equal(0, gain.Fraction, 10);
    }

    [Fact]
    public void ExtraStorageHelpsOverfillAndMoreBluePollenHelpsUnderfill()
    {
        var layout = Template("Recommended - Blue");
        double Hourly() => Metric(Calculator.Calculate(layout, Data), "honeyIndex");
        double overfilled = Hourly();
        layout.Custom.Add(new() { Stat = "Capacity", Op = EffectOp.Mul, Value = 1.1 });
        Assert.True(Hourly() > overfilled);
        layout.Custom[0].Value = 4;
        Assert.True(Metric(Calculator.Calculate(layout, Data), "fill") < 0.75);
        double underfilled = Hourly();
        layout.Custom.Add(new() { Stat = "Blue Pollen", Op = EffectOp.Mul, Value = 1.1 });
        Assert.True(Hourly() > underfilled);
    }
}
