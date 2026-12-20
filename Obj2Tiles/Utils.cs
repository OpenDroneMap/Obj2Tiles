using System.Diagnostics;
using System.Globalization;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages.Model;
using Obj2Tiles.Tiles;
using SilentWave.Obj2Gltf;

namespace Obj2Tiles;

public static class Utils
{
    private static readonly string[] MtlMapKeywords =
    {
        "map_Kd", "map_Ka", "map_Ks", "map_Bump", "map_d", "map_Ns",
        "norm", "bump", "disp", "decal"
    };

    // Subset of MtlMapKeywords that Material.ReadMtl treats as the normal/bump map, kept in sync
    // with the "norm"/"bump"/"map_Bump" cases there. Matching is OrdinalIgnoreCase (see
    // GetMtlTextureDependencies), so this also covers "map_bump".
    private static readonly string[] NormalMapKeywords = { "map_Bump", "norm", "bump" };

    private static readonly Dictionary<string, int> MtlOptionValueCounts =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["-blendu"] = 1, ["-blendv"] = 1, ["-bm"] = 1, ["-boost"] = 1,
            ["-cc"] = 1, ["-clamp"] = 1, ["-imfchan"] = 1, ["-mm"] = 2,
            ["-texres"] = 1, ["-type"] = 1,
            // -o, -s, -t take 1-3 numeric values and are handled separately
        };

    // Strips leading MTL option arguments (e.g. "-bm 1.0 -s 1 1") and returns
    // the texture path with separators normalized for the current platform.
    private static string ExtractTexturePath(string lineRemainder) =>
        ObjStatement.FileName(ExtractRawTexturePath(lineRemainder)).Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

    // The texture path after the MTL option arguments, as the line writes it.
    private static string ExtractRawTexturePath(string lineRemainder)
    {
        var tokens = lineRemainder.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        while (i < tokens.Length && tokens[i].StartsWith('-'))
        {
            var option = tokens[i];
            i++;
            if (option.Equals("-o", StringComparison.OrdinalIgnoreCase) ||
                option.Equals("-s", StringComparison.OrdinalIgnoreCase) ||
                option.Equals("-t", StringComparison.OrdinalIgnoreCase))
            {
                int consumed = 0;
                while (i < tokens.Length && consumed < 3 &&
                       double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                { i++; consumed++; }
            }
            else
            {
                MtlOptionValueCounts.TryGetValue(option, out var cnt);
                if (cnt == 0) cnt = 1;
                i = Math.Min(i + cnt, tokens.Length);
            }
        }
        return string.Join(' ', tokens[i..]);
    }

    // Tries to locate a file by progressively relaxing the base directory.
    // Returns the resolved absolute path, or null if no candidate exists.
    private static string? ResolveTexturePath(string path, string mtlFolder, string objFolder)
    {
        string candidate;

        candidate = Path.GetFullPath(Path.Combine(mtlFolder, path));
        if (File.Exists(candidate)) return candidate;

        if (!string.Equals(mtlFolder, objFolder, StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.GetFullPath(Path.Combine(objFolder, path));
            if (File.Exists(candidate)) return candidate;
        }

        var fileName = Path.GetFileName(path);
        if (fileName.Length < path.Length)
        {
            candidate = Path.GetFullPath(Path.Combine(mtlFolder, fileName));
            if (File.Exists(candidate)) return candidate;

            if (!string.Equals(mtlFolder, objFolder, StringComparison.OrdinalIgnoreCase))
            {
                candidate = Path.GetFullPath(Path.Combine(objFolder, fileName));
                if (File.Exists(candidate)) return candidate;
            }
        }

        candidate = Path.GetFullPath(path);
        if (File.Exists(candidate)) return candidate;

        // Last resort: some asset sets keep textures in a conventionally-named
        // subfolder ("texture"/"textures"/"tex") next to the MTL or OBJ, while
        // the MTL itself references the file with no such prefix (or a different one).
        var baseFolders = string.Equals(mtlFolder, objFolder, StringComparison.OrdinalIgnoreCase)
            ? new[] { mtlFolder }
            : new[] { mtlFolder, objFolder };

        foreach (var baseFolder in baseFolders)
        {
            var subFolder = Library.Common.FindTextureSubfolder(baseFolder);
            if (subFolder == null) continue;

            candidate = Path.GetFullPath(Path.Combine(subFolder, path));
            if (File.Exists(candidate)) return candidate;

            if (fileName.Length < path.Length)
            {
                candidate = Path.GetFullPath(Path.Combine(subFolder, fileName));
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }

    // A texture an MTL references: the 0-based line that names it, the path as the line writes it, that path
    // normalized, and the file it resolves to.
    private readonly record struct MtlTexture(int Line, string RawPath, string RelPath, string ResolvedPath);

    // Every texture referenced by the MTL file whose lines are given. Uses the full resolution algorithm.
    private static IEnumerable<MtlTexture> GetMtlTextureDependencies(
        string mtlPath, string objFolder, bool ignoreNormalMaps = false) =>
        File.Exists(mtlPath)
            ? GetMtlTextureDependencies(File.ReadAllLines(mtlPath), mtlPath, objFolder, ignoreNormalMaps)
            : [];

    private static IEnumerable<MtlTexture> GetMtlTextureDependencies(string[] lines, string mtlPath,
        string objFolder, bool ignoreNormalMaps)
    {
        var mtlFolder = Path.GetDirectoryName(Path.GetFullPath(mtlPath)) ?? string.Empty;

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var trimmedLine = lines[lineIndex].Trim();
            if (string.IsNullOrEmpty(trimmedLine) || trimmedLine.StartsWith('#')) continue;

            foreach (var keyword in MtlMapKeywords)
            {
                if (ignoreNormalMaps && NormalMapKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)) continue;
                if (!trimmedLine.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) continue;
                // Reject prefix matches like "map_Kd2" for "map_Kd"
                if (trimmedLine.Length > keyword.Length &&
                    trimmedLine[keyword.Length] != ' ' && trimmedLine[keyword.Length] != '\t') continue;

                var remainder = trimmedLine.Length > keyword.Length
                    ? trimmedLine[(keyword.Length + 1)..]
                    : string.Empty;

                var rawPath = ExtractRawTexturePath(remainder);
                var texPath = ExtractTexturePath(remainder);
                if (string.IsNullOrWhiteSpace(texPath)) break;

                if (Path.IsPathRooted(texPath))
                {
                    Debug.WriteLine($" ?> Skipping rooted MTL dependency: {texPath}");
                    break;
                }

                var resolved = ResolveTexturePath(texPath, mtlFolder, objFolder);
                if (resolved != null)
                    yield return new MtlTexture(lineIndex, rawPath, texPath, resolved);
                else
                    Debug.WriteLine($" ?> Could not resolve MTL dependency: {texPath}");

                break;
            }
        }
    }

    // Returns the normalized relative paths of all files that the OBJ depends on
    // (the MTL itself plus every texture it references).
    public static IEnumerable<string> GetObjDependencies(string objPath)
    {
        var objFolder = Path.GetDirectoryName(Path.GetFullPath(objPath)) ?? string.Empty;
        var dependencies = new List<string>();

        foreach (var line in File.ReadLines(objPath))
        {
            var trimmedLine = line.Trim();
            if (!trimmedLine.StartsWith("mtllib")) continue;
            if (trimmedLine.Length <= 6 || (trimmedLine[6] != ' ' && trimmedLine[6] != '\t')) continue;

            var mtlRelPath = ObjStatement.FileName(trimmedLine[7..].Trim())
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            dependencies.Add(mtlRelPath);

            var mtlAbsPath = Path.Combine(objFolder, mtlRelPath);
            foreach (var texture in GetMtlTextureDependencies(mtlAbsPath, objFolder))
                dependencies.Add(texture.RelPath);
        }

        return dependencies;
    }


    public static BoundingVolume ToBoundingVolume(this Box3 box)
    {
        return new BoundingVolume
        {
            Box = [
                box.Center.X, -box.Center.Z, box.Center.Y,
                box.Width / 2, 0, 0,
                0, -box.Depth / 2, 0,
                0, 0, box.Height / 2
            ]
        };
    }

    public static void CopyObjDependencies(string input, string output, bool ignoreNormalMaps = false)
    {
        var objFolder = Path.GetDirectoryName(Path.GetFullPath(input)) ?? string.Empty;
        var outputFull = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // A line at a time: the model can be larger than the memory
        foreach (var line in File.ReadLines(input))
        {
            var trimmedLine = line.Trim();
            if (!trimmedLine.StartsWith("mtllib")) continue;
            if (trimmedLine.Length <= 6 || (trimmedLine[6] != ' ' && trimmedLine[6] != '\t')) continue;

            var mtlRelPath = ObjStatement.FileName(trimmedLine[7..].Trim())
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            var mtlSrcPath = Path.Combine(objFolder, mtlRelPath);
            var mtlDestPath = Path.Combine(output, mtlRelPath);
            if (!IsWithinOutput(outputFull, mtlDestPath))
            {
                Debug.WriteLine($" ?> Skipping MTL outside output folder: {mtlRelPath}");
                continue;
            }
            var mtlDestFolder = Path.GetDirectoryName(mtlDestPath);
            if (mtlDestFolder != null) Directory.CreateDirectory(mtlDestFolder);

            if (!File.Exists(mtlSrcPath))
                continue;

            var mtlLines = File.ReadAllLines(mtlSrcPath);
            var textures = GetMtlTextureDependencies(mtlLines, mtlSrcPath, objFolder, ignoreNormalMaps).ToArray();
            var mtlRewritten = false;

            foreach (var texture in textures)
            {
                var relPath = texture.RelPath;
                var texDestPath = Path.Combine(output, relPath);

                // A texture the MTL names outside its folder ("../textures/skin.png") is copied into the folder
                // under the same path with each ".." made a "_parent" folder, and the copied MTL names that path:
                // the staged MTL is read from the output folder, where the path as written would leave it, and
                // the texture was then lost from the tileset.
                if (!IsWithinOutput(outputFull, texDestPath) &&
                    StagedTexturePath(relPath) is { } stagedPath &&
                    RewriteTexturePath(mtlLines, texture, stagedPath))
                {
                    relPath = stagedPath;
                    texDestPath = Path.Combine(output, relPath);
                    mtlRewritten = true;
                }

                if (!IsWithinOutput(outputFull, texDestPath))
                {
                    Debug.WriteLine($" ?> Skipping texture outside output folder: {relPath}");
                    continue;
                }
                var texDestFolder = Path.GetDirectoryName(texDestPath);
                if (texDestFolder != null) Directory.CreateDirectory(texDestFolder);

                if (File.Exists(texDestPath)) continue;

                File.Copy(texture.ResolvedPath, texDestPath, true);
                Console.WriteLine($" -> Copied {relPath}");
            }

            if (File.Exists(mtlDestPath))
                continue;

            if (mtlRewritten)
                File.WriteAllLines(mtlDestPath, mtlLines);
            else
                File.Copy(mtlSrcPath, mtlDestPath, true);
            Console.WriteLine($" -> Copied {mtlRelPath}");
        }
    }

    // The path relPath (relative, normalized) takes inside the staging folder: each ".." becomes a "_parent" folder
    // and each "." is dropped. Null when nothing is left of it.
    private static string? StagedTexturePath(string relPath)
    {
        var parts = relPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".")
            .Select(part => part == ".." ? "_parent" : part)
            .ToArray();

        return parts.Length == 0 ? null : Path.Combine(parts);
    }

    // Writes stagedPath in place of the texture's path on its line of the MTL; false when the line does not end with
    // the path as written (options after the path, or spacing the path's words do not keep), so it is left as it is.
    private static bool RewriteTexturePath(string[] mtlLines, MtlTexture texture, string stagedPath)
    {
        var line = mtlLines[texture.Line].TrimEnd();
        if (!line.EndsWith(texture.RawPath, StringComparison.Ordinal))
            return false;

        mtlLines[texture.Line] = line[..^texture.RawPath.Length] + stagedPath.Replace('\\', '/');
        return true;
    }

    // Guards against path traversal: ensures destPath resolves inside the output folder.
    private static bool IsWithinOutput(string outputFull, string destPath)
    {
        var full = Path.GetFullPath(destPath);
        return full == outputFull ||
               full.StartsWith(outputFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static void ConvertB3dm(string objPath, string destPath, GltfConverterOptions? gltfOptions = null)
    {
        var glbBytes = ConvertToGlbBytes(objPath, gltfOptions);
        var b3dm = new B3dm(glbBytes);

        File.WriteAllBytes(destPath, b3dm.ToBytes());
    }

    public static void ConvertGlb(string objPath, string destPath, GltfConverterOptions? gltfOptions = null)
    {
        var glbBytes = ConvertToGlbBytes(objPath, gltfOptions);

        File.WriteAllBytes(destPath, glbBytes);
    }

    private static byte[] ConvertToGlbBytes(string objPath, GltfConverterOptions? gltfOptions = null)
    {
        var dir = Path.GetDirectoryName(objPath);
        var name = Path.GetFileNameWithoutExtension(objPath);

        var converter = Converter.MakeDefault();
        var outputFile = dir != null ? Path.Combine(dir, $"{name}.gltf") : $"{name}.gltf";

        converter.Convert(objPath, outputFile, gltfOptions);

        var glbConv = new Gltf2GlbConverter();
        glbConv.Convert(new Gltf2GlbOptions(outputFile));

        var glbFile = Path.ChangeExtension(outputFile, ".glb");

        return File.ReadAllBytes(glbFile);
    }
}
