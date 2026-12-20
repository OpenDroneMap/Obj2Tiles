using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;

namespace Obj2Tiles.Stages;

public static partial class StagesFacade
{
    public static async Task<Dictionary<string, TileBounds>[]> Split(string[] sourceFiles, string destFolder, int divisions,
        bool zsplit, bool keepOriginalTextures = false, SplitPointStrategy splitPointStrategy = SplitPointStrategy.VertexBaricenter,
        bool isOctree = false, float lodTextureScale = 1.0f, double overlap = 0.0, bool ignoreNormalMaps = false,
        int maxTextureSize = 0, int textureQuality = 75, TextureFormat textureFormat = TextureFormat.Jpeg, int fineTextureQuality = 0,
        bool singleMaterialPerPart = false, ProgressReporter? progress = null, PartLods? part = null,
        int tileTextureSize = 0)
    {
        // The model is a part of itself: all levels, with nothing cut yet
        var (meshName, _, levelsCut, firstLod, lods, cuts) = part ?? new PartLods(MeshT.DefaultName, sourceFiles, 0, 0, sourceFiles.Length);

        var results = new Dictionary<string, TileBounds>[sourceFiles.Length];

        // One part per LOD; each LOD's tile count is known once its mesh has been split.
        var counter = progress?.BeginParts("splitting", sourceFiles.Length);

        // In octree mode, LOD-0 (finest) gets the most divisions; the split plan must cover that maximum depth.
        // The levels that cut the model into parts are done.
        int Divisions(int lod) => (isOctree ? divisions + lods - lod - 1 : divisions) - levelsCut;
        int maxDivisions = Divisions(firstLod);

        // Pre-compute split plan from LOD-0 vertices (lightweight — no mesh splitting, just vertex partitioning)
        var (replaySplitPoint, globalBounds) = cuts == null
            ? CreateSplitPlan(sourceFiles[0], maxDivisions, zsplit, splitPointStrategy, ignoreNormalMaps, meshName)
            : (Replay(cuts, splitPointStrategy), null);

        // The mesh of the plan, of which only the plan is left. The heap need not have grown since the last collection:
        // the mesh may have been live in it.
        HeapGarbage.CollectDropped();

        // Split the LODs using the pre-computed split plan.
        // In octree mode, the finest LOD (index=0) gets the most divisions; each coarser LOD gets one fewer.
        var tasks = new List<Task<Dictionary<string, TileBounds>>>();
        for (var index = 0; index < sourceFiles.Length; index++)
        {
            var file = sourceFiles[index];
            var lod = firstLod + index;
            var dest = Path.Combine(destFolder, "LOD-" + lod);

            var textureStrategy = keepOriginalTextures ? TexturesStrategy.KeepOriginal :
                lod == 0 ? TexturesStrategy.Repack : TexturesStrategy.RepackCompressed;

            // With a size for the texture of a tile, the coarser levels are scaled to it and not by their number
            var atlasSize = lod == 0 ? 0 : tileTextureSize;
            float textureDownscale = lod == 0 || atlasSize > 0 ? 1.0f : (float)Math.Pow(lodTextureScale, lod);

            // LOD-0 is the finest, most-visible representation, so it gets its own quality knob;
            // 0 (the default) falls back to the general --texture-quality for every LOD.
            int effectiveTextureQuality = lod == 0 && fineTextureQuality > 0 ? fineTextureQuality : textureQuality;

            var counted = index;
            tasks.Add(Split(file, dest, Divisions(lod), zsplit, textureStrategy, splitPointStrategy,
                replaySplitPoint, globalBounds, textureDownscale, maxTextureSize, effectiveTextureQuality, textureFormat,
                overlap, ignoreNormalMaps, singleMaterialPerPart, downscaleAfterCap: true,
                onTilesCounted: counter == null ? null : total => counter.SetTotal(counted, total),
                onTileWritten: counter == null ? null : () => counter.Advance(counted),
                meshName: meshName, isTile: part != null, tileTextureSize: atlasSize));
        }

        await Task.WhenAll(tasks);

        for (var i = 0; i < tasks.Count; i++)
            results[i] = tasks[i].Result;

        return results;
    }

