using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Obj2Tiles.Common;
using Obj2Tiles.Library.Geometry;
using Shouldly;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.PixelFormats;
using Path = System.IO.Path;

namespace Obj2Tiles.Library.Test;

public class Mesh3Tests
{
    private const string TestDataPath = "TestData";
    private const string TestOutputPath = "TestOutput";
    private const string BrightonTexturingTestUrl = "https://github.com/DroneDB/test_data/raw/master/brighton/odm_texturing.zip";

    private static string GetTestOutputPath(string testName)
    {
        var folder = Path.Combine(TestOutputPath, testName);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        return folder;
    }

    [SetUp]
    public void Setup()
    {
        Directory.CreateDirectory(TestOutputPath);
    }

    private static readonly IVertexUtils yutils = new VertexUtilsY();
    private static readonly IVertexUtils xutils = new VertexUtilsX();
    private static readonly IVertexUtils zutils = new VertexUtilsZ();

    [Test]
    public void WriteObj_Square_RemoveUnused()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Square_RemoveUnused));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "square-unused.obj"));

        mesh.WriteObj(Path.Combine(testPath, "square.obj"));
    }

    [Test]
    public void WriteObj_Cube2_Repacking()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube2_Repacking));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2/cube.obj"));

        mesh.TexturesStrategy = TexturesStrategy.Repack;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Cube2_PreserveOriginalTextures()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube2_PreserveOriginalTextures));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2/cube.obj"));
        mesh.TexturesStrategy = TexturesStrategy.KeepOriginal;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Cube_Repacking()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube_Repacking));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube/cube.obj"));

        mesh.TexturesStrategy = TexturesStrategy.Repack;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Cube_PreserveOriginalTextures()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube_PreserveOriginalTextures));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube/cube.obj"));
        mesh.TexturesStrategy = TexturesStrategy.KeepOriginal;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Cube_SingleMaterialPerPart_ProducesReloadableSingleMaterialAtlas()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube_SingleMaterialPerPart_ProducesReloadableSingleMaterialAtlas));
        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube", "cube.obj"));
        mesh.TexturesStrategy = TexturesStrategy.Repack;
        mesh.SingleMaterialPerPart = true;

        var outputPath = Path.Combine(testPath, "mesh.obj");
        mesh.WriteObj(outputPath);

        var output = (MeshT)MeshUtils.LoadMesh(outputPath);
        output.Materials.Count.ShouldBe(1);
        output.Faces.All(face => face.MaterialIndex == 0).ShouldBeTrue();
        File.Exists(Path.Combine(testPath, output.Materials[0].Texture!)).ShouldBeTrue();
    }

    [Test]
    public void WriteObj_Cube_SingleMaterialPerPart_SubPixelChartsFitWithoutPadding()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Cube_SingleMaterialPerPart_SubPixelChartsFitWithoutPadding));
        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube", "cube.obj"));
        mesh.SingleMaterialPerPart = true;
        mesh.MaxTextureSize = 4;

        var outputPath = Path.Combine(testPath, "mesh.obj");
        mesh.WriteObj(outputPath);

        var output = (MeshT)MeshUtils.LoadMesh(outputPath);
        output.Materials.Count.ShouldBe(1);
        output.Faces.All(face => face.MaterialIndex == 0).ShouldBeTrue();
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_SubPixelChartsDoNotReservePadding()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_SubPixelChartsDoNotReservePadding));
        var texturePath = Path.Combine(testPath, "source.png");
        using (var texture = new Image<Rgba32>(256, 256, new Rgba32(255, 0, 0, 255)))
            texture.SaveAsPng(texturePath);

        const int chartCount = 64;
        var vertices = new[] { new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0) };
        var textureVertices = new List<Vertex2>(chartCount * 3);
        var faces = new List<FaceT>(chartCount);
        for (var i = 0; i < chartCount; i++)
        {
            var textureIndex = textureVertices.Count;
            var u = i * 0.015;
            textureVertices.Add(new Vertex2(u, 0));
            textureVertices.Add(new Vertex2(u + 0.01, 0));
            textureVertices.Add(new Vertex2(u, 0.01));
            faces.Add(new FaceT(0, 1, 2, textureIndex, textureIndex + 1, textureIndex + 2, 0));
        }

        var mesh = new MeshT(vertices, textureVertices, faces, [new Materials.Material("tiny", texturePath)])
        {
            TexturesStrategy = TexturesStrategy.Repack,
            SingleMaterialPerPart = true,
            MaxTextureSize = 32
        };

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));

        using var atlas = Image.Load(Path.Combine(testPath, mesh.Materials[0].Texture!));
        atlas.Width.ShouldBe(32);
        atlas.Height.ShouldBe(32);
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_RotatedCharts_KeepSourceContent()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_RotatedCharts_KeepSourceContent));
        var texturePath = Path.Combine(testPath, "grad.png");

        // Non-square source texture with a distinct color per pixel region.
        const int srcW = 128, srcH = 32;
        using (var tex = new Image<Rgba32>(srcW, srcH))
        {
            tex.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < srcH; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < srcW; x++)
                        row[x] = new Rgba32((byte)(x * 2 % 256), (byte)(y * 8 % 256), 128, 255);
                }
            });
            tex.SaveAsPng(texturePath);
        }

        // Anisotropic UV boxes to provoke 90-degree rotations in the packer.
        var boxes = new[]
        {
            new RectangleF(0.02f, 0.05f, 0.18f, 0.90f),
            new RectangleF(0.25f, 0.30f, 0.70f, 0.20f),
            new RectangleF(0.40f, 0.60f, 0.55f, 0.35f),
            new RectangleF(0.60f, 0.02f, 0.10f, 0.25f),
            new RectangleF(0.75f, 0.55f, 0.22f, 0.44f),
        };

        var vertices = new List<Vertex3>();
        var textureVertices = new List<Vertex2>();
        var faces = new List<FaceT>();
        var faceVertexUv = new List<(Vertex2 A, Vertex2 B, Vertex2 C)>();
        foreach (var b in boxes)
        {
            int vi = vertices.Count;
            vertices.Add(new Vertex3(0, 0, 0));
            vertices.Add(new Vertex3(1, 0, 0));
            vertices.Add(new Vertex3(0, 1, 0));
            int ti = textureVertices.Count;
            textureVertices.Add(new Vertex2(b.Left, b.Top));
            textureVertices.Add(new Vertex2(b.Left + b.Width, b.Top));
            textureVertices.Add(new Vertex2(b.Left, b.Top + b.Height));
            faces.Add(new FaceT(vi, vi + 1, vi + 2, ti, ti + 1, ti + 2, 0));
            faceVertexUv.Add((textureVertices[ti], textureVertices[ti + 1], textureVertices[ti + 2]));
        }

        var mesh = new MeshT(vertices, textureVertices, faces, [new Materials.Material("grad", texturePath)])
        {
            TexturesStrategy = TexturesStrategy.Repack,
            SingleMaterialPerPart = true,
            MaxTextureSize = 512
        };

        mesh.WriteObj(Path.Combine(testPath, "out.obj"));

        using var atlas = Image.Load<Rgba32>(Path.Combine(testPath, mesh.Materials[0].Texture!));
        int edge = atlas.Width;
        edge.ShouldBe(atlas.Height);

        int failures = 0;
        for (int fi = 0; fi < mesh.Faces.Count; fi++)
        {
            var face = mesh.Faces[fi];
            var orig = faceVertexUv[fi];
            var pairs = new[]
            {
                (orig.A, mesh.TextureVertices[face.TextureIndexA]),
                (orig.B, mesh.TextureVertices[face.TextureIndexB]),
                (orig.C, mesh.TextureVertices[face.TextureIndexC]),
            };
            foreach (var (o, n) in pairs)
            {
                int sx = Math.Clamp((int)Math.Round(o.X * srcW), 0, srcW - 1);
                int sy = Math.Clamp((int)Math.Round((1 - o.Y) * srcH), 0, srcH - 1);
                int ax = Math.Clamp((int)Math.Round(n.X * edge), 0, edge - 1);
                int ay = Math.Clamp((int)Math.Round((1 - n.Y) * edge), 0, edge - 1);

                byte expR = (byte)(sx * 2 % 256);
                byte expG = (byte)(sy * 8 % 256);
                var got = atlas[ax, ay];
                if (Math.Abs(got.R - expR) > 16 || Math.Abs(got.G - expG) > 16)
                    failures++;
            }
        }

        failures.ShouldBe(0, "atlas content must match source colors at remapped UVs");
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_NonSquareTexture_KeepsPerAxisDensity()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_NonSquareTexture_KeepsPerAxisDensity));
        var texturePath = Path.Combine(testPath, "stripes.png");

        // 1px-wide black/white vertical stripes: they average to gray if the U axis is downscaled.
        const int srcW = 128, srcH = 16;
        using (var tex = new Image<Rgba32>(srcW, srcH))
        {
            tex.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < srcH; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < srcW; x++)
                        row[x] = x / 2 % 2 == 0 ? new Rgba32(0, 0, 0, 255) : new Rgba32(255, 255, 255, 255);
                }
            });
            tex.SaveAsPng(texturePath);
        }

        var vertices = new[] { new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0) };
        var textureVertices = new List<Vertex2> { new(0, 0), new(1, 0), new(0, 1) };
        var faces = new List<FaceT> { new(0, 1, 2, 0, 1, 2, 0) };

        var mesh = new MeshT(vertices, textureVertices, faces, [new Materials.Material("stripes", texturePath)])
        {
            TexturesStrategy = TexturesStrategy.Repack,
            SingleMaterialPerPart = true,
            MaxTextureSize = 0 // uncapped: density must be preserved 1:1
        };

        mesh.WriteObj(Path.Combine(testPath, "out.obj"));

        using var atlas = Image.Load<Rgba32>(Path.Combine(testPath, mesh.Materials[0].Texture!));
        int edge = atlas.Width;

        // Inside the drawn chart (drawn pixels are opaque, the untouched atlas background is not):
        int pure = 0, grayish = 0;
        atlas.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < accessor.Width; x++)
                {
                    var p = row[x];
                    if (p.A < 128) continue;                                                 // untouched background
                    if (Math.Abs((int)p.R - p.G) > 8 || Math.Abs((int)p.G - p.B) > 8) continue; // ignore tint
                    int lum = p.R;
                    if (lum is < 40 or > 215) pure++;
                    else if (lum is > 80 and < 175) grayish++;
                }
            }
        });
        pure.ShouldBeGreaterThan(0, "atlas must contain the stripe extremes");
        grayish.ShouldBeLessThan(pure / 10,
            "the vast majority of inlier pixels must be pure stripes; grayish pixels indicate a downscaled U axis");
    }

    private const int CappedTextureSize = 256;

    // Atlas/bleed rounding the assertions must tolerate (2 bleed rings plus chart ceil/floor).
    private const int BleedTolerance = 8;

    // Single full-UV face over a 1024px texture written with MaxTextureSize 256; returns the output
    // texture's edge and the texel span the face actually maps to (the edge is power-of-two rounded,
    // so only the span reveals whether a --lod-texture-scale tier was applied).
    private static (int Edge, int Span) WriteCappedTextureMesh(string testName, TexturesStrategy strategy,
        bool singleMaterial, float downscale, bool downscaleAfterCap = false)
    {
        var testPath = GetTestOutputPath(testName);
        var texturePath = Path.Combine(testPath, "source.png");
        using (var texture = new Image<Rgba32>(1024, 1024, new Rgba32(0, 128, 255, 255)))
            texture.SaveAsPng(texturePath);

        var vertices = new[] { new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0) };
        var textureVertices = new List<Vertex2> { new(0, 0), new(1, 0), new(0, 1) };
        var faces = new List<FaceT> { new(0, 1, 2, 0, 1, 2, 0) };

        var mesh = new MeshT(vertices, textureVertices, faces, [new Materials.Material("capped", texturePath)])
        {
            TexturesStrategy = strategy,
            SingleMaterialPerPart = singleMaterial,
            MaxTextureSize = CappedTextureSize,
            TextureDownscale = downscale,
            DownscaleAfterCap = downscaleAfterCap
        };

        mesh.WriteObj(Path.Combine(testPath, "out.obj"));

        var info = Image.Identify(Path.Combine(testPath, mesh.Materials[0].Texture!));
        var face = mesh.Faces[0];
        var uvs = new[] { face.TextureIndexA, face.TextureIndexB, face.TextureIndexC }
            .Select(i => mesh.TextureVertices[i]).ToArray();
        var spanU = (uvs.Max(v => v.X) - uvs.Min(v => v.X)) * info.Width;
        var spanV = (uvs.Max(v => v.Y) - uvs.Min(v => v.Y)) * info.Height;
        return (Math.Max(info.Width, info.Height), (int)Math.Round(Math.Max(spanU, spanV)));
    }

    [TestCase(true, 128)]
    [TestCase(false, 256)]
    public void WriteObj_Compress_MaxTextureSizeAndDownscale(bool downscaleAfterCap, int expectedEdge)
    {
        WriteCappedTextureMesh($"{nameof(WriteObj_Compress_MaxTextureSizeAndDownscale)}_{downscaleAfterCap}",
                TexturesStrategy.Compress, singleMaterial: false, downscale: 0.5f, downscaleAfterCap)
            .Edge.ShouldBe(expectedEdge);
    }

    // A non-square JPEG colour texture and PNG normal map, as an ODM model has, written by Compress: the
    // textures are decoded at their output size, which must stay exactly (int)(side * scale) of each side.
    [TestCase(256, 1.0f, false, 256, 153)]
    [TestCase(256, 0.5f, false, 256, 153)]
    [TestCase(256, 0.5f, true, 128, 76)]
    [TestCase(0, 0.5f, false, 500, 300)]
    [TestCase(0, 1.0f, false, 1000, 600)]
    public void WriteObj_Compress_NonSquareJpegKeepsTheExactSize(int maxTextureSize, float downscale,
        bool downscaleAfterCap, int expectedWidth, int expectedHeight)
    {
        var testPath = GetTestOutputPath(
            $"{nameof(WriteObj_Compress_NonSquareJpegKeepsTheExactSize)}_{maxTextureSize}_{downscale}_{downscaleAfterCap}");
        var texturePath = Path.Combine(testPath, "source.jpg");
        var normalMapPath = Path.Combine(testPath, "normal.png");
        using (var texture = new Image<Rgb24>(1000, 600, new Rgb24(0, 128, 255)))
            texture.SaveAsJpeg(texturePath);
        using (var normalMap = new Image<Rgb24>(1000, 600, new Rgb24(128, 128, 255)))
            normalMap.SaveAsPng(normalMapPath);

        var vertices = new[] { new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0) };
        var textureVertices = new List<Vertex2> { new(0, 0), new(1, 0), new(0, 1) };
        var faces = new List<FaceT> { new(0, 1, 2, 0, 1, 2, 0) };
        var mesh = new MeshT(vertices, textureVertices, faces,
            [new Materials.Material("jpeg", texturePath, normalMap: normalMapPath)])
        {
            TexturesStrategy = TexturesStrategy.Compress,
            MaxTextureSize = maxTextureSize,
            TextureDownscale = downscale,
            DownscaleAfterCap = downscaleAfterCap
        };

        mesh.WriteObj(Path.Combine(testPath, "out.obj"));

        foreach (var written in new[] { mesh.Materials[0].Texture!, mesh.Materials[0].NormalMap! })
        {
            var info = Image.Identify(Path.Combine(testPath, written));
            (info.Width, info.Height).ShouldBe((expectedWidth, expectedHeight), written);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void WriteObj_Repack_LodDownscaleAppliesBelowMaxTextureSize(bool singleMaterial)
    {
        var name = $"{nameof(WriteObj_Repack_LodDownscaleAppliesBelowMaxTextureSize)}_{singleMaterial}";
        var (lod0Edge, lod0Span) = WriteCappedTextureMesh(name + "_lod0", TexturesStrategy.Repack, singleMaterial, 1.0f);
        var (lod1Edge, lod1Span) = WriteCappedTextureMesh(name + "_lod1", TexturesStrategy.RepackCompressed, singleMaterial, 0.5f);

        lod0Edge.ShouldBeLessThanOrEqualTo(CappedTextureSize, "--max-texture-size must bound the atlas, not only the source");
        lod1Edge.ShouldBeLessThanOrEqualTo(CappedTextureSize, "--max-texture-size must bound the atlas, not only the source");

        // LOD-0 sits at the capped baseline, LOD-1 one --lod-texture-scale tier below it.
        lod0Span.ShouldBeInRange(CappedTextureSize - BleedTolerance, CappedTextureSize);
        lod1Span.ShouldBeInRange(lod0Span / 2 - BleedTolerance, lod0Span / 2 + BleedTolerance,
            "--lod-texture-scale must still shrink LOD-1 when the source exceeds --max-texture-size");
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_TooManyChartsForCap_Throws()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_TooManyChartsForCap_Throws));
        var texturePath = Path.Combine(testPath, "source.png");
        using (var texture = new Image<Rgba32>(256, 256, new Rgba32(255, 0, 0, 255)))
            texture.SaveAsPng(texturePath);

        const int chartCount = 64;
        var vertices = new[] { new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0) };
        var textureVertices = new List<Vertex2>(chartCount * 3);
        var faces = new List<FaceT>(chartCount);
        for (var i = 0; i < chartCount; i++)
        {
            var textureIndex = textureVertices.Count;
            var u = i * 0.015;
            textureVertices.Add(new Vertex2(u, 0));
            textureVertices.Add(new Vertex2(u + 0.01, 0));
            textureVertices.Add(new Vertex2(u, 0.01));
            faces.Add(new FaceT(0, 1, 2, textureIndex, textureIndex + 1, textureIndex + 2, 0));
        }

        var mesh = new MeshT(vertices, textureVertices, faces, [new Materials.Material("tiny", texturePath)])
        {
            TexturesStrategy = TexturesStrategy.Repack,
            SingleMaterialPerPart = true,
            MaxTextureSize = 4 // cannot ever hold 64 distinct charts
        };

        var ex = Should.Throw<InvalidOperationException>(
            () => mesh.WriteObj(Path.Combine(testPath, "mesh.obj")));
        ex.Message.ShouldContain("--max-texture-size");
    }

    // ---- Repack of textures that repeat, and of materials that overflow an atlas ----

    private readonly record struct Chart(double U, double V, double Width, double Height);

    private sealed record ChartPart(string Name, string? Diffuse, string? Normal, Chart[] Charts);

    // One right triangle per chart, filling the lower-left half of its box, each at positions of its own so that
    // no two charts are neighbours. A part is one material.
    private static MeshT BuildChartMesh(params ChartPart[] parts)
    {
        var vertices = new List<Vertex3>();
        var textureVertices = new List<Vertex2>();
        var faces = new List<FaceT>();

        for (var p = 0; p < parts.Length; p++)
        {
            foreach (var chart in parts[p].Charts)
            {
                var v = vertices.Count;
                var t = textureVertices.Count;
                vertices.Add(new Vertex3(2 * v, 0, 0));
                vertices.Add(new Vertex3(2 * v + 1, 0, 0));
                vertices.Add(new Vertex3(2 * v, 1, 0));
                textureVertices.Add(new Vertex2(chart.U, chart.V));
                textureVertices.Add(new Vertex2(chart.U + chart.Width, chart.V));
                textureVertices.Add(new Vertex2(chart.U, chart.V + chart.Height));
                faces.Add(new FaceT(v, v + 1, v + 2, t, t + 1, t + 2, p));
            }
        }

        return new MeshT(vertices, textureVertices, faces,
            parts.Select(part => new Materials.Material(part.Name, part.Diffuse, part.Normal)));
    }

    private static void SaveSolidPng(string path, int width, int height)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(30, 160, 220, 255));
        image.SaveAsPng(path);
    }

    // The three texture coordinates of every face of the given materials, as text, in no particular order.
    private static string[] UvsOfFaces(MeshT mesh, Func<int, bool> materialSelected) =>
        mesh.Faces.Where(face => materialSelected(face.MaterialIndex))
            .Select(face => string.Join(" ", new[] { face.TextureIndexA, face.TextureIndexB, face.TextureIndexC }
                .Select(i => FormattableString.Invariant($"{mesh.TextureVertices[i].X:0.####},{mesh.TextureVertices[i].Y:0.####}"))))
            .Order().ToArray();

    private static string WriteWithConsole(MeshT mesh, string objPath)
    {
        var previous = Console.Out;
        var log = new StringWriter();
        Console.SetOut(log);
        try
        {
            mesh.WriteObj(objPath);
        }
        finally
        {
            Console.SetOut(previous);
        }

        return log.ToString();
    }

    [Test]
    public void WriteObj_Repack_MaterialOverflowingAnAtlas_NamesTheCopiesAfterTheMaterial()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Repack_MaterialOverflowingAnAtlas_NamesTheCopiesAfterTheMaterial));
        var texturePath = Path.Combine(testPath, "source.png");
        SaveSolidPng(texturePath, 64, 64);

        // 25 charts of a fifth of the texture each: the coverage is 0.9 and none crosses a repeat, but an atlas of
        // 64 pixels holds nine of them with their padding.
        var charts = Enumerable.Range(0, 25).Select(i => new Chart(0.2 * (i % 5), 0.2 * (i / 5), 0.19, 0.19)).ToArray();
        var mesh = BuildChartMesh(new ChartPart("paint", texturePath, null, charts));
        mesh.TexturesStrategy = TexturesStrategy.Repack;
        mesh.MaxTextureSize = 64;

        mesh.WriteObj(Path.Combine(testPath, "out.obj"));

        mesh.Materials.Count.ShouldBeGreaterThanOrEqualTo(3);
        mesh.Materials.Select(m => m.Name).ShouldBe(
            Enumerable.Range(0, mesh.Materials.Count).Select(i => i == 0 ? "paint" : $"paint-{i}").ToArray());
        mesh.Materials.Select(m => m.Texture).Distinct().Count().ShouldBe(mesh.Materials.Count);
        for (var i = 0; i < mesh.Materials.Count; i++)
        {
            mesh.Materials[i].Texture.ShouldBe($"{mesh.Name}-texture-diffuse-{i}.png");
            File.Exists(Path.Combine(testPath, mesh.Materials[i].Texture!)).ShouldBeTrue(mesh.Materials[i].Texture);
        }
    }

    // A material that cannot be packed in an atlas the size of its texture (its charts cover it more than once, or
    // one crosses the edge of a repeat of it) is written as its source texture, and its coordinates are not changed.
    // maps: d = diffuse, n = normal map, dn = both. Every material has two charts of the whole texture, or one chart
    // that crosses the edge when crossing is set. A cap is 0 for none; tileTexture is the size that all the textures
    // of the tile share, and otherPacked the materials with a texture of their own that the tile packs.
    [TestCase("d", 1, 128, 128, 0, 0, 0, 1.0f, false, 0, 128, 128, TestName = "WholeTexture")]
    [TestCase("dn", 1, 128, 128, 0, 0, 0, 1.0f, false, 0, 128, 128, TestName = "WholeTextureWithNormalMap")]
    [TestCase("n", 1, 128, 64, 0, 0, 0, 1.0f, false, 0, 128, 64, TestName = "NormalMapOnly")]
    [TestCase("d", 3, 128, 128, 0, 0, 0, 1.0f, false, 0, 128, 128, TestName = "ThreeMaterialsOnOneSource")]
    [TestCase("d", 1, 2048, 2048, 1024, 0, 0, 1.0f, false, 0, 1024, 1024, TestName = "MaxTextureSizeCap")]
    [TestCase("d", 1, 2048, 2048, 1024, 256, 0, 1.0f, false, 0, 256, 256, TestName = "TextureBudgetCap")]
    [TestCase("d", 1, 2048, 1024, 1024, 0, 0, 0.5f, false, 0, 512, 256, TestName = "DownscaleOnTopOfCap")]
    [TestCase("d", 16, 2048, 2048, 0, 0, 1024, 1.0f, false, 0, 1024, 1024, TestName = "BudgetCountsFilesNotMaterials")]
    [TestCase("d", 16, 2048, 2048, 0, 0, 1024, 1.0f, false, 2, 512, 512, TestName = "BudgetCountsPackedMaterialsToo")]
    [TestCase("d", 1, 128, 128, 0, 0, 0, 1.0f, true, 0, 128, 128, TestName = "ChartCrossingARepeat")]
    public void WriteObj_Repack_TextureThatRepeats_IsWrittenOnceAsItIs(string maps, int materials, int sourceWidth,
        int sourceHeight, int maxTextureSize, int maxAtlasSize, int tileTexture, float downscale, bool crossing,
        int otherPacked, int expectedWidth, int expectedHeight)
    {
        var testName = $"{nameof(WriteObj_Repack_TextureThatRepeats_IsWrittenOnceAsItIs)}_{TestContext.CurrentContext.Test.Name}";
        var testPath = GetTestOutputPath(testName);
        var diffusePath = maps.Contains('d') ? Path.Combine(testPath, "source.png") : null;
        var normalPath = maps.Contains('n') ? Path.Combine(testPath, "normal.png") : null;
        if (diffusePath != null) SaveSolidPng(diffusePath, sourceWidth, sourceHeight);
        if (normalPath != null) SaveSolidPng(normalPath, sourceWidth, sourceHeight);

        Chart[] charts = crossing
            ? [new Chart(0.9, 0, 0.2, 0.2)]
            : [new Chart(0, 0, 1, 1), new Chart(0, 0, 1, 1)];
        var parts = Enumerable.Range(0, materials).Select(i => new ChartPart($"m{i}", diffusePath, normalPath, charts))
            .Concat(Enumerable.Range(0, otherPacked).Select(i =>
            {
                var other = Path.Combine(testPath, $"other{i}.png");
                SaveSolidPng(other, 64, 64);
                return new ChartPart($"other{i}", other, null, [new Chart(0, 0, 0.5, 0.5)]);
            })).ToArray();

        MeshT Written(string run, out string log)
        {
            var folder = Path.Combine(testPath, run);
            Directory.CreateDirectory(folder);
            var mesh = BuildChartMesh(parts);
            mesh.TexturesStrategy = TexturesStrategy.Repack;
            mesh.MaxTextureSize = maxTextureSize;
            mesh.MaxAtlasSize = maxAtlasSize;
            mesh.TextureDownscale = downscale;
            mesh.TileTextureSize = tileTexture;
            log = WriteWithConsole(mesh, Path.Combine(folder, "out.obj"));
            return mesh;
        }

        var before = UvsOfFaces(BuildChartMesh(parts), i => i < materials);
        var first = Written("first", out var log);

        // One file for the maps of every material that uses the source, named after the first of them.
        var folderOfFirst = Path.Combine(testPath, "first");
        var diffuseName = diffusePath != null ? $"{first.Name}-texture-diffuse-0.png" : null;
        var normalName = normalPath != null ? $"{first.Name}-texture-normal-0.png" : null;
        for (var i = 0; i < materials; i++)
        {
            first.Materials[i].Texture.ShouldBe(diffuseName, $"material {i}");
            first.Materials[i].NormalMap.ShouldBe(normalName, $"material {i}");
        }

        Directory.GetFiles(folderOfFirst, "*-texture-diffuse-*").Length.ShouldBe((diffusePath != null ? 1 : 0) + otherPacked);
        Directory.GetFiles(folderOfFirst, "*-texture-normal-*").Length.ShouldBe(normalPath != null ? 1 : 0);
        foreach (var written in new[] { diffuseName, normalName }.OfType<string>())
        {
            var info = Image.Identify(Path.Combine(folderOfFirst, written));
            (info.Width, info.Height).ShouldBe((expectedWidth, expectedHeight), written);
        }

        UvsOfFaces(first, i => i < materials).ShouldBe(before);
        log.ShouldContain("uses its source texture");

        // The same names whatever the order in which the threads end.
        var second = Written("second", out _);
        second.Materials.Select(m => (m.Name, m.Texture, m.NormalMap))
            .ShouldBe(first.Materials.Select(m => (m.Name, m.Texture, m.NormalMap)));
    }

    // A chart is cut from the repeat of the texture it is in: the chart from (2.2, 3.1) to (2.6, 3.5) shows the
    // texels (0.2, 0.1) to (0.6, 0.5), in the coordinates of the atlas, between 0 and 1. A chart that crosses the edge
    // of a repeat (0.9 to 1.1) of a part with one material is baked from the repeated texture: right edge, then left
    // edge, a tall chart that the packer turns, and two charts of different widths on one source, at the size of the
    // source and downscaled. The source is a gradient: red is the column and green the row, so a sample in the atlas
    // says where it is from. boxes holds u, v, width and height of each chart.
    [TestCase(TexturesStrategy.Repack, false, 1.0f, false, false, 2.2, 3.1, 0.4, 0.4, TestName = "ChartInCell23")]
    [TestCase(TexturesStrategy.Repack, true, 1.0f, false, false, 2.2, 3.1, 0.4, 0.4, TestName = "ChartInCell23_SingleMaterial")]
    [TestCase(TexturesStrategy.Repack, true, 1.0f, true, false, 0.9, 0.0, 0.2, 0.2, TestName = "ChartCrossingTheRightEdge")]
    [TestCase(TexturesStrategy.Repack, true, 1.0f, true, false, 0.0, 0.9, 0.2, 0.2, TestName = "ChartCrossingTheTopEdge")]
    [TestCase(TexturesStrategy.Repack, true, 1.0f, true, true, 0.95, 0.8, 0.1, 0.4, TestName = "TallChartCrossingBothEdges_Rotated")]
    [TestCase(TexturesStrategy.Repack, true, 1.0f, true, false, 0.9, 0.0, 0.2, 0.2, 1.85, 0.5, 0.3, 0.3, TestName = "TwoCrossingChartsOnOneSource")]
    [TestCase(TexturesStrategy.Repack, true, 0.5f, true, false, 0.9, 0.0, 0.2, 0.2, 1.85, 0.5, 0.3, 0.3, TestName = "TwoCrossingChartsOnOneSource_Downscaled")]
    public void WriteObj_Repack_ChartOutsideTheFirstRepeat_ShowsTheTexelsOfItsRepeat(TexturesStrategy strategy,
        bool singleMaterial, float downscale, bool crossing, bool rotated, params double[] boxes)
    {
        var testPath = GetTestOutputPath($"{nameof(WriteObj_Repack_ChartOutsideTheFirstRepeat_ShowsTheTexelsOfItsRepeat)}_{TestContext.CurrentContext.Test.Name}");
        var texturePath = Path.Combine(testPath, "gradient.png");
        using (var source = new Image<Rgba32>(256, 256))
        {
            for (var y = 0; y < 256; y++)
            for (var x = 0; x < 256; x++)
                source[x, y] = new Rgba32((byte)x, (byte)y, 128, 255);
            source.SaveAsPng(texturePath);
        }

        var charts = boxes.Chunk(4).Select(box => new Chart(box[0], box[1], box[2], box[3])).ToArray();
        var mesh = BuildChartMesh(new ChartPart("grad", texturePath, null, charts));
        mesh.TexturesStrategy = strategy;
        mesh.SingleMaterialPerPart = singleMaterial;
        mesh.MaxTextureSize = 512;
        mesh.TextureDownscale = downscale;

        Vertex2[] UvOf(FaceT face) => new[] { face.TextureIndexA, face.TextureIndexB, face.TextureIndexC }
            .Select(i => mesh.TextureVertices[i]).ToArray();

        var originalUvs = mesh.Faces.Select(UvOf).ToArray();

        var log = WriteWithConsole(mesh, Path.Combine(testPath, "out.obj"));

        mesh.Materials.Count.ShouldBe(1);
        if (crossing)
            log.ShouldContain("cross a texture repeat");

        using var atlas = Image.Load<Rgba32>(Path.Combine(testPath, mesh.Materials[0].Texture!));

        var failures = new List<string>();
        for (var f = 0; f < mesh.Faces.Count; f++)
        {
            var originalUv = originalUvs[f];
            var atlasUv = UvOf(mesh.Faces[f]);
            foreach (var corner in atlasUv)
            {
                corner.X.ShouldBeInRange(0, 1);
                corner.Y.ShouldBeInRange(0, 1);
            }

            // A turned chart runs its U along the V of the atlas: its second corner, one box width to the right of
            // the first, is then above or below it in the atlas.
            (Math.Abs(atlasUv[1].X - atlasUv[0].X) < Math.Abs(atlasUv[1].Y - atlasUv[0].Y))
                .ShouldBe(rotated, $"face {f} turned");

            // Points inside the triangle, on both sides of and none on the line where the texture repeats.
            foreach (var (a, b) in new[] { (0.1, 0.1), (0.2, 0.1), (0.7, 0.1), (0.1, 0.2), (0.1, 0.7), (0.2, 0.2) })
            {
                double At(Func<Vertex2, double> axis, Vertex2[] uv) =>
                    axis(uv[0]) + a * (axis(uv[1]) - axis(uv[0])) + b * (axis(uv[2]) - axis(uv[0]));

                var sourceU = At(p => p.X, originalUv);
                var sourceV = At(p => p.Y, originalUv);
                var expectedRed = (sourceU - Math.Floor(sourceU)) * 255;
                var expectedGreen = (1 - (sourceV - Math.Floor(sourceV))) * 255;

                // A texel of the source is one level of the gradient. The atlas texel that the point falls in, and
                // the filter when downscaled, put a sample up to two levels off: a chart shifted by five texels fails.
                var x = Math.Clamp((int)(At(p => p.X, atlasUv) * atlas.Width), 0, atlas.Width - 1);
                var y = Math.Clamp((int)((1 - At(p => p.Y, atlasUv)) * atlas.Height), 0, atlas.Height - 1);
                var got = atlas[x, y];
                if (Math.Abs(got.R - expectedRed) > 4 || Math.Abs(got.G - expectedGreen) > 4)
                    failures.Add($"face {f} ({a}, {b}): red {got.R} green {got.G}, expected {expectedRed:0} {expectedGreen:0}");
            }
        }

        failures.ShouldBeEmpty();
    }

    // A face whose three texture coordinates are all 0, 0 (what a face without texture coordinates gets, or the
    // placeholder some exporters write) is a chart on the corner of a repeat, not one that crosses it: its material is
    // packed in an atlas, and a part with one material does not bake it.
    [TestCase(false, TestName = "Atlas")]
    [TestCase(true, TestName = "SingleMaterial")]
    public void WriteObj_Repack_FaceAtTheOrigin_DoesNotCrossARepeat(bool singleMaterial)
    {
        var testPath = GetTestOutputPath($"{nameof(WriteObj_Repack_FaceAtTheOrigin_DoesNotCrossARepeat)}_{TestContext.CurrentContext.Test.Name}");
        var texturePath = Path.Combine(testPath, "source.png");
        SaveSolidPng(texturePath, 128, 128);

        var mesh = BuildChartMesh(new ChartPart("paint", texturePath, null,
            [new Chart(0.1, 0.1, 0.4, 0.4), new Chart(0, 0, 0, 0)]));
        mesh.TexturesStrategy = TexturesStrategy.Repack;
        mesh.SingleMaterialPerPart = singleMaterial;

        var log = WriteWithConsole(mesh, Path.Combine(testPath, "out.obj"));

        log.ShouldNotContain("uses its source texture");
        log.ShouldNotContain("cross a texture repeat");
        var info = Image.Identify(Path.Combine(testPath, mesh.Materials[0].Texture!));
        (info.Width < 128 && info.Height < 128).ShouldBeTrue($"{info.Width}x{info.Height}");
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_PngSources_WritePngAtlas()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_PngSources_WritePngAtlas));
        var texturePath = Path.Combine(testPath, "source.png");
        using (var texture = new Image<Rgba32>(16, 16, new Rgba32(10, 200, 30, 255)))
            texture.SaveAsPng(texturePath);

        var mesh = new MeshT(
            [new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0)],
            [new Vertex2(0, 0), new Vertex2(1, 0), new Vertex2(0, 1)],
            [new FaceT(0, 1, 2, 0, 1, 2, 0)],
            [new Materials.Material("pngmat", texturePath)])
        {
            TexturesStrategy = TexturesStrategy.Repack,
            SingleMaterialPerPart = true
        };

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
        Path.GetExtension(mesh.Materials[0].Texture!).ShouldBe(".png");
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_JpegSources_WriteJpegAtlas()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_JpegSources_WriteJpegAtlas));
        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube", "cube.obj"));
        mesh.TexturesStrategy = TexturesStrategy.Repack;
        mesh.SingleMaterialPerPart = true;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));

        Path.GetExtension(mesh.Materials[0].Texture!).ShouldBe(".jpg");
        File.Exists(Path.Combine(testPath, mesh.Materials[0].Texture!)).ShouldBeTrue();
    }

    [Test]
    public void WriteObj_SingleMaterialPerPart_JpegDiffuse_NormalMapStaysLosslessPng()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SingleMaterialPerPart_JpegDiffuse_NormalMapStaysLosslessPng));
        var diffusePath = Path.Combine(testPath, "diffuse.jpg");
        var normalPath = Path.Combine(testPath, "normal.png");
        using (var diffuse = new Image<Rgba32>(16, 16, new Rgba32(200, 100, 50, 255)))
            diffuse.SaveAsJpeg(diffusePath);
        using (var normal = new Image<Rgba32>(16, 16, new Rgba32(128, 128, 255, 255)))
            normal.SaveAsPng(normalPath);

        var mesh = new MeshT(
            [new Vertex3(0, 0, 0), new Vertex3(1, 0, 0), new Vertex3(0, 1, 0)],
            [new Vertex2(0, 0), new Vertex2(1, 0), new Vertex2(0, 1)],
            [new FaceT(0, 1, 2, 0, 1, 2, 0)],
            [new Materials.Material("mat", diffusePath, normalPath)])
        {
            TexturesStrategy = TexturesStrategy.RepackCompressed,
            SingleMaterialPerPart = true
        };

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));

        Path.GetExtension(mesh.Materials[0].Texture!).ShouldBe(".jpg");
        mesh.Materials[0].NormalMap.ShouldNotBeNull();
        Path.GetExtension(mesh.Materials[0].NormalMap!).ShouldBe(".png");
        File.Exists(Path.Combine(testPath, mesh.Materials[0].NormalMap!)).ShouldBeTrue();
    }

    [Test]
    public void WriteObj_Brighton_Repacking()
    {
        using var fs = new TestFS(BrightonTexturingTestUrl, nameof(Mesh3Tests));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(fs.TestFolder, "odm_textured_model_geo.obj"));

        mesh.TexturesStrategy = TexturesStrategy.Repack;
        var outputPath = Path.Combine(fs.TestFolder, "output");
        Directory.CreateDirectory(outputPath);

        mesh.WriteObj(Path.Combine(outputPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Brighton_SingleMaterialPerPart_ProducesReloadableSingleMaterialAtlas()
    {
        using var fs = new TestFS(BrightonTexturingTestUrl, nameof(WriteObj_Brighton_SingleMaterialPerPart_ProducesReloadableSingleMaterialAtlas));
        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(fs.TestFolder, "odm_textured_model_geo.obj"));
        mesh.TexturesStrategy = TexturesStrategy.Repack;
        mesh.SingleMaterialPerPart = true;

        var outputPath = Path.Combine(fs.TestFolder, "single-material.obj");
        mesh.WriteObj(outputPath);

        var output = (MeshT)MeshUtils.LoadMesh(outputPath);
        output.Materials.Count.ShouldBe(1);
        output.Faces.All(face => face.MaterialIndex == 0).ShouldBeTrue();
        File.Exists(Path.Combine(fs.TestFolder, output.Materials[0].Texture!)).ShouldBeTrue();
    }


    [Test]
    [Explicit]
    public void WriteObj_Canyon_Repacking()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Canyon_Repacking));

        var mesh = (MeshT)MeshUtils.LoadMesh(@"C:\datasets\canyon\odm_texturing\odm_textured_model_geo.obj");

        mesh.TexturesStrategy = TexturesStrategy.Repack;

        mesh.WriteObj(Path.Combine(testPath, "mesh.obj"));
    }

    [Test]
    public void WriteObj_Splitted_Cube_PreserveOriginalTextures()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Splitted_Cube_PreserveOriginalTextures));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube/cube.obj"));

        var center = mesh.GetVertexBaricenter();

        mesh.Split(xutils, center.X, out var left, out var right);

        ((MeshT)left).TexturesStrategy = TexturesStrategy.KeepOriginal;
        ((MeshT)right).TexturesStrategy = TexturesStrategy.KeepOriginal;

        left.WriteObj(Path.Combine(testPath, "left.obj"));
        right.WriteObj(Path.Combine(testPath, "right.obj"));
    }

    [Test]
    public void WriteObj_SplittedX_Cube_Repacking()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SplittedX_Cube_Repacking));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube/cube.obj"));

        var center = mesh.GetVertexBaricenter();

        mesh.Split(xutils, center.X, out var left, out var right);

        ((MeshT)left).TexturesStrategy = TexturesStrategy.Repack;
        ((MeshT)right).TexturesStrategy = TexturesStrategy.Repack;

        left.WriteObj(Path.Combine(testPath, "left.obj"));
        right.WriteObj(Path.Combine(testPath, "right.obj"));
    }

    [Test]
    public void WriteObj_SplittedX_Cube_PreserveOriginalTextures()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_SplittedX_Cube_PreserveOriginalTextures));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube/cube.obj"));

        var center = mesh.GetVertexBaricenter();

        mesh.Split(xutils, center.X, out var left, out var right);

        ((MeshT)left).TexturesStrategy = TexturesStrategy.KeepOriginal;
        ((MeshT)right).TexturesStrategy = TexturesStrategy.KeepOriginal;

        left.WriteObj(Path.Combine(testPath, "left.obj"));
        right.WriteObj(Path.Combine(testPath, "right.obj"));
    }

    [Test]
    public void WriteObj_Splitted_Cube2_PreserveOriginalTextures()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Splitted_Cube2_PreserveOriginalTextures));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2/cube.obj"));

        var center = mesh.GetVertexBaricenter();

        mesh.Split(xutils, center.X, out var left, out var right);

        ((MeshT)left).TexturesStrategy = TexturesStrategy.KeepOriginal;
        ((MeshT)right).TexturesStrategy = TexturesStrategy.KeepOriginal;

        left.WriteObj(Path.Combine(testPath, "left.obj"));
        right.WriteObj(Path.Combine(testPath, "right.obj"));
    }

    [Test]
    public void WriteObj_Splitted_Cube2_Repacking()
    {
        var testPath = GetTestOutputPath(nameof(WriteObj_Splitted_Cube2_Repacking));

        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2/cube.obj"));

        var center = mesh.GetVertexBaricenter();

        mesh.Split(xutils, center.X, out var left, out var right);

        ((MeshT)left).TexturesStrategy = TexturesStrategy.Repack;
        ((MeshT)right).TexturesStrategy = TexturesStrategy.Repack;

        left.WriteObj(Path.Combine(testPath, "left.obj"));
        right.WriteObj(Path.Combine(testPath, "right.obj"));
    }

    [Test]
    public void Image_TestDrawImage()
    {
        var imagePath = "TestData/cube/pic5.jpg";
        var imagePath2 = "TestData/cube/pic6.jpg";
        var imagePath3 = "TestData/cube/pic3.jpg";
        var imagePath4 = "TestData/cube/pic1.jpg";

        var testPath = GetTestOutputPath(nameof(Image_TestDrawImage));

        using var image = Image.Load<Rgba32>(imagePath);
        using var image2 = Image.Load<Rgba32>(imagePath2);
        using var image3 = Image.Load<Rgba32>(imagePath3);
        using var image4 = Image.Load<Rgba32>(imagePath4);

        using var newImage = new Image<Rgba32>(image.Width * 2, image.Height * 2);

        Common.CopyImage(image, newImage, 0, 0, image.Width, image.Height, 0, 0);
        Common.CopyImage(image2, newImage, 0, 0, image2.Width, image2.Height, image.Width, 0);
        Common.CopyImage(image3, newImage, 0, 0, image3.Width, image3.Height, 0, image.Height);
        Common.CopyImage(image4, newImage, 0, 0, image4.Width, image4.Height, image.Width, image.Height);

        newImage.Save(Path.Combine(testPath, "collage.jpg"));
    }

    [Test]
    public void Image_TestHalfImage()
    {

        var testPath = GetTestOutputPath(nameof(Image_TestHalfImage));

        var sourcePath = Path.Combine(TestDataPath, "cube/pic1.jpg");
        using var image = Image.Load<Rgba32>(sourcePath);

        using var newImage = new Image<Rgba32>(image.Width, image.Height);

        Common.CopyImage(image, newImage, 0, 0, image.Width / 2, image.Height, 0, 0);
        newImage.SaveAsJpeg(Path.Combine(testPath, "out.jpg"));
    }

    [Test]
    public void Orientation_TestOk()
    {
        var v1 = new Vertex3(0, 0, 0);
        var v2 = new Vertex3(1, 0, 0);
        var v3 = new Vertex3(0, 1, 0);

        var o = Common.Orientation(v1, v2, v3);

        o.Z.ShouldBe(1);
        o.X.ShouldBe(0);
        o.Y.ShouldBe(0);
    }


    [Test]
    public void Orientation_TestZero()
    {
        var v1 = new Vertex3(0, 0, 0);
        var v2 = new Vertex3(0, 0, 0);
        var v3 = new Vertex3(0, 0, 0);

        var o = Common.Orientation(v1, v2, v3);

        o.Z.ShouldBe(0);
        o.X.ShouldBe(0);
        o.Y.ShouldBe(0);
    }

    [Test]
    public void Orientation_TestCubeMesh()
    {
        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2/cube.obj"));

        var orientation = mesh.GetAverageOrientation();

        orientation.X.ShouldBe(0);
        orientation.Y.ShouldBe(0);
        orientation.Z.ShouldBe(0);
    }

    [Test]
    public void Orientation_TestBrighton()
    {

        using var fs = new TestFS(BrightonTexturingTestUrl, nameof(Mesh3Tests));

        var mesh = (MeshT)MeshUtils.LoadMesh(Path.Combine(fs.TestFolder, "odm_textured_model_geo.obj"));

        var orientation = mesh.GetAverageOrientation();

    }
}