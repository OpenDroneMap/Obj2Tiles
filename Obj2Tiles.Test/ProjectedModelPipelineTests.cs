using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Obj2Tiles.Stages.Model;
using Obj2Tiles.Test.Quality;
using Shouldly;

namespace Obj2Tiles.Test;

/// <summary>
/// The whole pipeline, as the CLI runs it, on a small textured model around 1200133.06 8179735.03 47.5: the tiles
/// of a model with projected coordinates keep their precision through a translation on their glTF nodes, and the
/// tiles of a model near the zero point are what they were without it.
/// </summary>
public class ProjectedModelPipelineTests
{
    private const double Tolerance = 0.001;

    // The floor of the centre of the model on x and y; z is near the zero point.
    private static readonly double[] ExpectedTranslation = [1200148, 8179750, 0];

    public sealed record PipelineConfig(string Name, string[] Args, bool ThreeTz = false)
    {
        public override string ToString() => Name;
    }

    private static readonly PipelineConfig[] Configs =
    [
        new("b3dm-flat", ["--local", "--no-octree", "--lods", "3", "--divisions", "2"]),
        new("b3dm-octree", ["--local", "--octree", "--lods", "3", "--divisions", "2"]),
        new("glb-flat", ["--local", "--no-octree", "--glb", "--lods", "2", "--divisions", "1"]),
        new("glb-octree", ["--local", "--octree", "--glb", "--lods", "4", "--divisions", "1"]),
        new("3tz-octree", ["--local", "--octree", "--lods", "3", "--divisions", "2"], ThreeTz: true),
    ];

    private static IEnumerable<TestCaseData> ConfigCases => Configs.Select(c => new TestCaseData(c).SetArgDisplayNames(c.Name));

    private static string ProjectedObj => ProjectedPipeline.GridObj(ProjectedPipeline.X0, ProjectedPipeline.Y0, ProjectedPipeline.Z0);

