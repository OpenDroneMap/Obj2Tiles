using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Obj2Tiles.Test.Quality;

namespace Obj2Tiles.Test;

/// <summary>
/// One run of the real CLI on a generated model, with its intermediate files kept: the log, the tileset that
/// came out, and the OBJ files of the splitting stage that each tile was made from. A run is made once and
/// shared by the tests that look at different parts of it.
/// </summary>
public sealed class PipelineRun
{
    public string Name { get; }
    public CliResult Cli { get; }
    public string Output { get; }
    public TilesetOutput Tiles { get; }

    private readonly string _intermediate;

    public PipelineRun(string name, CliResult cli, string output, string intermediate, TilesetOutput tiles)
    {
        Name = name;
        Cli = cli;
        Output = output;
        _intermediate = intermediate;
        Tiles = tiles;
    }

    public string[] LogLines => Cli.Stdout.Split('\n');

    /// <summary>The lines of the log that tell the tile positions are relative to an origin.</summary>
    public string[] OriginLines => LogLines.Where(l => l.Contains("relative to the origin")).ToArray();

    /// <summary>The OBJ a tile's content was made from: the split tile, or the root's coarsest mesh.</summary>
    public string SourceObj(string contentUri)
    {
        if (contentUri.StartsWith("root.", StringComparison.Ordinal))
            return Directory.GetFiles(Folder("-obj2tiles-root"), "*.obj").Single();

        return Path.Combine(Folder("-obj2tiles-split"), Path.ChangeExtension(contentUri, ".obj"));
    }

    private string Folder(string suffix) =>
        Directory.GetDirectories(_intermediate, "*" + suffix).Single();
}

/// <summary>
/// The models of the pipeline tests and the cache of their runs. A model is a grid of triangles, textured
/// with a gradient, with a bump in the height, and a face count that gives several tiles in each level.
/// </summary>
public static class ProjectedPipeline
{
    /// <summary>The corner of the projected model: a UTM-like position with two decimals.</summary>
    public const double X0 = 1200133.06, Y0 = 8179735.03, Z0 = 47.5;

    // 31 cells of 1 unit: the centre is 15.5 units from the corner, so the floor of the centre is stable
    // against the few hundredths that a decimated level can lose at a corner.
    public const int Cells = 31;

    private static readonly Dictionary<string, PipelineRun> Runs = new();
    private static readonly object RunsLock = new();

    /// <summary>
    /// A grid of cells x cells squares of one unit (two triangles each) from the corner, with a bump in the
    /// height. firstVertex is a vertex line that no face uses and that comes first in the file; strayTriangle adds
    /// one triangle at X 10,000,000.
    /// </summary>
    public static string GridObj(double x0, double y0, double z0, int cells = Cells, bool textured = true,
        string? firstVertex = null, bool strayTriangle = false)
    {
        var obj = new System.Text.StringBuilder(textured ? "mtllib model.mtl\n" : "");
        var inv = CultureInfo.InvariantCulture;
        var offset = firstVertex == null ? 0 : 1;

        if (firstVertex != null)
            obj.Append(firstVertex).Append('\n');

        for (var j = 0; j <= cells; j++)
        for (var i = 0; i <= cells; i++)
        {
            var z = z0 + 0.5 * Math.Sin(i * 0.4) * Math.Cos(j * 0.3);
            obj.Append(string.Create(inv, $"v {x0 + i:0.00} {y0 + j:0.00} {z:0.000}\n"));
            if (textured)
                obj.Append(string.Create(inv, $"vt {(double)i / cells:0.0000} {(double)j / cells:0.0000}\n"));
        }

        var stray = offset + (cells + 1) * (cells + 1) + 1;
        if (strayTriangle)
            obj.Append("v 10000000 0 0\nv 10000001 0 0\nv 10000000 1 0\n");
        if (textured) obj.Append("usemtl m\n");

        int Index(int i, int j) => offset + j * (cells + 1) + i + 1;

        for (var j = 0; j < cells; j++)
        for (var i = 0; i < cells; i++)
        {
            int a = Index(i, j), b = Index(i + 1, j), c = Index(i + 1, j + 1), d = Index(i, j + 1);
            obj.Append(textured ? $"f {a}/{a} {b}/{b} {c}/{c}\nf {a}/{a} {c}/{c} {d}/{d}\n" : $"f {a} {b} {c}\nf {a} {c} {d}\n");
        }

        if (strayTriangle)
            obj.Append($"f {stray} {stray + 1} {stray + 2}\n");

        return obj.ToString();
    }

