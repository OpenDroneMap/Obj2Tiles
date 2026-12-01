using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Obj2Tiles.Test;

/// <summary>
/// A produced tileset, a folder with a tileset.json or a .3tz archive: the tileset and the glTF of each tile
/// that has content.
/// </summary>
public sealed class TilesetOutput
{
    public JObject Tileset { get; }

    /// <summary>The content uri of each tile (the root's included) and its glTF.</summary>
    public IReadOnlyDictionary<string, GltfContent> Contents { get; }

    /// <summary>The root tile's transform (16 numbers, column-major), or null when it has none.</summary>
    public double[]? RootTransform =>
        (Tileset["root"]!["transform"] as JArray)?.Select(v => v.Value<double>()).ToArray();

    private TilesetOutput(JObject tileset, IReadOnlyDictionary<string, GltfContent> contents)
    {
        Tileset = tileset;
        Contents = contents;
    }

    public static TilesetOutput Open(string path)
    {
        Func<string, byte[]> read;

        if (path.EndsWith(".3tz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), e =>
            {
                using var stream = e.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            });
            read = name => entries[name];
        }
        else
        {
            read = name => File.ReadAllBytes(Path.Combine(path, name));
        }

        var tileset = JObject.Parse(System.Text.Encoding.UTF8.GetString(read("tileset.json")));
        var contents = Uris(tileset["root"]!).ToDictionary(uri => uri, uri => GltfContent.FromBytes(read(uri)));

        return new TilesetOutput(tileset, contents);
    }

    /// <summary>The tiles of the tileset, the root first, then each tile's descendants.</summary>
    public IEnumerable<JToken> Tiles() => TilesOf(Tileset["root"]!);

    private static IEnumerable<JToken> TilesOf(JToken tile) =>
        Enumerable.Repeat(tile, 1).Concat(((tile["children"] as JArray) ?? []).SelectMany(TilesOf));

    private static IEnumerable<string> Uris(JToken root) =>
        TilesOf(root).Select(t => t["content"]?["uri"]?.Value<string>()).OfType<string>();
}