    private static PipelineRun Run(PipelineConfig c) =>
        ProjectedPipeline.Run("projected-" + c.Name, ProjectedObj, c.Args, threeTz: c.ThreeTz);

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_EveryTileHasSeveralLevelsAndTheRoot(PipelineConfig config)
    {
        var run = Run(config);
        var uris = run.Tiles.Contents.Keys.ToArray();
        var lods = int.Parse(config.Args[Array.IndexOf(config.Args, "--lods") + 1]);

        uris.ShouldContain(u => u.StartsWith("root."));
        for (var lod = 0; lod < lods; lod++)
            uris.Count(u => u.StartsWith($"LOD-{lod}/")).ShouldBeGreaterThan(0, $"LOD-{lod} has no tile");
        uris.Length.ShouldBeGreaterThan(4);
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_PositionPlusTranslationIsThePositionInTheSplitObj(PipelineConfig config)
    {
        var run = Run(config);

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            var obj = ProjectedPipeline.ObjVertices(run.SourceObj(uri));
            var vertices = gltf.VerticesInInputAxes();

            vertices.ShouldNotBeEmpty(uri);
            ProjectedPipeline.MaxDeviation(vertices, obj).ShouldBeLessThanOrEqualTo(Tolerance, uri);
        }
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_StoredPositionsAreRelativeToTheOrigin(PipelineConfig config)
    {
        var run = Run(config);

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            // Relative to the origin the model spans +-16 units; the floats of the input would be 1.2e6 and 8.2e6.
            var stored = gltf.MeshNodes.SelectMany(gltf.StoredPositions).ToList();
            stored.Max(p => Math.Max(Math.Abs(p[0]), Math.Abs(p[1]))).ShouldBeLessThan(40, uri);
        }
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_AllTilesAndTheRootHaveTheSameTranslation(PipelineConfig config)
    {
        var run = Run(config);

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            gltf.MeshNodes.ShouldNotBeEmpty(uri);
            foreach (var translation in gltf.MeshNodeTranslations)
                translation.ShouldBe(ExpectedTranslation, uri);
        }
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_EachPositionIsInTheBoundingVolumeOfItsTile(PipelineConfig config)
    {
        var run = Run(config);
        var checkedTiles = 0;

        foreach (var tile in run.Tiles.Tiles())
        {
            var uri = tile["content"]?["uri"]?.Value<string>();
            var box = tile["boundingVolume"]?["box"]?.Select(v => v.Value<double>()).ToArray();
            if (uri == null || box == null) continue;

            // The tileset has the axes (x, -z, y) of the content: centre and half axes of the box.
            foreach (var v in run.Tiles.Contents[uri].VerticesInInputAxes())
            {
                Math.Abs(v[0] - box[0]).ShouldBeLessThanOrEqualTo(Math.Abs(box[3]) + Tolerance, uri);
                Math.Abs(-v[2] - box[1]).ShouldBeLessThanOrEqualTo(Math.Abs(box[7]) + Tolerance, uri);
                Math.Abs(v[1] - box[2]).ShouldBeLessThanOrEqualTo(Math.Abs(box[11]) + Tolerance, uri);
            }

            checkedTiles++;
        }

        checkedTiles.ShouldBeGreaterThan(4);
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_BoundingVolumesAndRootTransformAreThoseOfTheInput(PipelineConfig config)
    {
        var run = Run(config);
        var box = run.Tiles.Tileset["root"]!["boundingVolume"]!["box"]!.Select(v => v.Value<double>()).ToArray();

        // The box is in the coordinates of the input, not relative to the origin: centre x, -z, y.
        box[0].ShouldBe(ProjectedPipeline.X0 + ProjectedPipeline.Cells / 2.0, 0.1);
        box[2].ShouldBe(ProjectedPipeline.Y0 + ProjectedPipeline.Cells / 2.0, 0.1);
        Math.Abs(box[3]).ShouldBe(ProjectedPipeline.Cells / 2.0, 0.1);
        run.Tiles.RootTransform.ShouldBe(Identity);
    }

    [TestCaseSource(nameof(ConfigCases))]
    public void Tiling_ProjectedModel_LogsTheOriginOnce(PipelineConfig config)
    {
        var lines = Run(config).OriginLines;

        lines.Length.ShouldBe(1);
        lines[0].ShouldContain("origin 1200148 8179750 0,");
    }

    [Test]
    public void Tiling_ProjectedModelWithSeveralDivisionsAndZSplit_KeepsPositionsAndTranslation()
    {
        var run = ProjectedPipeline.Run("projected-zsplit", ProjectedObj,
            ["--local", "--octree", "--zsplit", "--lods", "2", "--divisions", "3"]);

        run.Tiles.Contents.Count.ShouldBeGreaterThan(8);
        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            gltf.MeshNodeTranslations.ShouldAllBe(t => t!.SequenceEqual(ExpectedTranslation));
            ProjectedPipeline.MaxDeviation(gltf.VerticesInInputAxes(), ProjectedPipeline.ObjVertices(run.SourceObj(uri)))
                .ShouldBeLessThanOrEqualTo(Tolerance, uri);
        }
    }

    // ---- a model near the zero point: no origin, the tiles are what they were -------------------------------

    [TestCase("b3dm", new string[0])]
    [TestCase("glb", new[] { "--glb" })]
    public void Tiling_ModelNearTheZeroPoint_HasNoTranslationNoLogLineAndTheFloatParseOfThePositions(string name, string[] extra)
    {
        var run = ProjectedPipeline.Run("near-zero-" + name, ProjectedPipeline.GridObj(100.06, 200.03, 47.5),
            ["--local", "--lods", "2", "--divisions", "1", .. extra]);

        run.OriginLines.ShouldBeEmpty();

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            gltf.MeshNodes.ShouldNotBeEmpty(uri);
            gltf.MeshNodeTranslations.ShouldAllBe(t => t == null, uri);
            gltf.Json.ToString().ShouldNotContain("translation");

            var expected = ProjectedPipeline.ObjVertexTexts(run.SourceObj(uri))
                .Select(t => (Bits(FloatParse(t[0])), Bits(FloatParse(t[1])), Bits(FloatParse(t[2])))).ToHashSet();
            var stored = gltf.MeshNodes.SelectMany(gltf.StoredPositions).Select(p => (Bits(p[0]), Bits(p[1]), Bits(p[2])));

            stored.ShouldAllBe(p => expected.Contains(p), uri);
        }
    }

    // ---- the first vertex of the file is not a vertex of the model --------------------------------------------

