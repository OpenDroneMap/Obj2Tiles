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
}
