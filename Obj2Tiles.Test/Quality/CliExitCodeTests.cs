using System.IO;
using System.Linq;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Test.Quality;

/// <summary>
/// Process exit codes of informational invocations and of models that cannot be tiled (batch/CI callers rely on
/// them).
/// </summary>
[TestFixture]
[Category("QualityGate")]
public class CliExitCodeTests
{
    [TestCase("--help")]
    [TestCase("--version")]
    public void InformationalFlag_exitsWithZero(string flag)
    {
        var run = CliHarness.RunCli(new[] { flag }, workingDir: Path.GetTempPath());

        run.ExitCode.ShouldBe(0, run.Tail);
    }

    private const string NoFaces = "model.obj has no faces to tile: it may be empty or not an OBJ model.";

    private const string NoArea =
        "model.obj has no face with an area to tile: the corners of each face are at one point or on one line.";

    // Vertices only: no level would have triangles, and the tileset infinite geometric errors.
    [TestCase(1)]
    [TestCase(3)]
    public void ModelWithoutFaces_isRefusedWithExitCode2(int lods)
    {
        using var dataset = QualityDataset.Generated("no-faces", "v 0 0 0\nv 1 0 0\nv 0 1 0\n");
        var output = Path.Combine(CliHarness.FreshOutputFolder($"{nameof(ModelWithoutFaces_isRefusedWithExitCode2)}_{lods}"), "out");

        var run = CliHarness.RunCli(new[] { "--local", "--lods", lods.ToString(), dataset.InputObj, output });

        run.ExitCode.ShouldBe(2, run.Tail);
        run.Stderr.Trim().ShouldBe(NoFaces);
        File.Exists(Path.Combine(output, "tileset.json")).ShouldBeFalse();
    }

    // A file that is not a model, such as an empty upload or a web page saved under the model's name, or a model
    // whose faces have no area (the decimation drops every one of them), is refused with exit code 2 and one line on
    // stderr naming the file, and nothing is written.
    [TestCase("empty", "", NoFaces)]
    [TestCase("html", "<!DOCTYPE html>\n<html><head><title>Sign in</title></head>\n<body><p>Sign in.</p></body></html>\n",
        NoFaces)]
    [TestCase("one-point", "v 0 0 0\nv 0 0 0\nv 0 0 0\nv 0 0 0\nf 1 2 3\nf 1 3 4\n", NoArea)]
    [TestCase("one-line", "v 0 0 0\nv 1 0 0\nv 2 0 0\nv 3 0 0\nf 1 2 3\nf 1 3 4\n", NoArea)]
    public void FileThatIsNotAModel_isRefusedWithExitCode2(string name, string content, string message)
    {
        var folder = CliHarness.FreshOutputFolder("not-a-model-" + name);
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, content);
        var output = Path.Combine(folder, "out");

        var run = CliHarness.RunCli(new[] { input, output, "--local" }, workingDir: folder);

