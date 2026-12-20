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
        DecimationMode mode = DecimationMode.Standard, bool ignoreNormalMaps = false, ProgressReporter? progress = null) =>
        Decimate(sourcePath, destPath, lods, mode, ignoreNormalMaps, progress,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    internal static async Task<DecimateResult> Decimate(string sourcePath, string destPath, int lods,
        DecimationMode mode, bool ignoreNormalMaps, ProgressReporter? progress, long availableMemory)
    {
        // One step per LOD: LOD-0 is the copied source, every other LOD a decimated mesh.
        var counter = progress?.Begin("decimation", lods);

        var (decimation, result) = BeginDecimation(sourcePath, destPath, lods, mode, counter, availableMemory);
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
        DecimationMode mode, ProgressReporter.StageCounter? counter, long availableMemory)
    {
        var qualities = Enumerable.Range(0, lods - 1).Select(i => 1.0f - ((i + 1) / (float)lods)).ToArray();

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

        var lodsInParallel = LodsInParallel(TriangleCount(subMeshes), sourceObjMesh.Vertices!.Length, qualities.Length,
            availableMemory);

        return (DecimateLods(sourceObjMesh, fileName, [.. qualities.Zip(destFiles.Skip(1))], mode, lodsInParallel,
            () => counter?.Advance()), result);
    }

    // Writes a file of the model decimated to each quality, at most lodsInParallel of them at the same time.
    // A finished task drops its delegate, and the model with it. An async delegate, or an async method here, would not
    // do: their state would keep the model for as long as the stages after this one run as continuations of it.
    internal static Task DecimateLods(ObjMesh sourceObjMesh, string fileName,
        IReadOnlyList<(float Quality, string DestFile)> lods, DecimationMode mode, int lodsInParallel, Action onLodWritten)
    {
        var scheduler = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, lodsInParallel).ConcurrentScheduler;

        return Task.WhenAll(lods.Select(lod => Task.Factory.StartNew(() =>
        {
            if (File.Exists(lod.DestFile))
                File.Delete(lod.DestFile);

            Console.WriteLine(" -> Decimating mesh {0} with quality {1:0.00}", fileName, lod.Quality);
            InternalDecimate(sourceObjMesh, lod.DestFile, lod.Quality, mode);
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

    private static void InternalDecimate(ObjMesh sourceObjMesh, string destPath, float quality, DecimationMode mode)
    {
        quality = MathHelper.Clamp01(quality);

        var currentTriangleCount = TriangleCount(sourceObjMesh.SubMeshIndices);

        var targetTriangleCount = (int)Math.Ceiling(currentTriangleCount * quality);
        Console.WriteLine(" ?> Input: {0} vertices, {1} triangles (target {2})",
            sourceObjMesh.Vertices!.Length, currentTriangleCount, targetTriangleCount);

        var stopwatch = Stopwatch.StartNew();
        var destObjMesh = Simplify(sourceObjMesh, targetTriangleCount, quality, mode);
        stopwatch.Stop();

        var outputTriangleCount = TriangleCount(destObjMesh.SubMeshIndices);
        EnsureHasTriangles(outputTriangleCount, $"The level of detail at quality {quality:0.00}");

        HeapGarbage.CollectAfterGrowth();
        destObjMesh.WriteFile(destPath);

        if (outputTriangleCount >= currentTriangleCount * 0.95)
        {
            Console.WriteLine(" ?> WARNING: LOD at quality {0:0.00} could only reduce to {1}/{2} triangles",
                quality, outputTriangleCount, currentTriangleCount);
        }

        var reduction = (float)outputTriangleCount / currentTriangleCount;
        var timeTaken = (float)stopwatch.Elapsed.TotalSeconds;
        Console.WriteLine(" ?> Output: {0} vertices, {1} triangles ({2} reduction; {3:0.0000} sec)",
            destObjMesh.Vertices!.Length, outputTriangleCount, reduction, timeTaken);
    }

    // The algorithm and its work arrays, several times the size of the meshes, are reachable only from the frame of
    // this method: a local variable of the caller would keep them, in code that the runtime has not optimized, until
    // the caller has written the file of the LOD. An inlined method has no frame of its own.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ObjMesh Simplify(ObjMesh sourceObjMesh, int targetTriangleCount, float quality, DecimationMode mode)
    {
        var sourceTexCoords2D = sourceObjMesh.TexCoords2D;
        var sourceTexCoords3D = sourceObjMesh.TexCoords3D;
        var hasTextures = sourceTexCoords2D != null || sourceTexCoords3D != null;

        var sourceMesh = new Mesh(sourceObjMesh.Vertices!, sourceObjMesh.SubMeshIndices!)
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
                PreserveBorderEdges = preserveBorderEdges,
                PreserveUVFoldoverEdges = preserveUVFoldoverEdges,
                PreserveSurfaceCurvature = true,
                Aggressiveness = aggressiveness,
                MaxIterationCount = maxIterations,
                // double.Epsilon is the smallest representable positive double (~4.9e-324), not a
                // usable welding tolerance - this is the double-precision machine epsilon (C/C++
                // DBL_EPSILON), matching SimplificationOptions.Default.
                VertexLinkDistance = 2.2204460492503131E-16
            }
        };

        var destMesh = MeshDecimation.DecimateMesh(algorithm, sourceMesh, targetTriangleCount);

        var destObjMesh = new ObjMesh(destMesh.Vertices, destMesh.GetSubMeshIndices())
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