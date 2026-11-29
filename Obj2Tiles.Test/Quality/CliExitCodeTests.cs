using System.IO;
using System.Linq;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Test.Quality;

/// <summary>Process exit codes of informational invocations (batch/CI callers rely on them).</summary>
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

    // What tiling would leave out of a model is a warning naming the line, and --strict refuses the model with the
    // same message instead, writing nothing.
    [TestCase("bad-number", "model.obj line 2: \"1.2.3\" is not a number.",
        "v 0 0 0\nv 1.2.3 0 0\nv 1 1 0.1\nv 0 1 0\nf 1 2 3\nf 1 3 4\n", null)]
    [TestCase("missing-texture", "model.mtl line 3: the texture \"skin.png\" is not in the model's folder.",
        "mtllib model.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nusemtl skin\nf 1/1 2/2 3/3\nf 1/1 3/3 4/4\n",
        "newmtl skin\nKd 1 1 1\nmap_Kd skin.png\n")]
    [TestCase("missing-normal", "model.obj line 5: the face uses normal 1, but no normals come before it.",
        "v 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nf 1//1 2//1 3//1\nf 1 3 4\n", null)]
    [TestCase("not-finite", "model.obj line 3: \"1e999\" is not a number.",
        "v 0 0 0\nv 1 0 0\nv 1 1 1e999\nv 0 1 0\nf 1 2 3\nf 1 3 4\n", null)]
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
        // Each vertex has three colour channels that are not numbers: twelve warnings.
        using var dataset = QualityDataset.Generated("many-warnings",
            "v 0 0 0 a b c\nv 1 0 0 d e f\nv 1 1 0.1 g h i\nv 0 1 0 j k l\nf 1 2 3\nf 1 3 4\n");
        var folder = CliHarness.FreshOutputFolder("many-warnings");

        var run = CliHarness.RunCli([dataset.InputObj, Path.Combine(folder, "out"), "--local", "--lods", "2"],
            workingDir: folder);

        run.ExitCode.ShouldBe(0, run.Tail);
        Lines(run.Stdout).Count(line => line.StartsWith(" !> Warning: ")).ShouldBe(10, run.Tail);
        Lines(run.Stdout).ShouldContain(" !> 12 warnings about the input in all; the first 10 are above.");
    }

    // A texture the MTL names outside the model's folder ("../textures/skin.png") is in the tileset, and --strict
    // does not refuse the model for it: the copy of the MTL the tiling reads names the texture where it was copied.
    [Test]
    public void TextureOutsideTheModelFolder_isTiled_alsoUnderStrict()
    {
        var folder = CliHarness.FreshOutputFolder("texture-outside-model-folder");
        var modelFolder = Path.Combine(folder, "model");
        var textures = Path.Combine(folder, "textures");
        Directory.CreateDirectory(modelFolder);
        Directory.CreateDirectory(textures);
        File.WriteAllText(Path.Combine(modelFolder, "model.obj"),
            "mtllib model.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0.1\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n" +
            "usemtl skin\nf 1/1 2/2 3/3\nf 1/1 3/3 4/4\n");
        File.WriteAllText(Path.Combine(modelFolder, "model.mtl"),
            "newmtl skin\nKd 1 1 1\nmap_Kd -s 1 1 1 ../textures/skin.png\n");
        using (var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(16, 16))
            SixLabors.ImageSharp.ImageExtensions.SaveAsPng(image, Path.Combine(textures, "skin.png"));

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
