using System.Globalization;
using System.Runtime.CompilerServices;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages.Model;

namespace Obj2Tiles.Stages;

/// <summary>
/// The decimation and the splitting of a model that is cut into parts (<see cref="ModelParts"/>): the stages of a whole model,
/// for one part after the other, so that their memory is that of a part.
/// </summary>
public static partial class StagesFacade
{
    /// <summary>
    /// The triangles of the root tile: the first thing a viewer loads, whole, on any connection. It is about 4 MB, and stands
    /// for the model only until the tiles under it are there.
    /// </summary>
    internal const int RootTriangles = 100_000;

    // A root of more triangles than this is reduced to RootTriangles; one just above it is not worth the time.
    internal const int MaxRootTriangles = 150_000;

    /// <summary>
    /// The edge of the texture of a tile of the levels of a ratio: a texel is then a fifth of an edge of its triangles, and as large
    /// as a pixel when the viewer takes the next level.
    /// </summary>
    internal const int TileTextureSize = 1024;

    /// <summary>The number of materials that the faces of an OBJ use.</summary>
    internal static int MaterialsOf(string path) =>
        File.ReadLines(path).Where(line => line.StartsWith("usemtl ", StringComparison.Ordinal)).Distinct().Count();

    // What the parts give together to make the root from: enough to choose from, and little enough to hold in memory.
    private const int RootSourceTriangles = 1_000_000;

    // A part of fewer triangles is not decimated: there is nothing to gain, and a level could lose all of them.
    private const int MinTrianglesToDecimate = 1000;

    /// <summary>A model in parts: the levels of each part and those of the parts together, and the mesh of the root.</summary>
    internal sealed record PartsResult(IReadOnlyList<PartLods> Parts, string RootFile);

    /// <summary>
    /// Whether the splitting of a model in parts gives the tiles of the whole model: the cells must come from the
    /// vertices (GlobalBounding cuts a square box), and the tiles must not overlap.
    /// </summary>
    internal static bool CanSplitInParts(SplitPointStrategy strategy, double overlap, int divisions) =>
        strategy != SplitPointStrategy.GlobalBounding && overlap <= 0 && divisions > 0;

    /// <summary>The parts of a model in a folder, and how the levels of detail are cut.</summary>
    internal sealed record CutModel(IReadOnlyList<ModelPart> Parts, int LevelsCut, LodPlan Lods,
        IReadOnlyDictionary<string, Vertex3> Cuts)
    {
        public int Triangles => Parts.Sum(p => p.Triangles);
    }

    /// <summary>The levels of detail of a run: how many, the cuts of the coarsest, whether each finer one is cut once more, and their ratio.</summary>
    internal readonly record struct LodPlan(int Lods, int Divisions, bool Octree, double? Ratio = null)
    {
        public int DivisionsOf(int lod) => Octree ? Divisions + Lods - 1 - lod : Divisions;

        // A level with fewer cuts than the parts is made of all of them together, as a model of its own. With evenly spaced
        // levels that would be a large model again.
        public int MaxLevelsCut => Ratio == null ? Divisions : DivisionsOf(0);
    }

