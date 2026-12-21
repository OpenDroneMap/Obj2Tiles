using System.Diagnostics;
using System.Runtime.CompilerServices;
using MeshDecimatorCore;
using MeshDecimatorCore.Algorithms;
using MeshDecimatorCore.Math;
using Obj2Tiles.Library;
using Obj2Tiles.Stages.Model;
using Mesh = MeshDecimatorCore.Mesh;

namespace Obj2Tiles.Stages;

public static partial class StagesFacade
{
    public static Task<DecimateResult> Decimate(string sourcePath, string destPath, int lods,
        DecimationMode mode = DecimationMode.Standard, bool ignoreNormalMaps = false, ProgressReporter? progress = null,
        double? lodRatio = null) =>
        Decimate(sourcePath, destPath, lods, mode, ignoreNormalMaps, progress,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, lodRatio);

    internal static async Task<DecimateResult> Decimate(string sourcePath, string destPath, int lods,
        DecimationMode mode, bool ignoreNormalMaps, ProgressReporter? progress, long availableMemory,
        double? lodRatio = null)
    {
        // One step per LOD: LOD-0 is the copied source, every other LOD a decimated mesh.
        var counter = progress?.Begin("decimation", lods);

        var (decimation, result) = BeginDecimation(sourcePath, destPath, lods, mode, counter, availableMemory, lodRatio);
        await decimation;

        Console.WriteLine(" ?> Decimation done");

        Console.WriteLine(" -> Copying obj dependencies");
        Utils.CopyObjDependencies(sourcePath, destPath, ignoreNormalMaps);
        Console.WriteLine(" ?> Dependencies copied");

        return result;
    }

    // Reads the model and begins to write its LODs; the result is valid when that is done. The model is reachable only
    // from the frame of this method and the decimation that it begins: the state of an async method, which may keep its
    // local variables, lives as long as what follows the method, up to the rest of the run.
    private static (Task Decimation, DecimateResult Result) BeginDecimation(string sourcePath, string destPath, int lods,
        DecimationMode mode, ProgressReporter.StageCounter? counter, long availableMemory, double? lodRatio)
    {
        var qualities = LodQualities(lods, lodRatio);

        var sourceObjMesh = new ObjMesh();
        sourceObjMesh.ReadFile(sourcePath);

        var fileName = Path.GetFileName(sourcePath);

        // An empty file, or one that is not an OBJ model (a web page saved under its name has no statement an OBJ
        // reader knows), has nothing to tile; tiling it wrote a tileset whose geometric error was "Infinity".
        if (sourceObjMesh.SubMeshIndices is not { Length: > 0 } subMeshes)
            throw new InputRefusedException($"{fileName} has no faces to tile: it may be empty or not an OBJ model.");

        // The decimation drops a face without area, so a model of only such faces gives a LOD without faces, and
        // the root tile made from it had the same "Infinity".
        if (!HasFaceWithArea(sourceObjMesh.Vertices!, subMeshes))
            throw new InputRefusedException(
                $"{fileName} has no face with an area to tile: the corners of each face are at one point or on one line.");

        var originalSourceFile = Path.Combine(destPath, fileName);
        File.Copy(sourcePath, originalSourceFile, true);

        var destFiles = new List<string> { originalSourceFile };
        counter?.Advance();

        for (var index = 0; index < qualities.Length; index++)
            destFiles.Add(Path.Combine(destPath, Path.GetFileNameWithoutExtension(sourcePath) + "_" + index + ".obj"));

        var result = new DecimateResult { DestFiles = destFiles.ToArray(), Bounds = sourceObjMesh.Bounds };

        // What the read of a large model leaves behind is several times the size of the model.
        HeapGarbage.CollectAfterGrowth();

        if (lodRatio != null)
        {
            var targets = LodTargets(qualities, result.DestFiles.Skip(1), mode, lodRatio).ToArray();
            return (Task.Run(() => DecimateInTurn(originalSourceFile, targets, () => counter?.Advance())), result);
        }

        var lodsInParallel = LodsInParallel(TriangleCount(subMeshes), sourceObjMesh.Vertices!.Length, qualities.Length,
            availableMemory);

        return (DecimateLods(sourceObjMesh, fileName,
            [.. LodTargets(qualities, destFiles.Skip(1), mode, lodRatio)], lodsInParallel,
            () => counter?.Advance()), result);
    }

