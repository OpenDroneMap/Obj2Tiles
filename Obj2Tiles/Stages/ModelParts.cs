using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Obj2Tiles.Library;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Library.Materials;

namespace Obj2Tiles.Stages;

/// <summary>
/// A part of a model: an OBJ with the faces of one cell of the split plan. <see cref="Name"/> is the name the mesh of that
/// cell has in the splitting ("Mesh-XL-YR"), so the tiles cut from the part have the names they have in the whole model.
/// </summary>
internal sealed record ModelPart(string Name, string Path, int Triangles);

/// <summary>
/// Cuts a large model into parts on disk, along the first levels of its split plan. The stages that follow work on one
/// part at a time, so their memory is that of a part, whatever the size of the model. What is in memory here is the numbers
/// of the vertices and of the texture coordinates: 24 and 8 bytes each (12 more with vertex colours).
/// </summary>
internal sealed partial class ModelParts
{
    /// <summary>A model of more triangles than this is cut into parts.</summary>
    public const int DefaultMaxTriangles = 5_000_000;

    /// <summary>The triangles a part should have at most; a split plan that is not deep enough gives larger ones.</summary>
    public const int DefaultPartTriangles = 4_000_000;

    // A triangle of an OBJ takes more bytes than this ("f 1 2 3" and half a vertex): a smaller file is not read to count.
    private const int MinBytesPerTriangle = 25;

    private const int NoMaterial = -1;

    private readonly record struct Position(double X, double Y, double Z);

    private readonly record struct Uv(float U, float V);

    private readonly record struct Colour(float R, float G, float B);

    // A face in the order of the file: the indices of its vertices and texture coordinates (-1: none)
    private readonly record struct FaceRecord(int A, int B, int C, int Ta, int Tb, int Tc, int Material);

    private readonly ChunkedList<Position> _positions = new();
    private readonly ChunkedList<Uv> _uvs = new();
    private readonly ChunkedList<Colour> _colours = new();
    private readonly List<string> _libraries = [];
    private readonly List<string> _materials = [];
    private readonly string _path;
    private bool _someFacesHaveNoMaterial;

    private ModelParts(string path) => _path = path;

    public int Triangles { get; private set; }

    /// <summary>
    /// The model at <paramref name="path"/> with its vertices read, or null when it has no more than
    /// <paramref name="maxTriangles"/> triangles, or faces both with a material and without: in the parts, and in the
    /// root made from them, the faces without would get the material of the faces before them.
    /// </summary>
    public static ModelParts? Open(string path, int maxTriangles = DefaultMaxTriangles)
    {
        if (new FileInfo(path).Length < (long)maxTriangles * MinBytesPerTriangle)
            return null;

        var model = new ModelParts(path);
        model.ReadVertices();
        return model.Triangles > maxTriangles && !model._someFacesHaveNoMaterial ? model : null;
    }

    private void ReadVertices()
    {
        using var reader = new ObjStatementReader(_path);
        long triangles = 0;
        var material = false;
        while (reader.Read())
        {
            switch (reader.Keyword)
            {
                case "v":
                    reader.Require(3, "coordinates");
                    _positions.Add(new Position(reader.Number(1, "coordinate"), reader.Number(2, "coordinate"),
                        reader.Number(3, "coordinate")));
                    if (reader.Words.Length >= 7)
                    {
                        // A vertex without a colour in a model with vertex colours is white, as for the other readers.
                        while (_colours.Count < _positions.Count - 1)
                            _colours.Add(new Colour(1, 1, 1));
                        _colours.Add(new Colour(reader.Float(4, "colour"), reader.Float(5, "colour"),
                            reader.Float(6, "colour")));
                    }

                    break;
                case "vt":
                    reader.Require(2, "numbers");
                    _uvs.Add(new Uv(reader.Float(1, "texture coordinate"), reader.Float(2, "texture coordinate")));
                    break;
                case "usemtl" when reader.Words.Length >= 2:
                    _someFacesHaveNoMaterial |= !material && triangles > 0;
                    material = true;
                    break;
                case "f":
                    triangles += Math.Max(0, reader.Words.Length - 3);
                    break;
                case "mtllib" when reader.Words.Length >= 2:
                    _libraries.Add(reader.Argument);
                    break;
            }
        }

        if (_colours.Count > 0)
            while (_colours.Count < _positions.Count)
                _colours.Add(new Colour(1, 1, 1));

        Triangles = checked((int)triangles);
    }

    // ---- The cells of the parts

