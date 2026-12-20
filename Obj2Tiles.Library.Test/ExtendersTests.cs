using System.Collections.Generic;
using NUnit.Framework;
using Obj2Tiles.Library.Geometry;
using Shouldly;

namespace Obj2Tiles.Library.Test;

public class ExtendersTests
{
    [Test]
    public void AddIndex_ToADictionary_GivesANewItemTheNextIndexAndAKnownItemItsIndex()
    {
        var dictionary = new Dictionary<string, int>();

        dictionary.AddIndex("c").ShouldBe(0);
        dictionary.AddIndex("a").ShouldBe(1);
        dictionary.AddIndex("c").ShouldBe(0);
        dictionary.AddIndex("b").ShouldBe(2);
        dictionary.Count.ShouldBe(3);
    }

    [TestCase(0.0, -0.0)]
    [TestCase(-0.0, 0.0)]
    public void AddIndex_OfZerosOfBothSigns_GivesThemOneIndexAndKeepsTheFirst(double first, double second)
    {
        var dictionary = new Dictionary<Vertex3, int>();

        dictionary.AddIndex(new Vertex3(first, 1, 2)).ShouldBe(0);
        dictionary.AddIndex(new Vertex3(second, 1, 2)).ShouldBe(0);

        // The sign is written to the file of the tile.
        double.IsNegative(dictionary.InIndexOrder().ShouldHaveSingleItem().X).ShouldBe(double.IsNegative(first));
    }

    [Test]
    public void InIndexOrder_OfADictionaryFilledByAddIndex_HasEachKeyAtItsIndex()
    {
        var dictionary = new Dictionary<string, int>();
        var keys = new[] { "c", "a", "c", "b", "a" };
        foreach (var key in keys)
            dictionary.AddIndex(key);

        dictionary.InIndexOrder().ShouldBe(["c", "a", "b"]);
    }

    [Test]
    public void InIndexOrder_OfADictionaryThatEnumeratesInAnotherOrder_HasEachKeyAtItsIndex()
    {
        // Not the order of the insertion, which a Dictionary enumerates in but does not promise.
        new SortedDictionary<string, int> { ["a"] = 2, ["b"] = 0, ["c"] = 1 }.InIndexOrder().ShouldBe(["b", "c", "a"]);
    }

    [Test]
    public void InIndexOrder_OfAnEmptyDictionary_IsEmpty() =>
        new Dictionary<string, int>().InIndexOrder().ShouldBeEmpty();
}
