using System.Numerics;
using HiveCalc.Core;

namespace HiveCalc.Tests;

public class ComboPlacementTests
{
    private static readonly ComboDef Pair = new()
    {
        Code = "pair",
        Slots = [new(1, 1, "A", true), new(3, 1, "B")]
    };

    private static Vector2 Center(int slot) => new(slot % 5, slot / 5 + slot % 5 % 2 * .5f);

    [Fact]
    public void ThePointWithinASlotChoosesTheNearestMiddle()
    {
        var places = ComboFinder.Placements(Pair).ToArray();
        Assert.Equal([20, 22], ComboPlaces.Nearest(places, 22, Center(22) - new Vector2(.2f, 0), Center)!);
        Assert.Equal([22, 24], ComboPlaces.Nearest(places, 22, Center(22) + new Vector2(.2f, 0), Center)!);

        // At a corner, even a point toward the outside picks the nearest shape covering it.
        Assert.Equal([0, 2], ComboPlaces.Nearest(places, 0, Center(0) - new Vector2(.4f, .2f), Center)!);
        Assert.Equal([47, 49], ComboPlaces.Nearest(places, 49, Center(49) + new Vector2(.4f, .2f), Center)!);
        Assert.Equal([21, 23], ComboPlaces.Nearest(places, 21, Center(21) - new Vector2(.4f, 0), Center)!);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(30)]
    [InlineData(47)]
    public void EverySlotUsesTheNearestPlaceThatCoversIt(int count)
    {
        var places = ComboFinder.Placements(Pair, count).ToArray();
        for (int slot = 0; slot < count; slot++)
        {
            var point = Center(slot) + new Vector2(.1f, 0);
            var chosen = ComboPlaces.Nearest(places, slot, point, Center);
            var covering = places.Where(p => p.Contains(slot)).ToArray();
            var expected = (covering.Length > 0 ? covering : places)
                .MinBy(p => Vector2.DistanceSquared(point, (Center(p[0]) + Center(p[1])) / 2));
            Assert.Same(expected, chosen);
            if (chosen != null) Assert.All(chosen, i => Assert.InRange(i, 0, count - 1));
        }
    }

    [Fact]
    public void ACornerTheShapeCannotCoverShowsTheClosestPlace()
    {
        var falling = Pair with { Slots = [new(1, 2, "A"), new(2, 1, "B")] };
        var places = ComboFinder.Placements(falling).ToArray();
        Assert.DoesNotContain(places, p => p.Contains(0));
        var chosen = ComboPlaces.Nearest(places, 0, Center(0), Center);
        Assert.Same(places.MinBy(p => Vector2.DistanceSquared(Center(0), (Center(p[0]) + Center(p[1])) / 2)), chosen);
    }

    [Fact]
    public void AShapeThatDoesNotFitHasNoPlace()
    {
        var tall = Pair with { Slots = [new(1, 1, "A"), new(1, 9, "B")] };
        var places = ComboFinder.Placements(tall, 25).ToArray();
        Assert.Empty(places);
        Assert.Null(ComboPlaces.Nearest(places, 20, Center(20), Center));
    }

    [Fact]
    public void ARefusedPlaceLeavesTheHiveAndHistoryUnchanged()
    {
        var data = new GameData();
        data.Combos.Add(Pair.Code, Pair);
        data.Combos.Add("longer", Pair with { Code = "longer", Slots = [.. Pair.Slots, new(5, 1, "C")] });
        var hive = new HiveLayout();
        hive.Slots[4].Bee = "C";
        var history = new HiveHistory();
        history.Reset(hive);

        Assert.Equal("Blocked by another combo", ComboPlaces.Put(hive, data, Pair, [0, 2], true, 12));
        Assert.Equal(history.Current, HiveHistory.Write(hive));
        Assert.False(history.Commit(hive, _ => "place"));
        Assert.Null(history.Undo());
    }

    [Fact]
    public void APlacedShapeCanBeUndoneInOneStep()
    {
        var data = new GameData();
        data.Combos.Add(Pair.Code, Pair);
        var hive = new HiveLayout();
        var history = new HiveHistory();
        history.Reset(hive);
        var before = history.Current;

        Assert.Null(ComboPlaces.Put(hive, data, Pair, [0, 2], false, 12));
        Assert.True(history.Commit(hive, _ => "place"));
        Assert.Equal("A", hive.Slots[0].Bee);
        Assert.Equal("B", hive.Slots[2].Bee);
        Assert.Equal(before, HiveHistory.Write(history.Undo()!));
        Assert.Null(history.Undo());
    }
}
