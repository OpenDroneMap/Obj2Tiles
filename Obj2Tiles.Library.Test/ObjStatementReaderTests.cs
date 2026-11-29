using System.IO;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Library.Test;

/// <summary>
/// The statement reader both OBJ readers share: lines, face corners, and what it refuses or leaves out.
/// </summary>
public class ObjStatementReaderTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "obj2tiles-reader-" + Path.GetRandomFileName());
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown()
    {
        InputReport.Strict = false;
        Directory.Delete(_folder, true);
    }

    // A reader at the last statement of an OBJ file with the given text.
    private ObjStatementReader AtLastStatement(string text)
    {
        var path = Path.Combine(_folder, "model.obj");
        File.WriteAllText(path, text);
        var reader = new ObjStatementReader(path);
        while (reader.Read())
        {
        }

        return reader;
    }

    [Test]
    public void Read_SkipsBlankLinesAndComments_AndCountsThem()
    {
        var path = Path.Combine(_folder, "model.obj");
        File.WriteAllText(path, "# a comment\n\n\t\nv 1 2 3\n  # indented comment\nvn 0 0 1\n");
        using var reader = new ObjStatementReader(path);

        reader.Read().ShouldBeTrue();
        (reader.Keyword, reader.LineNumber).ShouldBe(("v", 4));
        reader.Read().ShouldBeTrue();
        (reader.Keyword, reader.LineNumber).ShouldBe(("vn", 6));
        reader.Read().ShouldBeFalse();
    }

    [Test]
    public void Corners_RelativeIndices_CountBackFromTheLastRead()
    {
        using var reader = AtLastStatement("f -3/-3/-1 -2/-2/-1 -1/-1/-1\n");

        reader.Corners(4, 4, 1).ShouldBe([new FaceCorner(1, 1, 0), new FaceCorner(2, 2, 0), new FaceCorner(3, 3, 0)]);
    }

    [Test]
    public void Corners_WithoutTextureOrNormal_AreMinusOne()
    {
        using var reader = AtLastStatement("f 1//1 2 3/2\n");

        reader.Corners(3, 2, 1).ShouldBe([new FaceCorner(0, -1, 0), new FaceCorner(1, -1, -1), new FaceCorner(2, 1, -1)]);
    }

    [TestCase("f 1 2 9", "model.obj line 1: the face uses vertex 9, but only 3 vertices come before it.")]
    [TestCase("f 0 1 2", "model.obj line 1: \"0\" is not a vertex index.")]
    [TestCase("f 1/1/1/1 2 3", "model.obj line 1: the face corner \"1/1/1/1\" has more than two slashes.")]
    [TestCase("f 1/5 2/1 3/1", "model.obj line 1: the face uses texture coordinate 5, but only 1 texture coordinate comes before it.")]
    [TestCase("f 1 2", "model.obj line 1: \"f\" needs 3 corners, and this one has 2.")]
    public void Corners_ThatCannotBeRead_RefuseTheFile(string face, string message)
    {
        using var reader = AtLastStatement(face + "\n");

        Should.Throw<InputRefusedException>(() => reader.Corners(3, 1, 0)).Message.ShouldBe(message);
    }

    [Test]
    public void Corners_ANormalThatIsNotThere_IsLeftOut_OrRefusedUnderStrict()
    {
        using var reader = AtLastStatement("f 1//4 2//1 3//1\n");

        reader.Corners(3, 0, 1)[0].ShouldBe(new FaceCorner(0, -1, -1));

        InputReport.Strict = true;
        Should.Throw<InputRefusedException>(() => reader.Corners(3, 0, 1)).Message
            .ShouldBe("model.obj line 1: the face uses normal 4, but only 1 normal comes before it.");
    }

    [TestCase("1.5", 1.5)]
    [TestCase("-2e3", -2000)]
    public void Number_IsRead(string word, double number)
    {
        using var reader = AtLastStatement($"v {word} 0 0\n");

        reader.Number(1, "coordinate").ShouldBe(number);
    }

    // A word that is not a finite number refuses the file, also without --strict: leaving it out as 0 moved the
    // vertex, and NaN or an infinity gave a tileset with bounds that are not finite.
    [TestCase("1.2.3")]
    [TestCase("nan")]
    [TestCase("1e999")]
    public void Number_ThatIsNotFinite_IsRefused(string word)
    {
        using var reader = AtLastStatement($"v 0 0 0\nv 1 {word} 0\n");

        Should.Throw<InputRefusedException>(() => reader.Number(2, "coordinate")).Message
            .ShouldBe($"model.obj line 2: the coordinate \"{word}\" is not a finite number.");
    }

    [Test]
    public void Float_ThatAFloatCannotHold_IsRefused()
    {
        using var reader = AtLastStatement("vn 1e39 0 1\n");

        reader.Float(3, "normal").ShouldBe(1f);
        Should.Throw<InputRefusedException>(() => reader.Float(1, "normal")).Message
            .ShouldBe("model.obj line 1: the normal \"1e39\" is not a finite number.");
    }
}
