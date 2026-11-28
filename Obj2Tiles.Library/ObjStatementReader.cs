using System.Globalization;

namespace Obj2Tiles.Library;

/// <summary>
/// One corner of a face: the 0-based indices of its vertex, its texture coordinate and its normal, -1 for the ones
/// the corner does not give.
/// </summary>
public readonly record struct FaceCorner(int Vertex, int TextureVertex, int Normal);

/// <summary>
/// Reads the statements of an OBJ or MTL file one at a time, knowing the line each one is on. The two readers of a
/// model's own file, the decimation's (ObjMesh) and the splitting's (MeshUtils, which reads the model as LOD-0),
/// both read it through here, so that a statement means the same to both: a statement neither can use refuses the file
/// with its line (<see cref="InputRefusedException"/>) rather than failing on an exception or being skipped, and what
/// can be left out of the model (a number that does not parse, a normal that is not there) is left out as
/// <see cref="InputReport"/> says.
/// </summary>
public sealed class ObjStatementReader : IDisposable
{
    private readonly StreamReader _reader;

    public ObjStatementReader(string path)
    {
        _reader = new StreamReader(path);
        FileName = Path.GetFileName(path);
    }

    /// <summary>The name of the file, as the messages give it.</summary>
    public string FileName { get; }

    /// <summary>The 1-based line of the current statement.</summary>
    public int LineNumber { get; private set; }

    /// <summary>The line of the current statement, as it is in the file.</summary>
    public string Line { get; private set; } = string.Empty;

    /// <summary>The words of the current statement, its keyword first (see <see cref="ObjStatement.Tokens"/>).</summary>
    public string[] Words { get; private set; } = [];

    public string Keyword => Words[0];

    /// <summary>The argument of the current statement (see <see cref="ObjStatement.Split"/>).</summary>
    public string Argument => ObjStatement.Argument(Line);

    /// <summary>
    /// Moves to the next statement, past blank lines and comments; false at the end of the file.
    /// </summary>
    public bool Read()
    {
        while (_reader.ReadLine() is { } line)
        {
            LineNumber++;

            var words = ObjStatement.Tokens(line);
            if (words.Length == 0 || words[0][0] == '#')
                continue;

            Line = line;
            Words = words;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Refuses the current statement unless it has at least <paramref name="count"/> words after its keyword.
    /// </summary>
    public void Require(int count, string what)
    {
        if (Words.Length - 1 < count)
            throw Refuse($"\"{Keyword}\" needs {count} {what}, and this one has {Words.Length - 1}");
    }

    /// <summary>
    /// The number at <paramref name="index"/> of the current statement. A word that is not a finite number is left
    /// out as <see cref="InputReport.Drop"/> says, and read as 0.
    /// </summary>
    public double Number(int index) => Number(index, double.MaxValue);

    /// <summary>
    /// The number at <paramref name="index"/> of the current statement as a float, by the rule of
    /// <see cref="Number(int)"/>; a number a float cannot hold is not a finite number either.
    /// </summary>
    public float Float(int index) => (float)Number(index, float.MaxValue);

    private double Number(int index, double largest)
    {
        var word = Words[index];
        if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            Math.Abs(number) <= largest)
            return number;

        Drop($"\"{word}\" is not a number");
        return 0;
    }

    /// <summary>
    /// The corners of the current face statement, given the vertices, texture coordinates and normals read so far.
    /// A relative (negative) index counts back from the last one read. A vertex or texture coordinate that is not
    /// there refuses the file; a normal that is not there is left out (-1) as <see cref="InputReport.Drop"/> says.
    /// </summary>
    public FaceCorner[] Corners(int vertices, int textureVertices, int normals)
    {
        Require(3, "corners");

        var corners = new FaceCorner[Words.Length - 1];
        for (var i = 0; i < corners.Length; i++)
        {
            var word = Words[i + 1];
            var parts = word.Split('/');
            if (parts.Length > 3)
                throw Refuse($"the face corner \"{word}\" has more than two slashes");

            corners[i] = new FaceCorner(
                Index(parts[0], vertices, "vertex", "vertices", leaveOut: false),
                parts.Length > 1 && parts[1].Length > 0
                    ? Index(parts[1], textureVertices, "texture coordinate", "texture coordinates", leaveOut: false)
                    : -1,
                parts.Length > 2 && parts[2].Length > 0
                    ? Index(parts[2], normals, "normal", "normals", leaveOut: true)
                    : -1);
        }

        return corners;
    }

    // The index a corner's word refers to. One that refers to none refuses the file, or, when it can be left out,
    // is -1 as InputReport.Drop says.
    private int Index(string word, int count, string what, string whats, bool leaveOut)
    {
        string? problem = null;
        var index = -1;

        if (!int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ||
            number == 0)
            problem = $"\"{word}\" is not a {what} index";
        else if ((index = Resolve(number, count)) < 0)
            problem = count switch
            {
                0 => $"the face uses {what} {number}, but no {whats} come before it",
                1 => $"the face uses {what} {number}, but only 1 {what} comes before it",
                _ => $"the face uses {what} {number}, but only {count} {whats} come before it"
            };

        if (problem == null)
            return index;
        if (!leaveOut)
            throw Refuse(problem);

        Drop(problem);
        return -1;
    }

    // The 0-based index an OBJ index (1-based, or negative to count back from the last of count) refers to; -1 when
    // it refers to none of them.
    private static int Resolve(int number, int count)
    {
        var index = number < 0 ? count + number : number - 1;
        return index >= 0 && index < count ? index : -1;
    }

    /// <summary>The refusal of the file over the current statement, naming its line.</summary>
    public InputRefusedException Refuse(string problem) => new(InputReport.Message(FileName, LineNumber, problem));

    /// <summary>Leaves out what <paramref name="problem"/> says of the current statement (see <see cref="InputReport.Drop"/>).</summary>
    public void Drop(string problem) => InputReport.Drop(FileName, LineNumber, problem);

    public void Dispose() => _reader.Dispose();
}
