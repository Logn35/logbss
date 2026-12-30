using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.Tests;

public class BloomTests
{
    private static readonly GameData Data = EngineTests.Data;
    private static HiveLayout Hive(string field = "Pine Tree Forest")
    {
        string path = Path.Combine(HoneyTests.Real, PrivateFiles.Dec27);
        var h = File.Exists(path) ? LayoutStore.Load(path) : HoneyTests.Template("Recommended - Blue");
        h.Scenario.Field = field;
        return h;
    }
    private static HiveLayout With(HiveLayout h, string id, double active, double petals = 5)
    {
        h.Buffs[id] = new() { Amount = petals, Uptime = active };
        return h;
    }
    private static double Honey(HiveLayout h) => HoneyAnalysis.Value(Calculator.Calculate(h, Data), "honeyIndex");
    private static string[] Names(string field) => [.. Blooms.In(field, Data).Select(b => b.Name).Order()];

    [Fact]
    public void FieldsListTheirColoursWithSourceAndWithoutWeights()
    {
        Assert.Equal(["Blue"], Names("Pine Tree Forest"));
        Assert.Equal(["Blue", "Cyan", "White"], Names("Bamboo Field"));
        Assert.Equal(["Blue", "Red", "Scarlet"], Names("Mountain Top Field"));
        Assert.Equal(["Blue", "Green", "Red", "White"], Names("Clover Field"));
        Assert.Equal(["Grey", "Red", "Scarlet", "Violet"], Names("Rose Field"));
        Assert.Equal(["Marigold", "Yellow"], Names("Sunflower Field"));
        Assert.Equal("very rare", Data.Blooms["bloom_periwinkle"].In("Stump Field")!.How);
        Assert.Empty(Names("Ant Field"));
        // Every field of the game has at least one colour, every colour has a buff.
        Assert.All(Data.Fields.Keys, f => Assert.NotEmpty(Names(f)));
        Assert.Equal(Data.Buffs.Keys.Where(k => k.StartsWith("bloom_")).Order(), Data.Blooms.Keys.Order());
        Assert.Empty(DataChecks.Validate(Data));
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(EngineTests.Folder, "blooms.json")));
        var meta = file.RootElement.GetProperty("meta");
        Assert.StartsWith("https://bssmeta.org/", meta.GetProperty("src").GetString());
        Assert.Equal(JsonValueKind.Null, meta.GetProperty("weights").ValueKind);
        Assert.False(string.IsNullOrEmpty(meta.GetProperty("conf").GetString()));
    }

    [Fact]
    public void AColourCountsOnlyWhereItGrowsAndKeepsItsNumbers()
    {
        double pine = Honey(Hive()), bamboo = Honey(Hive("Bamboo Field"));
        var h = With(Hive("Bamboo Field"), "bloom_cyan", 0.25, 7);
        double counted = Honey(h);
        Assert.True(counted > bamboo);
        h.Scenario.Field = "Pine Tree Forest";
        Assert.Equal(pine, Honey(h));
        Assert.Contains("Does not grow", Calculator.Calculate(h, Data).BuffStates["bloom_cyan"].Note);
        Assert.Equal((true, 7, 0.25), (h.Buffs["bloom_cyan"].On, h.Buffs["bloom_cyan"].Amount, h.Buffs["bloom_cyan"].Uptime));
        h.Scenario.Field = "Bamboo Field";
        Assert.Equal(counted, Honey(h));
    }

    [Fact]
    public void NothingIsAssumedAndThePartOfTheHourAlwaysCounts()
    {
        foreach (string field in Data.Fields.Keys) Assert.Empty(Blooms.Counted(Hive(field), Data));
        double none = Honey(Hive());
        Assert.Equal(none, Honey(With(Hive(), "bloom_blue", 0)));
        Assert.Equal(none, Honey(With(Hive(), "bloom_blue", 1, 0)));
        var h = Hive();
        h.Scenario.TimeAveraged = false; // other buffs then count in full, petals never do
        double full = Honey(h);
        double tenth = Honey(With(h, "bloom_blue", 0.1)), all = Honey(With(h, "bloom_blue", 1));
        Assert.True(tenth > full && all > full && tenth - full < (all - full) / 4);
        var range = Blooms.WhatIf(Hive(), Data, "bloom_blue");
        Assert.Equal(none, range.Without);
        Assert.Equal(Blooms.Shares.Select(s => Honey(With(Hive(), "bloom_blue", s))), range.With);
    }

    [PrivateFact(PrivateFiles.Dec27)]
    public void WarnsAboutCountingTwiceInPineWithTheUsersTuning()
    {
        static bool Warns(HiveLayout h) => Calculator.Calculate(h, Data).Warnings.Any(w => w.StartsWith("Blooms may count twice"));
        Assert.False(Warns(Hive()));
        Assert.False(Warns(With(Hive(), "bloom_blue", 0)));
        Assert.False(Warns(With(Hive(), "bloom_cyan", 0.5))); // does not grow there, so it does not count
        Assert.True(Warns(With(Hive(), "bloom_blue", 0.1)));
        Assert.False(Warns(With(Hive("Stump Field"), "bloom_blue", 0.1)));
    }

    [Fact]
    public void PetalsAreNeverAdvice()
    {
        var hive = With(Hive("Bamboo Field"), "bloom_blue", 0.1);
        string petals(HiveLayout h) => JsonSerializer.Serialize(h.Buffs.Where(b => b.Key.StartsWith("bloom_")));
        var steps = UpgradePlanner.Rank(hive, Hive("Bamboo Field"), Data, []);
        Assert.NotEmpty(steps);
        Assert.All(steps, s => Assert.Equal(petals(hive), petals(s.Layout)));
        Assert.DoesNotContain(steps, s => (s.Name + s.Note).Contains("petal", StringComparison.OrdinalIgnoreCase) || (s.Name + s.Note).Contains("bloom", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Not a target: pollen that converts at once skips the balloons and Honey At Hive, so it costs honey while there is room left.</summary>
    [PrivateFact(PrivateFiles.Dec27)]
    public void InstantPetalsCostHoneyWhileTheBalloonsAreNotFull()
    {
        double Change(double pollen)
        {
            var h = Hive("Sunflower Field");
            h.Scenario.PollenCorrection = pollen;
            double none = Honey(h);
            return Honey(With(h, "bloom_merigold", 1)) / none - 1;
        }
        Assert.True(Change(0.25) < 0);
        Assert.True(Change(100) > 0);
    }
}
