namespace Obj2Tiles.Library;

/// <summary>
/// The model given to Obj2Tiles cannot be tiled. The message is one line written for the person who made the file:
/// it names the file and, where there is one, the line, e.g. <c>model.obj line 12: the face uses vertex 99, but
/// only 8 vertices come before it.</c> The program exits with code 2 on it and with code 1 on every other failure,
/// so a caller can tell a file to fix from a run to retry.
/// </summary>
public sealed class InputRefusedException(string message) : Exception(message);
