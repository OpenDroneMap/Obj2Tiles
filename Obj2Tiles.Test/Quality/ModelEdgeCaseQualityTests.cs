using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Test.Quality;

/// <summary>
/// Valid OBJ models that exporters (Blender, Assimp) write and that Obj2Tiles must tile whole: parts without
/// texture coordinates next to textured ones, material names with spaces, textures of any size, vertex colours on
/// some objects only, texture coordinates on the last object only, faces before the first usemtl. Each runs
/// with the options of a KTX2 tiling (the --texture-format Ktx2 --ktx2-quality 192 --split-strategy VertexMedian
/// options of DroneDB), through the whole gate (inspector and official validator).
/// </summary>
[TestFixture]
[Category("QualityGate")]
public class ModelEdgeCaseQualityTests
{
    private const int Cells = 20;
    private const int GridTriangles = 2 * Cells * Cells;

    private static string Run(string caseId, QualityDataset dataset, int lods, int divisions, int maxTextureSize = 0)
    {
        var args = new List<string> { "--lods", lods.ToString(CultureInfo.InvariantCulture),
            "--divisions", divisions.ToString(CultureInfo.InvariantCulture), "--local",
            "--texture-format", "Ktx2", "--ktx2-quality", "192", "--split-strategy", "VertexMedian" };
        if (divisions > 0)
            args.Add("--octree");
        if (maxTextureSize > 0)
            args.AddRange(["--max-texture-size", maxTextureSize.ToString(CultureInfo.InvariantCulture)]);

        var expected = new QualityExpectations
        {
            Lods = lods, Divisions = divisions, Octree = divisions > 0, Local = true,
            TextureFormat = QualityTextureFormat.Ktx2, MaxTextureSize = maxTextureSize
        };

        return CliQualityGateTests.RunValidateAndAssert(caseId, dataset, args, expected);
    }

    // The materials of the tiles of a level, without the "-<n>" suffix of the atlases a material is split into.
    private static string[] MaterialsOf(string output, string level) =>
        TilesetInspector.TrianglesByMaterial(output, level).Keys
            .Select(name => Regex.Replace(name, "-[0-9]+$", "")).Distinct().ToArray();

    private static void EveryLevelHasMaterials(string output, int lods, params string[] materials)
    {
        for (var lod = 0; lod < lods; lod++)
            MaterialsOf(output, $"LOD-{lod}").ShouldBe(materials, ignoreOrder: true, $"LOD-{lod}");
    }

    // A textured grid and, beside it, a grid of faces without texture coordinates; both materials have
    // spaces in their names (the second one two in a row).
    private static QualityDataset TexturedAndPlainParts() => QualityDataset.Generated("textured-and-plain",
        new ObjBuilder().Line("mtllib model.mtl")
            .Line("usemtl Body Paint").Grid(0, textured: true)
            .Line("usemtl Paint 1  Carmine").Grid(Cells + 1, textured: false)
            .ToString(),
        "newmtl Body Paint\nKd 1 1 1\nmap_Kd body.png\n\nnewmtl Paint 1  Carmine\nKd 0.6 0.05 0.1\n",
        ("body.png", 64, 64));

    [Test]
    public void FacesWithoutTextureCoordinates_andMaterialNamesWithSpaces_areInTheFinestLevel()
    {
        using var dataset = TexturedAndPlainParts();

        var output = Run("textured-and-plain", dataset, lods: 2, divisions: 0);

        var finest = TilesetInspector.TrianglesByMaterial(output, "LOD-0");
        finest.ShouldBe(new Dictionary<string, int> { ["Body Paint"] = GridTriangles, ["Paint 1  Carmine"] = GridTriangles },
            ignoreOrder: true);
    }

    [Test]
    public void FacesWithoutTextureCoordinates_andMaterialNamesWithSpaces_areInEverySplitTileLevel()
    {
        using var dataset = TexturedAndPlainParts();

        var output = Run("textured-and-plain-octree", dataset, lods: 3, divisions: 1);

        EveryLevelHasMaterials(output, 3, "Body Paint", "Paint 1  Carmine");
    }

