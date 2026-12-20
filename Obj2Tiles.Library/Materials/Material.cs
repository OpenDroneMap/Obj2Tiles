using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Obj2Tiles.Library.Materials;

public class Material : ICloneable
{
    public readonly string Name;
    public string? Texture;
    public string? NormalMap;

    private static readonly Dictionary<string, int> MtlOptionValueCounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["-blendu"] = 1, ["-blendv"] = 1, ["-bm"] = 1, ["-boost"] = 1,
        ["-cc"] = 1, ["-clamp"] = 1, ["-imfchan"] = 1, ["-mm"] = 2,
        ["-texres"] = 1, ["-type"] = 1,
        // -o, -s, -t take 1-3 numeric values and are handled separately
    };

    // Strips leading MTL option arguments (e.g. "-bm 1.0 -s 1 1") and returns
    // the texture path at the end of the line, with separators normalized for the
    // current platform. Handles paths that contain spaces.
    private static string ExtractTexturePath(string lineRemainder)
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
        var raw = ObjStatement.FileName(string.Join(' ', tokens[i..]));
        return raw.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }

    // Tries to locate a texture file by progressively relaxing the base directory.
    // Returns the full absolute path on success, null if the file cannot be found.
    private static string? ResolvePath(string path, string mtlFolder, string objFolder)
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
            var subFolder = Common.FindTextureSubfolder(baseFolder);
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

    /// <summary>
    /// Ka - Ambient
    /// </summary>
    public readonly RGB? AmbientColor;

    /// <summary>
    /// Kd - Diffuse
    /// </summary>
    public readonly RGB? DiffuseColor;

    /// <summary>
    /// Ks - Specular
    /// </summary>
    public readonly RGB? SpecularColor;

    /// <summary>
    /// Ns - Specular exponent
    /// </summary>
    public readonly double? SpecularExponent;

    /// <summary>
    /// d - Dissolve / Transparency (Tr = 1 - d)
    /// </summary>
    public readonly double? Dissolve;

    public readonly IlluminationModel? IlluminationModel;

    public Material(string name, string? texture = null, string? normalMap = null, RGB? ambientColor = null, RGB? diffuseColor = null,
        RGB? specularColor = null, double? specularExponent = null, double? dissolve = null,
        IlluminationModel? illuminationModel = null)
    {
        Name = name;
        Texture = texture;
        NormalMap = normalMap;
        AmbientColor = ambientColor;
        DiffuseColor = diffuseColor;
        SpecularColor = specularColor;
        SpecularExponent = specularExponent;
        Dissolve = dissolve;
        IlluminationModel = illuminationModel;
    }

    public static Material[] ReadMtl(string path, out string[] dependencies, string? objFilePath = null,
        bool ignoreNormalMaps = false)
    {
        using var reader = new ObjStatementReader(path);
        var materials = new List<Material>();
        var deps = new List<string>();

        string? texture = null;
        string? normalMap = null;
        var name = string.Empty;
        RGB? ambientColor = null, diffuseColor = null, specularColor = null;
        double? specularExponent = null, dissolve = null;
        IlluminationModel? illuminationModel = null;

        var mtlFolder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var objFolder = objFilePath != null
            ? (Path.GetDirectoryName(Path.GetFullPath(objFilePath)) ?? string.Empty)
            : mtlFolder;

        // The texture a map statement names. One that is not there is left out as InputReport.Drop says; leaving it
        // out silently gave a tileset with the texture missing and nothing to tell why.
        string? Texture(string remainder)
        {
            var texPath = ExtractTexturePath(remainder);
            if (string.IsNullOrEmpty(texPath))
                return null;

            var resolved = ResolvePath(texPath, mtlFolder, objFolder);
            if (resolved != null)
                deps.Add(resolved);
            else
                reader.Drop($"the texture \"{texPath}\" is not in the model's folder");

            return resolved;
        }

        // The colour of a Ka, Kd or Ks statement.
        RGB Colour() => new(reader.Number(1, "colour"), reader.Number(2, "colour"), reader.Number(3, "colour"));

        while (reader.Read())
        {
            var keyword = reader.Keyword;
            var remainder = reader.Argument;
            // The words after the keyword: number n of the statement is reader.Number(n + 1).
            var parts = reader.Words.AsSpan(1);

            switch (keyword)
            {
                case "newmtl":
                    if (name.Length > 0)
                        materials.Add(new Material(name, texture, normalMap, ambientColor, diffuseColor, specularColor,
                            specularExponent, dissolve, illuminationModel));

                    name = remainder;
                    texture = null;
                    normalMap = null;
                    ambientColor = null;
                    diffuseColor = null;
                    specularColor = null;
                    specularExponent = null;
                    dissolve = null;
                    illuminationModel = null;
                    break;

                case "map_Kd":
                    texture = Texture(remainder);
                    break;
                case "norm":
                case "bump":
                case "map_Bump":
                case "map_bump":
                {
                    if (ignoreNormalMaps) break;

                    normalMap = Texture(remainder);
                    break;
                }
                case "Ka" when parts.Length >= 3:
                    ambientColor = Colour();
                    break;
                case "Kd" when parts.Length >= 3:
                    diffuseColor = Colour();
                    break;
                case "Ks" when parts.Length >= 3:
                    specularColor = Colour();
                    break;
                case "Ns" when parts.Length >= 1:
                    specularExponent = reader.Number(1, "specular exponent");
                    break;
                case "d" when parts.Length >= 1:
                    dissolve = reader.Number(1, "dissolve");
                    break;
                case "Tr" when parts.Length >= 1:
                    dissolve = 1 - reader.Number(1, "transparency");
                    break;
                case "illum" when parts.Length >= 1:
                    illuminationModel = (IlluminationModel)(int)reader.Number(1, "illumination model");
                    break;
                default:
                    Debug.WriteLine($"Unknown line: '{reader.Line}'");
                    break;
            }
        }

        materials.Add(new Material(name, texture, normalMap, ambientColor, diffuseColor, specularColor, specularExponent, dissolve,
            illuminationModel));

        dependencies = deps.ToArray();

        return materials.ToArray();
    }

    public string ToMtl()
    {
        var builder = new StringBuilder();

        builder.Append("newmtl ");
        builder.AppendLine(Name);

        if (Texture != null)
        {
            builder.Append("map_Kd ");
            builder.AppendLine(Texture.Replace('\\', '/'));
        }
        if (NormalMap != null)
        {
            builder.Append("norm ");
            builder.AppendLine(NormalMap.Replace('\\', '/'));
        }

        if (AmbientColor != null)
        {
            builder.Append("Ka ");
            builder.AppendLine(AmbientColor.ToString());
        }

        if (DiffuseColor != null)
        {
            builder.Append("Kd ");
            builder.AppendLine(DiffuseColor.ToString());
        }

        if (SpecularColor != null)
        {
            builder.Append("Ks ");
            builder.AppendLine(SpecularColor.ToString());
        }

        if (SpecularExponent != null)
        {
            builder.Append("Ns ");
            builder.AppendLine(SpecularExponent.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (Dissolve != null)
        {
            builder.Append("d ");
            builder.AppendLine(Dissolve.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (IlluminationModel != null)
        {
            builder.Append("illum ");
            builder.AppendLine(((int)IlluminationModel).ToString());
        }

        return builder.ToString();
    }

    public object Clone()
    {
        return new Material(
            Name,
            Texture,
            NormalMap,
            AmbientColor,
            DiffuseColor,
            SpecularColor,
            SpecularExponent,
            Dissolve,
            IlluminationModel);
    }
}