    /// <summary>
    /// The share of the triangles of the model that each level after the first keeps: evenly spaced, or for each the share
    /// <paramref name="lodRatio"/> of the level before it.
    /// </summary>
    internal static float[] LodQualities(int lods, double? lodRatio) =>
        [.. Enumerable.Range(1, lods - 1).Select(i => lodRatio is { } ratio ? (float)Math.Pow(ratio, i) : 1.0f - i / (float)lods)];

    // Below this quality the seams of the textures may collapse when the level has too many triangles with them: it is seen
    // from far away, and a model of many small charts keeps most of its triangles otherwise.
    private const float SeamsMayCollapseBelow = 0.1f;

    // The share of its target that a level may exceed
    private const double TooManyTriangles = 1.5;

    /// <summary>
    /// A level of detail to make of a mesh. <paramref name="KeepBorders"/> keeps the edges of the mesh at any quality: the
    /// borders of a part of a model must stay where the parts next to it have theirs. <paramref name="SeamsMayCollapse"/>
    /// makes the level again without the seams of the textures when the mode leaves it too many triangles, and
    /// <paramref name="MayCluster"/> clusters what is still too much (<see cref="ModelParts.WriteClustered"/>), which moves the borders.
    /// </summary>
    internal readonly record struct LodTarget(float Quality, string DestFile, DecimationMode Mode, bool KeepBorders = false,
        bool SeamsMayCollapse = false, bool MayCluster = false);

    // The targets of the levels after the first. The levels of a ratio go far below those that are evenly spaced, where the
    // decimation would take a model in loose pieces apart if it did not keep the borders.
    private static IEnumerable<LodTarget> LodTargets(IEnumerable<float> qualities, IEnumerable<string> files, DecimationMode mode,
        double? lodRatio, bool isPart = false) =>
        qualities.Zip(files, (quality, file) =>
        {
            var farAway = lodRatio != null && quality < SeamsMayCollapseBelow;
            return new LodTarget(quality, file, mode, isPart || lodRatio != null, farAway, farAway && !isPart);
        });

    /// <summary>
    /// Writes the levels of a ratio, each made from the file of the level before it: a level has so few triangles less than
    /// that one that nothing is gained by starting from the model each time, and the work is that of the first level.
    /// The qualities are shares of <paramref name="triangles"/>, or of the triangles of the source when that is 0.
    /// </summary>
    internal static void DecimateInTurn(string sourcePath, IEnumerable<LodTarget> targets, Action onLodWritten, int triangles = 0,
        int minTriangles = MinTrianglesToDecimate)
    {
        foreach (var target in targets)
        {
            triangles = DecimateFile(sourcePath, target, triangles, minTriangles);
            HeapGarbage.CollectAfterGrowth();
            onLodWritten();
            sourcePath = target.DestFile;
        }
    }

    // Writes a level from a file, with the share target.Quality of the triangles, or of those of the file when that is 0. Returns the
    // triangles that the quality is a share of. In a method of its own, so that the meshes go with its frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int DecimateFile(string path, LodTarget target, int triangles, int minTriangles)
    {
        var mesh = new ObjMesh();
        mesh.ReadFile(path);
        HeapGarbage.CollectAfterGrowth();

        var ofFile = TriangleCount(mesh.SubMeshIndices);
        if (triangles == 0)
            triangles = ofFile;

        var wanted = Math.Max(minTriangles, (int)(triangles * (double)target.Quality));
        if (ofFile <= wanted)
        {
            File.Copy(path, target.DestFile, true);
            return triangles;
        }

        Console.WriteLine(" -> Decimating mesh {0} with quality {1:0.0000}", Path.GetFileName(path), target.Quality);
        var left = InternalDecimate(mesh, target with { Quality = (float)wanted / ofFile });
        mesh = null;
        if (target.MayCluster && left > wanted * TooManyTriangles)
            ClusterFile(target.DestFile, target.DestFile, wanted);

        return triangles;
    }

    // Returns the file that has the clustered model, or null when it cannot be clustered
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ClusterFile(string path, string destPath, int triangles)
    {
        HeapGarbage.CollectAfterGrowth();
        if (ModelParts.Open(path, triangles) is not { } model)
            return null;

        var clustered = destPath + ".clustered";
        var left = model.WriteClustered(clustered, triangles);
        File.Move(clustered, destPath, true);
        Console.WriteLine($" ?> The decimation left {model.Triangles} triangles: clustered to {left}");
        return destPath;
    }

