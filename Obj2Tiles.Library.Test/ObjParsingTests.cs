using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Obj2Tiles.Common;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;
using Shouldly;

namespace Obj2Tiles.Library.Test;

/// <summary>
/// Tests for MeshUtils.LoadMesh — the OBJ parser used by the splitting stage.
/// Covers all OBJ format corner cases and validates fixes for Issues #35, #60, #64.
/// </summary>
public class ObjParsingTests
{
    private const string TestDataPath = "TestData";

    // --- Vertex parsing ---

    [Test]
    public void LoadMesh_Triangle_ParsesVerticesAndFaces()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "triangle.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(4);
        mesh.FacesCount.ShouldBe(2);
    }

    [Test]
    public void LoadMesh_ScientificNotation_ParsesCorrectly()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "scientific-notation.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(3);
        mesh.FacesCount.ShouldBe(1);

        // v 1.5e-3 2.0e2 -3.1e1 → (0.0015, 200, -31)
        var bounds = mesh.Bounds;
        bounds.Min.X.ShouldBe(0.0, tolerance: 0.01);
        bounds.Max.Y.ShouldBe(200.0, tolerance: 0.01);
    }

    [Test]
    public void LoadMesh_CommentsAndBlanks_IgnoredCorrectly()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "comments-and-blanks.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(3);
        mesh.FacesCount.ShouldBe(1);
    }

    [Test]
    public void LoadMesh_EmptyFile_ReturnsEmptyMesh()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "empty.obj"));

        mesh.VertexCount.ShouldBe(0);
        mesh.FacesCount.ShouldBe(0);
    }

    [Test]
    public void LoadMesh_OnlyVertices_NoFaces()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "only-vertices.obj"));

        mesh.VertexCount.ShouldBe(4);
        mesh.FacesCount.ShouldBe(0);
    }

    // --- Face format variants ---

    [Test]
    public void LoadMesh_FaceFormatV_VN_ParsesCorrectly()
    {
        // f v//vn format — normals are recognized but ignored, mesh is non-textured
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "triangle-normals.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(3);
        mesh.FacesCount.ShouldBe(1);
    }

    [Test]
    public void LoadMesh_FaceFormatV_VT_VN_ParsesCorrectly()
    {
        // f v/vt/vn format — produces MeshT
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "triangle-vt-vn.obj"));

        mesh.ShouldBeOfType<MeshT>();
        mesh.VertexCount.ShouldBe(3);
        mesh.FacesCount.ShouldBe(1);
    }

    // --- Quad and N-gon triangulation (Fixed: Issue #60) ---

    [Test]
    public void LoadMesh_QuadFace_TriangulatedTo2Triangles()
    {
        // Fixed: Issue #60 — quads were silently ignored, now fan-triangulated
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "quad.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(4);
        mesh.FacesCount.ShouldBe(2); // quad → 2 triangles via fan triangulation
    }

    [Test]
    public void LoadMesh_NgonFace_TriangulatedCorrectly()
    {
        // Fixed: Issue #60 — n-gons (5+ vertices) now fan-triangulated
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "ngon.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(5);
        mesh.FacesCount.ShouldBe(3); // pentagon → 3 triangles via fan triangulation
    }

    // --- UV coordinates outside 0 to 1 (Issue #35) ---

    [Test]
    public void LoadMesh_UvOutsideUnitRange_KeptAsWritten()
    {
        // Issue #35: such a model loads, and its coordinates are the ones in the file (a texture repeats).
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "triangle-uv-negative.obj"));

        var textured = mesh.ShouldBeOfType<MeshT>();
        textured.VertexCount.ShouldBe(3);
        textured.FacesCount.ShouldBe(1);
        textured.TextureVertices.Select(v => (v.X, v.Y)).ToArray()
            .ShouldBe([(-0.5, 1.5), (2.3, -0.2), (0.5, 0.5)]);
    }

    // --- Line element skipping (Fixed: Issue #64) ---

    [Test]
    public void LoadMesh_LineElement_SkippedGracefully()
    {
        // Fixed: Issue #64 — 'l' elements now skipped instead of throwing NotSupportedException
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "triangle-with-lines.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(4);
        mesh.FacesCount.ShouldBe(1);
    }

    [Test]
    public void LoadMesh_CstypeElement_StillThrows()
    {
        // Curvilinear elements remain unsupported: they refuse the model, naming the line
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "v 0 0 0\nv 1 0 0\nv 0.5 1 0\ncstype bezier\nf 1 2 3\n");
            Should.Throw<InputRefusedException>(() => MeshUtils.LoadMesh(tempFile)).Message.ShouldContain("line 4");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    // --- Degenerate faces ---

    [Test]
    public void LoadMesh_DegenerateFace_LoadsWithoutCrash()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "degenerate-faces.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.FacesCount.ShouldBe(2); // both faces loaded, even the degenerate one
    }

    // --- Material handling ---

    [Test]
    public void LoadMesh_MultiMaterial_ParsesMaterials()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "multi-material.obj"), out var deps);

        mesh.ShouldBeOfType<MeshT>();
        mesh.FacesCount.ShouldBe(4);
        deps.Length.ShouldBeGreaterThan(0); // mtl file is a dependency
    }

    [Test]
    public void LoadMesh_MtlFileNameWithSpaces_LoadsMaterialsCorrectly()
    {
        // Fixed: mtllib line with spaces in the filename was truncated to the first
        // word (segs.Length == 2 guard), so the MTL was never loaded and every
        // subsequent usemtl threw "Material X not found".
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "spaced-mtllib.obj"), out var deps);

        mesh.ShouldBeOfType<MeshT>();
        mesh.FacesCount.ShouldBe(1);
        deps.Length.ShouldBeGreaterThan(0);
    }

    [Test]
    public void LoadMesh_MissingMtlFile_IsRefused()
    {
        // mtllib points to a non-existent file → the model is refused, naming the file (not "Access denied")
        Should.Throw<InputRefusedException>(() =>
            MeshUtils.LoadMesh(Path.Combine(TestDataPath, "mtllib-missing.obj"))).Message.ShouldContain("material library");
    }

    // --- Leading whitespace handling ---

    [Test]
    public void LoadMesh_LeadingWhitespaceOnMtlLib_DoesNotThrow()
    {
        // OBJ files from some exporters (e.g., WebODM/ODM) may have leading whitespace
        // (tabs or spaces) before directive keywords. The parser splits on spaces only,
        // so a leading tab causes "mtllib" to become "\tmtllib" which does not match
        // the switch case, leaving materialsDict empty and every "usemtl" throwing
        // "Material X not found".
        using var area = new TestArea("LeadingWhitespaceMtlLib");
        var mtl = Path.Combine(area.TestFolder, "model.mtl");
        File.WriteAllText(mtl, "newmtl matA\n");

        var obj = Path.Combine(area.TestFolder, "model.obj");
        File.WriteAllText(obj,
            "\tmtllib model.mtl\r\n" +     // leading tab
            "v 0 0 0\r\n" +
            "vt 0 0\r\n" +
            "v 1 0 0\r\n" +
            "vt 1 0\r\n" +
            "v 0 1 0\r\n" +
            "vt 0 1\r\n" +
            "\tusemtl matA\r\n" +         // leading tab
            "f 1/1 2/2 3/3\r\n");

        var mesh = MeshUtils.LoadMesh(obj);

        mesh.ShouldBeOfType<MeshT>();
        mesh.FacesCount.ShouldBe(1);
    }

    [Test]
    public void LoadMesh_LeadingWhitespaceOnAllKeywords_ParsesCorrectly()
    {
        // Ensure leading whitespace (tabs, spaces) is handled for all directive types
        using var area = new TestArea("LeadingWhitespaceAll");
        var obj = Path.Combine(area.TestFolder, "model.obj");
        File.WriteAllText(obj,
            "\tv 0 0 0\r\n" +             // leading tab on vertex
            "    vt 0 0\r\n" +            // leading spaces on texcoord
            "\tv 1 0 0\r\n" +             // leading tab
            "    vt 1 0\r\n" +
            "\tv 0 1 0\r\n" +             // leading tab
            "    vt 0 1\r\n" +
            "\t\tvn 0 1 0\r\n" +          // leading tabs on normal (skipped, but should not crash)
            "f 1/1 2/2 3/3\r\n" +         // normal face
            "\t\tv 0.5 0.5 0\r\n" +       // leading tabs on vertex
            "\t\tvt 0.5 0.5\r\n" +
            "\t\tf 1/1 2/2 4/4\r\n");     // leading tabs on face

        var mesh = MeshUtils.LoadMesh(obj);

        // No material, so no texture: the texture coordinates are not kept.
        mesh.ShouldBeOfType<Mesh>();
        // Without TrimStart, the second face (leading tabs) would be silently skipped.
        // With the fix, both faces are parsed.
        mesh.FacesCount.ShouldBe(2);
    }

    // --- Normals parsing (Fixed: segs.Length condition) ---

    [Test]
    public void LoadMesh_FileWithNormals_DoesNotThrow()
    {
        // Fixed: vn case had wrong segs.Length == 3 (should be >= 4)
        // The normals are recognized and skipped without error
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube2", "cube.obj"));

        mesh.ShouldBeOfType<MeshT>();
        mesh.FacesCount.ShouldBe(12);
    }

    // --- Cube geometry validation ---

    [Test]
    public void LoadMesh_Cube3D_CorrectBounds()
    {
        var mesh = MeshUtils.LoadMesh(Path.Combine(TestDataPath, "cube-3d.obj"));

        mesh.ShouldBeOfType<Mesh>();
        mesh.VertexCount.ShouldBe(8);
        mesh.FacesCount.ShouldBe(12);

        var bounds = mesh.Bounds;
        bounds.Min.X.ShouldBe(-1.0);
        bounds.Min.Y.ShouldBe(-1.0);
        bounds.Min.Z.ShouldBe(-1.0);
        bounds.Max.X.ShouldBe(1.0);
        bounds.Max.Y.ShouldBe(1.0);
        bounds.Max.Z.ShouldBe(1.0);
    }

    // --- Statements that cannot be read refuse the model, naming the line ---

    private static IMesh LoadText(string obj)
    {
        var folder = Path.Combine(Path.GetTempPath(), "o2t-objparsing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "model.obj");
            File.WriteAllText(file, obj);
            return MeshUtils.LoadMesh(file);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string RefusalOf(string obj) => Should.Throw<InputRefusedException>(() => LoadText(obj)).Message;

    [Test]
    public void LoadMesh_FaceUsingAVertexThatIsNotThere_IsRefusedNamingTheLine()
    {
        RefusalOf("v 0 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 9\n")
            .ShouldBe("model.obj line 4: the face uses vertex 9, but only 3 vertices come before it.");
    }

    [Test]
    public void LoadMesh_FaceWithTwoCorners_IsRefused()
    {
        RefusalOf("v 0 0 0\nv 1 0 0\nf 1 2\n").ShouldBe("model.obj line 3: \"f\" needs 3 corners, and this one has 2.");
    }

    [Test]
    public void LoadMesh_RelativeIndices_CountBackFromTheLastVertex()
    {
        var mesh = (Mesh)LoadText("v 9 9 9\nv 0 0 0\nv 1 0 0\nv 1 1 0\nf -3 -2 -1\n");

        mesh.FacesCount.ShouldBe(1);
        var face = mesh.Faces[0];
        (face.IndexA, face.IndexB, face.IndexC).ShouldBe((1, 2, 3));
    }

    // A coordinate that is not a finite number gave a tileset with "Infinity" or "NaN" bounds, and the decimation
    // read a word that is not a number as 0 while the splitting failed on it.
    [TestCase("v 0 0 abc", "coordinate \"abc\"")]
    [TestCase("v NaN 0 0", "coordinate \"NaN\"")]
    [TestCase("v 1e400 0 0", "coordinate \"1e400\"")]
    [TestCase("v 0 -Infinity 0", "coordinate \"-Infinity\"")]
    [TestCase("v 0 0 1,5", "coordinate \"1,5\"")]
    [TestCase("v 0 0 0 1 abc 1", "colour \"abc\"")]
    [TestCase("vt 0 nan", "texture coordinate \"nan\"")]
    public void LoadMesh_NumberThatIsNotFinite_IsRefusedNamingTheLine(string statement, string what)
    {
        RefusalOf("v 0 0 0\nv 1 0 0\n" + statement + "\nv 0 1 0\nf 1 2 4\n")
            .ShouldBe($"model.obj line 3: the {what} is not a finite number.");
    }
}
