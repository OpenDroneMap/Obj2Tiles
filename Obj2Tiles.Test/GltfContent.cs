using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Obj2Tiles.Tiles;

namespace Obj2Tiles.Test;

/// <summary>
/// The glTF of a tile, read from a GLB or from the GLB inside a b3dm: its JSON, its binary chunk, the
/// translation of each node and the positions of each mesh, as the floats the file stores and as the doubles a
/// renderer gets when it adds the node's translation. Shared by the tests that look into the tiles.
/// </summary>
public sealed class GltfContent
{
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinChunk = 0x004E4942;

    public JObject Json { get; }
    public byte[] Bin { get; }

    private GltfContent(JObject json, byte[] bin)
    {
        Json = json;
        Bin = bin;
    }

    /// <summary>A GLB, or a b3dm (the GLB is then the one in it), recognised by its magic.</summary>
    public static GltfContent FromBytes(byte[] data)
    {
        if (data.Length >= 4 && Encoding.ASCII.GetString(data, 0, 4) == "b3dm")
            data = B3dmReader.ReadB3dm(new MemoryStream(data)).GlbData;

        return FromGlb(data);
    }

    public static GltfContent FromFile(string path) => FromBytes(File.ReadAllBytes(path));

    /// <summary>The JSON chunk of a GLB.</summary>
    public static JObject ReadJson(byte[] glb) => FromGlb(glb).Json;

    private static GltfContent FromGlb(byte[] glb)
    {
        if (glb.Length < 20 || Encoding.ASCII.GetString(glb, 0, 4) != "glTF")
            throw new InvalidDataException("not a GLB");

        JObject? json = null;
        var bin = Array.Empty<byte>();

        // GLB layout: header magic(4) version(4) length(4), then chunks: length(4) type(4) payload.
        for (var offset = 12; offset + 8 <= glb.Length;)
        {
            var length = (int)BitConverter.ToUInt32(glb, offset);
            var type = BitConverter.ToUInt32(glb, offset + 4);
            var payload = offset + 8;

            if (type == JsonChunk)
                json = JObject.Parse(Encoding.UTF8.GetString(glb, payload, length));
            else if (type == BinChunk)
                bin = glb.AsSpan(payload, length).ToArray();

            offset = payload + length;
        }

        return new GltfContent(json ?? throw new InvalidDataException("no JSON chunk"), bin);
    }

    /// <summary>The nodes that have a mesh.</summary>
    public IReadOnlyList<JToken> MeshNodes =>
        (Json["nodes"] as JArray ?? []).Where(n => n["mesh"] != null).ToList();

    /// <summary>The translation of a node, or null when it has none.</summary>
    public static double[]? TranslationOf(JToken node) =>
        (node["translation"] as JArray)?.Select(v => v.Value<double>()).ToArray();

    /// <summary>The translation of each node that has a mesh (null for a node without one).</summary>
    public IReadOnlyList<double[]?> MeshNodeTranslations => MeshNodes.Select(TranslationOf).ToList();

    /// <summary>The positions stored for a node's mesh: x, y, z as the floats of the file.</summary>
    public IEnumerable<float[]> StoredPositions(JToken node) =>
        PrimitivesOf(node).SelectMany(p => ReadPositions(p["attributes"]!["POSITION"]!.Value<int>()));

    private IEnumerable<JToken> PrimitivesOf(JToken node) =>
        (Json["meshes"]![node["mesh"]!.Value<int>()]!["primitives"] as JArray)!;

    /// <summary>
    /// Every vertex of the tile, in the axes of the input (a tile's content has them): the stored position plus
    /// the translation of its node, added in doubles.
    /// </summary>
    public List<double[]> VerticesInInputAxes()
    {
        var vertices = new List<double[]>();

        foreach (var node in MeshNodes)
        {
            var t = TranslationOf(node) ?? [0, 0, 0];
            vertices.AddRange(StoredPositions(node).Select(p => new[] { p[0] + t[0], p[1] + t[1], p[2] + t[2] }));
        }

        return vertices;
    }

    /// <summary>The minimum and maximum of the POSITION accessors of the mesh nodes, as the file stores them.</summary>
    public IEnumerable<(float[] Min, float[] Max)> PositionAccessorBounds()
    {
        foreach (var node in MeshNodes)
        foreach (var primitive in PrimitivesOf(node))
        {
            var accessor = Json["accessors"]![primitive["attributes"]!["POSITION"]!.Value<int>()]!;
            yield return (accessor["min"]!.Select(v => v.Value<float>()).ToArray(),
                accessor["max"]!.Select(v => v.Value<float>()).ToArray());
        }
    }

    private IEnumerable<float[]> ReadPositions(int accessorIndex)
    {
        var accessor = Json["accessors"]![accessorIndex]!;
        var view = Json["bufferViews"]![accessor["bufferView"]!.Value<int>()]!;
        var offset = (view["byteOffset"]?.Value<int>() ?? 0) + (accessor["byteOffset"]?.Value<int>() ?? 0);
        var stride = view["byteStride"]?.Value<int>() ?? 12;

        for (var i = 0; i < accessor["count"]!.Value<int>(); i++)
        {
            var at = offset + i * stride;
            yield return [BitConverter.ToSingle(Bin, at), BitConverter.ToSingle(Bin, at + 4), BitConverter.ToSingle(Bin, at + 8)];
        }
    }
}
