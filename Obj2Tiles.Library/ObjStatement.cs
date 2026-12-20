namespace Obj2Tiles.Library;

/// <summary>
/// Reads the statements of OBJ and MTL files: a keyword, then its argument.
/// </summary>
public static class ObjStatement
{
    private static readonly char[] Separators = [' ', '\t'];

    /// <summary>
    /// Splits <paramref name="line"/> into its keyword and its argument, which is the rest of the line without the
    /// whitespace around it. The names given to <c>usemtl</c>, <c>newmtl</c>, <c>mtllib</c>, <c>g</c> and
    /// <c>o</c> run to the end of the line, so a name with spaces ("Paint 1 Carmine", as Blender and Assimp write
    /// them) is one name, and every reader of a name must take it from here to find the same one.
    /// </summary>
    public static (string Keyword, string Argument) Split(string line)
    {
        var statement = line.AsSpan().Trim();
        var end = statement.IndexOfAny(Separators);

        return end < 0
            ? (statement.ToString(), string.Empty)
            : (statement[..end].ToString(), statement[(end + 1)..].Trim().ToString());
    }

    /// <summary>
    /// The words of the statement <paramref name="line"/>: OBJ and MTL separate them by spaces or tabs, and
    /// exporters (ODM among them) indent statements with a tab, so a keyword is found only when both separate
    /// words. A blank line has none.
    /// </summary>
    public static string[] Tokens(string line) =>
        line.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The argument of the statement <paramref name="line"/>: see <see cref="Split"/>.
    /// </summary>
    public static string Argument(string line) => Split(line).Argument;

    /// <summary>
    /// The file name <paramref name="argument"/> gives: some exporters (Metashape among them) write the name of a
    /// material library or of a texture in double quotes, which are not part of it. The format says nothing of
    /// quotes; Blender and obj2gltf take them off too. Quotes that are not one pair around the whole argument
    /// ("a.mtl" "b.mtl") are left as they are.
    /// </summary>
    public static string FileName(string argument) =>
        argument.Length > 2 && argument.IndexOf('"', 1) == argument.Length - 1 && argument[0] == '"'
            ? argument[1..^1]
            : argument;

    /// <summary>
    /// The triangles of a face of <paramref name="corners"/> corners, as indices into its corners: a fan from the
    /// first corner, (0, 1, 2), (0, 2, 3) and so on, so a quad is two triangles and a hexagon four. Every reader of
    /// a face takes its triangles from here, so a face keeps all of them at every level of detail. The decimation
    /// cuts a quad into the same two triangles but starts the second at corner 2, an order its decimated levels
    /// depend on.
    /// </summary>
    /// <remarks>
    /// A fan covers a convex face exactly, and convex faces are what exporters write. The fan of a concave face
    /// can cross itself; that would take ear clipping, which no exporter's output has needed so far.
    /// </remarks>
    public static IEnumerable<(int A, int B, int C)> Fan(int corners)
    {
        for (var i = 1; i < corners - 1; i++)
            yield return (0, i, i + 1);
    }
}
