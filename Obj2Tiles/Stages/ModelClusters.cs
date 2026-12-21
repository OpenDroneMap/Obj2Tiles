namespace Obj2Tiles.Stages;

/// <summary>
/// Reduces a model to a number of triangles at any cost to its shape, for a tile that is seen from far away. The
/// decimation keeps what it cannot collapse: a model of many small loose pieces, or of slivers, keeps most of its triangles.
/// </summary>
internal sealed partial class ModelParts
{
    // Each step has cells 10 % larger than what the count of the step before asks for; two or three steps do.
    private const double StepMargin = 1.1;

    private readonly record struct ClusterCell(long X, long Y, long Z);

    /// <summary>
    /// Writes the model with at most <paramref name="maxTriangles"/> triangles: the vertices in a cell of a grid become one,
    /// and the triangles that this leaves without an area, or twice, go.
    /// </summary>
    public int WriteClustered(string destPath, int maxTriangles)
    {
        var faces = new ChunkedList<FaceRecord>();
        foreach (var face in ReadFaces())
            faces.Add(face);

        var edge = AverageEdge(faces);
        var scale = Math.Sqrt(Math.Max(1, (double)faces.Count / maxTriangles));

        while (true)
        {
            var (clusters, count) = Cluster(edge, scale);
            var kept = KeptFaces(faces, clusters);
            if (kept.Count <= maxTriangles)
                return WriteFaces(destPath, faces, kept, clusters, count);
            scale *= StepMargin * Math.Sqrt((double)kept.Count / maxTriangles);
        }
    }

    // The average length of an edge along each axis is the shape of a cell. A model whose axes have different units (degrees and
    // metres) keeps its shape so, where a cell with equal sides would be as wide as the model.
    private Position AverageEdge(ChunkedList<FaceRecord> faces)
    {
        double x = 0, y = 0, z = 0;
        for (var i = 0; i < faces.Count; i++)
        {
            var (a, b, c) = (_positions[faces[i].A], _positions[faces[i].B], _positions[faces[i].C]);
            x += Math.Abs(a.X - b.X) + Math.Abs(b.X - c.X) + Math.Abs(c.X - a.X);
            y += Math.Abs(a.Y - b.Y) + Math.Abs(b.Y - c.Y) + Math.Abs(c.Y - a.Y);
            z += Math.Abs(a.Z - b.Z) + Math.Abs(b.Z - c.Z) + Math.Abs(c.Z - a.Z);
        }

        var edges = Math.Max(1, 3.0 * faces.Count);
        return new Position(x / edges, y / edges, z / edges);
    }

    // The cluster of each vertex, and how many there are
    private (int[] Clusters, int Count) Cluster(Position edge, double scale)
    {
        // An axis along which all vertices are the same has one cell
        static long On(double value, double size) => size > 0 ? (long)Math.Floor(value / size) : 0;

        var cells = new Dictionary<ClusterCell, int>();
        var clusters = new int[_positions.Count];
        for (var i = 0; i < clusters.Length; i++)
        {
            var p = _positions[i];
            var cell = new ClusterCell(On(p.X, edge.X * scale), On(p.Y, edge.Y * scale), On(p.Z, edge.Z * scale));
            if (!cells.TryGetValue(cell, out clusters[i]))
                cells.Add(cell, clusters[i] = cells.Count);
        }

        return (clusters, cells.Count);
    }

    // The faces with corners in three clusters, one for each three: the largest, which shows the most of the texture
    private List<int> KeptFaces(ChunkedList<FaceRecord> faces, int[] clusters)
    {
        var places = new Dictionary<(int, int, int), int>();
        var kept = new List<int>();
        for (var i = 0; i < faces.Count; i++)
        {
            var (a, b, c) = (clusters[faces[i].A], clusters[faces[i].B], clusters[faces[i].C]);
            if (a == b || b == c || c == a)
                continue;
            var (low, high) = (Math.Min(a, Math.Min(b, c)), Math.Max(a, Math.Max(b, c)));
            if (places.TryAdd((low, a ^ b ^ c ^ low ^ high, high), kept.Count))
                kept.Add(i);
            else if (places[(low, a ^ b ^ c ^ low ^ high, high)] is var place && Area(faces[i]) > Area(faces[kept[place]]))
                kept[place] = i;
        }

        return kept;
    }

    private double Area(FaceRecord face)
    {
        var (a, b, c) = (_positions[face.A], _positions[face.B], _positions[face.C]);
        var (ux, uy, uz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var (vx, vy, vz) = (c.X - a.X, c.Y - a.Y, c.Z - a.Z);
        return Math.Sqrt(Math.Pow(uy * vz - uz * vy, 2) + Math.Pow(uz * vx - ux * vz, 2) + Math.Pow(ux * vy - uy * vx, 2)) / 2;
    }

    // A corner is the average of its cluster. Any one of the vertices would do for the count, but the surface would fold over
    // itself where a cell has vertices of two sides of a ridge.
    private int WriteFaces(string destPath, ChunkedList<FaceRecord> faces, List<int> kept, int[] clusters, int count)
    {
        var corners = new Average[count];
        for (var i = 0; i < clusters.Length; i++)
            corners[clusters[i]].Add(_positions[i], _colours.Count > 0 ? _colours[i] : default);

        // The texture coordinates stay those of the face, all three in one chart of the texture. An average of the cluster
        // can lie between two charts, where the texture has the colour of nothing.
        (Position, Colour, Uv?) Of(int vertex, int uv)
        {
            var (position, colour) = corners[clusters[vertex]].Value;
            return (position, colour, uv < 0 ? null : _uvs[uv]);
        }

        using var writer = new PartWriter(destPath, _colours.Count > 0, _materials);
        foreach (var library in _libraries)
            writer.Library(library);

        foreach (var index in kept)
        {
            var f = faces[index];
            writer.Material(f.Material);
            writer.Face(Of(f.A, f.Ta), Of(f.B, f.Tb), Of(f.C, f.Tc));
        }

        return writer.Triangles;
    }

    private struct Average
    {
        private double _x, _y, _z, _r, _g, _b;
        private int _count;

        public void Add(Position p, Colour c)
        {
            (_x, _y, _z) = (_x + p.X, _y + p.Y, _z + p.Z);
            (_r, _g, _b) = (_r + c.R, _g + c.G, _b + c.B);
            _count++;
        }

        public readonly (Position, Colour) Value => (new Position(_x / _count, _y / _count, _z / _count),
            new Colour((float)(_r / _count), (float)(_g / _count), (float)(_b / _count)));
    }
}
