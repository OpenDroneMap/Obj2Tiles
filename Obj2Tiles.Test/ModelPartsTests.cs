using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages;
using Shouldly;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Obj2Tiles.Test;

/// <summary>
/// A large model is cut into parts on disk and tiled a part at a time (<see cref="ModelParts"/>). The tiles must be those of the
/// model tiled whole: the same names, the same surface, with the same colours, texture coordinates and materials, and no
/// gap where two parts meet, at any level of detail.
/// </summary>
public class ModelPartsTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.GetFullPath(Path.Combine("TestOutput", nameof(ModelPartsTests), TestContext.CurrentContext.Test.ID));
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, true);

    private enum Look
    {
        Plain,
        Coloured,
        Materials
    }

    // A wavy surface of side * side quads. With materials it has two, one of them used by faces without texture coordinates.
    private string Surface(Look look, int side = 60, double offset = 0, bool inDegrees = false)
    {
        var obj = new StringBuilder();
        var points = side + 1;
        if (look == Look.Materials)
        {
            File.WriteAllText(Path.Combine(_folder, "my model.mtl"), "newmtl sea green\nKd 0 1 0\nnewmtl plain\nKd 1 0 0\n");
            obj.Append("mtllib \"my model.mtl\"\n");
        }

        for (var i = 0; i < points * points; i++)
        {
            var (x, y) = (i % points, i / points);
            obj.Append(inDegrees
                ? string.Create(CultureInfo.InvariantCulture, $"v {-79.5 + x * 1.1e-5:R} {44.2 + y * 0.9e-5:R} ")
                : string.Create(CultureInfo.InvariantCulture, $"v {offset + x * 1.1} {offset + y * 0.9} "));
            obj.Append(CultureInfo.InvariantCulture, $"{Math.Sin(x * 0.7) * Math.Cos(y * 0.5)}");
            if (look == Look.Coloured)
                obj.Append(CultureInfo.InvariantCulture, $" {x / (double)side} {y / (double)side} 0.25");
            obj.Append('\n');
            if (look == Look.Materials)
                obj.Append(CultureInfo.InvariantCulture, $"vt {x / (double)side} {y / (double)side}\n");
        }

        for (var y = 0; y < side; y++)
        {
            if (look == Look.Materials)
                obj.Append(y % 10 == 9 ? "usemtl plain\n" : "usemtl sea green\n");
            for (var x = 0; x < side; x++)
            {
                var a = y * points + x + 1;
                string Corner(int v) => look == Look.Materials && y % 10 != 9 ? $"{v}/{v}" : $"{v}";
                // Quads, so that the fan is the same too
                obj.Append($"f {Corner(a)} {Corner(a + 1)} {Corner(a + points + 1)} {Corner(a + points)}\n");
            }
        }

        var path = Path.Combine(_folder, "my model.obj");
        File.WriteAllText(path, obj.ToString());
        return path;
    }

    private const int Lods = 3, Divisions = 2;

    private async Task<(Dictionary<string, TileBounds>[] Tiles, string Folder, StagesFacade.PartsResult? Parts)> Tile(string input, bool inParts,
        bool zSplit = false, SplitPointStrategy strategy = SplitPointStrategy.VertexMedian, int partTriangles = 2000,
        StagesFacade.LodPlan? levels = null)
    {
        var plan = levels ?? new StagesFacade.LodPlan(Lods, Divisions, true);
        var lodFolder = Directory.CreateDirectory(Path.Combine(_folder, inParts ? "parts-lods" : "whole-lods")).FullName;
        var tiles = Path.Combine(_folder, inParts ? "parts" : "whole");

        Task<Dictionary<string, TileBounds>[]> Split(string[] files, PartLods? part = null) =>
            StagesFacade.Split(files, tiles, plan.Divisions, zSplit, splitPointStrategy: strategy, isOctree: true, part: part);

        if (!inParts)
        {
            var whole = await StagesFacade.Decimate(input, lodFolder, plan.Lods, lodRatio: plan.Ratio);
            return (await Split(whole.DestFiles), tiles, null);
        }

        var cut = StagesFacade.CutIntoParts(input, lodFolder, plan, zSplit, strategy, false, maxTriangles: 0, partTriangles)!;
        var parts = await StagesFacade.DecimateParts(cut, lodFolder, DecimationMode.Standard, null);
        return (await StagesFacade.SplitParts(parts, plan.Lods, part => Split(part.Files, part), null), tiles, parts);
    }

    private static IEnumerable<MeshFaces> TilesOf(string folder, int lod) =>
        Directory.GetFiles(Path.Combine(folder, $"LOD-{lod}"), "*.obj").Select(MeshFaces.Read);

    // The triangles of a tile, by the values of their corners
    private sealed class MeshFaces
    {
        public readonly List<((double X, double Y, double Z)[] Corners, double[] Values, string Material)> Faces = [];

        public static MeshFaces Read(string path)
        {
            var mesh = new MeshFaces();
            var (v, c, t, material) = (new List<(double, double, double)>(), new List<double[]>(), new List<double[]>(), "");
            foreach (var line in File.ReadLines(path))
            {
                var words = ObjStatement.Tokens(line);
                double[] Numbers(int from) => words.Skip(from).Select(w => double.Parse(w, CultureInfo.InvariantCulture)).ToArray();
                switch (words.FirstOrDefault())
                {
                    case "v":
                        var n = Numbers(1);
                        v.Add((n[0], n[1], n[2]));
                        c.Add(n[3..]);
                        break;
                    case "vt": t.Add(Numbers(1)); break;
                    case "usemtl": material = ObjStatement.Argument(line); break;
                    case "f":
                        var corners = words.Skip(1).Select(w => w.Split('/')).ToArray();
                        mesh.Faces.Add((corners.Select(k => v[int.Parse(k[0]) - 1]).ToArray(),
                            corners.SelectMany(k => c[int.Parse(k[0]) - 1]).ToArray(), material));
                        break;
                }
            }

            return mesh;
        }

        public double Area => Faces.Sum(f => AreaOf(f.Corners));

        public static double AreaOf((double X, double Y, double Z)[] p)
        {
            var (ax, ay, az) = (p[1].X - p[0].X, p[1].Y - p[0].Y, p[1].Z - p[0].Z);
            var (bx, by, bz) = (p[2].X - p[0].X, p[2].Y - p[0].Y, p[2].Z - p[0].Z);
            return Math.Sqrt(Math.Pow(ay * bz - az * by, 2) + Math.Pow(az * bx - ax * bz, 2) + Math.Pow(ax * by - ay * bx, 2)) / 2;
        }
    }

    [TestCase(false, SplitPointStrategy.VertexMedian)]
    [TestCase(true, SplitPointStrategy.VertexMedian)]
    [TestCase(false, SplitPointStrategy.VertexBaricenter)]
    [TestCase(true, SplitPointStrategy.AbsoluteCenter)]
    public async Task TheTilesOfAModelInParts_AreThoseOfTheModel(bool zSplit, SplitPointStrategy strategy)
    {
        var input = Surface(Look.Materials);
        var whole = await Tile(input, false, zSplit, strategy);
        var parts = await Tile(input, true, zSplit, strategy);
        parts.Parts!.Parts.Count.ShouldBeGreaterThan(1);

        var source = TilesOf(whole.Folder, 0).Sum(m => m.Area);
        for (var lod = 0; lod < Lods; lod++)
        {
            // With cuts on Z the cells have few vertices of this small model, and which of them have a tile is chance
            if (!zSplit)
                parts.Tiles[lod].Keys.ShouldBe(whole.Tiles[lod].Keys, ignoreOrder: true, $"LOD-{lod}");

            // A surface that is cut keeps its area: nothing is lost or there twice. A decimated surface has another area, by as
            // much as the decimation of the whole model gives it.
            var (expected, area) = (TilesOf(whole.Folder, lod).Sum(m => m.Area), TilesOf(parts.Folder, lod).Sum(m => m.Area));
            area.ShouldBe(source, Math.Abs(expected - source) + source * (lod == 0 ? 1e-6 : 0.02), $"LOD-{lod}");
        }

        // The area of each material at the finest level
        Dictionary<string, double> ByMaterial(string folder) => TilesOf(folder, 0).SelectMany(m => m.Faces)
            .GroupBy(f => f.Material).ToDictionary(g => g.Key, g => Math.Round(g.Sum(f => MeshFaces.AreaOf(f.Corners)), 3));
        ByMaterial(parts.Folder).ShouldBe(ByMaterial(whole.Folder), ignoreOrder: true);
    }

    // The parts are decimated apart, and a border that moved would leave a gap. An edge of only one triangle lies on the
    // border of the model or on a cut; there, its middle lies on an edge of the other side. The edges themselves need not be
    // the same: each side is cut further at points of its own.
    [Test]
    public async Task TilesMeetWithoutAGap_AtEveryLevel([Values(0, 1, 2)] int lod, [Values] bool inParts, [Values] bool byRatio)
    {
        const int side = 60;
        var (_, folder, _) = await Tile(Surface(Look.Plain, side), inParts,
            levels: byRatio ? new StagesFacade.LodPlan(3, 1, true, 0.25) : null);

        static (double, double, double) Rounded((double X, double Y, double Z) p) =>
            (Math.Round(p.X, 7), Math.Round(p.Y, 7), Math.Round(p.Z, 7));

        var edges = new Dictionary<((double X, double Y, double Z) A, (double X, double Y, double Z) B), int>();
        // A cut through a vertex leaves triangles without an area: they hide no gap
        foreach (var face in TilesOf(folder, lod).SelectMany(m => m.Faces).Where(f => MeshFaces.AreaOf(f.Corners) > 1e-9))
            for (var i = 0; i < 3; i++)
            {
                var (a, b) = (Rounded(face.Corners[i]), Rounded(face.Corners[(i + 1) % 3]));
                var key = a.CompareTo(b) < 0 ? (a, b) : (b, a);
                if (a != b)
                    edges[key] = edges.GetValueOrDefault(key) + 1;
            }

        // A level that is clustered draws the border of the model in, by the size of its triangles at most. No cut of the tiles is
        // as near to it.
        var border = byRatio && lod == 2 ? 3 : 1e-6;
        bool OnBorder((double X, double Y, double Z) p) =>
            p.X < border || p.Y < border || p.X > side * 1.1 - border || p.Y > side * 0.9 - border;

        var single = edges.Where(e => e.Value == 1).Select(e => e.Key).Where(e => !(OnBorder(e.A) && OnBorder(e.B))).ToArray();
        single.Where(e => !single.Any(other => other != e && DistanceOfMiddle(e, other) < 1e-5)).ShouldBeEmpty();

        static double DistanceOfMiddle(((double X, double Y, double Z) A, (double X, double Y, double Z) B) e,
            ((double X, double Y, double Z) A, (double X, double Y, double Z) B) other)
        {
            var (x, y, z) = ((e.A.X + e.B.X) / 2 - other.A.X, (e.A.Y + e.B.Y) / 2 - other.A.Y, (e.A.Z + e.B.Z) / 2 - other.A.Z);
            var (dx, dy, dz) = (other.B.X - other.A.X, other.B.Y - other.A.Y, other.B.Z - other.A.Z);
            var t = Math.Clamp((x * dx + y * dy + z * dz) / (dx * dx + dy * dy + dz * dz), 0, 1);
            return Math.Sqrt(Math.Pow(x - t * dx, 2) + Math.Pow(y - t * dy, 2) + Math.Pow(z - t * dz, 2));
        }
    }

    // With a ratio each level has a quarter of the triangles of the one before it, in a quarter of the tiles. The coarse levels have
    // fewer cuts than the model has parts, so they are made of several parts.
    [TestCase(false, 0.25)]
    [TestCase(true, 0.125)]
    public async Task TheLevelsOfARatio_HaveTilesOfTheSameSize(bool zSplit, double ratio)
    {
        var plan = new StagesFacade.LodPlan(3, 1, true, ratio);
        var (tiles, folder, parts) = await Tile(Surface(Look.Materials, 200), true, zSplit, partTriangles: 4000, levels: plan);

        parts!.Parts.ShouldContain(p => p.FirstLod == 2, "the coarsest level is made of all parts together");

        var triangles = Enumerable.Range(0, plan.Lods).Select(lod => TilesOf(folder, lod).Sum(m => m.Faces.Count)).ToArray();
        var area = TilesOf(folder, 0).Sum(m => m.Area);
        for (var lod = 1; lod < plan.Lods; lod++)
        {
            // The cuts of the tiles and the borders of the parts, which stay, add to it on a model as small as this one
            triangles[lod].ShouldBeLessThan(triangles[lod - 1] / 2, $"LOD-{lod}");
            // The triangles of the coarsest level are as large as the waves of the surface, which it cannot follow
            TilesOf(folder, lod).Sum(m => m.Area).ShouldBe(area, area * 0.2, $"LOD-{lod}");

            // Each tile is under one of the level before it
            foreach (var tile in tiles[lod - 1].Keys)
                tiles[lod].Keys.Count(coarser => tile.StartsWith(coarser + "-", StringComparison.Ordinal)).ShouldBe(1, tile);
        }
    }

    [TestCase(4, null, ExpectedResult = new[] { 0.75f, 0.5f, 0.25f })]
    [TestCase(4, 0.25, ExpectedResult = new[] { 0.25f, 0.0625f, 0.015625f })]
    [TestCase(1, 0.25, ExpectedResult = new float[0])]
    public float[] TheShareOfTrianglesOfEachLevel(int lods, double? ratio) => StagesFacade.LodQualities(lods, ratio);

    // The texture of a coarse tile is scaled to the size of a tile, whatever the shape of its charts: these strips are as long as
    // the texture, and each length rounds to pixels in its own way.
    [Test]
    public async Task TheAtlasOfATile_HasTheSizeOfATile([Values(997, 1021, 1024, 1500, 2048)] int width, [Values] bool upright)
    {
        using (var image = new Image<Rgba32>(width, width, new Rgba32(90, 120, 60)))
            await image.SaveAsPngAsync(Path.Combine(_folder, "strips.png"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "strips.mtl"), "newmtl strips\nmap_Kd strips.png\n");

        var obj = new StringBuilder("mtllib strips.mtl\nusemtl strips\n");
        for (var i = 0; i < 9; i++)
        {
            foreach (var (x, y) in ((double, double)[])[(0, 0), (1, 0), (1, 0.013), (0, 0.013)])
            {
                obj.Append(CultureInfo.InvariantCulture, $"v {x * 10} {i + y * 10} 0\n");
                obj.Append(upright
                    ? string.Create(CultureInfo.InvariantCulture, $"vt {i * 0.1 + y} {x}\n")
                    : string.Create(CultureInfo.InvariantCulture, $"vt {x} {i * 0.1 + y}\n"));
            }

            string Corner(int c) => $"{i * 4 + c}/{i * 4 + c}";
            obj.Append($"f {Corner(1)} {Corner(2)} {Corner(3)} {Corner(4)}\n");
        }

        var input = Path.Combine(_folder, "strips.obj");
        await File.WriteAllTextAsync(input, obj.ToString());

        foreach (var size in (int[])[64, 256, 512])
        {
            var tiles = Path.Combine(_folder, $"tiles-{size}");
            // Level 1 of 2: a level after the first, with the model as one tile
            await StagesFacade.Split([input], tiles, 0, false, isOctree: true, tileTextureSize: size,
                part: new PartLods(MeshT.DefaultName, [input], 0, 1, 2));

            var atlases = Directory.GetFiles(Path.Combine(tiles, "LOD-1"), "*.jpg");
            atlases.ShouldNotBeEmpty();
            foreach (var atlas in atlases)
                Image.Identify(atlas).Width.ShouldBeLessThanOrEqualTo(size);
        }
    }

    // Triangles with a vertex twice, on a seam of the texture, gave the first triangle of the mesh a vertex of theirs: the cube
    // that a Blender file starts with got a spike that was as long as the model.
    [Test]
    public void ACubeNextToAModel_GetsNoSpikes([Values(DecimationMode.Standard, DecimationMode.Aggressive)] DecimationMode mode,
        [Values] bool isPart, [Values] bool withVerticesTwice)
    {
        var input = Surface(Look.Plain, 40, offset: 100);
        const string cube = """
            v 1 1 -1
            v 1 -1 -1
            v 1 1 1
            v 1 -1 1
            v -1 1 -1
            v -1 -1 -1
            v -1 1 1
            v -1 -1 1
            vt 0.875 0.5
            vt 0.625 0.75
            vt 0.625 0.5
            vt 0.375 1
            vt 0.375 0.75
            vt 0.625 0
            vt 0.375 0.25
            vt 0.375 0
            vt 0.375 0.5
            vt 0.125 0.75
            vt 0.125 0.5
            vt 0.625 0.25
            vt 0.875 0.75
            vt 0.625 1
            f 5/1 3/2 1/3
            f 3/2 8/4 4/5
            f 7/6 6/7 8/8
            f 2/9 8/10 6/11
            f 1/3 4/5 2/9
            f 5/12 2/9 6/7
            f 5/1 7/13 3/2
            f 3/2 7/14 8/4
            f 7/6 5/12 6/7
            f 2/9 4/5 8/10
            f 1/3 3/2 4/5
            f 5/12 1/3 2/9

            """;
        // The surface has two charts of the texture, with a seam in the middle of it
        var quad = 0;
        var obj = new StringBuilder(cube).Append("vt 0.1 0.1\nvt 0.9 0.9\n");
        foreach (var line in File.ReadLines(input))
        {
            if (!line.StartsWith('f'))
            {
                obj.Append(line).Append('\n');
                continue;
            }

            var chart = quad++ % 40 < 20 ? 15 : 16;
            obj.Append("f ").AppendJoin(' ', line.Split(' ').Skip(1).Select(v => $"{int.Parse(v) + 8}/{chart}")).Append('\n');
        }

        for (var y = 1; y < 40 && withVerticesTwice; y++)
        {
            var (a, b) = (8 + y * 41 + 21, 8 + (y + 1) * 41 + 21);
            obj.Append($"f {a}/15 {b}/15 {b}/15\nf {a}/16 {a}/16 {b}/16\nf {a}/15 {a}/15 {a}/15\n");
        }

        File.WriteAllText(input, obj.ToString());

        var levels = new[] { 0.25f, 0.0625f, 0.0156f }.Select((q, i) => new StagesFacade.LodTarget(q, Path.Combine(_folder, $"level{i}.obj"),
            mode, KeepBorders: isPart)).ToList();
        StagesFacade.DecimateInTurn(input, levels, () => { }, minTriangles: 20);

        foreach (var level in levels)
            foreach (var corner in MeshFaces.Read(level.DestFile).Faces.SelectMany(f => f.Corners))
                (Math.Max(Math.Abs(corner.X), Math.Max(Math.Abs(corner.Y), Math.Abs(corner.Z))) < 1.1 || corner is { X: > 99, Y: > 99 })
                    .ShouldBeTrue($"{corner} in {level.DestFile}");
    }

    // The colour of a vertex that a cut makes is between those of the edge, and the large coordinates of a projected model
    // keep their decimals
    [Test]
    public async Task ColoursAndLargeCoordinates_AreKept()
    {
        const double offset = 5_179_735.125;
        var (_, folder, _) = await Tile(Surface(Look.Coloured, offset: offset), true);

        foreach (var face in TilesOf(folder, 0).SelectMany(m => m.Faces))
            for (var i = 0; i < 3; i++)
            {
                face.Values[i * 3].ShouldBe((face.Corners[i].X - offset) / 66, 1e-5);
                face.Values[i * 3 + 1].ShouldBe((face.Corners[i].Y - offset) / 54, 1e-5);
                face.Values[i * 3 + 2].ShouldBe(0.25, 1e-6);
            }
    }

    // The root is the whole model, with its materials, in one mesh
    [Test]
    public async Task TheRoot_IsTheWholeModel()
    {
        var input = Surface(Look.Materials);
        var (_, _, parts) = await Tile(input, true);

        var root = MeshUtils.LoadMesh(parts!.RootFile);
        var whole = MeshUtils.LoadMesh(input);
        root.Bounds.Width.ShouldBe(whole.Bounds.Width, 1e-6);
        root.Bounds.Height.ShouldBe(whole.Bounds.Height, 1e-6);
        MeshFaces.Read(parts.RootFile).Area.ShouldBe(Quads(MeshFaces.Read(input)), 5);
        MeshFaces.Read(parts.RootFile).Faces.Select(f => f.Material).Distinct().ShouldBe(["sea green", "plain"], ignoreOrder: true);

        // The input has quads: both triangles of each
        static double Quads(MeshFaces mesh) => mesh.Faces.Sum(f =>
            MeshFaces.AreaOf(f.Corners[..3]) + MeshFaces.AreaOf([f.Corners[0], f.Corners[2], f.Corners[3]]));
    }

    // The root is limited whatever the decimation can do: each triangle of this surface is loose, or it is a whole one
    [Test]
    public void TheRootOfALargeModel_HasFewTriangles([Values] bool loose)
    {
        var input = Surface(Look.Materials);
        if (loose)
        {
            var faces = MeshFaces.Read(input).Faces;
            var obj = new StringBuilder("mtllib my model.mtl\nusemtl sea green\n");
            // Apart by more than the distance at which the decimation links two vertices
            foreach (var (f, n) in faces.Select((f, n) => (f, n)))
                foreach (var p in f.Corners[..3])
                    obj.Append(CultureInfo.InvariantCulture, $"v {p.X} {p.Y} {p.Z + n % 7 * 1e-3}\nvt {p.X / 66} {p.Y / 54}\n");
            for (var i = 0; i < faces.Count; i++)
                obj.Append($"f {i * 3 + 1}/{i * 3 + 1} {i * 3 + 2}/{i * 3 + 2} {i * 3 + 3}/{i * 3 + 3}\n");
            File.WriteAllText(input, obj.ToString());
        }

        var root = StagesFacade.LimitRoot(input, _folder, maxTriangles: 1000, rootTriangles: 700);

        MeshFaces.Read(root).Faces.Count.ShouldBeInRange(100, 1000);
        var (limited, whole) = (MeshUtils.LoadMesh(root), MeshUtils.LoadMesh(input));
        limited.Bounds.Width.ShouldBe(whole.Bounds.Width, 6);
        limited.Bounds.Height.ShouldBe(whole.Bounds.Height, 6);
        MeshFaces.Read(root).Faces.Select(f => f.Material).ShouldContain("sea green");

        StagesFacade.LimitRoot(input, _folder, maxTriangles: 8000).ShouldBe(input, "a small model is its own root");
    }

    // A longitude, a latitude and a height in metres: slivers, of which the decimation collapsed none
    [Test]
    public async Task AModelInDegrees_IsDecimated()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "lods")).FullName;
        var lods = await StagesFacade.Decimate(Surface(Look.Coloured, inDegrees: true), folder, 4);

        var coarsest = MeshFaces.Read(lods.DestFiles[^1]);
        coarsest.Faces.Count.ShouldBeLessThan(7200 / 3);
        coarsest.Faces.SelectMany(f => f.Corners).ShouldAllBe(p =>
            p.X > -79.5001 && p.X < -79.4992 && p.Y > 44.1999 && p.Y < 44.2007);
    }

    // A face much larger than the cells reaches into cells without a vertex of the model
    [Test]
    public async Task AFaceLargerThanTheCells_IsCutIntoAllOfThem()
    {
        var obj = new StringBuilder(File.ReadAllText(Surface(Look.Plain, 40)));
        var count = 41 * 41;
        obj.Append("v -500 -400 9\nv 500 -400 9\nv 0 700 9\n").Append($"f {count + 1} {count + 2} {count + 3}\n");
        var input = Path.Combine(_folder, "large face.obj");
        File.WriteAllText(input, obj.ToString());

        var whole = await Tile(input, false);
        var parts = await Tile(input, true, partTriangles: 100);

        var expected = TilesOf(whole.Folder, 0).Sum(m => m.Area);
        TilesOf(parts.Folder, 0).Sum(m => m.Area).ShouldBe(expected, expected * 1e-6);
    }

    [Test]
    public void AModelIsTiledWhole_WhenItIsSmall_OrSomeFacesHaveNoMaterial()
    {
        var input = Surface(Look.Materials);
        ModelParts.Open(input, 7200).ShouldBeNull("it has 7200 triangles");
        ModelParts.Open(input, 7199).ShouldNotBeNull().Triangles.ShouldBe(7200);
        ModelParts.Open(input).ShouldBeNull();

        File.WriteAllText(input, File.ReadAllText(input).Replace("vt 0 0\n", "vt 0 0\nf 1 1 1\n"));
        ModelParts.Open(input, 100).ShouldBeNull("a face comes before the first material");
    }

    [TestCase(10_000_000, 3, false, ExpectedResult = 1)]
    [TestCase(50_000_000, 3, false, ExpectedResult = 2)]
    [TestCase(110_000_000, 3, false, ExpectedResult = 3)]
    [TestCase(110_000_000, 2, false, ExpectedResult = 2)]
    [TestCase(50_000_000, 3, true, ExpectedResult = 2)]
    [TestCase(1_000, 3, false, ExpectedResult = 0)]
    public int ThePartsAreCutAlongAsManyLevelsAsTheyNeed(int triangles, int divisions, bool zSplit) =>
        ModelParts.DepthFor(triangles, ModelParts.DefaultPartTriangles, divisions, zSplit);
}