    // The inspector checks that every KTX2 image is a whole number of 4x4 blocks.
    [TestCase(250, 250)]
    [TestCase(249, 250)]
    [TestCase(30, 2)]
    public void TextureOfAnySize_isAWholeNumberOfKtx2Blocks(int width, int height)
    {
        using var dataset = QualityDataset.Generated($"texture-{width}x{height}",
            new ObjBuilder().Line("mtllib model.mtl").Line("usemtl t").Grid(0, textured: true).ToString(),
            "newmtl t\nKd 1 1 1\nmap_Kd t.png\n", ("t.png", width, height));

        Run($"texture-{width}x{height}", dataset, lods: 1, divisions: 0);
    }

    // As Blender writes several objects: the first without material, texture coordinates or vertex colours,
    // the second with vertex colours, the third with a material and texture coordinates. The faces before the
    // first usemtl have the default material at every level, not the texture of the last object.
    [TestCase(1, 0)]
    [TestCase(3, 1)]
    public void ObjectsWithDifferentAttributes_areTiled(int lods, int divisions)
    {
        using var dataset = QualityDataset.Generated("mixed-objects",
            new ObjBuilder().Line("mtllib model.mtl")
                .Line("o Plain").Grid(0, textured: false)
                .Line("o Coloured").Grid(Cells + 1, textured: false, coloured: true)
                .Line("o Textured").Line("usemtl t").Grid(2 * (Cells + 1), textured: true)
                .ToString(),
            "newmtl t\nKd 1 1 1\nmap_Kd t.png\n", ("t.png", 64, 64));

        var output = Run($"mixed-objects-{lods}-{divisions}", dataset, lods, divisions);

        EveryLevelHasMaterials(output, lods, "default", "t");
        TilesetInspector.TrianglesByMaterial(output, "LOD-0").Values.Sum().ShouldBeGreaterThanOrEqualTo(3 * GridTriangles);
    }

    // As Blender writes objects without material when only the last one has texture coordinates: there is no
    // texture, so the model is tiled untextured, with every face.
    [Test]
    public void TextureCoordinatesWithoutMaterials_areTiledUntextured()
    {
        using var dataset = QualityDataset.Generated("uvs-without-materials",
            new ObjBuilder().Line("o Plain").Grid(0, textured: false)
                .Line("o Unwrapped").Grid(Cells + 1, textured: true)
                .ToString());

        var output = Run("uvs-without-materials", dataset, lods: 1, divisions: 0);

        TilesetInspector.TrianglesByMaterial(output, "LOD-0").Values.Sum().ShouldBe(2 * GridTriangles);
    }

    // As Blender writes n-gons: faces of six corners, four triangles each. Every vertex of a hexagon is on its
    // border, which the decimation keeps above 20 % quality, so the coarsest level holds every triangle as well.
    [Test]
    public void FacesOfMoreThanFourCorners_areInEveryLevel()
    {
        const int hexagons = 10;
        using var dataset = QualityDataset.Generated("hexagons", new ObjBuilder().Hexagons(hexagons).ToString());

        var output = Run("hexagons", dataset, lods: 2, divisions: 0);

        for (var lod = 0; lod < 2; lod++)
            TilesetInspector.TrianglesByMaterial(output, $"LOD-{lod}").Values.Sum().ShouldBe(4 * hexagons, $"LOD-{lod}");
    }

    // As Blender writes a surface of n-gons: a honeycomb of hexagons that share their corners with their
    // neighbours. The corners inside the honeycomb are not on a border, so the decimation removes triangles,
    // and the coarser level is still a valid tileset.
    [Test]
    public void FacesOfMoreThanFourCorners_thatShareCorners_areDecimated()
    {
        const int columns = 12, rows = 12;
        using var dataset = QualityDataset.Generated("honeycomb", new ObjBuilder().Honeycomb(columns, rows).ToString());

        var output = Run("honeycomb", dataset, lods: 2, divisions: 0);

        TilesetInspector.TrianglesByMaterial(output, "LOD-0").Values.Sum().ShouldBe(4 * columns * rows);
        var coarse = TilesetInspector.TrianglesByMaterial(output, "LOD-1").Values.Sum();
        coarse.ShouldBeGreaterThan(0);
        coarse.ShouldBeLessThan(4 * columns * rows);
    }