    /// <summary>
    /// Cuts the model into parts in <paramref name="folder"/>, with its material libraries, or returns null when it is small
    /// enough to be tiled whole. Not async: what is read of the model must go before the stages begin, and the state
    /// of an async method would keep it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static CutModel? CutIntoParts(string sourcePath, string folder, LodPlan lods, bool zSplit, SplitPointStrategy strategy,
        bool ignoreNormalMaps, int maxTriangles = ModelParts.DefaultMaxTriangles, int partTriangles = ModelParts.DefaultPartTriangles)
    {
        if (ModelParts.Open(sourcePath, maxTriangles) is not { } model)
            return null;

        var levels = ModelParts.DepthFor(model.Triangles, partTriangles, lods.MaxLevelsCut, zSplit);
        Console.WriteLine($" -> The model has {model.Triangles} triangles: cutting it into parts along {levels} level(s) of the split plan");

        Utils.CopyObjDependencies(sourcePath, folder, ignoreNormalMaps);
        var cuts = new Dictionary<string, Vertex3>();
        var parts = model.Write(folder, levels, lods.DivisionsOf(0), zSplit, strategy, cuts);
        Console.WriteLine($" ?> {parts.Count} parts, the largest of {parts.Max(p => p.Triangles)} triangles");
        return new CutModel(parts, levels, lods, cuts);
    }

    /// <summary>Makes the levels of detail of each part, those that are made of all parts together, and the mesh of the root.</summary>
    internal static async Task<PartsResult> DecimateParts(CutModel cut, string folder, DecimationMode mode, ProgressReporter? progress)
    {
        // The numbers of the vertices of the whole model, which the cut needed
        HeapGarbage.CollectDropped();

        var (parts, plan) = (cut.Parts, cut.Lods);
        var qualities = LodQualities(plan.Lods, plan.Ratio);

        // The first levels are made for each part. The others are made of all parts together: those with fewer cuts than the
        // parts, and those far away that the level before them leaves little to make from. The parts must keep their borders,
        // and a model of many pieces as small as a part would keep most of its triangles for them.
        var lodsOfPart = Enumerable.Range(0, plan.Lods).TakeWhile(lod => plan.DivisionsOf(lod) >= cut.LevelsCut &&
            (lod < 2 || plan.Ratio == null || qualities[lod - 1] >= SeamsMayCollapseBelow ||
             cut.Triangles * (double)qualities[lod - 2] > ModelParts.DefaultPartTriangles)).Count();

        // The cut, then the levels of each part and those of all parts together
        var counter = progress?.Begin("decimation", 1 + parts.Count * lodsOfPart + plan.Lods - lodsOfPart);
        counter?.Advance();

        if (plan.Ratio != null)
        {
            // As many parts at the same time as levels of one part would be with evenly spaced levels
            var largest = parts.Max(p => p.Triangles);
            Parallel.ForEach(parts, new ParallelOptions
            {
                MaxDegreeOfParallelism = LodsInParallel(largest, largest, Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
            }, part => DecimateInTurn(part.Path, LodTargets(qualities, FilesOf(part).Skip(1), mode, plan.Ratio, isPart: true), () => counter?.Advance()));
        }

        string[] FilesOf(ModelPart part) =>
            [part.Path, .. Enumerable.Range(0, lodsOfPart - 1).Select(i => Path.Combine(folder, $"{part.Name}_{i}.obj"))];

        var result = new List<PartLods>();
        var coarsest = new List<string>();
        foreach (var part in parts)
        {
            var files = FilesOf(part);
            counter?.Advance();

            if (plan.Ratio != null)
            {
                coarsest.Add(files[^1]);
            }
            else
            {
                var targets = LodTargets(qualities, files.Skip(1), mode, plan.Ratio, isPart: true).ToList();
                // The coarsest of evenly spaced levels is far too large to make the root from. The seams of the textures would keep
                // most of a model with many small ones, and do not show from far away.
                var root = Path.Combine(folder, $"{part.Name}_root.obj");
                targets.Add(new LodTarget((float)Math.Min(1, (double)RootSourceTriangles / cut.Triangles), root,
                    DecimationMode.Aggressive, KeepBorders: true));
                await DecimatePart(part, targets, () => counter?.Advance());
                HeapGarbage.CollectAfterGrowth();
                coarsest.Add(root);
            }

            result.Add(new PartLods(part.Name, files, cut.LevelsCut, 0, plan.Lods, cut.Cuts));
        }

        // All parts together, as they meet: from here on their borders are no borders any more
        var whole = Path.Combine(folder, "whole.obj");
        var triangles = MergeObjs(coarsest, whole);
        if (plan.Ratio == null)
            coarsest.ForEach(File.Delete);

        var lods = Enumerable.Range(lodsOfPart, plan.Lods - lodsOfPart)
            .Select(lod => (Lod: lod, File: Path.Combine(folder, $"whole_{lod}.obj"))).ToList();
        var targetsOfWhole = LodTargets(lods.Select(l => qualities[l.Lod - 1]), lods.Select(l => l.File), mode, plan.Ratio);
        DecimateInTurn(whole, targetsOfWhole, () => counter?.Advance(), cut.Triangles);
        result.AddRange(lods.Select(l => new PartLods(MeshT.DefaultName, [l.File], 0, l.Lod, plan.Lods, cut.Cuts)));

        // The splitting deletes the files of the levels, and the root is made after it
        if (lods.Count > 0)
            File.Copy(lods[^1].File, whole, true);
        return new PartsResult(result, whole);
    }

    // Not async: the state of an async method would keep the mesh of the part (see BeginDecimation).
    private static Task DecimatePart(ModelPart part, IReadOnlyList<LodTarget> targets, Action onLodWritten)
    {
        if (part.Triangles < MinTrianglesToDecimate)
        {
            foreach (var target in targets)
            {
                File.Copy(part.Path, target.DestFile, true);
                onLodWritten();
            }

            return Task.CompletedTask;
        }

        var mesh = new ObjMesh();
        mesh.ReadFile(part.Path);
        HeapGarbage.CollectAfterGrowth();

        var inParallel = LodsInParallel(part.Triangles, mesh.Vertices!.Length, targets.Count,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        return DecimateLods(mesh, Path.GetFileName(part.Path), targets, inParallel, onLodWritten);
    }

    /// <summary>Splits the levels of each part into the tiles that the whole model would have.</summary>
    internal static async Task<Dictionary<string, TileBounds>[]> SplitParts(PartsResult model, int lods,
        Func<PartLods, Task<Dictionary<string, TileBounds>[]>> split, ProgressReporter? progress)
    {
        var results = Enumerable.Range(0, lods).Select(_ => new Dictionary<string, TileBounds>()).ToArray();
        var counter = progress?.Begin("splitting", model.Parts.Count);

        foreach (var part in model.Parts)
        {
            var tiles = await split(part);
            for (var i = 0; i < tiles.Length; i++)
                foreach (var (name, bounds) in tiles[i])
                    results[part.FirstLod + i].Add(name, bounds);

            foreach (var file in part.Files)
                File.Delete(file);
            HeapGarbage.CollectAfterGrowth();
            counter?.Advance();
        }

        return results;
    }

    /// <summary>
    /// The mesh of the root tile in <paramref name="folder"/>: <paramref name="sourcePath"/> itself, or that model with about
    /// <paramref name="rootTriangles"/> triangles when it has more than <paramref name="maxTriangles"/>. It is decimated, and what the
    /// decimation cannot reduce is clustered. Not async, so that the model goes with its frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string LimitRoot(string sourcePath, string folder, int maxTriangles = MaxRootTriangles, int rootTriangles = RootTriangles)
    {
        var triangles = ModelParts.Open(sourcePath, maxTriangles)?.Triangles ?? 0;
        if (triangles == 0)
            return sourcePath;

        Console.WriteLine($" -> The mesh of the root tile has {triangles} triangles: reducing it to {rootTriangles}");
        HeapGarbage.CollectAfterGrowth();

        var root = Path.Combine(folder, "root-reduced.obj");
        // The decimation takes the memory of a part, so a larger mesh is only clustered
        if (triangles > ModelParts.DefaultMaxTriangles)
            return ClusterFile(sourcePath, root, rootTriangles) ?? sourcePath;

        // With its borders: of a model in loose pieces, the decimation would take away one piece after the other, whole areas
        // of it, until the rest has few enough triangles
        DecimateInTurn(sourcePath, [new LodTarget((float)rootTriangles / triangles, root, DecimationMode.Aggressive,
            KeepBorders: true, MayCluster: true)], () => { });
        return root;
    }

    /// <summary>
    /// Writes the models of <paramref name="files"/>, which name the same material libraries, as one. Only the statements the
    /// decimation writes are read: vertices, texture coordinates, normals, materials and triangles. Returns the triangles.
    /// </summary>
    internal static int MergeObjs(IEnumerable<string> files, string destFile)
    {
        using var writer = new StreamWriter(destFile) { NewLine = "\n" };
        var libraries = new HashSet<string>();
        int vertices = 0, uvs = 0, normals = 0, triangles = 0;

        foreach (var file in files)
        {
            using var reader = new ObjStatementReader(file);
            int v = 0, vt = 0, vn = 0;
            while (reader.Read())
            {
                switch (reader.Keyword)
                {
                    case "v": v++; writer.WriteLine(reader.Line); break;
                    case "vt": vt++; writer.WriteLine(reader.Line); break;
                    case "vn": vn++; writer.WriteLine(reader.Line); break;
                    case "usemtl": writer.WriteLine(reader.Line); break;
                    case "mtllib" when libraries.Add(reader.Argument): writer.WriteLine(reader.Line); break;
                    case "f":
                        writer.Write('f');
                        foreach (var corner in reader.Corners(v, vt, vn))
                        {
                            writer.Write(string.Create(CultureInfo.InvariantCulture, $" {corner.Vertex + 1 + vertices}"));
                            if (corner.TextureVertex >= 0 || corner.Normal >= 0)
                                writer.Write('/');
                            if (corner.TextureVertex >= 0)
                                writer.Write(string.Create(CultureInfo.InvariantCulture, $"{corner.TextureVertex + 1 + uvs}"));
                            if (corner.Normal >= 0)
                                writer.Write(string.Create(CultureInfo.InvariantCulture, $"/{corner.Normal + 1 + normals}"));
                        }

                        writer.WriteLine();
                        triangles++;
                        break;
                }
            }

            vertices += v;
            uvs += vt;
            normals += vn;
        }

        return triangles;
    }
}

/// <summary>
/// The files of some levels of detail of a part of a model: a cell of the split plan after <paramref name="LevelsCut"/> of its levels,
/// with the levels from <paramref name="FirstLod"/> on, of the <paramref name="Lods"/> levels of the model. <paramref name="Cuts"/> has
/// the cuts to make, by the name of the cell; without them they are made at the centres of the vertices of the first file.
/// </summary>
public sealed record PartLods(string Name, string[] Files, int LevelsCut, int FirstLod, int Lods,
    IReadOnlyDictionary<string, Vertex3>? Cuts = null);
