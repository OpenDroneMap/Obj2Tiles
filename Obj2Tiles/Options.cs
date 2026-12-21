using System.Text.Json.Serialization;
using CommandLine;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages;

namespace Obj2Tiles;

public sealed class Options
{
    [Value(0, MetaName = "Input", Required = true, HelpText = "Input OBJ file.")]
    public string Input { get; set; } = null!;

    [Value(1, MetaName = "Output", Required = true, HelpText = "Output folder.")]
    public string Output { get; set; } = null!;

    [Option('s', "stage", Required = false, HelpText = "Stage to stop at (Decimation, Splitting, Tiling)", Default = Stage.Tiling)]
    public Stage StopAt { get; set; }

    [Option('p', "preset", Required = false, HelpText = "Applies a bundle of option defaults. 'legacy' sets --no-zsplit --no-octree --lod-texture-scale 1.0. 'standard' sets --octree --local --zsplit --lod-texture-scale 0.5 --decimation-mode Quality --glb --texture-quality 80 --fine-texture-quality 90 --max-texture-size 8192. Any of these options given explicitly on the command line take precedence over the preset; with 'standard', passing --lat/--lon keeps the tileset georeferenced instead of forcing --local.", Default = Preset.None)]
    public Preset Preset { get; set; }

    [Option('d', "divisions", Required = false, HelpText = "How many levels of spatial splitting the coarsest LOD sits at (with --octree, each finer LOD gets one extra level; without it, every LOD uses this same depth). See README.md for how this determines the number of tiles.", Default = 2)]
    public int Divisions { get; set; }

    [Option('z', "zsplit", Required = false, HelpText = "Splits along z-axis too", Default = false)]
    public bool ZSplit { get; set; }

    [Option("no-zsplit", Required = false, HelpText = "Disables z-axis splitting, overriding --zsplit.", Default = false)]
    public bool NoZSplit { get; set; }

    [Option('l', "lods", Required = false, HelpText = "How many levels of details", Default = 3)]
    public int LODs { get; set; }

    [Option("lod-ratio", Required = false, HelpText = "The share of the triangles of a level of detail that the next coarser one keeps, above 0 and below 1. With --octree a level has 4 times fewer tiles than the one before it, so 0.25 gives tiles of about the same size at every level. If omitted, the levels are evenly spaced: 100 %, 75 %, 50 % and 25 % for 4 levels.", Default = null)]
    public double? LodRatio { get; set; }

    [Option('m', "decimation-mode", Required = false, HelpText = "Decimation mode: Aggressive (max reduction, may distort UV seams), Standard (usually good results, may have distortions in certain cases), or Quality (best results but slower and less vertex reduction)", Default = DecimationMode.Standard)]
    public DecimationMode DecimationMode { get; set; } = DecimationMode.Standard;

    [Option('k', "keeptextures", Required = false, HelpText = "Keeps original textures", Default = false)]
    public bool KeepOriginalTextures { get; set; }

    [Option("ignore-normal-maps", Required = false, HelpText = "Excludes normal maps entirely: not copied as a dependency and not referenced in the output materials/textures.", Default = false)]
    public bool IgnoreNormalMaps { get; set; }

    [Option("single-material-per-part", Required = false, HelpText = "Forces every sliced part to use one material with at most one texture per supported map.", Default = false)]
    public bool SingleMaterialPerPart { get; set; }

    [Option('g', "split-strategy", Required = false, HelpText = "Split strategy: AbsoluteCenter, GlobalBounding (global square grid), VertexBaricenter, or VertexMedian (balanced tiles)", Default = SplitPointStrategy.VertexBaricenter)]
    public SplitPointStrategy SplitPointStrategy { get; set; } = SplitPointStrategy.VertexBaricenter;

    [Option("lat", Required = false, HelpText = "Latitude of the mesh", Default = null)]
    public double? Latitude { get; set; }