    // As an exporter writes a model with a repeated texture: 300 separate quads that each map the whole texture. They
    // cannot be packed in an atlas the size of the texture, and the 128 pixel texture is written once, not 300 times.
    [Test]
    public void SeparateQuadsThatEachMapTheWholeTexture_areTiledWithOneTexture()
    {
        using var dataset = QualityDataset.Generated("repeated-texture",
            new ObjBuilder().Line("mtllib model.mtl").Line("usemtl t").SeparateQuads(300).ToString(),
            "newmtl t\nKd 1 1 1\nmap_Kd t.png\n", ("t.png", 128, 128));

        var output = Run("repeated-texture", dataset, lods: 1, divisions: 1, maxTextureSize: 256);

        // The split cuts the triangles on its planes, so there can be more than the 600 that were written.
        TilesetInspector.TrianglesByMaterial(output, "LOD-0").Values.Sum().ShouldBeGreaterThanOrEqualTo(2 * 300);
    }

    // A quad whose texture coordinates run from 0 to 3, as a floor with a tiled texture: the coordinates stay as
    // written, so the texture repeats three times, whichever tiles the quad is split into.
    [Test]
    public void TextureCoordinatesFromZeroToThree_areKeptThroughTheSplit()
    {
        using var dataset = QualityDataset.Generated("uv-0-to-3",
            new ObjBuilder().Line("mtllib model.mtl").Line("usemtl t").Grid(0, textured: true, uvScale: 3).ToString(),
            "newmtl t\nKd 1 1 1\nmap_Kd t.png\n", ("t.png", 64, 64));

        var output = Run("uv-0-to-3", dataset, lods: 1, divisions: 1);

        var (min, max) = TextureCoordinateRange(output, "LOD-0");
        (max.U - min.U).ShouldBe(3, 0.01);
        (max.V - min.V).ShouldBe(3, 0.01);
    }

    // The smallest and largest texture coordinate (TEXCOORD_0) of the tiles of one folder of a tileset directory.
    private static ((double U, double V) Min, (double U, double V) Max) TextureCoordinateRange(string output, string levelFolder)
    {
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;

        foreach (var file in Directory.GetFiles(Path.Combine(output, levelFolder), "*.b3dm"))
        {
            // The GLB is the part of the b3dm that starts with its magic (after the tables of the b3dm).
            var data = File.ReadAllBytes(file);
            var glb = Enumerable.Range(28, data.Length - 28)
                .First(i => data[i] == 'g' && data[i + 1] == 'l' && data[i + 2] == 'T' && data[i + 3] == 'F');
            var jsonLength = (int)BitConverter.ToUInt32(data, glb + 12);
            var json = JObject.Parse(Encoding.UTF8.GetString(data, glb + 20, jsonLength));
            var binStart = glb + 20 + jsonLength + 8;

            foreach (var primitive in json["meshes"]!.SelectMany(m => m["primitives"]!))
            {
                var accessor = json["accessors"]![primitive["attributes"]!["TEXCOORD_0"]!.Value<int>()]!;
                var view = json["bufferViews"]![accessor["bufferView"]!.Value<int>()]!;
                accessor["componentType"]!.Value<int>().ShouldBe(5126, "float coordinates");

                var stride = view["byteStride"]?.Value<int>() ?? 8;
                var first = binStart + (view["byteOffset"]?.Value<int>() ?? 0) + (accessor["byteOffset"]?.Value<int>() ?? 0);
                for (var i = 0; i < accessor["count"]!.Value<int>(); i++)
                {
                    double u = BitConverter.ToSingle(data, first + i * stride);
                    double v = BitConverter.ToSingle(data, first + i * stride + 4);
                    minU = Math.Min(minU, u);
                    maxU = Math.Max(maxU, u);
                    minV = Math.Min(minV, v);
                    maxV = Math.Max(maxV, v);
                }
            }
        }

        return ((minU, minV), (maxU, maxV));
    }

    private sealed class ObjBuilder
    {
        private readonly StringBuilder _obj = new();
        private int _vertices;
        private int _textureVertices;

        public ObjBuilder Line(string line)
        {
            _obj.Append(line).Append('\n');
            return this;
        }

