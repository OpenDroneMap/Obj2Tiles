
# Obj2Tiles - Converts OBJ file to 3D Tiles format

![license](https://img.shields.io/github/license/OpenDroneMap/Obj2Tiles)
![commits](https://img.shields.io/github/commit-activity/m/OpenDroneMap/Obj2Tiles)
![languages](https://img.shields.io/github/languages/top/OpenDroneMap/Obj2Tiles)
[![Build & Test](https://github.com/OpenDroneMap/Obj2Tiles/actions/workflows/build-test.yml/badge.svg)](https://github.com/OpenDroneMap/Obj2Tiles/actions/workflows/build-test.yml)
[![Publish](https://github.com/OpenDroneMap/Obj2Tiles/actions/workflows/publish.yml/badge.svg)](https://github.com/OpenDroneMap/Obj2Tiles/actions/workflows/publish.yml)
![Discord](https://img.shields.io/discord/1491016144310767670?label=Discord&logo=discord&color=5865F2)

Obj2Tiles is a fully-featured tool to convert OBJ files to 3D Tiles format.
It runs a three-stage pipeline: **Decimation** → **Splitting** → **Tiling**, creating multiple LODs, splitting the mesh into spatial tiles, and repacking textures.

## Community

**[Join the Discord](https://discord.gg/e9M3vBvzge)** server to get help, share feedback, discuss features, and connect with other users:

## Installation

You can download precompiled binaries for Windows, Linux and macOS from https://github.com/OpenDroneMap/Obj2Tiles/releases.

## Usage

```
Obj2Tiles [options] <input.obj> <output>
```

`<output>` is either a folder (a loose `tileset.json` + tiles tree) or a path ending in `.3tz`, which produces a single [3D Tiles Archive](#output-format) file.

### Exit codes

| Code | Meaning |
|------|---------|
| `0` | The tileset was written |
| `1` | The run failed: an invalid option, an error while reading or writing, or a fault of Obj2Tiles |
| `2` | The input cannot be tiled: it is empty or not an OBJ model, none of its faces has an area, a statement in it cannot be read (such as a number that is not finite: `abc`, `nan`, `inf` or one too large for its type), or `--strict` refused what tiling it would leave out. Nothing is written, and stderr has one line saying why, naming the file and line, e.g. `model.obj line 12: the face uses vertex 99, but only 8 vertices come before it.` |

## Command line parameters

### Input / Output

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `Input` (pos. 0) |  | Input OBJ file (required) | `model.obj` |
| `Output` (pos. 1) |  | Output folder, or a `.3tz` file for a single [3D Tiles Archive](#output-format) (required) | `./tileset-output` or `model.3tz` |

### Pipeline Control

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `-s, --stage` | `Tiling` | Stage to stop at: `Decimation`, `Splitting`, or `Tiling` | `--stage Splitting` |
| `-l, --lods` | `3` | Number of levels of detail to generate | `--lods 5` |
| `--lod-ratio` | evenly spaced | The share of the triangles of a LOD that the next coarser one keeps, above 0 and below 1. See [Decimation](#1-decimation) | `--lod-ratio 0.25` |
| `-p, --preset` | `None` | Bundle of option defaults. `Legacy` = `--no-zsplit --no-octree --lod-texture-scale 1.0`. `Standard` = `--octree --local --zsplit --lod-texture-scale 0.5 --decimation-mode Quality --glb --texture-quality 80 --fine-texture-quality 90 --max-texture-size 8192`. Options given explicitly always win over the preset; with `Standard`, passing `--lat`/`--lon` keeps the tileset georeferenced instead of forcing `--local` | `--preset standard` |
| `-m, --decimation-mode` | `Standard` | `Aggressive` (maximum reduction, UV seams may collapse), `Standard` (preserves UV seams/foldovers on textured meshes), or `Quality` (treats seams as borders: best texture fidelity, slower, less reduction) | `--decimation-mode Quality` |

### Splitting

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `-d, --divisions` | `2` | Recursion depth for binary splitting along each axis - in `--octree` mode, the depth of the coarsest LOD specifically. See [Tile count](#tile-count) for how this determines the number of tiles | `--divisions 3` |
| `-z, --zsplit` | `false` | Also split along the Z-axis (not just X and Y) | `--zsplit` |
| `--no-zsplit` | `false` | Disable Z-axis splitting, overriding `--zsplit` (useful with `--preset`) | `--no-zsplit` |
| `-g, --split-strategy` | `VertexBaricenter` | How the split grid is computed: `AbsoluteCenter` (local bounding-box center), `GlobalBounding` (one global square grid from the source AABB), `VertexBaricenter` (vertex average), or `VertexMedian` (vertex median, most balanced) | `--split-strategy GlobalBounding` |
| `-k, --keeptextures` | `false` | Keep original textures instead of repacking them (not recommended) | `--keeptextures` |
| `--single-material-per-part` | `false` | Force every sliced part to emit one material and at most one atlas per supported map (base color and normal). This necessarily repacks textures, including when used with `--keeptextures` | `--single-material-per-part` |
| `--octree` | `false` | Use octree spatial subdivision: each LOD gets one additional division level, producing a proper parent-child tile hierarchy instead of per-tile LOD chains. Combine with `--zsplit` for a true 8-way octree | `--octree --zsplit` |
| `--no-octree` | `false` | Disable octree subdivision, overriding `--octree` (useful with `--preset`) | `--no-octree` |
| `--overlap` | `0` | Overlap distance between adjacent tiles, in mesh units. When > 0 each tile extends past the split plane by this amount, hiding sub-pixel seams at the cost of duplicated geometry. Each tile is also nudged by a deterministic per-axis offset of at most 1e-4 of its bounding-box diagonal (and never more than 20% of the overlap) to avoid z-fighting in the duplicated band. Works with every `--split-strategy` | `--overlap 0.001` |
| `--lod-texture-scale` | `0.5` | Per-LOD texture downscale factor. LOD-0 always keeps full resolution; each subsequent LOD multiplies the previous atlas resolution by this factor. E.g. `0.5` gives LOD-1 at half resolution, LOD-2 at quarter, etc. Uses ImageSharp's default resampler | `--lod-texture-scale 0.5` |

### Textures

Controls how repacked texture atlases are encoded.

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `--texture-format` | `Jpeg` | Output format for repacked textures: `Jpeg` (default), `Webp` (25-35% smaller, emits `EXT_texture_webp`), or `Ktx2` (GPU-compressed Basis Universal, emits `KHR_texture_basisu`, cuts VRAM 4-8x - see [KTX2 GPU Texture Compression](#ktx2-gpu-texture-compression)) | `--texture-format Ktx2` |
| `--texture-quality` | `75` | JPEG/WebP quality (1-100). Higher is better quality but larger files. Only for `Jpeg` and `Webp` formats | `--texture-quality 90` |
| `--fine-texture-quality` | `0` | JPEG/WebP quality (1-100) for LOD-0 (the finest LOD) only. `0` (default) falls back to `--texture-quality` for LOD-0 too | `--fine-texture-quality 95` |
| `--max-texture-size` | `4096` | Maximum texture atlas resolution per side (pixels). Source textures larger than this are downscaled. `0` disables the cap | `--max-texture-size 2048` |
| `--ktx2-quality` | `128` | KTX2 ETC1S/BasisLZ quality (1-255; higher = better quality, larger files). Reinterpreted as UASTC quality (0-4) when `--ktx2-uastc` is set. Only used with `--texture-format Ktx2` | `--ktx2-quality 200` |
| `--ktx2-uastc` | `false` | Use UASTC instead of ETC1S/BasisLZ for KTX2 textures. UASTC transcodes to BC7/ASTC for near-lossless quality at ~3x the size of ETC1S. Only used with `--texture-format Ktx2` | `--ktx2-uastc` |
| `--ktx2-threads` | `0` | Number of libktx encoder threads per texture. `0` preserves the current default of one encoder thread per texture; positive values require `--texture-format Ktx2` | `--ktx2-threads 4` |
| `--ktx2-zstd-level` | `0` | Zstandard supercompression level for UASTC KTX2 textures (`1`-`22`; `0` disables). Requires `--texture-format Ktx2` and `--ktx2-uastc`; levels above `20` use substantially more memory | `--ktx2-zstd-level 18` |
| `--ktx-path` |  | Path to the libktx native library or its directory. When omitted, resolved from `OBJ2TILES_KTX`, then the executable directory (where the bundled lib lives), then system `PATH`. Only used with `--texture-format Ktx2` | `--ktx-path /usr/lib/libktx.so` |
| `--ignore-normal-maps` | `false` | Drop normal maps entirely: they are neither copied nor referenced by the output materials | `--ignore-normal-maps` |

Normal maps are read from the MTL `norm`, `bump` and `map_Bump` keywords and are always written losslessly as PNG, regardless of `--texture-format` and texture strategy, because lossy compression corrupts the encoded directions.

### Geo-referencing

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `--lat` |  | Latitude in WGS84 decimal degrees | `--lat 45.4642` |
| `--lon` |  | Longitude in WGS84 decimal degrees | `--lon 9.1903` |
| `--alt` | `0` | Altitude in meters above the WGS84 ellipsoid | `--alt 120` |
| `--scale` | `1` | Scale factor for local geometry (e.g. `1200.0/3937.0` for survey feet). Does NOT affect altitude or ECEF position | `--scale 0.3048` |
| `--local` | `false` | Local mode: no ECEF geo-referencing, uses an identity matrix. Use when you don't need globe placement | `--local` |
| `--y-up-to-z-up` | `false` | Apply a 90° rotation around the X-axis to convert Y-up OBJ files to Z-up (3D Tiles convention) | `--y-up-to-z-up` |

### Output format

By default Obj2Tiles writes a loose folder tree (`tileset.json`, `LOD-*/` and `root.b3dm`). It can instead pack everything into a single **3D Tiles Archive** (`.3tz`) file - a ZIP container defined by the [3TZ specification](https://github.com/erikdahlstrom/3tz-specification). The archive embeds a trailing `@3dtilesIndex1@` index so viewers can random-access individual tiles without unpacking it. `.3tz` output is selected automatically when the output path ends with `.3tz`, or explicitly with `--3tz`.

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `--3tz` | `false` | Produce a single `.3tz` archive instead of a folder tree (implied by a `.3tz` output path). When set without a `.3tz` extension, the archive is written to `<output>.3tz` | `--3tz` |
| `--3tz-compression` | `6` | DEFLATE level for `.3tz` content, `0`-`9` (gzip-style), see table below. The index is always stored uncompressed | `--3tz-compression 9` |
| `--no-root-content` | `false` | Omit `root.b3dm` and emit a legal contentless tileset root. Useful when only separately audited child tiles should be published, but requires a renderer that descends into children of contentless roots | `--no-root-content` |
| `--glb` | `false` | Write plain glTF binary (`.glb`) tile content instead of `.b3dm`, with `asset.version` `1.1` (3D Tiles 1.1). Make sure your renderer supports 3D Tiles 1.1 | `--glb` |
| `--b3dm` | `false` | Force legacy `.b3dm` content, overriding `--glb` (useful with `--preset standard`) | `--b3dm` |
| `--unlit` | `false` | Mark every material with `KHR_materials_unlit`, so viewers show the baked texture colors without PBR lighting (typical for photogrammetry) | `--unlit` |

**Compression levels (`--3tz-compression`):**

| Value | Effect |
|-------|--------|
| `0` | Stored (no compression) - fastest reads, largest file |
| `1`-`3` | Fastest DEFLATE |
| `4`-`6` | Balanced DEFLATE (default `6`) |
| `7`-`9` | Smallest DEFLATE |

> Notes: `.3tz` output requires the full Tiling stage (it cannot be combined with `--stage Decimation`/`Splitting`). Archives and individual files must stay below 4 GB (ZIP64 is not emitted). **Zstandard** compression (allowed by the 3TZ spec) is planned for a future release.

### Other

| Parameter | Default | Description | Example |
|-----------|---------|-------------|---------|
| `-e, --error` | auto | Base geometric error value for the root tile in `tileset.json`. If omitted or `0`, it's auto-computed from the coarsest LOD via `--error-estimation-mode`/`--error-factor` | `--error 500` |
| `--error-estimation-mode` | `AverageEdgeLength` | How geometric error is estimated: `BoundingBoxDiagonal`, `AverageEdgeLength`, `MaximumEdgeLength` compute each tile's error from that tile's own geometry (bounding-box diagonal, or average/maximum triangle edge length, times `--error-factor`). Below 4 faces, `AverageEdgeLength`/`MaximumEdgeLength` fall back to `bounding-box diagonal * 0.1` since an edge-length estimate isn't meaningful. The `Toplevel*` variants instead compute one value at the root from the coarsest LOD using the same metric, then halve it once per LOD subdivision. In every mode a tile's error is capped at its parent's | `--error-estimation-mode MaximumEdgeLength` |
| `--error-factor` | `0.1` (`*BoundingBoxDiagonal`) / `1.0` (`*AverageEdgeLength`, `*MaximumEdgeLength`) | Multiplier applied to the metric selected by `--error-estimation-mode` | `--error-factor 0.3` |
| `--use-system-temp` | `false` | Use the system temp folder for intermediate files instead of the output folder | `--use-system-temp` |
| `--keep-intermediate` | `false` | Keep intermediate files (decimated OBJs, split tiles) for debugging | `--keep-intermediate` |
| `--strict` | `false` | Refuse the input (exit code 2) instead of warning when tiling it would leave something out: a face's normal that is not there (otherwise left out), or a texture the MTL names that is not in the folder (otherwise the material has none). The refusal's message is the warning's, e.g. `model.mtl line 3: the texture "skin.png" is not in the model's folder.` | `--strict` |
| `--textures-in-memory` | `false` | Keep the decoded source textures in memory during the splitting stage instead of in files mapped into memory among the intermediate files: faster on a slow disk when memory is plentiful, but the run then needs the decoded size of every texture in memory (256 MB for each 8192x8192 one) | `--textures-in-memory` |
| `--progress` | `false` | Also write machine-readable progress on stdout, one JSON object per line: `{"stage":"decimation\|splitting\|root\|tiling\|packing","done":n,"total":m,"percent":p}` (splitting lines also carry `"lod"`; there done/total count that LOD's tiles and percent is the whole stage, each LOD weighing the same; the first splitting line, without `"lod"`, counts the LODs), ending with `{"stage":"done","percent":100,"elapsed":s}` or `{"stage":"error","message":"..."}`. Stages are `decimation`, `splitting`, `root` (the root tile), `tiling` and `packing` (for `.3tz`). The usual log lines are unchanged and never start with `{`: keep the lines that do | `--progress` |
| `--help` |  | Display help screen | `--help` |
| `--version` |  | Display version information | `--version` |

## Pipeline Stages

### 1. Decimation

The source OBJ is decimated using the **Fast Quadric Mesh Simplification** algorithm (originally by Sven Forstmann, [sp4cerat/Fast-Quadric-Mesh-Simplification](https://github.com/sp4cerat/Fast-Quadric-Mesh-Simplification)). The C# implementation is vendored in `MeshDecimatorCore/`, ported from [Whinarn/MeshDecimator](https://github.com/Whinarn/MeshDecimator) and modernized for current .NET.

The number of LODs is controlled by `--lods`. Decimation quality levels follow this formula:

```
quality[i] = 1 - ((i + 1) / lods)
```

For example, with 5 LODs the quality levels are: LOD-0 is the original (100%), followed by 80%, 60%, 40%, 20%.
If you specify 1 LOD, decimation is skipped entirely.

With `--lod-ratio` each LOD keeps that share of the triangles of the one before it instead: `--lods 4 --lod-ratio 0.25` gives 100%, 25%, 6.25% and 1.6%. With `--octree` a LOD has 4 times fewer tiles than the one before it (8 times with `--zsplit`), so a ratio of `0.25` (`0.125`) gives tiles of about the same size at every LOD, where evenly spaced LODs give coarse tiles many times heavier than the fine ones. Use it with few divisions and more LODs, such as `--divisions 1 --lods 6`: the viewer then goes from the root to 4 tiles, then 16, and downloads little until it comes close. Below 10% the texture seams may collapse when the LOD would keep too many triangles with them.

The root tile has about 100,000 triangles at most: a coarsest LOD of more than 150,000 is decimated again for it, and clustered when the decimation cannot reduce it that far (a model of many loose pieces, for example).

### 2. Splitting

For every decimated mesh, the program splits it recursively along the X and Y axes (and optionally Z with `--zsplit`). Each split produces a new mesh with repacked textures using the [MaxRects bin packing](https://github.com/juj/RectangleBinPack/) algorithm by [Jukka Jylänki](https://github.com/juj).

**Split strategies** (`--split-strategy`):

- **`VertexBaricenter`** (default): split point is the barycenter of the sub-mesh vertices. Adapts to geometry concentration, producing balanced tiles.
- **`AbsoluteCenter`**: split point is the bounding box center. Produces a spatially uniform grid but may yield uneven tiles for non-uniform geometry.
- **`GlobalBounding`**: creates a square XY bounding box from the LOD-0 source AABB, centered on the source and sized to its longest XY side. Every recursion level subdivides those same global cells into smaller squares, so all LODs use one stable grid. With `--zsplit`, Z uses the source AABB depth.
- **`VertexMedian`**: split point is the vertex median. Most balanced of all strategies - robust to outliers and skewed distributions. Uses a *pre-computed split plan* from LOD-0 vertices so all LODs share the same split points without redundant computation.

**Single-material tiles** (`--single-material-per-part`):

When source meshes come with UDIM tiles scattered all over the place, sliced meshes can receive a lot of materials (and thereby also textures) each.

When enabling this, each sliced mesh combines all of its used materials into one material; texture inputs are packed into one single atlas. In most scenarios this may reduce overall resolution, which can be counteracted by using a higher `--max-texture-size`.

When using this with `--max-texture-size 0`, the repacking preserves the original texel density of each chart, so texture detail is carried over as-is (subject to the per-LOD `--lod-texture-scale` downscaling and the built-in 16384px atlas limit). The atlas resolution is chosen automatically to fit all charts while optimizing for space, which can result in textures with vastly varying resolutions. To reduce resolutions, either reduce the resolution of the input textures, or increase `--divisions` so each part carries fewer charts.

The option works with every split strategy, LOD mode and texture format.

`--keeptextures` is ignored when this is specified: textures are always repacked into the atlas.

Note: When there are too many charts (or too much texture detail) to fit into an atlas of the configured `--max-texture-size`, the converter fails with an error rather than silently dropping resolution. Increase `--max-texture-size` or `--divisions`.

**Octree mode** (`--octree`):

By default, every LOD produces the same number of tiles arranged as per-tile chains in `tileset.json`. With `--octree`, each LOD receives one additional division level compared to the next coarser LOD, and coarser tiles become spatial parents of finer ones - a proper tree hierarchy instead of flat chains. Combine `--octree` with `--zsplit` for a true 8-way octree.

#### Tile count

Every split level bisects the mesh along X and Y (and Z with `--zsplit`), so each level multiplies the tile count by a fixed **branching factor** `b`:

- `b = 4` normally (a level splits into 4 quadrants: X × Y)
- `b = 8` with `--zsplit` (a level splits into 8 octants: X × Y × Z)

**Without `--octree`:** every LOD is split to the same depth, `--divisions`. Tiles per LOD = `b^divisions`.

**With `--octree`:** `--divisions` sets the depth of the *coarsest* LOD, not the finest - each LOD one step finer adds one more level. For a run with `lods` LODs (indexed `0` = finest .. `lods-1` = coarsest):

```
depth(LOD i) = divisions + (lods - 1 - i)
tiles(LOD i) = b ^ depth(LOD i)
```

So the coarsest LOD (`i = lods-1`) sits at exactly `divisions` levels, and the finest LOD sits `lods-1` levels deeper. Example with `--divisions 2 --lods 3`:

| LOD | depth (no `--zsplit`, b=4) | tiles | depth (`--zsplit`, b=8) | tiles |
|-----|------|-------|------|-------|
| 0 (finest) | 2+3-0-1 = 4 | 4⁴ = 256 | 4 | 8⁴ = 4096 |
| 1 | 2+3-1-1 = 3 | 4³ = 64 | 3 | 8³ = 512 |
| 2 (coarsest) | 2+3-2-1 = 2 | 4² = 16 | 2 | 8² = 64 |

A common surprise: with the default `--divisions 2`, the coarsest LOD already sits two levels deep (16 or 64 tiles), not one (4 or 8). To make the coarsest LOD a single first-level split, use `--divisions 1`.

These formulas are upper bounds - branches with no geometry are pruned, so sparse or unevenly-distributed models produce fewer tiles in practice.

**Texture downscaling** (`--lod-texture-scale`):

Each tile's texture atlas is repacked from the portion of the source texture within that tile. Use `--lod-texture-scale` to reduce atlas resolution for coarser LODs:

| LOD | Scale (`--lod-texture-scale 0.5`) | Example atlas (4096×4096 source, 16 tiles) |
|-----|------------------------------------|--------------------------------------------|
| 0 (finest) | 1.0 (always full) | 1024×1024 (original format) |
| 1 | 0.5 | 512×512 JPEG |
| 2 | 0.25 | 256×256 JPEG |

Downscaling uses `Resize` with ImageSharp's default resampler. LOD-0 preserves the original texture format when a glTF can carry it (PNG, JPEG, WebP; any other source, such as a TIFF, is repacked to PNG); coarser LODs are re-encoded JPEG at `--texture-quality` (default 75).

**Textures of more than 8 bits per sample** (multispectral and thermal models):

The textures that OpenDroneMap writes for multispectral cameras are TIFFs of reflectance: one band of 16 bit integers or 32 bit floats, which fills a small part of the range of its type. Obj2Tiles brings them to 8 bits with a linear stretch from the 2nd to the 98th percentile of the non-zero samples (zero is the texel no photo covers and stays black), the stretch of the map view of most GIS programs. One stretch is computed over all the textures of the model, so a surface keeps one brightness from one texture to the next; when the samples are all one value the stretch spans the full range of the type. A band is shown as gray; the three channels of an RGB texture share the stretch. Textures of 8 bits per sample are read as they are.

### 3. Tiling

Each split mesh is converted to B3DM (3D Tiles) format via an OBJ → glTF → GLB → B3DM conversion pipeline. Then `tileset.json` is generated with bounding volumes, geometric errors, and the ECEF transform matrix.

**Coordinate system & geo-referencing:**

The tiling stage places the model on the globe using an **ECEF** (Earth-Centered, Earth-Fixed) transformation matrix in `tileset.json`.

| Flags | Behavior |
|-------|----------|
| `--lat 45 --lon 9 --alt 100` | Full ECEF transform at the given WGS84 coordinates |
| *(no lat/lon)* | Falls back to default coordinates (Duomo di Milano, 45.46°N 9.19°E) |
| `--local` | Identity matrix - no geo-referencing. Use for local viewers |

**Important notes:**
- `--scale` only affects local geometry size, **not** altitude or ECEF position. `--scale 100 --alt 17` places the model at 17 meters, not 1700.
- OBJ files typically use Y-up. Bounding volumes in `tileset.json` perform a Y↔Z swap internally (3D Tiles uses Z-up). If the model appears flipped, try `--y-up-to-z-up` for an additional 90° X-axis rotation.
- `--local` takes precedence over `--lat`/`--lon` (a warning is printed if both are specified).

**Models with large coordinates (projected coordinate systems):** a tile stores its positions as 32-bit floats, which keep about 7 digits, so a coordinate such as `8179735.03` would have steps of half a metre. For each axis, Obj2Tiles takes the centre of the model rounded down as the origin when the centre is at least 10000 units from zero and at least as far as the size of the model on that axis; otherwise the origin of that axis is 0. If one axis has an origin that is not zero, the log has one line with the three numbers, the positions in the tiles are relative to the origin, and every glTF node that has a mesh has a `translation` with it (in the axes of the input model). A viewer that applies the node transforms in doubles (checked: CesiumJS and 3d-tiles-renderer on three.js) shows the model without steps. The root transform and the bounding volumes in `tileset.json` are the same as before, and a model near the zero point gets the same tiles as before, with no `translation`. A tool that bakes the node transforms into 32-bit positions gets the steps back.

**Output format:** the tileset is written either as a loose folder tree or as a single `.3tz` archive - see [Output format](#output-format).

## KTX2 GPU Texture Compression

The `--texture-format Ktx2` option encodes every texture atlas as **KTX2 with Basis Universal supercompression** ([KHR_texture_basisu](https://github.com/KhronosGroup/glTF/blob/main/extensions/2.0/Khronos/KHR_texture_basisu/README.md)) instead of JPEG. This lets the GPU decompress and store the texture natively, reducing VRAM usage by 4-8x and cutting draw-call overhead compared to JPEG atlases.

**Two compression modes:**

| Mode | Flag | Quality range | Transcodes to | Best for |
|------|------|---------------|---------------|----------|
| **ETC1S / BasisLZ** (default) | *(none)* | `--ktx2-quality 1-255` | ETC2, BC1/BC3, PVRTC | Smallest files, maximum hardware compatibility |
| **UASTC** | `--ktx2-uastc` | `--ktx2-quality 0-4` | BC7, ASTC, ETC2 | Near-lossless quality, ~3x larger than ETC1S |

Obj2Tiles already converts multiple tiles concurrently. `--ktx2-threads N` additionally gives each active texture encode `N` libktx worker threads; leave it at `0` to retain the current one-thread-per-texture behavior, or raise it cautiously to avoid oversubscribing the machine.

UASTC data can optionally be losslessly supercompressed with Zstandard by setting `--ktx2-zstd-level 1-22`. Higher levels trade encoding time and memory for smaller files; levels above 20 require substantially more memory. ETC1S already uses BasisLZ supercompression and cannot be combined with Zstandard.

**Renderer requirements:**

Not all renderers support `KHR_texture_basisu`. Verified to work: CesiumJS, CesiumNative, Babylon.js, three.js (with `KTX2Loader`), and most WebGPU-capable renderers. Use `--texture-format Jpeg` (the default) for environments where `KHR_texture_basisu` support is uncertain.

### Bundled native library (libktx)

Encoding runs **in-process** via the KTX-Software C library (libktx v5.0.0-rc2, Apache-2.0) through P/Invoke - no external tool is executed and no installation is required. The published single-file binaries bundle the matching native library for each platform:

| Platform | File | Size |
|----------|------|------|
| Windows x64 | `ktx.dll` | 2.31 MB |
| Windows ARM64 | `ktx.dll` | 1.94 MB |
| Linux x64 | `libktx.so` | 3.25 MB |
| Linux ARM64 | `libktx.so` | 2.91 MB |
| macOS x64 | `libktx.dylib` | 2.67 MB |
| macOS ARM64 (Apple Silicon) | `libktx.dylib` | 2.38 MB |

libktx includes code of other projects (Basis Universal, astc-encoder, Zstandard, the Ericsson ETC decoder and others): their licences and notices are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md), which each release ships.

For `dotnet build` without a RID (development builds), the library is resolved in order from: `--ktx-path` / `OBJ2TILES_KTX` environment variable, the executable directory, and finally the system `PATH`.

### Updating libktx

To refresh the vendored libraries to a new KTX-Software release, run the PowerShell script bundled in the repository (then check the libktx section of THIRD_PARTY_NOTICES.md against the `LICENSES` and `REUSE.toml` of the new release):

```powershell
# Refresh all 6 platforms to the default version
pwsh Obj2Tiles/native/update-libktx.ps1

# Bump to a new version
pwsh Obj2Tiles/native/update-libktx.ps1 -Version 4.5.0

# Refresh only Linux and macOS (no 7-Zip required)
pwsh Obj2Tiles/native/update-libktx.ps1 -Rid linux-x64,linux-arm64,osx-x64,osx-arm64

# Skip checksum verification
pwsh Obj2Tiles/native/update-libktx.ps1 -SkipChecksum
```

**Requirements:**
- PowerShell 7+ (`pwsh`) - available on Windows, Linux, and macOS
- `tar` (included with Windows 10+, Linux, macOS) - used for Linux tarballs and the macOS `.pkg`
- **7-Zip** - required only for the Windows NSIS `.exe` installers. Install with `winget install 7zip.7zip`, `choco install 7zip`, `apt-get install p7zip-full`, or `brew install p7zip`
- Optional: set `$env:GITHUB_TOKEN` to raise the anonymous GitHub API rate limit

The script queries the GitHub release API to resolve download URLs and SHA-256 digests, downloads each platform asset, verifies integrity, extracts the native library, and copies it into `Obj2Tiles/native/<rid>/` with the correct filename. After updating, rebuild and re-publish to include the new library in the single-file executable. Also update the source-mapping comment in `Obj2Tiles/Obj2Tiles.csproj`.

## Examples

You can download a test OBJ file [here](https://github.com/DroneDB/test_data/raw/master/brighton/odm_texturing.zip)
(Brighton Beach textured model generated with [OpenDroneMap](https://github.com/OpenDroneMap/ODM)).

### Basic usage (defaults)

Run all pipeline stages and generate `tileset.json` in the output folder:

```bash
Obj2Tiles model.obj ./output
```

### 3D Tiles Archive (.3tz)

Pack the whole tileset into a single archive (selected by the `.3tz` extension) with maximum compression:

```bash
Obj2Tiles --3tz-compression 9 model.obj ./model.3tz
```

### KTX2 GPU-compressed textures

Encode every texture atlas as Basis Universal KTX2 for minimal VRAM consumption (ETC1S mode, quality 192):

```bash
Obj2Tiles --texture-format Ktx2 --ktx2-quality 192 --local model.obj ./output
```

UASTC mode for near-lossless quality targeting BC7/ASTC renderers (larger files):

```bash
Obj2Tiles --texture-format Ktx2 --ktx2-uastc --ktx2-quality 3 --local model.obj ./output
```

Add lossless Zstandard supercompression to UASTC output:

```bash
Obj2Tiles --texture-format Ktx2 --ktx2-uastc --ktx2-quality 3 --ktx2-zstd-level 18 --local model.obj ./output
```

Cap atlas size to 2048 px and raise JPEG quality for the default format:

```bash
Obj2Tiles --max-texture-size 2048 --texture-quality 90 --local model.obj ./output
```

### Octree with texture downscaling (recommended for large models)

Produce a proper octree hierarchy with textures halved at each LOD step:

```bash
Obj2Tiles --octree --zsplit --lods 3 --divisions 2 --lod-texture-scale 0.5 --local model.obj ./output
```

### Geo-referenced model

Place the model at specific GPS coordinates with 8 LODs and 3 levels of binary splitting (8x8 grid, 64 tiles):

```bash
Obj2Tiles --lods 8 --divisions 3 --lat 40.6894 --lon -74.0445 --alt 120 model.obj ./output
```

### Stop at decimation stage

Generate 8 decimated LODs without splitting or tiling:

```bash
Obj2Tiles --stage Decimation --lods 8 model.obj ./output
```

### Stop at splitting stage

Generate split tiles with 3 levels of binary splitting (8x8 grid, 64 tiles):

```bash
Obj2Tiles --stage Splitting --divisions 3 model.obj ./output
```

### Local mode (no geo-referencing)

For local 3D viewers that don't need globe placement:

```bash
Obj2Tiles --local model.obj ./output
```

### Balanced splitting with VertexMedian

Use the median-based split strategy for the most balanced tiles:

```bash
Obj2Tiles --split-strategy VertexMedian --lods 4 --divisions 2 --local model.obj ./output
```

### Stable global square grid with one material per tile

Split all LODs against one source-derived square grid and combine every tile's material maps, resulting in a runtime-performance optimized 3D Tileset:

```bash
Obj2Tiles --split-strategy GlobalBounding --divisions 1 --octree --single-material-per-part --max-texture-size 2048   model.obj ./output
```

### Survey feet to meters

Scale geometry from survey feet to meters:

```bash
Obj2Tiles --scale 0.3048 --lat 45.0 --lon 9.0 --alt 0 model.obj ./output
```

## Running

Obj2Tiles is built using [.NET 10.0](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Binary releases are available on [GitHub](https://github.com/OpenDroneMap/Obj2Tiles/releases) for Windows, Linux, and macOS.

Download the [latest release](https://github.com/OpenDroneMap/Obj2Tiles/releases/latest) or compile from source:

```bash
git clone https://github.com/OpenDroneMap/Obj2Tiles.git
cd Obj2Tiles
dotnet build -c Release
```

### Docker

A Docker image is available for Linux (x64 and arm64) with a multi-stage build and trimming for minimal runtime footprint:

```bash
docker run --rm -v $(pwd):/data ghcr.io/opendronemap/obj2tiles model.obj /data/output
```

Or build locally:

```bash
docker build -t obj2tiles .
docker run --rm -v $(pwd):/data obj2tiles model.obj /data/output
```

## Rotating the model

After generating `tileset.json`, you can edit the 4x4 Transform matrix to add translation, rotation, and scaling. This is the matrix structure:

![TransformationMatrix1](https://user-images.githubusercontent.com/7868983/169370131-18575153-4023-4a82-8ffd-3b5e2476dce2.png)

The tiling stage uses this matrix to place the model at the requested geo location:

![Translation-Matrix1](https://user-images.githubusercontent.com/7868983/169369875-3e337eb2-4168-4b43-b9dc-fef2cf6aecb0.png)

You can add scaling:

![Scaling-Matrix1](https://user-images.githubusercontent.com/7868983/169370506-16878adf-ce0c-4ba7-a107-5315693b80d8.png)

Or rotation around any of the 3 axes:

![RotationX-Matrix1](https://user-images.githubusercontent.com/7868983/169370741-9ba79f00-90cf-429a-b5b4-26c8d3d3e355.png)

![RotationY-Matrix1](https://user-images.githubusercontent.com/7868983/169370750-6cb3b744-e2fb-4606-912a-49e4a03905ae.png)

![RotationZ-Matrix1](https://user-images.githubusercontent.com/7868983/169370755-03f016ca-ca8c-461d-a6e9-8643885cd624.png)

By combining these matrices, you can rotate, scale, and translate the model.
More details on [BrainVoyager](https://www.brainvoyager.com/bv/doc/UsersGuide/CoordsAndTransforms/SpatialTransformationMatrices.html).

## OBJ Format Support

The OBJ parser handles the following format features:

- **Vertex formats**: `v x y z` and `v x y z r g b` (vertex colors)
- **Face formats**: `f v/vt/vn`, `f v//vn`, `f v/vt`, and `f v` (geometry only)
- **Quads and n-gons**: Automatically triangulated using fan triangulation (Issue #60)
- **Line elements**: Gracefully skipped (Issue #64)
- **Scientific notation**: Coordinates like `1.5e-3` are parsed correctly
- **UV wrapping**: Texture coordinates outside [0,1] are wrapped for UDIM/mirroring workflows (Issue #35)
- **MTL options**: Full support for `-bm`, `-blendu`, `-blendv`, `-boost`, `-cc`, `-clamp`, `-imfchan`, `-mm`, `-texres`, `-type`, `-o`, `-s`, `-t` and other material map options
- **Path resolution**: Textures are resolved by progressively relaxing the base directory (MTL folder, OBJ folder, absolute path)

## Remarks

- All pipeline stages are multi-threaded for performance. Tile writing runs in parallel.
- Stop the pipeline at any stage with the `--stage` flag.
- Keep intermediate files with `--keep-intermediate` for debugging.
- Use `--use-system-temp` to store intermediate files in the system temp folder.
- The LODs of a model are decimated in parallel while their working memory fits in 3 GiB, or in half of the memory that the process may use if that is less (in a container with a memory limit, .NET uses 75 % of the limit). With `--lods 4`, 3 GiB are enough for about 4.8 million triangles that share their vertices, and for about 1.8 million triangles that share none (a model with one normal for each face, for example). A larger model has fewer LODs decimated at the same time, down to one. The files are the same either way.
- A model of more than 5 million triangles is cut into parts on disk, along the first levels of the split plan, and each part of about 4 million triangles or fewer is decimated and split by itself. The memory is then that of a part, not of the model. The tiles have the names they have for a smaller model, and the borders of the parts stay where they are in every LOD, so there is no gap between two parts. The model is tiled whole when its output would not be the same or cannot be cut: with `--stage Decimation` or `Splitting`, `--split-strategy GlobalBounding`, `--overlap`, `--divisions 0`, or when some of its faces have a material and others have none. The intermediate files take about three times the size of the OBJ.
- Decoded source textures are kept among the intermediate files, in files mapped into memory, rather than in memory: an 8192x8192 texture takes 256 MB decoded, and the splitting stage reads every texture of the model. The operating system keeps in memory the parts being read and drops the rest when memory runs short, so a model with dozens of large textures fits in a few GB of memory. The files take that much disk space while the splitting stage runs and are deleted after it (on Linux and macOS they are deleted as soon as they are mapped, so a killed run leaves none behind). A texture that does not fit on the disk is kept in memory instead. Keep the intermediate files on a disk: on a file system held in memory, such as a `tmpfs` `/tmp` with `--use-system-temp`, they take memory again. `--textures-in-memory` keeps all of them in memory, which is faster on a slow disk when memory is plentiful. [`tools/synthetic-model`](tools/synthetic-model/README.md) measures time and memory.

## Gallery

![cesium](https://user-images.githubusercontent.com/7868983/170308702-14b32953-c3fd-4eb5-8b86-b40688dc354e.png)

![split-brighton](https://user-images.githubusercontent.com/7868983/169304507-5ccd970d-9fd2-4d09-81a1-e7f701cb913a.png)

![z-split](https://user-images.githubusercontent.com/7868983/169304532-7b46712a-7bb7-4c2e-a799-12df6c227ee9.png)

