using System.Globalization;
using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

/// <summary>Another colour, another game version, another Windows language.</summary>
public class OtherPlayersTests
{
    private static HiveLayout Red()
    {
        var hive = new HiveLayout { BeequipLimit = 11, Scenario = new() { TimeAveraged = true, Field = "Rose Field", GatherMinutes = 10, PollinationFactor = .7 } };
        string[] bees = ["Precise", "Spicy", "Fire", "Brave", "Rage", "Rascal", "Demo", "Vicious"];
        bees = [.. bees.Where(Data.Bees.ContainsKey)];
        foreach (string item in new[] { "elite-barrel", "porcelain-port-o-hive", "demon-mask", "tide-popper", "dark-scythe" })
            if (Data.Gear.TryGetValue(item, out var def)) hive.Gear[def.Slot] = item;
        Assert.True(hive.Gear.Count > 1);
        for (int i = 0; i < 50; i++) hive.Slots[i] = new() { Bee = bees[i % (bees.Length - 1)], Level = 12, Gifted = i % 3 == 0 };
        return hive;
    }

    [Fact]
    public void TheNoteAppearsForOtherHivesAndFieldsOnly()
    {
        var blue = Template("Recommended - Blue");
        Assert.True(Tuning.Checked(blue, Data));
        Assert.Empty(Tuning.Warning(blue, Data));

        Assert.True(Tuning.Checked(new(), Data)); // nothing to say about an empty hive
        blue.Scenario.Field = "Rose Field";
        Assert.False(Tuning.Checked(blue, Data));
        Assert.Equal("Not verified in Rose Field.", Tuning.Warning(blue, Data));
        Assert.False(Tuning.Checked(Red(), Data));
        var red = Red();
        Assert.Equal(Tuning.Default, Tuning.Basis(red.Scenario));
        red.Scenario.PollenCorrection = 1.234;
        Assert.Equal(("Manual calibration for Rose Field.", false), (Tuning.Basis(red.Scenario), Tuning.Checked(red, Data)));
        Assert.NotEmpty(Tuning.Warning(red, Data));
        red.Scenario.UndoAdjustment();
        red.Scenario.Field = "Pine Tree Forest";
        Assert.Equal(Tuning.NotChecked, Tuning.Warning(red, Data));
    }

    [PrivateFact(PrivateFiles.Mine)]
    public void ThePlayersCalibratedHiveIsRecognised() =>
        Assert.True(Tuning.Checked(LayoutStore.Load(Path.Combine(Real, PrivateFiles.Mine)), Data));