    [Option("lon", Required = false, HelpText = "Longitude of the mesh", Default = null)]
    public double? Longitude { get; set; }

    [Option("alt", Required = false, HelpText = "Altitude of the mesh (meters)", Default = 0)]
    public double Altitude { get; set; }

    [Option("scale", Required = false, HelpText = "Scale for data if using units other than meters. Accepts a decimal (0.3048) or a fraction numerator/denominator evaluated in full precision (1200.0/3937.0 for survey ft).", Default = "1")]
    public string Scale { get; set; } = "1";

    /// <summary>
    /// Parses a --scale value: a positive finite decimal ("0.3048") or a positive fraction
    /// with non-zero denominator ("1200.0/3937.0"), in invariant culture. The fraction form
    /// is evaluated as a single division so both operands keep full double precision.
    /// </summary>
    public static bool TryParseScale(string? raw, out double scale, out string? error)
    {
        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.Float;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        scale = 1;
        error = null;

        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            error = "--scale must be a positive number or a fraction like 1200.0/3937.0";
            return false;
        }

        var parts = text.Split('/');
        if (parts.Length == 1)
        {
            if (!double.TryParse(parts[0].Trim(), style, culture, out scale) ||
                !double.IsFinite(scale) || scale <= 0)
            {
                error = $"--scale '{raw}' must be a positive finite number or a fraction like 1200.0/3937.0";
                return false;
            }

            return true;
        }

        if (parts.Length != 2 ||
            !double.TryParse(parts[0].Trim(), style, culture, out var numerator) ||
            !double.TryParse(parts[1].Trim(), style, culture, out var denominator))
        {
            error = $"--scale '{raw}' is not a valid number or fraction (expected numerator/denominator)";
            return false;
        }

        if (denominator == 0)
        {
            error = $"--scale '{raw}' has a zero denominator";
            return false;
        }

        scale = numerator / denominator;
        if (!double.IsFinite(scale) || scale <= 0)
        {
            error = "--scale must be greater than 0";
            return false;
        }

