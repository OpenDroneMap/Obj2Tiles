using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeshDecimatorCore.Math;
using NUnit.Framework;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages;
using Obj2Tiles.Stages.Model;
using Shouldly;

namespace Obj2Tiles.Test;

/// <summary>
/// What the decimation and the splitting keep in memory, and how many levels of detail (LODs) are decimated at the same
/// time.
/// </summary>
[NonParallelizable]
public class StageMemoryTests
{
    private const long GiB = 1L << 30;
    private const long MiB = 1L << 20;

    // Of a wait that only a defect makes as long.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.GetFullPath(Path.Combine("TestOutput", nameof(StageMemoryTests), TestContext.CurrentContext.Test.ID));
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, true);

    // A wavy surface of side * side quads, so that each LOD has a different file.
    private static ObjMesh Surface(int side)
    {
        var points = side + 1;
        var vertices = Enumerable.Range(0, points * points)
            .Select(i => new Vector3d(i % points, i / points, Math.Sin(i % points * 0.7) * Math.Cos(i / points * 0.5)))
            .ToArray();
        var indices = Enumerable.Range(0, side * side)
            .Select(i => i / side * points + i % side)
            .SelectMany(a => new[] { a, a + 1, a + points, a + 1, a + points + 1, a + points })
            .ToArray();

        return new ObjMesh(vertices, indices);
    }

    private string SurfaceFile(int side)
    {
        var path = Path.Combine(_folder, "surface.obj");
        Surface(side).WriteFile(path);
        return path;
    }

    private (float Quality, string DestFile)[] Lods(string folder) =>
    [
        .. new[] { 0.75f, 0.5f, 0.25f }.Select((quality, i) =>
            (quality, Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, folder)).FullName, $"lod_{i}.obj")))
    ];

    // Calls onLine with each line that is written to it.
    private sealed class LineWriter(Action<string> onLine) : StringWriter
    {
        public override void WriteLine(string? value) => onLine(value ?? "");
        public override void WriteLine(string format, object? arg0, object? arg1) => onLine(string.Format(CultureInfo.InvariantCulture, format, arg0, arg1));
        public override void WriteLine(string format, object? arg0, object? arg1, object? arg2) => onLine(string.Format(CultureInfo.InvariantCulture, format, arg0, arg1, arg2));
        public override void WriteLine(string format, params object?[] arg) => onLine(string.Format(CultureInfo.InvariantCulture, format, arg));
    }

    private static async Task WithLog(Action<string> onLine, Func<Task> action)
    {
        var console = Console.Out;
        Console.SetOut(new LineWriter(line =>
        {
            lock (console)
                onLine(line);
        }));
        try
        {
            await action();
        }
        finally
        {
            Console.SetOut(console);
        }
    }

    // Small models: as fast as ever.
    [TestCase(278_314, 194_678, 3, 16, ExpectedResult = 3)]
    [TestCase(772_263, 396_791, 3, 16, ExpectedResult = 3)]
    // Triangles that share their vertices, up to the largest model whose three LODs fit in the memory of the work arrays.
    [TestCase(4_800_000, 2_400_000, 3, 16, ExpectedResult = 3)]
    // Two LODs of it fit.
    [TestCase(5_000_000, 2_500_000, 3, 64, ExpectedResult = 2)]
    [TestCase(7_200_000, 3_600_000, 3, 64, ExpectedResult = 2)]
    // One LOD at a time, also if not even one fits.
    [TestCase(8_000_000, 4_000_000, 3, 64, ExpectedResult = 1)]
    [TestCase(15_347_535, 8_066_522, 3, 64, ExpectedResult = 1)]
    [TestCase(15_258_490, 15_744_784, 3, 64, ExpectedResult = 1)]
    [TestCase(int.MaxValue, int.MaxValue, 3, 64, ExpectedResult = 1)]
    // Triangles that share no vertex need more memory.
    [TestCase(1_700_000, 5_100_000, 3, 16, ExpectedResult = 3)]
    [TestCase(1_900_000, 5_700_000, 3, 64, ExpectedResult = 2)]
    [TestCase(2_600_000, 7_800_000, 3, 64, ExpectedResult = 2)]
    [TestCase(2_800_000, 8_400_000, 3, 64, ExpectedResult = 1)]
    [TestCase(4_800_000, 14_400_000, 3, 64, ExpectedResult = 1)]
    // A process that may use 2 GiB has room for fewer LODs. Without a known limit, the memory of the work arrays is the limit.
    [TestCase(2_000_000, 1_000_000, 3, 16, ExpectedResult = 3)]
    [TestCase(2_000_000, 1_000_000, 3, 2, ExpectedResult = 2)]
    [TestCase(2_000_000, 6_000_000, 3, 2, ExpectedResult = 1)]
    [TestCase(2_000_000, 1_000_000, 3, 0, ExpectedResult = 3)]
    [TestCase(15_347_535, 8_066_522, 3, 0, ExpectedResult = 1)]
    // Never more than the LODs, and a valid number if none is decimated (--lods 1).
    [TestCase(1, 3, 1, 16, ExpectedResult = 1)]
    [TestCase(1, 3, 0, 16, ExpectedResult = 1)]
    public int LodsInParallel_OfAModel_FitInTheMemoryOfTheWorkArrays(int triangles, int vertices, int lods, int availableGiB) =>
        StagesFacade.LodsInParallel(triangles, vertices, lods, availableGiB * GiB);

    [Test]
    public async Task DecimateLods_OneAtATime_HasTheFilesOfTheParallelOnes()
    {
        var source = Surface(60);
        var serial = Lods("serial");
        var parallel = Lods("parallel");

        await StagesFacade.DecimateLods(source, "surface.obj", serial, DecimationMode.Standard, 1, () => { });
        await StagesFacade.DecimateLods(source, "surface.obj", parallel, DecimationMode.Standard, 3, () => { });

        for (var i = 0; i < serial.Length; i++)
            File.ReadAllBytes(serial[i].DestFile).ShouldBe(File.ReadAllBytes(parallel[i].DestFile));
        serial.Select(lod => new FileInfo(lod.DestFile).Length).ShouldBeUnique();
    }

    [Test]
    public async Task DecimateLods_OneAtATime_WritesEachLodBeforeTheNextBegins()
    {
        var events = new StringBuilder();

        await WithLog(line => events.Append(line.StartsWith(" -> Decimating") ? "[" : line.StartsWith(" ?> Output") ? "]" : ""),
            () => StagesFacade.DecimateLods(Surface(60), "surface.obj", Lods("lods"), DecimationMode.Standard, 1,
                () => events.Append('!')));

        events.ToString().ShouldBe("[]![]![]!");
    }

    [TestCase(1)]
    [TestCase(3)]
    public async Task DecimateLods_WithALodThatFails_ThrowsTheExceptionItself(int lodsInParallel)
    {
        var lods = Lods("lods");
        // No file can be written where a folder is.
        Directory.CreateDirectory(lods[1].DestFile);

        // The run ends with the message of the exception: the one of an AggregateException says nothing.
        await Should.ThrowAsync<UnauthorizedAccessException>(() =>
            StagesFacade.DecimateLods(Surface(20), "surface.obj", lods, DecimationMode.Standard, lodsInParallel, () => { }));
    }

    // An inlined method has no frame of its own, and the model would stay reachable from the frame of the test.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Source, Task Decimation) DecimationOfADroppedModel(
        (float Quality, string DestFile)[] lods, int lodsInParallel)
    {
        var source = Surface(60);
        return (new WeakReference(source),
            StagesFacade.DecimateLods(source, "surface.obj", lods, DecimationMode.Standard, lodsInParallel, () => { }));
    }

    [TestCase(1)]
    [TestCase(3)]
    public async Task DecimateLods_WhenAllLodsAreWritten_DoesNotKeepTheModel(int lodsInParallel)
    {
        var (source, decimation) = DecimationOfADroppedModel(Lods("lods"), lodsInParallel);

        // What follows the await may run on the stack of the thread that decimated the last LOD.
        await decimation.ConfigureAwait(false);

        GC.Collect();
        source.IsAlive.ShouldBeFalse();
    }

    [Test]
    public async Task DecimateLods_OneAtATimeWithTwoLodsThatFail_ThrowsTheExceptionOfTheFirstLod()
    {
        var lods = Lods("lods");
        lods[0].DestFile = Path.Combine(_folder, "missing", "lod_0.obj");
        Directory.CreateDirectory(lods[2].DestFile);

        await Should.ThrowAsync<DirectoryNotFoundException>(() =>
            StagesFacade.DecimateLods(Surface(20), "surface.obj", lods, DecimationMode.Standard, 1, () => { }));
    }

    private Task<DecimateResult> Decimate(string input, long availableMemory, ProgressReporter? progress = null) =>
        StagesFacade.Decimate(input, Directory.CreateDirectory(Path.Combine(_folder, "decimated")).FullName, 4,
            DecimationMode.Standard, false, progress, availableMemory);

    [Test]
    public async Task Decimate_WithoutMemoryForTwoLods_DecimatesOneAtATime()
    {
        var input = SurfaceFile(60);
        // The work arrays of a LOD need 1.5 MiB: 1 MiB for the triangles and 0.5 MiB for the vertices. The half of 4 MiB is
        // enough for the triangles of two LODs.
        var events = new StringBuilder();

        await WithLog(line => events.Append(line.StartsWith(" -> Decimating") ? "[" : line.StartsWith(" ?> Output") ? "]" : ""),
            () => Decimate(input, 4 * MiB));

        events.ToString().ShouldBe("[][][]");
    }

    [Test]
    public async Task Decimate_WithMemoryForAllLods_DecimatesAllAtTheSameTime()
    {
        var input = SurfaceFile(60);
        using var begun = new CountdownEvent(3);
        var allBegun = false;

        // The first LOD that ends (the first step is the copied source) does not free its place until the others began.
        var progress = new ProgressReporter(new LineWriter(line =>
        {
            if (JsonDocument.Parse(line).RootElement.GetProperty("done").GetInt32() == 2)
                allBegun = begun.Wait(Timeout);
        }));

        await WithLog(line =>
        {
            if (line.StartsWith(" -> Decimating"))
                begun.Signal();
        }, () => Decimate(input, 16 * GiB, progress));

        allBegun.ShouldBeTrue();
    }

    [Test]
    public async Task Decimate_WhenAllLodsAreWritten_DoesNotKeepTheModel()
    {
        var input = SurfaceFile(500);
        var before = GC.GetTotalMemory(true);
        var atTheEnd = long.MaxValue;

        await WithLog(line =>
        {
            if (line.StartsWith(" ?> Decimation done"))
                atTheEnd = GC.GetTotalMemory(true) - before;
        }, () => Decimate(input, 16 * GiB));

        // The model of 500 thousand triangles is 11 MiB.
        atTheEnd.ShouldBeLessThan(6 * MiB);
    }

    [Test]
    public async Task Decimate_WhileALodIsWritten_DoesNotKeepTheWorkArrays()
    {
        var source = Surface(300);
        var before = GC.GetTotalMemory(true);
        var atTheWrite = long.MaxValue;

        // The log line after the write of the LOD, in the method that writes it.
        await WithLog(line =>
        {
            if (line.StartsWith(" ?> Output"))
                atTheWrite = GC.GetTotalMemory(true) - before;
        }, () => StagesFacade.DecimateLods(source, "surface.obj", [Lods("lods")[1]], DecimationMode.Standard, 1, () => { }));

        // The decimated mesh of 90 thousand triangles is 2.2 MiB, the work arrays more than 30 MiB.
        atTheWrite.ShouldBeLessThan(15 * MiB);
        GC.KeepAlive(source);
    }

    [Test]
    public async Task Split_WhileTheTilesAreWritten_DoesNotKeepTheMeshesTheyAreCutFrom()
    {
        var input = SurfaceFile(300);

        var before = GC.GetTotalMemory(true);
        var mesh = MeshUtils.LoadMesh(input);
        var meshSize = GC.GetTotalMemory(true) - before;
        GC.KeepAlive(mesh);
        mesh = null;

        before = GC.GetTotalMemory(true);
        var atTheWrites = new List<long>();
        var progress = new ProgressReporter(new LineWriter(line =>
        {
            var step = JsonDocument.Parse(line).RootElement;
            if (step.TryGetProperty("lod", out _) && step.GetProperty("done").GetInt32() > 0)
                atTheWrites.Add(GC.GetTotalMemory(true) - before);
        }));
        await StagesFacade.Split([input], Path.Combine(_folder, "tiles"), 2, false,
            splitPointStrategy: SplitPointStrategy.VertexMedian, progress: progress);

        // The tiles are the whole model once. The mesh of the split plan, the mesh they are cut from and the halves and
        // quadrants between them were as large again each, until the last tile was written: the least of the values has
        // none of the memory that the writing of a tile takes for a moment.
        atTheWrites.Min().ShouldBeLessThan(meshSize * 3 / 2);
    }
}
