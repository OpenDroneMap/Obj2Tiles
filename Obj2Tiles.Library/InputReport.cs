namespace Obj2Tiles.Library;

/// <summary>
/// What the readers of the model's own files (the OBJ and its MTL) leave out of it: a number that does not parse, a
/// normal that is not there, a texture that is not in the folder. By default each is a warning and the reader goes on;
/// under <see cref="Strict"/> (--strict) the model is refused instead, with the same message. Damage no reader can work
/// around is refused either way (<see cref="ObjStatementReader.Refuse"/>).
/// </summary>
public static class InputReport
{
    // The warnings written in full; the rest are only counted, so a file with a broken line in every face does not
    // flood the log.
    private const int Shown = 10;

    // NOTE: keeps every distinct warning of the run, so without --strict a file broken on millions of lines grows it
    // without bound; if that ever matters, keep the first Shown messages and a count.
    private static readonly HashSet<string> Warnings = [];
    private static readonly object Gate = new();

    /// <summary>Refuse the model rather than leave anything out of it.</summary>
    public static bool Strict { get; set; }

    /// <summary>
    /// Leaves out what <paramref name="problem"/> says, at <paramref name="line"/> of <paramref name="fileName"/>,
    /// with a warning; under <see cref="Strict"/>, refuses the model. Every stage that reads the file reports the same
    /// problems, so each warning is written once.
    /// </summary>
    public static void Drop(string fileName, int line, string problem)
    {
        var message = Message(fileName, line, problem);
        if (Strict)
            throw new InputRefusedException(message);

        lock (Gate)
        {
            if (Warnings.Add(message) && Warnings.Count <= Shown)
                Console.WriteLine($" !> Warning: {message}");
        }
    }

    /// <summary>
    /// The line that closes the warnings when there were more than were written; null otherwise.
    /// </summary>
    public static string? Summary
    {
        get
        {
            lock (Gate)
                return Warnings.Count > Shown
                    ? $" !> {Warnings.Count} warnings about the input in all; the first {Shown} are above."
                    : null;
        }
    }

    /// <summary>A problem of the model as the person who made it reads it: file, line, then what is wrong.</summary>
    public static string Message(string fileName, int line, string problem) => $"{fileName} line {line}: {problem}.";
}