    [Test]
    public void Tiling_ProjectedModelWhoseFirstVertexIsTheZeroPointAndUnused_GetsTheOriginOfItsUsedVertices()
    {
        var run = ProjectedPipeline.Run("first-vertex-zero",
            ProjectedPipeline.GridObj(ProjectedPipeline.X0, ProjectedPipeline.Y0, ProjectedPipeline.Z0, textured: false, firstVertex: "v 0 0 0"),
            ["--local", "--lods", "2", "--divisions", "1"], textured: false);

        run.OriginLines.Length.ShouldBe(1);
        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            gltf.MeshNodeTranslations.ShouldAllBe(t => t!.SequenceEqual(ExpectedTranslation), uri);
            ProjectedPipeline.MaxDeviation(gltf.VerticesInInputAxes(), ProjectedPipeline.ObjVertices(run.SourceObj(uri)))
                .ShouldBeLessThanOrEqualTo(Tolerance, uri);
        }
    }

    [TestCase("first-vertex-far", false)]
    [TestCase("stray-triangle", true)]
    public void Tiling_ModelNearTheZeroPointWithAFarVertexOrFace_GivesNoTranslationAndTheFloatParsePositions(string name, bool strayTriangle)
    {
        var obj = ProjectedPipeline.GridObj(10.06, 20.03, 4.5, textured: false,
            firstVertex: strayTriangle ? null : "v 10000000 0 0", strayTriangle: strayTriangle);
        var run = ProjectedPipeline.Run(name, obj, ["--local", "--lods", "2", "--divisions", "1"], textured: false);

        run.OriginLines.ShouldBeEmpty();

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            gltf.MeshNodeTranslations.ShouldAllBe(t => t == null, uri);

            var expected = ProjectedPipeline.ObjVertexTexts(run.SourceObj(uri))
                .Select(t => (Bits(FloatParse(t[0])), Bits(FloatParse(t[1])), Bits(FloatParse(t[2])))).ToHashSet();
            var stored = gltf.MeshNodes.SelectMany(gltf.StoredPositions).Select(p => (Bits(p[0]), Bits(p[1]), Bits(p[2])));

            stored.ShouldAllBe(p => expected.Contains(p), uri);
        }
    }

    // ---- the root transform, as without the feature (the renderer's chain, in doubles) ----------------------------

    public sealed record RootCase(string Name, string[] Args, GpsCoords? Coords)
    {
        public override string ToString() => Name;
    }

    private static readonly RootCase[] RootCases =
    [
        new("local", ["--local"], null),
        new("lat-lon", ["--lat", "48.2", "--lon", "1.7", "--alt", "120"], new GpsCoords(48.2, 1.7, 120, 1, false)),
        new("scale", ["--lat", "48.2", "--lon", "1.7", "--alt", "120", "--scale", "0.3048"], new GpsCoords(48.2, 1.7, 120, 0.3048, false)),
        new("y-up-to-z-up", ["--lat", "48.2", "--lon", "1.7", "--alt", "120", "--y-up-to-z-up"], new GpsCoords(48.2, 1.7, 120, 1, true)),
        new("scale-and-y-up-to-z-up", ["--lat", "48.2", "--lon", "1.7", "--alt", "120", "--scale", "0.3048", "--y-up-to-z-up"],
            new GpsCoords(48.2, 1.7, 120, 0.3048, true)),
    ];

    private static IEnumerable<TestCaseData> RootCaseData => RootCases.Select(c => new TestCaseData(c).SetArgDisplayNames(c.Name));

    private static readonly double[] Identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

    private static PipelineRun RunRoot(RootCase c) =>
        ProjectedPipeline.Run("root-" + c.Name, ProjectedObj, ["--lods", "2", "--divisions", "1", .. c.Args]);

    [TestCaseSource(nameof(RootCaseData))]
    public void Tiling_ProjectedModel_RootTransformIsTheEcefTransformOfTheOptions(RootCase root)
    {
        var expected = root.Coords?.ToEcefTransform() ?? Identity;

        var actual = RunRoot(root).Tiles.RootTransform;

        actual.ShouldNotBeNull();
        for (var i = 0; i < 16; i++)
            actual[i].ShouldBe(expected[i], 1e-9, $"element {i}");
    }

    [TestCaseSource(nameof(RootCaseData))]
    public void Tiling_ProjectedModel_NodeTranslationThenYUpToZUpThenRootTransformGivesThePointOfTheInput(RootCase root)
    {
        var run = RunRoot(root);
        var matrix = root.Coords?.ToEcefTransform() ?? Identity;
        var checkedPoints = 0;

        foreach (var (uri, gltf) in run.Tiles.Contents)
        {
            var index = new VertexIndex(ProjectedPipeline.ObjVertices(run.SourceObj(uri)));

            foreach (var vertex in gltf.VerticesInInputAxes())
            {
                var input = index.Nearest(vertex);
                input.ShouldNotBeNull(uri);

                // What a renderer does: the node translation (already in the vertex), the rotation of a glTF from
                // y-up to z-up (x, y, z) -> (x, -z, y), then the transform of the root.
                var rendered = Transform(matrix, vertex[0], -vertex[2], vertex[1]);
                var expected = Transform(matrix, input[0], -input[2], input[1]);

                for (var axis = 0; axis < 3; axis++)
                    rendered[axis].ShouldBe(expected[axis], Tolerance, $"{uri} axis {axis}");

                checkedPoints++;
            }
        }

        checkedPoints.ShouldBeGreaterThan(1000);
    }

    // The point (x, y, z, 1) times the column-major matrix of a tile transform.
    private static double[] Transform(double[] m, double x, double y, double z) =>
    [
        m[0] * x + m[4] * y + m[8] * z + m[12],
        m[1] * x + m[5] * y + m[9] * z + m[13],
        m[2] * x + m[6] * y + m[10] * z + m[14],
    ];

    // ---- the stages that stop early are not changed ----------------------------------------------------------------

    [TestCase("Decimation")]
    [TestCase("Splitting")]
    public void EarlyStage_ProjectedModel_HasNoOriginLineAndNoShiftInThePositions(string stage)
    {
        using var dataset = QualityDataset.Generated("stage-" + stage, ProjectedObj, "newmtl m\nKd 1 1 1\nmap_Kd texture.png\n",
            ("texture.png", 64, 64));
        var output = Path.Combine(CliHarness.FreshOutputFolder("early-stage-" + stage), "out");

        var run = CliHarness.RunCli(["--stage", stage, "--local", "--lods", "2", "--divisions", "1", dataset.InputObj, output]);

        run.ExitCode.ShouldBe(0, run.Tail);
        run.Stdout.ShouldNotContain("relative to the origin");

        var vertices = Directory.GetFiles(output, "*.obj", SearchOption.AllDirectories)
            .SelectMany(ProjectedPipeline.ObjVertices).ToList();
        vertices.ShouldNotBeEmpty();
        vertices.ShouldAllBe(v => v[0] > ProjectedPipeline.X0 - 0.01 && v[0] < ProjectedPipeline.X0 + ProjectedPipeline.Cells + 0.01 &&
                                  v[1] > ProjectedPipeline.Y0 - 0.01 && v[1] < ProjectedPipeline.Y0 + ProjectedPipeline.Cells + 0.01);
        File.Exists(Path.Combine(output, "tileset.json")).ShouldBeFalse();
    }

    private static float FloatParse(string text) => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
}

/// <summary>The tileset of a projected model through the official 3D Tiles validator (the tile translation is valid glTF).</summary>
[TestFixture]
[Category("QualityGate")]
public class ProjectedModelValidatorTests
{
    [TestCase("b3dm", new string[0])]
    [TestCase("glb", new[] { "--glb" })]
    public void ProjectedModelTileset_PassesTheOfficialValidator(string name, string[] extra)
    {
        var run = ProjectedPipeline.Run("validator-" + name,
            ProjectedPipeline.GridObj(ProjectedPipeline.X0, ProjectedPipeline.Y0, ProjectedPipeline.Z0),
            ["--local", "--lods", "2", "--divisions", "1", .. extra]);

        run.OriginLines.Length.ShouldBe(1);
        CliQualityGateTests.ValidateWithOfficialValidator("projected-" + name, Path.GetDirectoryName(run.Output)!,
            Path.Combine(run.Output, "tileset.json"));
    }
}
