using System.IO;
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
    public void WhatTilingWouldLeaveOut_isAWarning_andRefusedUnderStrict(string name, string message, string obj,
        string? mtl)
    {
        using var dataset = QualityDataset.Generated(name, obj, mtl);
        var folder = CliHarness.FreshOutputFolder("strict-" + name);
        string[] Args(string output) => [dataset.InputObj, Path.Combine(folder, output), "--local", "--lods", "2"];

        var lenient = CliHarness.RunCli(Args("lenient"), workingDir: folder);

        lenient.ExitCode.ShouldBe(0, lenient.Tail);
        lenient.Stdout.ShouldContain($" !> Warning: {message}");

        var strict = CliHarness.RunCli([.. Args("strict"), "--strict"], workingDir: folder);

        strict.ExitCode.ShouldBe(2, strict.Tail);
        strict.Stderr.Trim().ShouldBe(message);
        Directory.Exists(Path.Combine(folder, "strict")).ShouldBeFalse("a refused run must not leave its output folder");
    }
}