    // Writes a file of the model decimated to each quality, at most lodsInParallel of them at the same time.
    // A finished task drops its delegate, and the model with it. An async delegate, or an async method here, would not
    // do: their state would keep the model for as long as the stages after this one run as continuations of it.
    internal static Task DecimateLods(ObjMesh sourceObjMesh, string fileName,
        IReadOnlyList<LodTarget> lods, int lodsInParallel, Action onLodWritten)
    {
        var scheduler = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, lodsInParallel).ConcurrentScheduler;

        return Task.WhenAll(lods.Select(lod => Task.Factory.StartNew(() =>
        {
            if (File.Exists(lod.DestFile))
                File.Delete(lod.DestFile);

            Console.WriteLine(" -> Decimating mesh {0} with quality {1:0.00}", fileName, lod.Quality);
            InternalDecimate(sourceObjMesh, lod);
            onLodWritten();
        }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler)));
    }

    // The work arrays of one LOD for each triangle (96 bytes, and three references of 8 bytes in an array that doubles
    // as soon as it grows) and for each vertex of the model: 120 bytes, 8 for the curvature, and 24 for the attributes
    // and the list of the border vertices, which depend on the model. A vertex is a position with its attributes, so a
    // texture seam or a hard edge splits it: a model has from half a vertex for each triangle to three, if its triangles
    // share none. Models of 15 million triangles with 0.5 and 1.0 vertices for each triangle were measured: 231 and 295
    // bytes for each triangle, 223 and 301 by these numbers.
    private const long DecimationBytesPerTriangle = 144;
    private const long DecimationBytesPerVertex = 152;

    // The memory of the work arrays of all LODs that are decimated at the same time. The three LODs of --lods 4 fit in
    // it up to about 4.8 million triangles that share their vertices, so they are made in parallel as fast as ever; a
    // larger model, whose work arrays would be the peak of the whole run, has fewer of them at the same time, down to
    // one.
    private const long DecimationMemory = 3L << 30;

    /// <summary>
    /// How many LODs are decimated at the same time: as many as fit in the memory for their work arrays, which is
    /// at most half of the memory that the process may use (zero if it is not known; in a container with a limit, .NET
    /// takes 75 % of the limit for it), and one if none does.
    /// </summary>
    internal static int LodsInParallel(int triangles, int vertices, int lods, long availableMemory)
    {
        var memory = availableMemory > 0 ? Math.Min(DecimationMemory, availableMemory / 2) : DecimationMemory;
        var memoryOfLod = DecimationBytesPerTriangle * triangles + DecimationBytesPerVertex * vertices;
        var fitting = memory / Math.Max(1, memoryOfLod);

        return (int)Math.Clamp(fitting, 1, Math.Max(1, lods));
    }

    // Whether a triangle of the sub-meshes has an area: the cross product of two of its edges is not zero. A model
    // that tiles has one among its first faces, so this stops there. A corner that is not a finite number gives no
    // area either.
    private static bool HasFaceWithArea(Vector3d[] vertices, int[][] subMeshes)
    {
        foreach (var triangles in subMeshes)
        {
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                var a = vertices[triangles[i]];
                var ab = vertices[triangles[i + 1]] - a;
                var ac = vertices[triangles[i + 2]] - a;
                Vector3d.Cross(ref ab, ref ac, out var normal);
                if (normal.MagnitudeSqr > 0)
                    return true;
            }
        }

        return false;
    }

    private static int InternalDecimate(ObjMesh sourceObjMesh, LodTarget lod)
    {
        var quality = MathHelper.Clamp01(lod.Quality);

        var currentTriangleCount = TriangleCount(sourceObjMesh.SubMeshIndices);

        var targetTriangleCount = (int)Math.Ceiling(currentTriangleCount * quality);
        Console.WriteLine(" ?> Input: {0} vertices, {1} triangles (target {2})",
            sourceObjMesh.Vertices!.Length, currentTriangleCount, targetTriangleCount);

        var stopwatch = Stopwatch.StartNew();
        var destObjMesh = Simplify(sourceObjMesh, targetTriangleCount, quality, lod.Mode, lod.KeepBorders);
        if (lod is { SeamsMayCollapse: true, Mode: not DecimationMode.Aggressive } &&
            TriangleCount(destObjMesh.SubMeshIndices) > targetTriangleCount * TooManyTriangles)
        {
            Console.WriteLine(" ?> {0} triangles are left with the texture seams: decimating without them",
                TriangleCount(destObjMesh.SubMeshIndices));
            destObjMesh = Simplify(sourceObjMesh, targetTriangleCount, quality, DecimationMode.Aggressive, lod.KeepBorders);
        }

        stopwatch.Stop();

        var outputTriangleCount = TriangleCount(destObjMesh.SubMeshIndices);
        EnsureHasTriangles(outputTriangleCount, $"The level of detail at quality {quality:0.00}");

        HeapGarbage.CollectAfterGrowth();
        destObjMesh.WriteFile(lod.DestFile);

        if (outputTriangleCount >= currentTriangleCount * 0.95)
        {
            Console.WriteLine(" ?> WARNING: LOD at quality {0:0.00} could only reduce to {1}/{2} triangles",
                quality, outputTriangleCount, currentTriangleCount);
        }

        var reduction = (float)outputTriangleCount / currentTriangleCount;
        var timeTaken = (float)stopwatch.Elapsed.TotalSeconds;
        Console.WriteLine(" ?> Output: {0} vertices, {1} triangles ({2} reduction; {3:0.0000} sec)",
            destObjMesh.Vertices!.Length, outputTriangleCount, reduction, timeTaken);
        return outputTriangleCount;
    }

    // The algorithm and its work arrays, several times the size of the meshes, are reachable only from the frame of
    // this method: a local variable of the caller would keep them, in code that the runtime has not optimized, until
    // the caller has written the file of the LOD. An inlined method has no frame of its own.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ObjMesh Simplify(ObjMesh sourceObjMesh, int targetTriangleCount, float quality, DecimationMode mode,
        bool keepBorders)
    {
        var sourceTexCoords2D = sourceObjMesh.TexCoords2D;
        var sourceTexCoords3D = sourceObjMesh.TexCoords3D;
        var hasTextures = sourceTexCoords2D != null || sourceTexCoords3D != null;

        var inDegrees = IsInDegrees(sourceObjMesh.Vertices!);
        var sourceMesh = new Mesh(inDegrees ? Scaled(sourceObjMesh.Vertices!, MetresPerDegree) : sourceObjMesh.Vertices!,
            sourceObjMesh.SubMeshIndices!)
        {
            Normals = sourceObjMesh.Normals,
            Colors = sourceObjMesh.VertexColors
        };

        if (sourceTexCoords2D != null)
        {
            sourceMesh.SetUVs(0, sourceTexCoords2D);
        }
        else if (sourceTexCoords3D != null)
        {
            sourceMesh.SetUVs(0, sourceTexCoords3D);
        }

        bool enableSmartLink;
        bool preserveUVSeamEdges;
        bool preserveUVFoldoverEdges;
        bool preserveBorderEdges;
        double aggressiveness;
        int maxIterations;

        switch (mode)
        {
            case DecimationMode.Aggressive:
                enableSmartLink = true;
                preserveUVSeamEdges = false;
                preserveUVFoldoverEdges = false;
                preserveBorderEdges = quality > 0.2f;
                aggressiveness = 7.0;
                maxIterations = 100;
                break;
            case DecimationMode.Quality:
                // Note: this is substantially equivalent to
                // enableSmartLink = true, preserveUVSeamEdges = true, preserveUVFoldoverEdges = true
                // ... but faster.
                enableSmartLink = false;
                preserveUVSeamEdges = false;
                preserveUVFoldoverEdges = false;
                preserveBorderEdges = true;
                // Less aggressive, more steps - slower but possibly slightly better
                aggressiveness = 5.0;
                maxIterations = 300;
                break;
            case DecimationMode.Standard:
            default:
                enableSmartLink = true;
                // With textures we should almost always preserve UV-seams and UV-foldovers
                // as not doing so will generate visible distortion.
                // Without textures the distortion effect is only related to normals
                // and is usually milder, so we can tolerate it when quality is low.
                preserveUVSeamEdges = hasTextures || quality > 0.5f;
                preserveUVFoldoverEdges = hasTextures || quality > 0.5f;
                preserveBorderEdges = quality > 0.2f;
                aggressiveness = 7.0;
                maxIterations = 100;
                break;
        }

        var algorithm = new FastQuadricMeshSimplification
        {
            Verbose = true,
            Options = new SimplificationOptions
            {
                EnableSmartLink = enableSmartLink,
                PreserveUVSeamEdges = preserveUVSeamEdges,
                PreserveBorderEdges = preserveBorderEdges || keepBorders,
                PreserveUVFoldoverEdges = preserveUVFoldoverEdges,
                PreserveSurfaceCurvature = true,
                Aggressiveness = aggressiveness,
                MaxIterationCount = maxIterations,
                // double.Epsilon is the smallest representable positive double (~4.9e-324), not a
                // usable welding tolerance - this is the double-precision machine epsilon (C/C++
                // DBL_EPSILON), matching SimplificationOptions.Default.
                VertexLinkDistance = 2.2204460492503131E-16,
                // The levels that keep the borders go further down than the evenly spaced ones, and have the flat areas where a
                // spike is likely; those keep the vertices they always had.
                KeepVerticesNearEdges = keepBorders
            }
        };

        var destMesh = MeshDecimation.DecimateMesh(algorithm, sourceMesh, targetTriangleCount);

        var destObjMesh = new ObjMesh(inDegrees ? Scaled(destMesh.Vertices, 1 / MetresPerDegree) : destMesh.Vertices,
            destMesh.GetSubMeshIndices())
        {
            Normals = destMesh.Normals,
            VertexColors = destMesh.Colors,
            MaterialLibraries = sourceObjMesh.MaterialLibraries,
            SubMeshMaterials = sourceObjMesh.SubMeshMaterials
        };

        if (sourceTexCoords2D != null)
        {
            var destUVs = destMesh.GetUVs2D(0);
            destObjMesh.TexCoords2D = destUVs;
        }
        else if (sourceTexCoords3D != null)
        {
            var destUVs = destMesh.GetUVs3D(0);
            destObjMesh.TexCoords3D = destUVs;
        }

        return destObjMesh;
    }

    // About the metres of a degree (111320). A power of two: a vertex that the decimation keeps comes back to the same numbers.
    private const double MetresPerDegree = 131072;

    // Whether X and Y are a longitude and a latitude, and Z metres: the triangles are then slivers, thousands of times taller than
    // wide, which the decimation does not collapse. Such a model is far from the origin for its width, and tall for it; a
    // model in metres that is as slender has its origin next to it.
    private static bool IsInDegrees(Vector3d[] vertices)
    {
        var (min, max) = (new Vector3d(double.MaxValue, double.MaxValue, double.MaxValue),
            new Vector3d(double.MinValue, double.MinValue, double.MinValue));
        foreach (var v in vertices)
        {
            min = new Vector3d(Math.Min(min.x, v.x), Math.Min(min.y, v.y), Math.Min(min.z, v.z));
            max = new Vector3d(Math.Max(max.x, v.x), Math.Max(max.y, v.y), Math.Max(max.z, v.z));
        }

        var width = Math.Max(max.x - min.x, max.y - min.y);
        return min.x >= -180 && max.x <= 180 && min.y >= -90 && max.y <= 90 &&
               Math.Max(Math.Abs(min.x), Math.Abs(min.y)) > 100 * width && max.z - min.z > 20 * width;
    }

    private static Vector3d[] Scaled(Vector3d[] vertices, double factor) =>
        Array.ConvertAll(vertices, v => new Vector3d(v.x * factor, v.y * factor, v.z));

    private static int TriangleCount(int[][]? subMeshIndices) => subMeshIndices?.Sum(t => t.Length / 3) ?? 0;

    // A level without triangles has no bounds, so its geometric error is infinite and tileset.json is not valid
    // 3D Tiles. The run fails here, with the reason, instead of writing that tileset and exiting with 0.
    private static void EnsureHasTriangles(int triangleCount, string what)
    {
        if (triangleCount == 0)
            throw new InvalidDataException($"{what} has no triangles to tile.");
    }

}

/// <summary>
/// Controls how aggressively the decimation stage simplifies geometry around UV seams.
/// </summary>
public enum DecimationMode
{
    /// <summary>
    /// Maximizes triangle reduction: UV seams and foldover edges are allowed to collapse
    /// like any other edge. Can produce texture-mapping artifacts on models with UV seams.
    /// </summary>
    Aggressive,

    /// <summary>
    /// Preserves UV seam and foldover edges (avoiding texture-mapping artifacts) when the
    /// mesh has textures, or when the quality target is above 0.5 even without textures;
    /// otherwise behaves like <see cref="Aggressive"/>.
    /// </summary>
    Standard,

    /// <summary>
    /// Disables smart-link vertex welding entirely: every UV seam is treated as a plain
    /// mesh border rather than being welded and classified as a seam/foldover edge (same
    /// <see cref="MeshDecimatorCore.SimplificationOptions.PreserveBorderEdges"/> rule as
    /// the other modes then applies to it). Safest for texture fidelity, at the cost of
    /// less aggressive decimation around seams.
    /// </summary>
    Quality
}