    /// <summary>Runs the CLI on the model once per name (the arguments and the model must be the same each time).</summary>
    public static PipelineRun Run(string name, string obj, string[] args, bool textured = true, bool threeTz = false)
    {
        lock (RunsLock)
        {
            if (Runs.TryGetValue(name, out var cached)) return cached;

            var run = Execute(name, obj, args, textured, threeTz);
            Runs[name] = run;
            return run;
        }
    }

    private static PipelineRun Execute(string name, string obj, string[] args, bool textured, bool is3tz)
    {
        using var dataset = QualityDataset.Generated(name, obj,
            textured ? "newmtl m\nKd 1 1 1\nmap_Kd texture.png\n" : null,
            textured ? new[] { ("texture.png", 64, 64) } : []);

        var folder = CliHarness.FreshOutputFolder(name);
        var output = Path.Combine(folder, is3tz ? "out.3tz" : "out");

        var cli = CliHarness.RunCli([.. args, "--keep-intermediate", dataset.InputObj, output]);
        if (cli.ExitCode != 0)
            throw new InvalidOperationException($"obj2tiles failed for {name} ({cli.ExitCode})\n{cli.Tail}");

        // The intermediate files are in a .temp folder beside the output (a folder) or the archive.
        var intermediate = Path.Combine(is3tz ? folder : output, ".temp");

        return new PipelineRun(name, cli, output, intermediate, TilesetOutput.Open(output));
    }

    /// <summary>The vertex positions (the v lines) of an OBJ, as the doubles of their text.</summary>
    public static List<double[]> ObjVertices(string path) => ObjVertexTexts(path)
        .Select(t => t.Select(s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray()).ToList();

    /// <summary>The vertex positions of an OBJ as written: the three texts of each v line.</summary>
    public static List<string[]> ObjVertexTexts(string path) => File.ReadLines(path)
        .Where(l => l.StartsWith("v ", StringComparison.Ordinal))
        .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(3).ToArray()).ToList();

    /// <summary>The largest deviation of a vertex from the nearest of the reference; infinity when one has none.</summary>
    public static double MaxDeviation(IEnumerable<double[]> vertices, IReadOnlyCollection<double[]> reference)
    {
        var index = new VertexIndex(reference);
        return vertices.Select(v => index.Nearest(v) is { } r ? Deviation(v, r) : double.PositiveInfinity)
            .DefaultIfEmpty(0).Max();
    }

    /// <summary>The distance on the axis where two vertices are furthest apart.</summary>
    public static double Deviation(double[] a, double[] b) =>
        Math.Max(Math.Abs(a[0] - b[0]), Math.Max(Math.Abs(a[1] - b[1]), Math.Abs(a[2] - b[2])));
}

/// <summary>The vertices of a model in a grid of cells of 0.01 units, to find the nearest one of a point.</summary>
public sealed class VertexIndex
{
    private const double CellSize = 0.01;

    private readonly ILookup<(long, long, long), double[]> _grid;

    public VertexIndex(IEnumerable<double[]> vertices) =>
        _grid = vertices.ToLookup(r => (Cell(r[0]), Cell(r[1]), Cell(r[2])));

    /// <summary>The nearest vertex when one is within 0.01 units on every axis, else null.</summary>
    public double[]? Nearest(double[] v)
    {
        double[]? best = null;

        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
        for (var dz = -1; dz <= 1; dz++)
        foreach (var r in _grid[(Cell(v[0]) + dx, Cell(v[1]) + dy, Cell(v[2]) + dz)])
            if (ProjectedPipeline.Deviation(r, v) <= CellSize && (best == null || ProjectedPipeline.Deviation(r, v) < ProjectedPipeline.Deviation(best, v)))
                best = r;

        return best;
    }

    private static long Cell(double v) => (long)Math.Floor(v / CellSize);
}
