using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class StatPageTests
{
    private static HiveLayout Hive() => LayoutStore.Load(Path.Combine(Real, "new hive 28 Dec, stat page.hive.json"));
    private static PageLine Line(string name) => StatPage.Lines.Single(l => l.Name == name);

    // Read from the stat page of the game, research/stats28. Convert Rate is left out until it is known whether x2 Convert Speed is in it.
    [PrivateTheory(PrivateFiles.StatPage)]
    [InlineData("Convert Rate At Hive", 5345), InlineData("Critical Chance", 17), InlineData("Critical Power", 469), InlineData("Super-Crit Chance", 0), InlineData("Super-Crit Power", 200)]
    [InlineData("Bee Ability Rate", 123), InlineData("Ability Token Lifespan", 120), InlineData("Ability Dupe Chance", 1)]
    [InlineData("Pollen", 249), InlineData("White Pollen", 304), InlineData("Red Pollen", 450), InlineData("Blue Pollen", 1253)]
    [InlineData("Tool Pollen", 128), InlineData("Bee Gather Pollen", 286), InlineData("Bee Ability Pollen", 107), InlineData("Bomb Pollen", 100), InlineData("Buzz Bomb Pollen", 100), InlineData("Red Bomb Pollen", 120)]
    [InlineData("Blue Bomb Pollen", 186), InlineData("Bubble Pollen", 210), InlineData("Flame Pollen", 145), InlineData("Lob Pollen", 140)]
    [InlineData("Instant Conversion", 30), InlineData("Instant White Conv", 40), InlineData("Instant Red Conv", 20), InlineData("Instant Blue Conv", 30), InlineData("Instant Bomb Conv", 0), InlineData("Instant Flame Conv", 0)]
    [InlineData("Unique Instant Conv", 20), InlineData("Effective Instant Conv", 44)]
    [InlineData("Honey Per Pollen", 140), InlineData("Honey At Hive", 197), InlineData("Honey From Tokens", 434)]
    [InlineData("Movespeed", 3335), InlineData("Jump Power", 7700), InlineData("Defense", 59), InlineData("Loot Luck", 252), InlineData("Bonus Convert Amount", 12000)]
    [InlineData("Bee Movespeed", 110), InlineData("Bond From Treats", 108), InlineData("Bond From Battle", 100)]
    [InlineData("Bee Attack", 500), InlineData("Red Attack", 400), InlineData("Blue Attack", 500), InlineData("Colorless Attack", 0), InlineData("Attack Multiplier", 110), InlineData("Bee Attack Speed", 100)]
    [InlineData("Goo", 132), InlineData("Goo Conversion", 0), InlineData("Honey Per Goo", 101)]
    [InlineData("Base Capacity", 267350000), InlineData("Capacity Multiplier", 12465), InlineData("White Field Capacity", 113), InlineData("Red Field Capacity", 125), InlineData("Blue Field Capacity", 1068)]
    public void TheHiveShowsWhatTheGameShows(string name, double hundredfold)
    {
        double value = StatPage.Value(Line(name), AtHive.Value)!.Value * 100;
        // The buffs were read a little later than the page, so one point or 1.2 percent may differ.
        Assert.InRange(value, Math.Min(hundredfold - 1, hundredfold * .988), Math.Max(hundredfold + 1, hundredfold * 1.012));
    }
    private static readonly Lazy<CalcResult> AtHive = new(() => Calculator.Calculate(StatPage.WithoutTokens(Hive(), Data), Data));

    [PrivateFact(PrivateFiles.StatPage)]
    public void WithoutTokensOnlyFieldBuffsGo()
    {
        var hive = Hive();
        string before = System.Text.Json.JsonSerializer.Serialize(hive);
        var bare = StatPage.WithoutTokens(hive, Data);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(hive));
        foreach (string id in new[] { "red_boost", "focus", "melody", "inspire", "pollen_mark", "balloon_aura", "pop_star_aura", "mother_bear_morph", "tabby_blessing" }) Assert.False(bare.Buffs[id].On);
        foreach (string id in new[] { "balloon_blessing", "tide_blessing", "bubble_bloat", "tabby_love", "blue_extract", "comforting_nectar", "badge_honey" }) Assert.Equal(hive.Buffs[id].Amount, bare.Buffs[id].Amount);
    }

    [PrivateFact(PrivateFiles.StatPage)]
    public void ThePageHasTheNamesAndNotationOfTheGame()
    {
        Assert.Equal(59, StatPage.Lines.Length);
        Assert.Equal(59, StatPage.Lines.Select(l => l.Key).Distinct().Count());
        Assert.Equal("Conversion Criticals Abilities Pollen By Color Pollen By Source Instant Conversion Honey Player Bees Attack Goo Capacity Hive Totals", string.Join(" ", StatPage.Lines.Select(l => l.Group).Distinct()));
        string Text(string name) => StatPage.Text(Line(name), StatPage.Value(Line(name), AtHive.Value));
        Assert.Equal(("2,673,500", "33.35", "77", "5", "120", "110%", "—"), (Text("Base Capacity"), Text("Movespeed"), Text("Jump Power"), Text("Bee Attack"), Text("Bonus Convert Amount"), Text("Attack Multiplier"), Text("Gather Total")));
        Assert.Equal(.44, StatRules.Combine(.3, .2), 9);
        // Every stat named here is one the calculator knows.
        var known = File.ReadAllLines(Path.Combine(EngineTests.Folder, "..", "src", "HiveCalc.Core", "StatNames.txt")).ToHashSet();
        Assert.Empty(StatPage.Lines.SelectMany(l => l.Stats).Except(known));
    }
}