    // A cut of the plan: a vertex below Value on the axis is in Left, else in Right; a node without an axis is a part.
    private sealed class Node(string name)
    {
        public string Name { get; } = name;
        public Axis Axis;
        public double Value;
        public Node? Left;
        public Node? Right;
    }

    private static double On(Axis axis, Position p) => axis switch { Axis.X => p.X, Axis.Y => p.Y, _ => p.Z };

    /// <summary>
    /// How many levels of the split plan give parts of at most <paramref name="partTriangles"/> triangles, at most
    /// <paramref name="maxDepth"/>.
    /// </summary>
    internal static int DepthFor(int triangles, int partTriangles, int maxDepth, bool zSplit)
    {
        var depth = 0;
        for (double part = triangles; depth < maxDepth && part > partTriangles; depth++)
            part /= zSplit ? 8 : 4;
        return depth;
    }

    // The plan of the splitting (StagesFacade.PreComputeSplitPlan*), on the numbers of the vertices: for each level one
    // cut on each axis, at the centre of the vertices of the cell; VertexMedian takes a new centre for each cut. The cuts go
    // into the plan down to the tiles, and the nodes end at the cells of the parts.
    private Node Plan(int[] order, int start, int count, string name, int depth, int partDepth, int axisIndex, Axis[] axes,
        SplitPointStrategy strategy, Vertex3? centre, Dictionary<string, Vertex3> plan)
    {
        var node = new Node(name);
        if (depth == 0 || count == 0)
            return node;

        if (axisIndex == 0 || strategy == SplitPointStrategy.VertexMedian)
            plan[name] = centre = Centre(order, start, count, strategy, strategy == SplitPointStrategy.VertexMedian ? [axes[axisIndex]] : axes);

        var axis = axes[axisIndex];
        var value = axis switch { Axis.X => centre!.X, Axis.Y => centre!.Y, _ => centre!.Z };

        // The vertices of the left half first
        var left = start;
        for (var i = start; i < start + count; i++)
        {
            if (On(axis, _positions[order[i]]) >= value)
                continue;
            (order[left], order[i]) = (order[i], order[left]);
            left++;
        }

        var (nextDepth, nextPart, nextAxis) = axisIndex + 1 == axes.Length ? (depth - 1, partDepth - 1, 0) : (depth, partDepth, axisIndex + 1);
        var below = Plan(order, start, left - start, $"{name}-{axis}L", nextDepth, nextPart, nextAxis, axes, strategy, centre, plan);
        var above = Plan(order, left, start + count - left, $"{name}-{axis}R", nextDepth, nextPart, nextAxis, axes, strategy, centre, plan);
        if (partDepth > 0)
            (node.Axis, node.Value, node.Left, node.Right) = (axis, value, below, above);
        return node;
    }

    // The centre on the axes that it is used on; 0 on the others
    private Vertex3 Centre(int[] order, int start, int count, SplitPointStrategy strategy, Axis[] axes)
    {
        var centre = new double[3];
        var values = strategy == SplitPointStrategy.VertexMedian ? new double[count] : [];
        foreach (var axis in axes)
        {
            double min = double.MaxValue, max = double.MinValue, sum = 0;
            for (var i = 0; i < count; i++)
            {
                var value = On(axis, _positions[order[start + i]]);
                if (values.Length > 0) values[i] = value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                sum += value;
            }

            if (values.Length > 0) Array.Sort(values);
            centre[(int)axis] = BetweenVertices(order, start, count, axis, strategy switch
            {
                SplitPointStrategy.VertexMedian => values[count / 2],
                SplitPointStrategy.VertexBaricenter => sum / count,
                _ => (min + max) / 2
            });
        }

        return new Vertex3(centre[0], centre[1], centre[2]);
    }

    // Moves a cut between the vertices next to it, with the same vertices on each side. A cut through a vertex (the median is
    // one) leaves triangles without an area on one side, and several copies of the vertex that differ in the last digit: the
    // decimation then takes the border of the part for its inside, and moves it. The place between the vertices is another one
    // on each axis: at the middle of both, the cuts of a regular grid would meet on its diagonals.
    private double BetweenVertices(int[] order, int start, int count, Axis axis, double cut)
    {
        double below = double.MinValue, above = double.MaxValue;
        for (var i = start; i < start + count; i++)
        {
            var value = On(axis, _positions[order[i]]);
            if (value < cut)
                below = Math.Max(below, value);
            else
                above = Math.Min(above, value);
        }

        if (below == double.MinValue || above == double.MaxValue)
            return cut;
        var between = below + (above - below) * (axis switch { Axis.X => 0.382, Axis.Y => 0.446, _ => 0.573 });
        return between > below && between < above ? between : cut;
    }