    [Fact]
    public void ARedHiveCalculates()
    {
        var result = Calculator.Calculate(Red(), Data);
        Assert.True(Metric(result, "honeyIndex") > 0);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("converge"));
    }

    [Fact]
    public void UnknownIdsAreKeptSaidAndCountNothing()
    {
        var known = Template("Recommended - Blue");
        known.Slots[0] = new();
        known.Gear.Remove("mask");
        var hive = LayoutStore.Clone(known);
        hive.Slots[0] = new() { Bee = "Quantum", Level = 20, Gifted = true, Mutation = "Teleport", MutationValue = 3, Beequip = new() { Id = "Time Machine", Potential = 5, Values = new() { ["Pollen:Pct"] = 9 } } };
        hive.Gear["mask"] = "quantum-mask";
        hive.Gear["jetpack"] = "mark-two";
        hive.Buffs["quantum_boost"] = new() { Amount = 10 };
        hive.Amulets["quasar"] = new() { Id = "Quasar Amulet", Stats = [new() { Stat = "Pollen", Op = EffectOp.Pct, Value = 5 }], Passives = ["Warp"] };
        hive.Stickers.Add("future-sticker");
        hive.Scenario.Field = known.Scenario.Field;
        hive.AllowedCombos = [.. Data.Combos.Keys, "HC999"];
        known.AllowedCombos = [.. Data.Combos.Keys];

        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".hive.json");
        try
        {
            LayoutStore.Save(path, hive);
            var again = LayoutStore.Load(path);
            Assert.Equal(JsonSerializer.Serialize(hive), JsonSerializer.Serialize(again));
            var result = Calculator.Calculate(again, Data);
            Assert.Equal(Metric(Calculator.Calculate(known, Data), "honeyIndex"), Metric(result, "honeyIndex"), 6);
            foreach (string id in new[] { "Quantum", "quantum-mask", "quantum_boost", "Quasar" }) Assert.Contains(result.Warnings, w => w.Contains(id));

            // None of the tools may crash on them.
            ComboReasons.Inactive(again, Data);
            HoneyAnalysis.WhatMattersMost(again, Data, "honeyIndex");
            HoneyAnalysis.ComboGains(again, Data);
            Assert.NotEmpty(UpgradePlanner.Rank(again, Template("Recommended - Blue"), Data, [new(again.Slots[0].Beequip!, "Real")]));
            UpgradePlanner.Rank(Template("Recommended - Blue"), again, Data, []);
            BeeTest.Run(again, Data, 0);
            Honeyday.Compare(again, Data);
            Honeyday.BestSwaps(again, Data, HoneydayBonus.Weekend);
            Assert.StartsWith("Unknown", Assert.Throws<ArgumentException>(() => HiveOptimizer.Optimize(again, Data, new() { Iterations = 10, Restarts = 1 })).Message);
            ComboArranger.Arrange(again, Data, ["HC388"], []);
            Assert.Equal(JsonSerializer.Serialize(hive), JsonSerializer.Serialize(again));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AnUnknownItemStaysInMyBeequips()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            List<OwnedBeequip> items = [new(new() { Id = "Time Machine", OwnedId = "a", Values = new() { ["Pollen:Pct"] = 9 } }, "Average"), .. SomeBeequips().Take(2)];
            OwnedBeequip.Save(path, items, Data);
            Assert.Equal(JsonSerializer.Serialize(items), JsonSerializer.Serialize(OwnedBeequip.Load(path, Data)));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Real files from three stages of the format, before Token Links, reports and Honeyday had their own settings.</summary>
    [PrivateTheory("older/scan.hive.json", "older/recommended.hive.json", "older/optimized.hive.json")]
    [InlineData("scan")]
    [InlineData("recommended")]
    [InlineData("optimized")]
    public void OlderFilesKeepLoadingAfterTheRefit(string name)
    {
        var hive = LayoutStore.Load(Path.Combine(Real, "older", name + ".hive.json"));
        Assert.Equal(1, hive.FormatVersion);
        Assert.Null(hive.Unfilled);
        double honey = Metric(Calculator.Calculate(hive, Data), "honeyIndex");
        Assert.True(double.IsFinite(honey) && honey > 0);
        Assert.Equal(honey, Metric(Calculator.Calculate(LayoutStore.Clone(hive), Data), "honeyIndex"));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    public void FilesAndResultsDoNotDependOnTheWindowsLanguage(string language)
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hive " + Guid.NewGuid())).FullName;
        (byte[][] Files, string Results) Run()
        {
            foreach (string old in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.Delete(old);
            var data = GameData.Load(EngineTests.Folder);
            Assert.Empty(data.LoadProblems);
            Assert.Empty(DataChecks.Validate(data));
            var results = new List<object>();
            foreach (string source in Hives().Concat(Directory.Exists(Path.Combine(Real, "older"))
                ? Directory.GetFiles(Path.Combine(Real, "older"), "scan.hive.json") : []))
            {
                var hive = LayoutStore.Load(source);
                string path = Path.Combine(folder, Path.GetFileName(source));
                LayoutStore.Save(path, hive);
                var r = Calculator.Calculate(LayoutStore.Load(path), data);
                results.Add(r.Metrics.Select(m => $"{m.Id} {BitConverter.DoubleToUInt64Bits(m.Value)}"));
                results.Add(r.Stats.Values.Select(s => $"{s.Stat} {BitConverter.DoubleToUInt64Bits(s.Total)}"));
                results.Add(r.Combos.Select(c => c.Code));
                foreach (var report in ReportStore.LoadBeside(source)) results.Add(ReportComparison.Conditions(hive, report));
            }
            var library = new ReportLibrary(Path.Combine(folder, "reports"));
            library.Use(new(new(2026, 12, 27, 8, 30, 0), "İıI şişe", Path.Combine(folder, "ıI.hive.json")));
            Assert.Equal(new DateTime(2026, 12, 27, 8, 30, 0), new ReportLibrary(library.Folder).Mine!.From);
            Assert.Equal("2026-12-27_0800", ReportStore.IdOf(new(2026, 12, 27, 8, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 27, 8, 0, 0), ReportStore.HourOf("2026-12-27_0800"));
            return ([.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllBytes)], JsonSerializer.Serialize(results));
        }
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var plain = Run();
            CultureInfo.CurrentCulture = new(language, false);
            var local = Run();
            Assert.Equal(plain.Files, local.Files);
            Assert.Equal(plain.Results, local.Results);
        }
        finally { CultureInfo.CurrentCulture = before; Directory.Delete(folder, true); }
    }

    [Fact]
    public void ABrokenDataFileIsNamedWithItsLine()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hive data " + Guid.NewGuid())).FullName;
        try
        {
            foreach (string file in Directory.GetFiles(EngineTests.Folder, "*.json")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            void Write(string file, string text) => File.WriteAllText(Path.Combine(folder, file), text);
            Write("fields.json", "[\n  { \"name\": \"New Field\", \"red\": 1, \"white\": 0, \"blue\": 0, \"flowerCount\": 700, \"colour\": \"Red\" },\n  {\n    \"name\": \"Bad Field\",\n    \"red\": \"much\"\n  }\n]");
            Write("mutations.json", "[\n\n  oops\n]");
            Write("version.json", "{ \"gameDate\": \"2027-01-02\", \"dataVersion\": \"2027-01-03\" }");
            var data = GameData.Load(folder);
            Assert.Contains(data.LoadProblems, p => p.StartsWith("fields.json, line 5: "));
            Assert.Contains(data.LoadProblems, p => p.StartsWith("mutations.json, line 3: "));
            Assert.Equal(("2027-01-02", "2027-01-03"), (data.GameDate, data.DataVersion));

            // A field that only the data knows. Its colour decides which field pollen counts.
            var hive = Red();
            hive.Scenario.Field = "New Field";
            double without = Metric(Calculator.Calculate(hive, data), "capacity");
            hive.Custom.Add(new() { Stat = "Red Field Capacity", Op = EffectOp.Pct, Value = 1 });
            Assert.True(Metric(Calculator.Calculate(hive, data), "capacity") > without * 1.5);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A bee, an item, a buff and gear that exist only in the data files.</summary>
    [Fact]
    public void NewThingsNeedNoCode()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hive data " + Guid.NewGuid())).FullName;
        try
        {
            foreach (string file in Directory.GetFiles(EngineTests.Folder, "*.json")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            void Double(string file, string list, string id, string from, string to)
            {
                string path = Path.Combine(folder, file);
                var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
                var rows = (root as System.Text.Json.Nodes.JsonArray ?? root[list]!.AsArray());
                var copy = rows.First(r => (string?)r![id] == from)!.DeepClone();
                copy[id] = to;
                copy["name"] = to;
                rows.Add(copy);
                File.WriteAllText(path, root.ToJsonString());
            }
            Double("bees.json", "bees", "id", "Buoyant", "Quantum");
            Double("beequips.json", "beequips", "id", "Kazoo", "Time Machine");
            Double("gear.json", "masks", "id", "diamond-mask", "quantum-mask");
            Double("buffs.json", "buffs", "id", "oil", "quantum_oil");
            var data = GameData.Load(folder);
            Assert.Empty(data.LoadProblems);
            Assert.DoesNotContain(DataChecks.Validate(data), p => p.Contains("Quantum") || p.Contains("quantum") || p.Contains("Time Machine"));
            var hive = Template("Recommended - Blue");
            hive.Slots[0] = new() { Bee = "Quantum", Level = 20 };
            hive.Gear["mask"] = "quantum-mask";
            hive.Buffs["quantum_oil"] = new() { Amount = 1 };
            var result = Calculator.Calculate(hive, data);
            Assert.DoesNotContain(result.Warnings, w => w.Contains("nknown"));
            Assert.Contains(result.Stats.Values, s => s.Contributions.Any(c => c.Source.Contains("quantum-mask") && c.Active));
        }
        finally { Directory.Delete(folder, true); }
    }
}
