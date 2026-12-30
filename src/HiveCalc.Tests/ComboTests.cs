using HiveCalc.Core;

namespace HiveCalc.Tests;

public class ComboTests
{
    private static readonly GameData Data = EngineTests.Data;

    [Theory]
    [InlineData("HC303", 5, 1, 6)]
    [InlineData("HC303", 6, 7, 12)]
    [InlineData("HC304", 0, 1, 6)]
    [InlineData("HC304", 1, 7, 12)]
    [InlineData("HC305", 5, 1, 6, 7)]
    [InlineData("HC305", 6, 7, 12, 8)]
    [InlineData("HC306", 5, 1, 7)]
    [InlineData("HC306", 6, 7, 8)]
    [InlineData("HC307", 0, 1, 2)]
    [InlineData("HC307", 1, 7, 3)]
    [InlineData("HC308", 5, 1, 7)]
    [InlineData("HC308", 6, 7, 8)]
    public void KnownPatternsOnBothParities(string code, params int[] indexes)
    {
        var layout = new HiveLayout();
        var combo = Data.Combos[code];
        for (int i = 0; i < indexes.Length; i++) layout.Slots[indexes[i]].Bee = combo.Slots[i].Bee;
        var active = Assert.Single(ComboFinder.Active(layout, Data));
        Assert.Equal(indexes, active.SlotIndexes);
        Assert.Equal(code, active.Code);
    }

    [Fact]
    public void EveryPlacementPreservesAdjacencyWithoutRotatingOrReflecting()
    {
        int count = 0, both = 0;
        foreach (var c in Data.Combos.Values)
        {
            HashSet<int> parity = [];
            foreach (var p in ComboFinder.Placements(c))
            {
                count++;
                parity.Add(p[0] % 5 % 2);
                for (int i = 0; i < p.Length; i++)
                for (int j = 0; j < i; j++)
                {
                    var a = c.Slots[i];
                    var b = c.Slots[j];
                    int dc = a.Col - b.Col, dr = a.Row - b.Row;
                    bool expected = dc == 0 ? Math.Abs(dr) == 1 :
                        Math.Abs(dc) == 1 && (dr == 0 || dr == (a.Col % 2 == 0 ? -1 : 1));
                    int x = p[i] % 5, x2 = p[j] % 5, y = p[i] / 5, y2 = p[j] / 5;
                    bool adjacent = x == x2 ? Math.Abs(y - y2) == 1 :
                        Math.Abs(x - x2) == 1 && (y == y2 || y2 == y + (x % 2 == 0 ? -1 : 1));
                    Assert.Equal(dc, x - x2);
                    Assert.Equal(expected, adjacent);
                }
            }
            if (parity.Count == 2) both++;
        }
        Assert.Equal(6211, count);
        Assert.Equal(199, both);
    }

    [Fact]
    public void GiftedAndMutationRulesAndMissingExplanation()
    {
        var hive = new HiveLayout();
        var combo = Data.Combos["HC311"];
        var p = ComboFinder.Placements(combo).First();
        foreach (var (j, i) in p.Index()) hive.Slots[i] = new() { Bee = combo.Slots[j].Bee, Gifted = true, Mutation = "Energy" };
        Assert.Contains(ComboFinder.Active(hive, Data), m => m.Code == "HC311");
        hive.Slots[p[1]].Mutation = null;
        hive.Slots[p[1]].Gifted = false;
        var match = Assert.Single(ComboFinder.NearlyComplete(hive, Data), m => m.SlotIndexes.SequenceEqual(p) && m.Code == "HC311");
        Assert.Equal(1, match.Missing);
        var req = Assert.Single(match.Requirements);
        Assert.Contains("Energy", req.Reason);
        Assert.Contains("gifted", req.Reason);
    }

    [Fact]
    public void OptimalDisjointSetAndCustomWeights()
    {
        var data = new GameData();
        var hive = new HiveLayout();
        void Pattern(string code, params int[] slots)
        {
            data.Combos.Add(code, new() { Code = code, Name = code,
                Slots = slots.Select(i => new ComboSlot(1, i + 1, $"B{i}")).ToArray() });
            foreach (int i in slots) hive.Slots[5 * i].Bee = $"B{i}";
        }
        Pattern("large", 1, 2, 3, 4);
        Pattern("lower", 0, 1, 2);
        Pattern("upper", 3, 4, 5);
        var all = ComboFinder.Find(hive, data);
        Assert.Equal(["lower", "upper"], all.Where(m => m.IsActive).Select(m => m.Code));
        var blocked = Assert.Single(all, m => !m.IsActive);
        Assert.Contains("lower", blocked.BlockedBy);
        Assert.Contains("upper", blocked.BlockedBy);
        Assert.Equal("large", Assert.Single(ComboFinder.Active(hive, data, c => c.Code == "large" ? 5 : 1)).Code);
    }

    [Fact]
    public void DuplicateCopiesAndLockedSlots()
    {
        var hive = new HiveLayout();
        foreach (int k in new[] { 0, 25 })
        {
            hive.Slots[k].Bee = "Hasty";
            hive.Slots[k + 5].Bee = "Ninja";
            hive.Slots[k + 10].Bee = "Lion";
        }
        var r = Calculator.Calculate(hive, Data);
        Assert.Single(r.Combos);
        Assert.Single(r.BlockedCombos);
        hive.SlotCount = 25;
        Assert.Empty(Calculator.Calculate(hive, Data).BlockedCombos);
    }

    [Fact]
    public void ArrangerHonorsPinsMovesWholeSlotsAndIsDeterministic()
    {
        var hive = new HiveLayout();
        string[] ids = ["Hasty", "Lion", "Ninja", "Bomber", "Puppy", "Bomber"];
        foreach (var (i, id) in ids.Index()) hive.Slots[i].Bee = id;
        hive.Slots[1].Mutation = "Energy";
        hive.Slots[1].Beequip = new() { Id = "Thumbtack" };
        ArrangeResult Run() => ComboArranger.Arrange(hive, Data, ["HC301", "HC302"], [0], 7);
        var best = Run();
        Assert.Equal(2, best.Score);
        Assert.Equal("Hasty", best.Layout.Slots[0].Bee);
        Assert.Equal("Lion", best.Layout.Slots[10].Bee);
        Assert.Equal("Energy", best.Layout.Slots[10].Mutation);
        Assert.Equal("Thumbtack", best.Layout.Slots[10].Beequip!.Id);
        Assert.Equal(best.Layout.Slots.Select(s => s.Bee), Run().Layout.Slots.Select(s => s.Bee));
        Assert.Equal("Lion", hive.Slots[1].Bee);
        Assert.Throws<OperationCanceledException>(() => ComboArranger.Arrange(hive, Data, ["HC301"], cancellationToken: new(true)));
    }
}
