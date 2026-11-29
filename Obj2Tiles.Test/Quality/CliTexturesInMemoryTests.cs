using System.IO;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Test.Quality;

/// <summary>
/// Where the CLI keeps the decoded source textures: in a scratch folder among the intermediate files by
/// default, in memory with --textures-in-memory (no scratch folder is made).
/// </summary>
[TestFixture]
[Category("QualityGate")]
public class CliTexturesInMemoryTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void TheTexturesScratchFolder_IsMadeUnlessTexturesInMemory(bool texturesInMemory)
    {
        using var dataset = QualityDataset.CubeTextured();
        var dir = Path.Combine(CliHarness.FreshOutputFolder($"textures-in-memory-{texturesInMemory}"), "out");

        // --keep-intermediate leaves the intermediate folders in <output>/.temp to look at.
        var args = new System.Collections.Generic.List<string>
            { "--local", "--lods", "2", "-d", "1", "--keep-intermediate", dataset.InputObj, dir };
        if (texturesInMemory)
            args.Insert(0, "--textures-in-memory");

        var run = CliHarness.RunCli(args);
        run.ExitCode.ShouldBe(0, run.Tail);

        var scratchFolders = Directory.GetDirectories(Path.Combine(dir, ".temp"), "*-obj2tiles-textures");
        scratchFolders.Length.ShouldBe(texturesInMemory ? 0 : 1);
        foreach (var folder in scratchFolders)
            Directory.GetFiles(folder).ShouldBeEmpty();
    }
}