    private Node CellOf(Node root, int vertex)
    {
        var position = _positions[vertex];
        var node = root;
        while (node.Left != null)
            node = On(node.Axis, position) < node.Value ? node.Left : node.Right!;
        return node;
    }

    // ---- The parts

    /// <summary>
    /// Writes the parts as OBJ files in <paramref name="folder"/>, which has the material libraries of the model.
    /// <paramref name="depth"/> is the number of levels of the plan the parts are cut along, and
    /// <paramref name="tileDepth"/> the number of those of the tiles. The cuts of all of them are added to <paramref name="plan"/>, by the
    /// name of the cell that each is the centre of.
    /// </summary>
    public IReadOnlyList<ModelPart> Write(string folder, int depth, int tileDepth, bool zSplit, SplitPointStrategy strategy,
        Dictionary<string, Vertex3> plan)
    {
        var axes = zSplit ? new[] { Axis.X, Axis.Y, Axis.Z } : [Axis.X, Axis.Y];
        var root = MakePlan(depth, tileDepth, axes, strategy, plan);

        var cells = new Dictionary<string, Cell>();
        try
        {
            var crossing = SortFaces(root, cells, folder);
            foreach (var mesh in CutCrossing(crossing, plan, depth, zSplit, strategy))
                CellNamed(cells, mesh.Name, folder).Cut.Add(mesh);

            var parts = new List<ModelPart>();
            foreach (var cell in cells.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                var path = Path.Combine(folder, cell.Name + ".obj");
                var triangles = WriteObj(cell, path);
                cell.Dispose();
                if (triangles > 0)
                    parts.Add(new ModelPart(cell.Name, path, triangles));
                else
                    File.Delete(path);
            }

            return parts;
        }
        finally
        {
            foreach (var cell in cells.Values)
                cell.Dispose();
        }
    }

    // In a method of its own, so that the order of the vertices goes with its frame
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Node MakePlan(int depth, int tileDepth, Axis[] axes, SplitPointStrategy strategy, Dictionary<string, Vertex3> plan)
    {
        var order = new int[_positions.Count];
        for (var i = 0; i < order.Length; i++)
            order[i] = i;
        return Plan(order, 0, order.Length, MeshT.DefaultName, tileDepth, depth, 0, axes, strategy, null, plan);
    }

    // The faces of a part: those that lie whole in its cell, in a file, and the pieces of those that a cut goes through
    private sealed class Cell : IDisposable
    {
        private readonly string _path;
        private FileStream? _stream;
        public readonly string Name;
        public readonly BinaryWriter Faces;
        public readonly List<MeshT> Cut = [];