        // A flat grid of Cells x Cells quads (two triangles each) starting at x = x0.
        // The texture coordinates run from 0 to uvScale.
        public ObjBuilder Grid(double x0, bool textured, bool coloured = false, double uvScale = 1)
        {
            var first = _vertices + 1;
            var firstUv = _textureVertices + 1;

            for (var j = 0; j <= Cells; j++)
            for (var i = 0; i <= Cells; i++)
            {
                _obj.Append(FormattableString.Invariant($"v {x0 + i} {j} {0.1 * ((i + j) % 2)}"));
                if (coloured)
                    _obj.Append(FormattableString.Invariant($" {(double)i / Cells} {(double)j / Cells} 0.5"));
                _obj.Append('\n');

                if (textured)
                    _obj.Append(FormattableString.Invariant($"vt {uvScale * i / Cells} {uvScale * j / Cells}\n"));
            }

            _vertices += (Cells + 1) * (Cells + 1);
            if (textured)
                _textureVertices += (Cells + 1) * (Cells + 1);

            string Corner(int i, int j)
            {
                var offset = j * (Cells + 1) + i;
                return textured ? $"{first + offset}/{firstUv + offset}" : $"{first + offset}";
            }

            for (var j = 0; j < Cells; j++)
            for (var i = 0; i < Cells; i++)
            {
                _obj.Append($"f {Corner(i, j)} {Corner(i + 1, j)} {Corner(i + 1, j + 1)}\n");
                _obj.Append($"f {Corner(i, j)} {Corner(i + 1, j + 1)} {Corner(i, j + 1)}\n");
            }

            return this;
        }

        // Quads (two triangles) in rows of 20, each with vertices of its own and texture coordinates from 0 to 1.
        public ObjBuilder SeparateQuads(int count)
        {
            for (var q = 0; q < count; q++)
            {
                double x = 2 * (q % 20), y = 2 * (q / 20);
                _obj.Append(FormattableString.Invariant(
                    $"v {x} {y} 0\nv {x + 1} {y} 0\nv {x + 1} {y + 1} 0\nv {x} {y + 1} 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n"));
                var (v, t) = (_vertices + 1, _textureVertices + 1);
                _obj.Append($"f {v}/{t} {v + 1}/{t + 1} {v + 2}/{t + 2}\nf {v}/{t} {v + 2}/{t + 2} {v + 3}/{t + 3}\n");
                _vertices += 4;
                _textureVertices += 4;
            }

            return this;
        }

        // Hexagons in a row, each one face of six corners with vertices of its own.
        public ObjBuilder Hexagons(int count)
        {
            for (var h = 0; h < count; h++)
            {
                var first = _vertices + 1;
                for (var corner = 0; corner < 6; corner++)
                {
                    var angle = Math.PI / 3 * corner;
                    _obj.Append(FormattableString.Invariant(
                        $"v {2 * h + 0.9 * Math.Cos(angle)} {0.9 * Math.Sin(angle)} {0.1 * (corner % 2)}\n"));
                }

                _vertices += 6;
                _obj.Append("f ").AppendJoin(' ', Enumerable.Range(first, 6)).Append('\n');
            }

            return this;
        }

        // A honeycomb of columns x rows hexagons (pointy side up, odd rows offset by half a hexagon), each one
        // face of six corners; a corner that hexagons share is one vertex. The surface is a gentle wave, so
        // the decimation has some shape to keep.
        public ObjBuilder Honeycomb(int columns, int rows)
        {
            var width = Math.Sqrt(3);
            var corners = new Dictionary<(long, long), int>();

            int Corner(double x, double y)
            {
                var key = ((long)Math.Round(x * 1000), (long)Math.Round(y * 1000));
                if (corners.TryGetValue(key, out var index))
                    return index;

                _obj.Append(FormattableString.Invariant($"v {x} {y} {0.2 * Math.Sin(x / 3) * Math.Cos(y / 3)}\n"));
                return corners[key] = ++_vertices;
            }

            for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                var cx = width * (column + 0.5 * (row % 2));
                var cy = 1.5 * row;
                var face = new int[6];
                for (var corner = 0; corner < 6; corner++)
                {
                    var angle = Math.PI / 6 + Math.PI / 3 * corner;
                    face[corner] = Corner(cx + Math.Cos(angle), cy + Math.Sin(angle));
                }

                _obj.Append("f ").AppendJoin(' ', face).Append('\n');
            }

            return this;
        }

        public override string ToString() => _obj.ToString();
    }
}
