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

    // Vertices only: no level has triangles, so a tileset would have infinite geometric errors.
    [TestCase(1)]
    [TestCase(3)]
    public void ModelWithoutFaces_failsWithExitCodeOne(int lods)
    {
        using var dataset = QualityDataset.Generated("no-faces", "v 0 0 0\nv 1 0 0\nv 0 1 0\n");
        var output = Path.Combine(CliHarness.FreshOutputFolder($"{nameof(ModelWithoutFaces_failsWithExitCodeOne)}_{lods}"), "out");

        var run = CliHarness.RunCli(new[] { "--local", "--lods", lods.ToString(), dataset.InputObj, output });

        run.ExitCode.ShouldBe(1, run.Tail);
        run.Stderr.ShouldContain("has no triangles to tile");
        File.Exists(Path.Combine(output, "tileset.json")).ShouldBeFalse();
    }
}