    // The split plan is made from the mesh of LOD-0, which nothing needs afterwards: it is reachable only from the frame
    // of this method, as a local variable of the caller would keep it until all LODs are split. An inlined method has no
    // frame of its own.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Func<IMesh, Vertex3> ReplaySplitPoint, Box3? GlobalBounds) CreateSplitPlan(string sourcePath,
        int maxDivisions, bool zsplit, SplitPointStrategy splitPointStrategy, bool ignoreNormalMaps,
        string meshName = MeshT.DefaultName)
    {
        Console.WriteLine(" -> Pre-computing split plan from LOD-0 vertices");
        var sw = Stopwatch.StartNew();

        var mesh0 = MeshUtils.LoadMesh(sourcePath, out _, ignoreNormalMaps);
        HeapGarbage.CollectAfterGrowth();
        var vertices0 = mesh0.Vertices.ToArray();

        var splitPlan = new Dictionary<string, Vertex3>();
        Box3? globalBounds = null;
        Func<IMesh, Vertex3> replaySplitPoint;

        if (splitPointStrategy == SplitPointStrategy.GlobalBounding)
        {
            var squareBounds = CreateGlobalSquareBounds(mesh0.Bounds);
            globalBounds = squareBounds;
            replaySplitPoint = _ => squareBounds.Center;
            Console.WriteLine($" ?> Global square bounds: {squareBounds}");
        }
        else
        {
            Func<Vertex3[], Vertex3> computeCenter = splitPointStrategy switch
            {
                SplitPointStrategy.AbsoluteCenter => ComputeBoundsCenter,
                SplitPointStrategy.VertexBaricenter => ComputeBaricenter,
                SplitPointStrategy.VertexMedian => ComputeMedian,
                _ => throw new ArgumentOutOfRangeException(nameof(splitPointStrategy))
            };

            if (splitPointStrategy == SplitPointStrategy.VertexMedian)
            {
                if (zsplit)
                    PreComputeSplitPlanXYZBalanced(vertices0, meshName, maxDivisions, computeCenter, splitPlan);
                else
                    PreComputeSplitPlanXYBalanced(vertices0, meshName, maxDivisions, computeCenter, splitPlan);
            }
            else
            {
                if (zsplit)
                    PreComputeSplitPlanXYZ(vertices0, meshName, maxDivisions, computeCenter, splitPlan);
                else
                    PreComputeSplitPlanXY(vertices0, meshName, maxDivisions, computeCenter, splitPlan);
            }

            replaySplitPoint = Replay(splitPlan, splitPointStrategy);
        }

        sw.Stop();
        Console.WriteLine($" ?> Split plan computed: {splitPlan.Count} split points in {sw.ElapsedMilliseconds}ms");

        return (replaySplitPoint, globalBounds);
    }

    /// <summary>
    /// The cut of a mesh: that of its name in the plan. A cell without a vertex of the model has none; a large face can still
    /// reach into it, and is cut at the centre of its piece.
    /// </summary>
    internal static Func<IMesh, Vertex3> Replay(IReadOnlyDictionary<string, Vertex3> plan, SplitPointStrategy strategy) =>
        mesh => plan.TryGetValue(mesh.Name, out var point) ? point : strategy switch
        {
            SplitPointStrategy.AbsoluteCenter => mesh.Bounds.Center,
            SplitPointStrategy.VertexBaricenter => mesh.GetVertexBaricenter(),
            SplitPointStrategy.VertexMedian => mesh.GetVertexMedian(),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy))
        };

    public static async Task<Dictionary<string, TileBounds>> Split(string sourcePath, string destPath, int divisions,
        bool zSplit = false,
        Box3? bounds = null,
        TexturesStrategy textureStrategy = TexturesStrategy.Repack,
        SplitPointStrategy splitPointStrategy = SplitPointStrategy.VertexBaricenter,
        float textureDownscale = 1.0f,
        int maxTextureSize = 0, int textureQuality = 75, TextureFormat textureFormat = TextureFormat.Jpeg,
        bool ignoreNormalMaps = false,
        bool singleMaterialPerPart = false)
    {
        Func<IMesh, Vertex3> getSplitPoint = splitPointStrategy switch
        {
            SplitPointStrategy.AbsoluteCenter => m => m.Bounds.Center,
            SplitPointStrategy.GlobalBounding => m => m.Bounds.Center,
            SplitPointStrategy.VertexBaricenter => m => m.GetVertexBaricenter(),
            SplitPointStrategy.VertexMedian => m => m.GetVertexMedian(),
            _ => throw new ArgumentOutOfRangeException(nameof(splitPointStrategy))
        };

        return await Split(sourcePath, destPath, divisions, zSplit, textureStrategy, splitPointStrategy,
            getSplitPoint, bounds, textureDownscale, maxTextureSize, textureQuality, textureFormat,
            ignoreNormalMaps: ignoreNormalMaps, singleMaterialPerPart: singleMaterialPerPart);
    }

    private static async Task<Dictionary<string, TileBounds>> Split(string sourcePath, string destPath, int divisions,
        bool zSplit,
        TexturesStrategy textureStrategy,
        SplitPointStrategy splitPointStrategy,
        Func<IMesh, Vertex3> getSplitPoint,
        Box3? bounds = null,
        float textureDownscale = 1.0f,
        int maxTextureSize = 0, int textureQuality = 75, TextureFormat textureFormat = TextureFormat.Jpeg,
        double overlap = 0.0,
        bool ignoreNormalMaps = false,
        bool singleMaterialPerPart = false,
        bool downscaleAfterCap = false,
        Action<int>? onTilesCounted = null,
        Action? onTileWritten = null,
        string meshName = MeshT.DefaultName,
        bool isTile = false,
        int tileTextureSize = 0)
    {
        var tilesBounds = new Dictionary<string, TileBounds>();

        Directory.CreateDirectory(destPath);

        var ms = await LoadTiles(sourcePath, divisions, zSplit, splitPointStrategy, getSplitPoint, bounds, overlap,
            ignoreNormalMaps, meshName);

        // The mesh and the halves that the tiles were cut from, most of the heap. Not again while the tiles are written:
        // a collection stops the threads of all of them.
        HeapGarbage.CollectDropped();

        if (divisions == 0 && !isTile)
        {
            Console.WriteLine(" -> Skipping split stage, just compressing textures and cleaning up the mesh");

            var mesh = ms.Single();

            if (mesh is MeshT t)
            {
                t.TexturesStrategy = TexturesStrategy.Compress;
                t.TextureDownscale = textureDownscale;
                t.MaxTextureSize = maxTextureSize;
                t.DownscaleAfterCap = downscaleAfterCap;
                t.TextureQuality = textureQuality;
                t.TextureFormat = textureFormat;
                t.SingleMaterialPerPart = singleMaterialPerPart;
            }

            onTilesCounted?.Invoke(1);
            mesh.WriteObj(Path.Combine(destPath, $"{mesh.Name}.obj"));
            onTileWritten?.Invoke();

            return new Dictionary<string, TileBounds>
            {
                { mesh.Name, new TileBounds(mesh.Bounds, mesh.AverageEdgeLength, mesh.MaximumEdgeLength, mesh.FacesCount) }
            };

        }

        Console.WriteLine(" -> Writing tiles");
        Console.WriteLine($" ?> Destination: {destPath}");
        Console.WriteLine($" ?> Texture strategy: {textureStrategy}, Texture downscale: {textureDownscale:F3}, Texture quality: {textureQuality}, Overlap: {overlap}");

        var sw = Stopwatch.StartNew();

        onTilesCounted?.Invoke(ms.Length);
        var boundsMap = new ConcurrentDictionary<string, TileBounds>();
        var progress = 0;
        var lodName = Path.GetFileName(destPath);

        Parallel.ForEach(ms, m =>
        {
            var n = Interlocked.Increment(ref progress);
            m.DebugName = $"{lodName}-Mesh-{n}/{ms.Length}";

            if (m is MeshT t)
            {
                t.TexturesStrategy = textureStrategy;
                t.TextureDownscale = textureDownscale;
                t.MaxTextureSize = maxTextureSize;
                t.TextureQuality = textureQuality;
                t.TextureFormat = textureFormat;
                t.SingleMaterialPerPart = singleMaterialPerPart;
                SetAtlasSize(t, tileTextureSize);
            }

            var tilePath = Path.Combine(destPath, $"{m.Name}.obj");
            var tileStart = sw.ElapsedMilliseconds;
            Console.WriteLine($" -> [{m.DebugName}] Writing Tile '{m.Name}' ({m.VertexCount}v, {m.FacesCount}f)");
            m.WriteObj(tilePath);
            Console.WriteLine($" ?> [{m.DebugName}] Done in {sw.ElapsedMilliseconds - tileStart}ms");

            boundsMap[m.Name] = new TileBounds(m.Bounds, m.AverageEdgeLength, m.MaximumEdgeLength, m.FacesCount);
            onTileWritten?.Invoke();
        });

        foreach (var kv in boundsMap)
            tilesBounds.Add(kv.Key, kv.Value);

        Console.WriteLine($" ?> {ms.Length} tiles written in {sw.ElapsedMilliseconds}ms");

        return tilesBounds;
    }

    // A tile has an atlas for each of its materials, which together have the pixels of one texture of the size.
    private static void SetAtlasSize(MeshT mesh, int tileTextureSize)
    {
        if (tileTextureSize == 0)
            return;

        if (mesh.SingleMaterialPerPart)
            mesh.MaxTextureSize = mesh.MaxTextureSize > 0 ? Math.Min(mesh.MaxTextureSize, tileTextureSize) : tileTextureSize;
        else
            mesh.MaxAtlasSize = TextureSizeFor(mesh.Faces.Select(face => face.MaterialIndex).Distinct().Count(), tileTextureSize);
    }

    /// <summary>The edge, a power of two, of each of some textures that together have about the pixels of one of the given size.</summary>
    internal static int TextureSizeFor(int textures, int size) =>
        Math.Max(64, (int)Math.Pow(2, Math.Round(Math.Log2(size / Math.Sqrt(Math.Max(1, textures))))));

    // The tiles of the model, or its whole mesh without a split. The mesh that is split and the meshes of the levels
    // above the tiles are reachable only from here, so they are not kept while the tiles are written.
    private static async Task<IMesh[]> LoadTiles(string sourcePath, int divisions, bool zSplit,
        SplitPointStrategy splitPointStrategy, Func<IMesh, Vertex3> getSplitPoint, Box3? bounds, double overlap,
        bool ignoreNormalMaps, string meshName)
    {
        Console.WriteLine($" -> Loading OBJ file \"{sourcePath}\"");

        var sw = Stopwatch.StartNew();
        var mesh = MeshUtils.LoadMesh(sourcePath, out _, ignoreNormalMaps);
        mesh.Name = meshName;

        Console.WriteLine(
            $" ?> Loaded {mesh.VertexCount} vertices, {mesh.FacesCount} faces in {sw.ElapsedMilliseconds}ms");

        if (divisions == 0)
            return [mesh];

        Console.WriteLine(
            $" -> Splitting with a depth of {divisions}{(zSplit ? " with z-split" : "")}");

        var meshes = new ConcurrentBag<IMesh>();

        sw.Restart();

        int count;

        if (splitPointStrategy == SplitPointStrategy.GlobalBounding)
        {
            var globalBounds = CreateGlobalSquareBounds(bounds ?? mesh.Bounds);
            count = zSplit
                ? await MeshUtils.RecurseSplitXYZ(mesh, divisions, globalBounds, meshes, overlap)
                : await MeshUtils.RecurseSplitXY(mesh, divisions, globalBounds, meshes, overlap);
        }
        else if (splitPointStrategy == SplitPointStrategy.VertexMedian)
        {
            count = zSplit
                ? await MeshUtils.RecurseSplitXYZBalanced(mesh, divisions, getSplitPoint, meshes, overlap)
                : await MeshUtils.RecurseSplitXYBalanced(mesh, divisions, getSplitPoint, meshes, overlap);
        }
        else
        {
            count = zSplit
                ? await MeshUtils.RecurseSplitXYZ(mesh, divisions, getSplitPoint, meshes, overlap)
                : await MeshUtils.RecurseSplitXY(mesh, divisions, getSplitPoint, meshes, overlap);
        }

        sw.Stop();

        Console.WriteLine(
            $" ?> Done {count} edge splits in {sw.ElapsedMilliseconds}ms ({(double)count / sw.ElapsedMilliseconds:F2} split/ms)");

        return meshes.ToArray();
    }

    private static Box3 CreateGlobalSquareBounds(Box3 sourceBounds)
    {
        // If we would adhere to a regular 3-axis AABB, where all sides are the same length,
        // z-splitting would be meaningless in almost every case, as it would performn no cuts on the z-axis.
        // In order to provide a use case for z-splitting, the box does not behave like a cube, once z-splitting is enabled.
        // Instead. When z-splitting is enabled, we simply clamp to sourceBounds.z, so that the mesh does get segmented across the entire height.

        var side = Math.Max(sourceBounds.Width, sourceBounds.Height);

        var center = sourceBounds.Center;
        var halfSide = side / 2;

        return new Box3(
            center.X - halfSide,
            center.Y - halfSide,
            sourceBounds.Min.Z,
            center.X + halfSide,
            center.Y + halfSide,
            sourceBounds.Max.Z);
    }

    #region Split Plan Pre-computation (vertex-only, no mesh splitting)

    private static Vertex3 ComputeBoundsCenter(Vertex3[] verts)
    {
        var minX = double.MaxValue; var minY = double.MaxValue; var minZ = double.MaxValue;
        var maxX = double.MinValue; var maxY = double.MinValue; var maxZ = double.MinValue;
        for (var i = 0; i < verts.Length; i++)
        {
            var v = verts[i];
            if (v.X < minX) minX = v.X; if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y; if (v.Y > maxY) maxY = v.Y;
            if (v.Z < minZ) minZ = v.Z; if (v.Z > maxZ) maxZ = v.Z;
        }
        return new Vertex3((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);
    }

    private static Vertex3 ComputeBaricenter(Vertex3[] verts)
    {
        double x = 0, y = 0, z = 0;
        for (var i = 0; i < verts.Length; i++)
        {
            x += verts[i].X; y += verts[i].Y; z += verts[i].Z;
        }
        var c = verts.Length;
        return new Vertex3(x / c, y / c, z / c);
    }

    private static Vertex3 ComputeMedian(Vertex3[] verts)
    {
        var count = verts.Length;
        var xs = new double[count]; var ys = new double[count]; var zs = new double[count];
        for (var i = 0; i < count; i++)
        {
            xs[i] = verts[i].X; ys[i] = verts[i].Y; zs[i] = verts[i].Z;
        }
        Array.Sort(xs); Array.Sort(ys); Array.Sort(zs);
        var mid = count / 2;
        return new Vertex3(xs[mid], ys[mid], zs[mid]);
    }

    private static (Vertex3[] left, Vertex3[] right) PartitionX(Vertex3[] verts, double x)
    {
        var left = new List<Vertex3>(verts.Length / 2);
        var right = new List<Vertex3>(verts.Length / 2);
        for (var i = 0; i < verts.Length; i++)
        {
            if (verts[i].X < x) left.Add(verts[i]); else right.Add(verts[i]);
        }
        return (left.ToArray(), right.ToArray());
    }

    private static (Vertex3[] left, Vertex3[] right) PartitionY(Vertex3[] verts, double y)
    {
        var left = new List<Vertex3>(verts.Length / 2);
        var right = new List<Vertex3>(verts.Length / 2);
        for (var i = 0; i < verts.Length; i++)
        {
            if (verts[i].Y < y) left.Add(verts[i]); else right.Add(verts[i]);
        }
        return (left.ToArray(), right.ToArray());
    }

    private static (Vertex3[] left, Vertex3[] right) PartitionZ(Vertex3[] verts, double z)
    {
        var left = new List<Vertex3>(verts.Length / 2);
        var right = new List<Vertex3>(verts.Length / 2);
        for (var i = 0; i < verts.Length; i++)
        {
            if (verts[i].Z < z) left.Add(verts[i]); else right.Add(verts[i]);
        }
        return (left.ToArray(), right.ToArray());
    }

    /// <summary>
    /// Non-balanced XY: one center for both axes, then recurse.
    /// Mirrors RecurseSplitXY(mesh, depth, Func, meshes).
    /// </summary>
    private static void PreComputeSplitPlanXY(Vertex3[] verts, string name, int depth,
        Func<Vertex3[], Vertex3> computeCenter, Dictionary<string, Vertex3> plan)
    {
        if (depth == 0 || verts.Length == 0) return;

        var center = computeCenter(verts);
        plan[name] = center;

        var (leftX, rightX) = PartitionX(verts, center.X);
        var (topLeft, bottomLeft) = PartitionY(leftX, center.Y);
        var (topRight, bottomRight) = PartitionY(rightX, center.Y);

        var nextDepth = depth - 1;
        if (topLeft.Length > 0) PreComputeSplitPlanXY(topLeft, $"{name}-XL-YL", nextDepth, computeCenter, plan);
        if (bottomLeft.Length > 0) PreComputeSplitPlanXY(bottomLeft, $"{name}-XL-YR", nextDepth, computeCenter, plan);
        if (topRight.Length > 0) PreComputeSplitPlanXY(topRight, $"{name}-XR-YL", nextDepth, computeCenter, plan);
        if (bottomRight.Length > 0) PreComputeSplitPlanXY(bottomRight, $"{name}-XR-YR", nextDepth, computeCenter, plan);
    }

    /// <summary>
    /// Non-balanced XYZ: one center for all three axes, then recurse.
    /// Mirrors RecurseSplitXYZ(mesh, depth, Func, meshes).
    /// </summary>
    private static void PreComputeSplitPlanXYZ(Vertex3[] verts, string name, int depth,
        Func<Vertex3[], Vertex3> computeCenter, Dictionary<string, Vertex3> plan)
    {
        if (depth == 0 || verts.Length == 0) return;

        var center = computeCenter(verts);
        plan[name] = center;

        var (leftX, rightX) = PartitionX(verts, center.X);
        var (topLeft, bottomLeft) = PartitionY(leftX, center.Y);
        var (topRight, bottomRight) = PartitionY(rightX, center.Y);

        var (tlNear, tlFar) = PartitionZ(topLeft, center.Z);
        var (blNear, blFar) = PartitionZ(bottomLeft, center.Z);
        var (trNear, trFar) = PartitionZ(topRight, center.Z);
        var (brNear, brFar) = PartitionZ(bottomRight, center.Z);

        var nextDepth = depth - 1;
        if (tlNear.Length > 0) PreComputeSplitPlanXYZ(tlNear, $"{name}-XL-YL-ZL", nextDepth, computeCenter, plan);
        if (tlFar.Length > 0) PreComputeSplitPlanXYZ(tlFar, $"{name}-XL-YL-ZR", nextDepth, computeCenter, plan);
        if (blNear.Length > 0) PreComputeSplitPlanXYZ(blNear, $"{name}-XL-YR-ZL", nextDepth, computeCenter, plan);
        if (blFar.Length > 0) PreComputeSplitPlanXYZ(blFar, $"{name}-XL-YR-ZR", nextDepth, computeCenter, plan);
        if (trNear.Length > 0) PreComputeSplitPlanXYZ(trNear, $"{name}-XR-YL-ZL", nextDepth, computeCenter, plan);
        if (trFar.Length > 0) PreComputeSplitPlanXYZ(trFar, $"{name}-XR-YL-ZR", nextDepth, computeCenter, plan);
        if (brNear.Length > 0) PreComputeSplitPlanXYZ(brNear, $"{name}-XR-YR-ZL", nextDepth, computeCenter, plan);
        if (brFar.Length > 0) PreComputeSplitPlanXYZ(brFar, $"{name}-XR-YR-ZR", nextDepth, computeCenter, plan);
    }

    /// <summary>
    /// Balanced XY: recompute split point per sub-partition per axis.
    /// Mirrors RecurseSplitXYBalanced(mesh, depth, Func, meshes).
    /// </summary>
    private static void PreComputeSplitPlanXYBalanced(Vertex3[] verts, string name, int depth,
        Func<Vertex3[], Vertex3> computeCenter, Dictionary<string, Vertex3> plan)
    {
        if (depth == 0 || verts.Length == 0) return;

        var splitX = computeCenter(verts);
        plan[name] = splitX;

        var (leftX, rightX) = PartitionX(verts, splitX.X);

        if (leftX.Length > 0)
        {
            var splitYLeft = computeCenter(leftX);
            plan[$"{name}-XL"] = splitYLeft;
            var (topLeft, bottomLeft) = PartitionY(leftX, splitYLeft.Y);

            if (depth > 1)
            {
                if (topLeft.Length > 0) PreComputeSplitPlanXYBalanced(topLeft, $"{name}-XL-YL", depth - 1, computeCenter, plan);
                if (bottomLeft.Length > 0) PreComputeSplitPlanXYBalanced(bottomLeft, $"{name}-XL-YR", depth - 1, computeCenter, plan);
            }
        }

        if (rightX.Length > 0)
        {
            var splitYRight = computeCenter(rightX);
            plan[$"{name}-XR"] = splitYRight;
            var (topRight, bottomRight) = PartitionY(rightX, splitYRight.Y);

            if (depth > 1)
            {
                if (topRight.Length > 0) PreComputeSplitPlanXYBalanced(topRight, $"{name}-XR-YL", depth - 1, computeCenter, plan);
                if (bottomRight.Length > 0) PreComputeSplitPlanXYBalanced(bottomRight, $"{name}-XR-YR", depth - 1, computeCenter, plan);
            }
        }
    }

    /// <summary>
    /// Balanced XYZ: recompute split point per sub-partition per axis.
    /// Mirrors RecurseSplitXYZBalanced(mesh, depth, Func, meshes).
    /// </summary>
    private static void PreComputeSplitPlanXYZBalanced(Vertex3[] verts, string name, int depth,
        Func<Vertex3[], Vertex3> computeCenter, Dictionary<string, Vertex3> plan)
    {
        if (depth == 0 || verts.Length == 0) return;

        var splitX = computeCenter(verts);
        plan[name] = splitX;

        var (leftX, rightX) = PartitionX(verts, splitX.X);

        var halves = new[] { (leftX, "XL"), (rightX, "XR") };
        var quadrants = new List<(Vertex3[] verts, string name)>();

        foreach (var (half, xLabel) in halves)
        {
            if (half.Length == 0) continue;
            var halfName = $"{name}-{xLabel}";
            var splitY = computeCenter(half);
            plan[halfName] = splitY;

            var (top, bottom) = PartitionY(half, splitY.Y);
            if (top.Length > 0) quadrants.Add((top, $"{halfName}-YL"));
            if (bottom.Length > 0) quadrants.Add((bottom, $"{halfName}-YR"));
        }

        var octants = new List<(Vertex3[] verts, string name)>();
        foreach (var (quad, quadName) in quadrants)
        {
            var splitZ = computeCenter(quad);
            plan[quadName] = splitZ;

            var (near, far) = PartitionZ(quad, splitZ.Z);
            if (near.Length > 0) octants.Add((near, $"{quadName}-ZL"));
            if (far.Length > 0) octants.Add((far, $"{quadName}-ZR"));
        }

        var nextDepth = depth - 1;
        if (nextDepth == 0) return;

        foreach (var (oct, octName) in octants)
            PreComputeSplitPlanXYZBalanced(oct, octName, nextDepth, computeCenter, plan);
    }

    #endregion
}

public enum SplitPointStrategy
{
    AbsoluteCenter,
    VertexBaricenter,
    VertexMedian,
    GlobalBounding
}