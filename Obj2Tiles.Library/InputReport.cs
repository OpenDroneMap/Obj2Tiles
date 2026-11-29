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

    // The distinct warnings of the run, kept as 64-bit hashes of their messages: with the messages, a file with a
    // million warnings took about 225 MB more memory than without them, and with the hashes about 35 MB.
    private static readonly HashSet<ulong> Warnings = [];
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
        if (Strict)
            throw new InputRefusedException(Message(fileName, line, problem));

        // The message is made only to be written: a file broken on every line would otherwise make one per word.
        var hash = Hash(fileName, line, problem);
        lock (Gate)
        {
            if (Warnings.Add(hash) && Warnings.Count <= Shown)
                Console.WriteLine($" !> Warning: {Message(fileName, line, problem)}");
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

    // FNV-1a over what the message is made of: 64 bits, since the collisions of a 32-bit string hash would drop
    // warnings from a file with millions of them, and without a dependency.
    private static ulong Hash(string fileName, int line, string problem)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in fileName)
            hash = (hash ^ c) * 1099511628211UL;
        hash = (hash ^ (uint)line) * 1099511628211UL;
        foreach (var c in problem)
            hash = (hash ^ c) * 1099511628211UL;
        return hash;
    }

    /// <summary>A problem of the model as the person who made it reads it: file, line, then what is wrong.</summary>
    public static string Message(string fileName, int line, string problem) => $"{fileName} line {line}: {problem}.";
}