        run.ExitCode.ShouldBe(2, run.Tail);
        run.Stderr.Trim().ShouldBe(message);
        Directory.Exists(output).ShouldBeFalse("a refused run must not leave its output folder");
    }

    // A statement that cannot be read is refused with exit code 2 and its line, whichever stage reads it first, also
    // without --strict.
    [TestCase("missing-vertex", "v 0 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 9\n",
        "model.obj line 4: the face uses vertex 9, but only 3 vertices come before it.")]
    [TestCase("nan", "v NaN 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 3\n",
        "model.obj line 1: the coordinate \"NaN\" is not a finite number.")]
    [TestCase("overflow", "v 1e400 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 3\n",
        "model.obj line 1: the coordinate \"1e400\" is not a finite number.")]
    [TestCase("not-a-number", "v 0 0 0\nv 1 0 0\nv 1 1 abc\nf 1 2 3\n",
        "model.obj line 3: the coordinate \"abc\" is not a finite number.")]
    public void StatementThatCannotBeRead_isRefusedWithExitCode2AndItsLine(string name, string content, string message)
    {
        var folder = CliHarness.FreshOutputFolder("unreadable-" + name);
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, content);

        var run = CliHarness.RunCli(new[] { input, Path.Combine(folder, "out"), "--local" }, workingDir: folder);

        run.ExitCode.ShouldBe(2, run.Tail);
        run.Stderr.Trim().ShouldBe(message);
    }

    [Test]
    public void RefusedRun_keepsAnOutputFolderThatWasThereBefore()
    {
        var folder = CliHarness.FreshOutputFolder("refused-existing-output");
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, "");
        var output = Path.Combine(folder, "out");
        Directory.CreateDirectory(output);

        var run = CliHarness.RunCli(new[] { input, output, "--local" }, workingDir: folder);

        run.ExitCode.ShouldBe(2, run.Tail);
        Directory.Exists(output).ShouldBeTrue("the run did not make the output folder, so it must not remove it");
    }

    [Test]
    public void ModelOfFacesWithFiveCorners_isTiled()
    {
        // The decimation left such faces out, so the model was taken for one without faces.
        var folder = CliHarness.FreshOutputFolder("pentagons");
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, "v 0 0 0\nv 1 0 0\nv 2 1 0\nv 1 2 0\nv 0 1 0\nv 0 1 1\nf 1 2 3 4 5\nf 1 2 3 4 6\n");
        var output = Path.Combine(folder, "out");

        var run = CliHarness.RunCli(new[] { input, output, "--local", "--lods", "2" }, workingDir: folder);

        run.ExitCode.ShouldBe(0, run.Tail);
        File.ReadAllText(Path.Combine(output, "tileset.json")).ShouldNotContain("Infinity");
    }

    [Test]
    public void ModelOfAQuadAndItsTwoTriangles_isTiled()
    {
        // A quad followed by the two triangles it is made of: cut into the fan, the quad repeated them exactly and
        // the decimation left no triangle, so the tileset's geometric error was not finite.
        var folder = CliHarness.FreshOutputFolder("quad-and-its-triangles");
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, "v 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nf 4 3 2 1\nf 4 3 2\nf 4 2 1\n");
        var output = Path.Combine(folder, "out");

        var run = CliHarness.RunCli(new[] { input, output, "--local", "--lods", "3" }, workingDir: folder);

        run.ExitCode.ShouldBe(0, run.Tail);
    }

    // What tiling would leave out of a model is a warning naming the line, and --strict refuses the model with the
    // same message instead, writing nothing.
    [TestCase("missing-texture", "model.mtl line 3: the texture \"skin.png\" is not in the model's folder.",
        "mtllib model.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nusemtl skin\nf 1/1 2/2 3/3\nf 1/1 3/3 4/4\n",
        "newmtl skin\nKd 1 1 1\nmap_Kd skin.png\n")]
    [TestCase("missing-normal", "model.obj line 5: the face uses normal 1, but no normals come before it.",
        "v 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nf 1//1 2//1 3//1\nf 1 3 4\n", null)]
    public void WhatTilingWouldLeaveOut_isAWarning_andRefusedUnderStrict(string name, string message, string obj,
        string? mtl)
    {
        using var dataset = QualityDataset.Generated(name, obj, mtl);
        var folder = CliHarness.FreshOutputFolder("strict-" + name);
        string[] Args(string output) => [dataset.InputObj, Path.Combine(folder, output), "--local", "--lods", "2"];

        var lenient = CliHarness.RunCli(Args("lenient"), workingDir: folder);

        lenient.ExitCode.ShouldBe(0, lenient.Tail);
        // Both OBJ readers, and every LOD's read of the MTL, meet the same problem: it is written once.
        Lines(lenient.Stdout).Count(line => line == $" !> Warning: {message}").ShouldBe(1, lenient.Tail);

        var strict = CliHarness.RunCli([.. Args("strict"), "--strict"], workingDir: folder);

        strict.ExitCode.ShouldBe(2, strict.Tail);
        strict.Stderr.Trim().ShouldBe(message);
        Directory.Exists(Path.Combine(folder, "strict")).ShouldBeFalse("a refused run must not leave its output folder");
    }

    // After the first ten warnings the rest are only counted, in one closing line.
    [Test]
    public void WarningsAfterTheFirstTen_areCountedInOneLine()
    {
        // A strip of twelve triangles, each naming a normal the model does not have: twelve warnings.
        var obj = new System.Text.StringBuilder();
        for (var i = 0; i <= 6; i++)
            obj.Append($"v {i} 0 0\nv {i} 1 {i % 2}\n");
        for (var i = 0; i < 6; i++)
        {
            var (a, b) = (2 * i + 1, 2 * i + 2);
            obj.Append($"f {a}//1 {b}//1 {a + 2}//1\nf {b}//1 {b + 2}//1 {a + 2}//1\n");
        }

        using var dataset = QualityDataset.Generated("many-warnings", obj.ToString());
        var folder = CliHarness.FreshOutputFolder("many-warnings");

        var run = CliHarness.RunCli([dataset.InputObj, Path.Combine(folder, "out"), "--local", "--lods", "2"],
            workingDir: folder);

        run.ExitCode.ShouldBe(0, run.Tail);
        Lines(run.Stdout).Count(line => line.StartsWith(" !> Warning: ")).ShouldBe(10, run.Tail);
        Lines(run.Stdout).ShouldContain(" !> 12 warnings about the input in all; the first 10 are above.");
    }

    // A texture the MTL names outside the model's folder ("../textures/skin.png") is in the tileset, and --strict
    // does not refuse the model for it: the copy of the MTL the tiling reads names the texture where it was copied.
    // Metashape writes the names of both files in quotes, which are not part of the names.
    [TestCase("outside", "model.mtl", "../textures/skin.png")]
    [TestCase("outside-quoted", "\"my model.mtl\"", "\"../textures/my skin.png\"")]
    [TestCase("beside-quoted", "\"my model.mtl\"", "\"my skin.png\"")]
    public void NamedMaterialLibraryAndTexture_areTiled_alsoUnderStrict(string name, string mtllib, string mapKd)
    {
        var folder = CliHarness.FreshOutputFolder("named-files-" + name);
        var modelFolder = Path.Combine(folder, "model");
        var texture = Path.Combine(modelFolder, mapKd.Trim('"'));
        Directory.CreateDirectory(modelFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(texture)!);
        File.WriteAllText(Path.Combine(modelFolder, "model.obj"),
            $"mtllib {mtllib}\nv 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n" +
            "usemtl skin\nf 1/1 2/2 3/3\nf 1/1 3/3 4/4\n");
        File.WriteAllText(Path.Combine(modelFolder, mtllib.Trim('"')),
            $"newmtl skin\nKd 1 1 1\nmap_Kd -s 1 1 1 {mapKd}\n");
        using (var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(16, 16))
            SixLabors.ImageSharp.ImageExtensions.SaveAsPng(image, texture);

        foreach (var strict in new[] { false, true })
        {
            var output = Path.Combine(folder, strict ? "strict" : "lenient");
            string[] args = [Path.Combine(modelFolder, "model.obj"), output, "--local", "--lods", "2"];

            var run = CliHarness.RunCli(strict ? [.. args, "--strict"] : args, workingDir: folder);

            run.ExitCode.ShouldBe(0, run.Tail);
            run.Stdout.ShouldNotContain(" !> Warning: ");
            Directory.GetFiles(Path.Combine(output, "LOD-0"), "*.b3dm")
                .ShouldAllBe(tile => File.ReadAllText(tile).Contains("\"images\""), "every tile has its texture");
        }
    }

    private static string[] Lines(string output) => output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
}