        public Cell(string name, string folder)
        {
            Name = name;
            _path = Path.Combine(folder, name + ".faces");
            _stream = new FileStream(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
            Faces = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
        }

        public IEnumerable<FaceRecord> ReadFaces()
        {
            Faces.Flush();
            _stream!.Position = 0;
            using var reader = new BinaryReader(new BufferedStream(_stream, 1 << 20), Encoding.UTF8, leaveOpen: true);
            for (var left = _stream.Length / (7 * sizeof(int)); left > 0; left--)
                yield return new FaceRecord(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
                    reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        }

        public void Dispose()
        {
            if (_stream == null)
                return;
            _stream.Dispose();
            _stream = null;
            Cut.Clear();
            File.Delete(_path);
        }
    }

    private static Cell CellNamed(Dictionary<string, Cell> cells, string name, string folder)
    {
        if (!cells.TryGetValue(name, out var cell))
            cells.Add(name, cell = new Cell(name, folder));
        return cell;
    }

    // Writes each face that lies whole in a cell to the cell; returns the others.
    private List<FaceRecord> SortFaces(Node root, Dictionary<string, Cell> cells, string folder)
    {
        var crossing = new List<FaceRecord>();
        foreach (var face in ReadFaces())
        {
            var cell = CellOf(root, face.A);
            if (cell != CellOf(root, face.B) || cell != CellOf(root, face.C))
            {
                crossing.Add(face);
                continue;
            }

            var faces = CellNamed(cells, cell.Name, folder).Faces;
            faces.Write(face.A);
            faces.Write(face.B);
            faces.Write(face.C);
            faces.Write(face.Ta);
            faces.Write(face.Tb);
            faces.Write(face.Tc);
            faces.Write(face.Material);
        }

        return crossing;
    }

    // The triangles of the model, in the order of the file
    private IEnumerable<FaceRecord> ReadFaces()
    {
        var materials = new Dictionary<string, int>();
        var material = NoMaterial;
        int vertices = 0, uvs = 0, normals = 0;
        _materials.Clear();

        using var reader = new ObjStatementReader(_path);
        while (reader.Read())
        {
            switch (reader.Keyword)
            {
                case "v":
                    vertices++;
                    break;
                case "vt":
                    uvs++;
                    break;
                case "vn":
                    normals++;
                    break;
                case "usemtl" when reader.Words.Length >= 2:
                    if (!materials.TryGetValue(reader.Argument, out material))
                    {
                        materials.Add(reader.Argument, material = _materials.Count);
                        _materials.Add(reader.Argument);
                    }

                    break;
                case "f":
                    var corners = reader.Corners(vertices, uvs, normals);
                    var textured = corners.Count(corner => corner.TextureVertex >= 0);
                    if (corners.Length > 3 && textured > 0 && textured < corners.Length)
                        throw reader.Refuse("the face has texture coordinates at some corners and not at others");

                    foreach (var (a, b, c) in ObjStatement.Fan(corners.Length))
                    {
                        var (c0, c1, c2) = (corners[a], corners[b], corners[c]);
                        yield return textured == corners.Length
                            ? new FaceRecord(c0.Vertex, c1.Vertex, c2.Vertex, c0.TextureVertex, c1.TextureVertex, c2.TextureVertex, material)
                            : new FaceRecord(c0.Vertex, c1.Vertex, c2.Vertex, -1, -1, -1, material);
                    }

                    break;
            }
        }
    }

    // Cuts the faces that lie in more than one cell as the splitting cuts them, so that both sides of a cut have the same
    // vertices. The index of a material is doubled, and odd for a face without texture coordinates.
    private IEnumerable<MeshT> CutCrossing(List<FaceRecord> crossing, Dictionary<string, Vertex3> plan, int depth, bool zSplit,
        SplitPointStrategy strategy)
    {
        if (crossing.Count == 0)
            return [];

        var vertexIndices = new Dictionary<int, int>();
        var uvIndices = new Dictionary<int, int> { [-1] = 0 };
        foreach (var f in crossing)
        {
            foreach (var v in (ReadOnlySpan<int>)[f.A, f.B, f.C])
                vertexIndices.TryAdd(v, vertexIndices.Count);
            foreach (var t in (ReadOnlySpan<int>)[f.Ta, f.Tb, f.Tc])
                uvIndices.TryAdd(t, uvIndices.Count);
        }

        var vertices = vertexIndices.OrderBy(p => p.Value).Select(p => _positions[p.Key]).Select(p => new Vertex3(p.X, p.Y, p.Z));
        var uvs = uvIndices.OrderBy(p => p.Value).Select(p => p.Key < 0 ? new Uv(0, 0) : _uvs[p.Key]).Select(t => new Vertex2(t.U, t.V));
        var colours = _colours.Count == 0
            ? null
            : vertexIndices.OrderBy(p => p.Value).Select(p => _colours[p.Key]).Select(c => new RGB(c.R, c.G, c.B));
        var faces = crossing.Select(f => new FaceT(vertexIndices[f.A], vertexIndices[f.B], vertexIndices[f.C],
            uvIndices[f.Ta], uvIndices[f.Tb], uvIndices[f.Tc], (f.Material + 1) * 2 + (f.Ta < 0 ? 1 : 0)));
        var mesh = new MeshT(vertices, uvs, faces, [], colours);

        var replay = StagesFacade.Replay(plan, strategy);
        var pieces = new ConcurrentBag<IMesh>();
        var work = (strategy == SplitPointStrategy.VertexMedian, zSplit) switch
        {
            (true, true) => MeshUtils.RecurseSplitXYZBalanced(mesh, depth, replay, pieces),
            (true, false) => MeshUtils.RecurseSplitXYBalanced(mesh, depth, replay, pieces),
            (false, true) => MeshUtils.RecurseSplitXYZ(mesh, depth, replay, pieces),
            (false, false) => MeshUtils.RecurseSplitXY(mesh, depth, replay, pieces)
        };
        work.GetAwaiter().GetResult();
        return pieces.Cast<MeshT>().ToList();
    }

    // ---- The OBJ of a part

    private int WriteObj(Cell cell, string path)
    {
        using var writer = new PartWriter(path, _colours.Count > 0, _materials);
        foreach (var library in _libraries)
            writer.Library(library);

        foreach (var f in cell.ReadFaces())
        {
            writer.Material(f.Material);
            writer.Face(Corner(f.A, f.Ta), Corner(f.B, f.Tb), Corner(f.C, f.Tc));
        }

        WriteCut(cell.Cut, writer);
        return writer.Triangles;
    }

    private (Position, Colour, Uv?) Corner(int vertex, int uv) =>
        (_positions[vertex], _colours.Count > 0 ? _colours[vertex] : default, uv < 0 ? null : _uvs[uv]);

    private static void WriteCut(List<MeshT> pieces, PartWriter writer)
    {
        foreach (var piece in pieces)
        {
            foreach (var face in piece.Faces)
            {
                (Position, Colour, Uv?) Of(int vertex, int uv)
                {
                    var (v, t) = (piece.Vertices[vertex], piece.TextureVertices[uv]);
                    var c = piece.VertexColors?[vertex];
                    return (new Position(v.X, v.Y, v.Z),
                        c == null ? default : new Colour((float)c.R, (float)c.G, (float)c.B),
                        face.MaterialIndex % 2 == 1 ? null : new Uv((float)t.X, (float)t.Y));
                }

                writer.Material(face.MaterialIndex / 2 - 1);
                writer.Face(Of(face.IndexA, face.TextureIndexA), Of(face.IndexB, face.TextureIndexB),
                    Of(face.IndexC, face.TextureIndexC));
            }
        }
    }

    // Writes an OBJ whose equal vertices, and equal texture coordinates, are one
    private sealed class PartWriter(string path, bool coloured, List<string> materials) : IDisposable
    {
        private readonly StreamWriter _out = new(path, false, new UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
        private readonly Dictionary<(Position, Colour), int> _vertices = new();
        private readonly Dictionary<Uv, int> _uvs = new();
        private int _material = NoMaterial;

        public int Triangles { get; private set; }

        public void Library(string name) => _out.WriteLine($"mtllib {name}");

        public void Material(int material)
        {
            if (material == _material)
                return;
            _material = material;
            _out.WriteLine($"usemtl {materials[material]}");
        }

        public void Face((Position, Colour, Uv?) a, (Position, Colour, Uv?) b, (Position, Colour, Uv?) c)
        {
            var (va, vb, vc) = (Vertex(a.Item1, a.Item2), Vertex(b.Item1, b.Item2), Vertex(c.Item1, c.Item2));
            if (a.Item3 is { } ta && b.Item3 is { } tb && c.Item3 is { } tc)
            {
                var (ia, ib, ic) = (Texture(ta), Texture(tb), Texture(tc));
                _out.Write(string.Create(CultureInfo.InvariantCulture, $"f {va}/{ia} {vb}/{ib} {vc}/{ic}\n"));
            }
            else
                _out.Write(string.Create(CultureInfo.InvariantCulture, $"f {va} {vb} {vc}\n"));

            Triangles++;
        }

        private int Vertex(Position p, Colour c)
        {
            if (_vertices.TryGetValue((p, c), out var index))
                return index;
            _vertices.Add((p, c), index = _vertices.Count + 1);
            _out.Write(coloured
                ? string.Create(CultureInfo.InvariantCulture, $"v {p.X:R} {p.Y:R} {p.Z:R} {c.R:R} {c.G:R} {c.B:R}\n")
                : string.Create(CultureInfo.InvariantCulture, $"v {p.X:R} {p.Y:R} {p.Z:R}\n"));
            return index;
        }

        private int Texture(Uv t)
        {
            if (_uvs.TryGetValue(t, out var index))
                return index;
            _uvs.Add(t, index = _uvs.Count + 1);
            _out.Write(string.Create(CultureInfo.InvariantCulture, $"vt {t.U:R} {t.V:R}\n"));
            return index;
        }

        public void Dispose() => _out.Dispose();
    }

    // A list that grows by blocks: a List doubles its array, which takes three times its size for a moment.
    private sealed class ChunkedList<T> where T : struct
    {
        private const int Bits = 20;
        private readonly List<T[]> _blocks = [];

        public int Count { get; private set; }

        public T this[int index] => _blocks[index >> Bits][index & ((1 << Bits) - 1)];

        public void Add(T item)
        {
            if (Count == _blocks.Count << Bits)
                _blocks.Add(new T[1 << Bits]);
            _blocks[Count >> Bits][Count & ((1 << Bits) - 1)] = item;
            Count = checked(Count + 1);
        }
    }
}
