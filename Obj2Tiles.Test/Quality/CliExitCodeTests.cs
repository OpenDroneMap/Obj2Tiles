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

    // A file that is not a model, such as an empty upload or a web page saved under the model's name, is refused with
    // exit code 2 and one line on stderr naming the file, and nothing is written.
    [TestCase("empty", "")]
    [TestCase("html", "<!DOCTYPE html>\n<html><head><title>Sign in</title></head>\n<body><p>Sign in.</p></body></html>\n")]
    public void FileThatIsNotAModel_isRefusedWithExitCode2(string name, string content)
    {
        var folder = CliHarness.FreshOutputFolder("not-a-model-" + name);
        var input = Path.Combine(folder, "model.obj");
        File.WriteAllText(input, content);
        var output = Path.Combine(folder, "out");

        var run = CliHarness.RunCli(new[] { input, output, "--local" }, workingDir: folder);

        run.ExitCode.ShouldBe(2, run.Tail);
        run.Stderr.Trim().ShouldBe("model.obj has no faces to tile: it may be empty or not an OBJ model.");
        Directory.Exists(output).ShouldBeFalse("a refused run must not leave its output folder");
    }
}
