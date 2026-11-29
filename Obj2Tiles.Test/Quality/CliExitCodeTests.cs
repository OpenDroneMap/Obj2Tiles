using System.IO;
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

    // A statement that cannot be read is refused with exit code 2 and its line, whichever stage reads it first.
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
}