        return true;
    }

    [Option('e',"error", Required = false, HelpText = "Base error for root node. If omitted (or 0), it's auto-computed from the coarsest LOD using --error-estimation-mode/--error-factor.", Default = null)]
    public double? BaseError { get; set; }

    [Option("error-estimation-mode", Required = false, HelpText = "How to estimate geometric error: BoundingBoxDiagonal/AverageEdgeLength/MaximumEdgeLength derive each tile's error from that tile's own geometry (bounding-box diagonal, or average/maximum triangle edge length, times --error-factor). The Toplevel* variants instead derive a single value at the root from the coarsest LOD using the same metric, then halve it once per LOD subdivision. A tile's error never exceeds its parent's.", Default = ErrorEstimationMode.AverageEdgeLength)]
    public ErrorEstimationMode ErrorEstimationMode { get; set; } = ErrorEstimationMode.AverageEdgeLength;

    [Option("error-factor", Required = false, HelpText = "Multiplier applied to the metric selected by --error-estimation-mode. If omitted, defaults to 0.1 for *BoundingBoxDiagonal modes, 1.0 for *AverageEdgeLength/*MaximumEdgeLength modes.", Default = null)]
    public double? ErrorFactor { get; set; }

    [Option("use-system-temp", Required = false, HelpText = "Uses the system temp folder", Default = false)]
    public bool UseSystemTempFolder { get; set; }

    [Option("keep-intermediate", Required = false, HelpText = "Keeps the intermediate files (do not cleanup)", Default = false)]
    public bool KeepIntermediateFiles { get; set; }

    [Option("textures-in-memory", Required = false, HelpText = "Keeps the decoded source textures in memory during the splitting stage, instead of in files mapped into memory among the intermediate files. Faster when memory is plentiful and the disk is slow, but the run then needs the decoded size of every texture in memory (256 MB for each 8192x8192 one)", Default = false)]
    public bool TexturesInMemory { get; set; }

    [Option('t', "y-up-to-z-up", Required = false, HelpText = "Convert the upward Y-axis to the upward Z-axis, which is used in some situations where the upward axis may be the Y-axis or the Z-axis after the obj is exported.", Default = false)]
    public bool YUpToZUp { get; set; }

    [Option("local", Required = false, HelpText = "Local mode: no ECEF geo-referencing, uses identity matrix in tileset.json. Use this when you don't need to place the model on a globe.", Default = false)]
    public bool LocalMode { get; set; }

    [Option("octree", Required = false, HelpText = "Use octree spatial subdivision: each LOD gets one additional division level relative to the next coarser LOD, producing a proper tile hierarchy instead of same-count tiles per LOD.", Default = false)]
    public bool Octree { get; set; }

    [Option("no-octree", Required = false, HelpText = "Disables octree spatial subdivision, overriding --octree.", Default = false)]
    public bool NoOctree { get; set; }

    [Option("no-root-content", Required = false, HelpText = "Omit root.b3dm and emit a content-less tileset root. Requires a renderer that descends into children of content-less roots.", Default = false)]
    public bool NoRootContent { get; set; }

    [Option("lod-texture-scale", Required = false, HelpText = "Per-LOD texture downscale factor. LOD-0 keeps full resolution (subject to --max-texture-size); each subsequent LOD multiplies the previous resolution by this factor. E.g. 0.5 gives LOD-1 at 1/2 resolution, LOD-2 at 1/4, etc. Use 1.0 to disable per-LOD downscaling.", Default = 0.5)]
    public double LodTextureScale { get; set; }

    [Option("max-texture-size", Required = false, HelpText = "Maximum texture resolution (per side, in pixels) used when repacking/compressing atlases. Larger source textures are downscaled to fit, which bounds the dominant LOD-0 texture cost. 0 disables the cap.", Default = 4096)]
    public int MaxTextureSize { get; set; }

    [Option("texture-quality", Required = false, HelpText = "JPEG/WebP quality (1-100) for compressed textures (RepackCompressed, the tileset root, and any Repack-strategy atlas that stays JPEG or WebP). Higher is better quality but larger. Also the fallback for --fine-texture-quality.", Default = 75)]
    public int TextureQuality { get; set; }

    [Option("fine-texture-quality", Required = false, HelpText = "JPEG/WebP quality (1-100) for LOD-0 (the finest LOD) textures only. Default 0 falls back to --texture-quality for LOD-0 too.", Default = 0)]
    public int FineTextureQuality { get; set; }

    [Option("texture-format", Required = false, HelpText = "Output image format for repacked/compressed textures: Jpeg (default), Webp or Ktx2. Webp emits the EXT_texture_webp glTF extension (25-35% smaller than JPEG). Ktx2 encodes GPU-compressed Basis Universal textures (KHR_texture_basisu), cutting GPU/VRAM usage ~4-8x, using the bundled libktx native library (no separate tool required); make sure your renderer supports the chosen format.", Default = TextureFormat.Jpeg)]
    public TextureFormat TextureFormat { get; set; }

    [Option("ktx2-quality", Required = false, HelpText = "KTX2 ETC1S/BasisLZ quality level (1-255, higher is better quality and larger). Reinterpreted as UASTC quality (0-4) when --ktx2-uastc is set. Only used with --texture-format Ktx2.", Default = 128)]
    public int Ktx2Quality { get; set; }

    [Option("ktx2-uastc", Required = false, HelpText = "Use UASTC (higher quality, larger, transcodes to BC7/ASTC) instead of the default ETC1S/BasisLZ mode for KTX2 textures.", Default = false)]
    public bool Ktx2Uastc { get; set; }

    [Option("ktx2-threads", Required = false, HelpText = "Number of libktx encoder threads per texture. 0 preserves the current single-threaded encoder behavior; positive values require --texture-format Ktx2.", Default = 0)]
    public int Ktx2Threads { get; set; }

    [Option("ktx2-zstd-level", Required = false, HelpText = "Zstandard supercompression level for UASTC KTX2 textures (1-22; 0 disables). Requires --texture-format Ktx2 and --ktx2-uastc.", Default = 0)]
    public int Ktx2ZstdLevel { get; set; }

    [Option("ktx-path", Required = false, HelpText = "Explicit path to the libktx native library (ktx.dll / libktx.so / libktx.dylib) or the directory containing it, used for --texture-format Ktx2. When omitted it is resolved from the OBJ2TILES_KTX environment variable, next to the executable (bundled), or on the system library path.", Default = null)]
    public string? KtxPath { get; set; }

    [Option("3tz", Required = false, HelpText = "Produce a single 3D Tiles Archive (.3tz) instead of a loose folder tree. Also enabled automatically when the output path ends with .3tz.", Default = false)]
    public bool ThreeTz { get; set; }

    [Option("3tz-compression", Required = false, HelpText = "DEFLATE level for .3tz output, 0-9 (gzip-style): 0 = stored (no compression), 1-3 = fastest, 4-6 = balanced, 7-9 = smallest. The index is always stored. Zstandard support is planned.", Default = 6)]
    public int ThreeTzCompression { get; set; }

    [Option("glb", Required = false, HelpText = "Uses plain glTF/GLB tile content instead of wrapping it in b3dm (3D Tiles 1.1 style).", Default = false)]
    public bool UseGlb { get; set; }

    [Option("b3dm", Required = false, HelpText = "Forces legacy b3dm tile content, overriding --glb.", Default = false)]
    public bool ForceB3dm { get; set; }

    [Option("unlit", Required = false, HelpText = "Marks every output material with the KHR_materials_unlit glTF extension, so viewers render the base color texture as-is without applying PBR lighting. Useful for photogrammetry content where lighting is already baked into the textures.", Default = false)]
    public bool Unlit { get; set; }

    [Option("overlap", Required = false, HelpText = "Overlap distance between adjacent split tiles, in mesh units. Default 0.0 disables overlap entirely (tiles share an exact boundary). When > 0, each tile is extended past the split plane by this amount, so adjacent tiles carry a redundant band of duplicated surface at the seam - this hides sub-pixel precision gaps at the cost of extra geometry. Each overlapping tile is also nudged by a small random per-axis offset (up to 1e-4 of the tile's bounding-box diagonal, and never more than 20% of the overlap) to avoid z-fighting between the coincident duplicated surfaces.", Default = 0.0)]
    public double Overlap { get; set; }

    [Option("progress", Required = false, HelpText = "Also writes machine-readable progress to stdout: one JSON object per line, e.g. {\"stage\":\"splitting\",\"lod\":0,\"done\":5,\"total\":64,\"percent\":37.5}, ending with {\"stage\":\"done\",...} or {\"stage\":\"error\",\"message\":...}. Stages are decimation, splitting, root (the root tile), tiling and packing (for .3tz). The usual log lines are unchanged and never start with '{', so keep the lines that do.", Default = false)]
    public bool Progress { get; set; }

    [Option("strict", Required = false, HelpText = "Refuses the input (exit code 2) instead of warning when it would leave something out of it: a face's normal that is not there, or a texture the MTL names that is not in the folder (otherwise the material has none). The message is the warning's.", Default = false)]
    public bool Strict { get; set; }

    [JsonIgnore]
    public bool EffectiveZSplit => ZSplit && !NoZSplit;

    [JsonIgnore]
    public bool EffectiveOctree => Octree && !NoOctree;

    [JsonIgnore]
    public bool EffectiveUseGlb => UseGlb && !ForceB3dm;
}

public enum Stage
{
    Decimation,
    Splitting,
    Tiling
}

public enum Preset
{
    None,
    Legacy,
    Standard
}
