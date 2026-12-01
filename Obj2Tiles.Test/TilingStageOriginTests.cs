using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages;
using Shouldly;
using SilentWave.Obj2Gltf;

namespace Obj2Tiles.Test;

/// <summary>
/// StagesFacade.Tile with tiles and bounds written by the test: the origin is taken from the union of the bounds
/// of every level of detail, and the root tile and the tiles share it and the options of the caller.
/// </summary>
public class TilingStageOriginTests
{
    private const string TestOutputPath = "TestOutput";

    // A triangle 10 units wide at X 20000, the content of a tile of any level.
    private const string Tile = "v 20000 100 0\nv 20010 100 0\nv 20000 110 0\nf 1 2 3\n";

    [SetUp]
    public void Setup() => Directory.CreateDirectory(TestOutputPath);

    private static Box3 Bounds(double minX, double maxX) => new(minX, 100, 0, maxX, 110, 0.5);

    private static Dictionary<string, TileBounds> OneTile(Box3 box) => new() { ["a"] = new TileBounds(box, 1, 1, 1) };

    /// <summary>Tiles "a" of two levels and the whole-model mesh of the root, tiled with the given bounds per level.</summary>
    private static (string Dest, string Log) Run(string name, Box3 lod0, Box3 lod1, GltfConverterOptions? options = null)
    {
        var folder = Path.Combine(TestOutputPath, name);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);

        var source = Path.Combine(folder, "split");
        foreach (var lod in new[] { "LOD-0", "LOD-1" })
        {
            Directory.CreateDirectory(Path.Combine(source, lod));
            File.WriteAllText(Path.Combine(source, lod, "a.obj"), Tile);
        }

        var rootObj = Path.Combine(folder, "root.obj");
        File.WriteAllText(rootObj, Tile);

        var dest = Path.Combine(folder, "tiles");
        Directory.CreateDirectory(dest);

        var log = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(log);
        try
        {
            StagesFacade.Tile(source, dest, 2, 10, [OneTile(lod0), OneTile(lod1)], localMode: true,
                rootSourceObj: rootObj, gltfOptions: options);
        }
        finally
        {
            Console.SetOut(previous);
        }

        return (dest, log.ToString());
    }

    private static IEnumerable<string> Tiles(string dest) =>
        new[] { "root.b3dm", "LOD-0/a.b3dm", "LOD-1/a.b3dm" }.Select(f => Path.Combine(dest, f));

    [Test]
    public void Tile_BoundsOfEveryLevelAreTheUnion_TheCoarseLevelCanKeepTheOriginAtZero()
    {
        // The finest level alone has its centre (20005) far above its size (10), so it would be shifted. The
        // coarse level reaches the zero point: with the union the centre (20005) is below the size (40010).
        var (dest, log) = Run(nameof(Tile_BoundsOfEveryLevelAreTheUnion_TheCoarseLevelCanKeepTheOriginAtZero),
            Bounds(20000, 20010), Bounds(0, 40010));

        log.ShouldNotContain("relative to the origin");
        foreach (var tile in Tiles(dest))
            GltfContent.FromFile(tile).MeshNodeTranslations.ShouldAllBe(t => t == null, tile);
    }

    [Test]
    public void Tile_BoundsOfEveryLevelAreTheUnion_TheCoarseLevelCanMoveTheCentre()
    {
        // The finest level alone is at 20005 with size 10. The coarse level is at 20000 to 30010: the union has
        // the centre 25005 and the size 10010, and the origin is the floor of that.
        var (dest, log) = Run(nameof(Tile_BoundsOfEveryLevelAreTheUnion_TheCoarseLevelCanMoveTheCentre),
            Bounds(20000, 20010), Bounds(20000, 30010));

        log.ShouldContain("origin 25005 0 0");
        foreach (var tile in Tiles(dest))
            GltfContent.FromFile(tile).MeshNodeTranslations.ShouldAllBe(t => t!.SequenceEqual(new[] { 25005d, 0d, 0d }), tile);
    }

    [Test]
    public void Tile_RootTileAndTilesOfEveryLevelShareTheOriginAndThePositions()
    {
        var (dest, log) = Run(nameof(Tile_RootTileAndTilesOfEveryLevelShareTheOriginAndThePositions),
            Bounds(20000, 20010), Bounds(20000, 20010));

        log.Split('\n').Count(l => l.Contains("relative to the origin")).ShouldBe(1);

        foreach (var tile in Tiles(dest))
        {
            var content = GltfContent.FromFile(tile);

            content.MeshNodeTranslations.ShouldAllBe(t => t!.SequenceEqual(new[] { 20005d, 0d, 0d }), tile);
            content.StoredPositions(content.MeshNodes[0]).Select(p => p[0]).Order().ToArray().ShouldBe(new[] { -5f, -5f, 5f }, tile);
        }
    }

    [Test]
    public void Tile_OptionsOfTheCaller_AreKeptAndTheInstanceIsNotChanged()
    {
        var options = new GltfConverterOptions { UnlitMaterials = true };

        var (dest, _) = Run(nameof(Tile_OptionsOfTheCaller_AreKeptAndTheInstanceIsNotChanged),
            Bounds(20000, 20010), Bounds(20000, 20010), options);

        options.PositionOrigin.IsZero.ShouldBeTrue();
        options.UnlitMaterials.ShouldBeTrue();

        foreach (var tile in Tiles(dest))
        {
            var content = GltfContent.FromFile(tile);

            content.MeshNodeTranslations.ShouldAllBe(t => t != null, tile);
            content.Json["extensionsUsed"]!.Select(e => e.Value<string>()).ShouldContain("KHR_materials_unlit", tile);
        }
    }

    [Test]
    public void Tile_ZeroOrigin_LeavesTheOptionsOfTheCallerAndTheNodesAlone()
    {
        var options = new GltfConverterOptions { UnlitMaterials = true };

        var (dest, log) = Run(nameof(Tile_ZeroOrigin_LeavesTheOptionsOfTheCallerAndTheNodesAlone),
            new Box3(-5, 100, 0, 5, 110, 0.5), new Box3(-5, 100, 0, 5, 110, 0.5), options);

        log.ShouldNotContain("relative to the origin");
        foreach (var tile in Tiles(dest))
            GltfContent.FromFile(tile).Json.ToString().ShouldNotContain("translation");
    }
}
