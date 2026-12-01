using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Shouldly;
using SilentWave.Obj2Gltf;
using SilentWave.Obj2Gltf.WaveFront;

namespace Obj2Tiles.Test;

/// <summary>
/// ObjParser.Parse with a position origin: a position on a shifted axis is read as a double and moved by the
/// origin before it becomes a float; an axis whose origin is zero is read as a float, exactly as without an origin.
/// </summary>
public class ObjParserPositionOriginTests
{
    private const string TestOutputPath = "TestOutput";

    // Texts whose nearest double is the exact midpoint between two floats (1 + 2^-24 and 1 + 3 * 2^-24): the
    // double rounds to the midpoint and the float of it rounds to even, while a float parse of the text rounds
    // to the nearer float, so the two reads differ in the last bit.
    private const string JustAboveMidpoint = "1.00000005960464477539063";
    private const string JustBelowMidpoint = "1.00000017881393432617187";

    [SetUp]
    public void Setup() => Directory.CreateDirectory(TestOutputPath);

    private static string WriteObj(string testName, string content)
    {
        var folder = Path.Combine(TestOutputPath, testName);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);

        var path = Path.Combine(folder, "model.obj");
        File.WriteAllText(path, content);
        return path;
    }

    private static float FloatParse(string text) =>
        float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    private static ObjModel Parse(string path, PositionOrigin origin = default) =>
        new ObjParser().Parse(path, origin: origin);

    [TestCase(JustAboveMidpoint)]
    [TestCase(JustBelowMidpoint)]
    public void DoubleRoundingTexts_ReadAsDoubleThenFloat_DifferFromFloatParse(string text)
    {
        // Precondition of the tests below: the texts tell the two reads apart.
        Bits((float)double.Parse(text, CultureInfo.InvariantCulture)).ShouldNotBe(Bits(FloatParse(text)));
    }

    [Test]
    public void Parse_ShiftedAxis_IsReadAsDoubleAndShifted()
    {
        var path = WriteObj(nameof(Parse_ShiftedAxis_IsReadAsDoubleAndShifted),
            "v 1200133.06 8179735.03 47.5\nv 1200163.06 8179765.03 48.25\nv 1200148.56 8179750.53 47.75\nf 1 2 3\n");

        var model = Parse(path, new PositionOrigin(1200148, 8179750, 0));

        // 0.0625 is a float step at 1.2e6: a float parse before the shift would give -14.9375 here.
        model.Vertices[0].X.ShouldBe((float)(1200133.06 - 1200148));
        model.Vertices[0].Y.ShouldBe((float)(8179735.03 - 8179750));
        model.Vertices[1].X.ShouldBe((float)(1200163.06 - 1200148));
        model.Vertices[2].Y.ShouldBe((float)(8179750.53 - 8179750));
        Math.Abs(model.Vertices[0].X - -14.94).ShouldBeLessThan(1e-5);
        Math.Abs(model.Vertices[0].Y - -14.97).ShouldBeLessThan(1e-5);
    }

    [Test]
    public void Parse_ZeroAxes_GiveExactlyTheFloatParseBits()
    {
        var path = WriteObj(nameof(Parse_ZeroAxes_GiveExactlyTheFloatParseBits),
            $"v {JustAboveMidpoint} 8179735.03 {JustBelowMidpoint}\nv 2 8179736.03 3\nv 4 8179737.03 5\nf 1 2 3\n");

        var model = Parse(path, new PositionOrigin(0, 8179750, 0));

        Bits(model.Vertices[0].X).ShouldBe(Bits(FloatParse(JustAboveMidpoint)));
        Bits(model.Vertices[0].Z).ShouldBe(Bits(FloatParse(JustBelowMidpoint)));
        model.Vertices[0].Y.ShouldBe((float)(8179735.03 - 8179750));
    }

    [Test]
    public void Parse_MixedAxes_ShiftOnlyTheAxesWithAnOrigin()
    {
        var path = WriteObj(nameof(Parse_MixedAxes_ShiftOnlyTheAxesWithAnOrigin),
            "v 333796.4 12.3456789 -5480373.7\nv 333797.4 13.3456789 -5480374.7\nv 333798.4 14.3456789 -5480375.7\nf 1 2 3\n");

        var model = Parse(path, new PositionOrigin(333796, 0, -5480374));

        model.Vertices[0].X.ShouldBe((float)(333796.4 - 333796));
        Bits(model.Vertices[0].Y).ShouldBe(Bits(FloatParse("12.3456789")));
        model.Vertices[0].Z.ShouldBe((float)(-5480373.7 + 5480374));
    }

    [Test]
    public void Parse_ScientificNotationOnAShiftedAxis_IsShiftedToo()
    {
        var path = WriteObj(nameof(Parse_ScientificNotationOnAShiftedAxis_IsShiftedToo),
            "v 1.20013306e6 0 0\nv 1.20013406e6 1 0\nv 1.20013506e6 0 1\nf 1 2 3\n");

        var model = Parse(path, new PositionOrigin(1200133, 0, 0));

        model.Vertices[0].X.ShouldBe((float)(1200133.06 - 1200133));
        model.Vertices[1].X.ShouldBe((float)(1200134.06 - 1200133));
    }

    [Test]
    public void Parse_VertexColors_AreNotShifted()
    {
        var path = WriteObj(nameof(Parse_VertexColors_AreNotShifted),
            "v 1200133.06 8179735.03 47.5 0.25 0.5 0.75\nv 1200134.06 8179735.03 47.5 1 0.5 0.25\n" +
            "v 1200133.06 8179736.03 47.5 0 0 0\nf 1 2 3\n");

        var model = Parse(path, new PositionOrigin(1200133, 8179735, 47));

        model.Colors.Count.ShouldBe(3);
        model.Colors[0].X.ShouldBe(0.25f);
        model.Colors[0].Y.ShouldBe(0.5f);
        model.Colors[0].Z.ShouldBe(0.75f);
        model.Colors[1].X.ShouldBe(1f);
    }

    [Test]
    public void Parse_NoOrigin_IsTheDefaultParse()
    {
        var path = WriteObj(nameof(Parse_NoOrigin_IsTheDefaultParse),
            $"v 1200133.06 8179735.03 {JustAboveMidpoint}\nv {JustBelowMidpoint} -0.1 47.5\nv 1e-3 12345.678 -9.87654321\nf 1 2 3\n");

        var model = new ObjParser().Parse(path);
        var withDefaultOrigin = Parse(path, default);
        var withZeroOrigin = Parse(path, new PositionOrigin(0, 0, 0));

        // Without an origin the positions are the float parse of the text, bit for bit.
        var expected = new[] { "1200133.06", "8179735.03", JustAboveMidpoint, JustBelowMidpoint, "-0.1", "47.5", "1e-3", "12345.678", "-9.87654321" }
            .Select(FloatParse).Select(Bits).ToArray();

        foreach (var parsed in new[] { model, withDefaultOrigin, withZeroOrigin })
            parsed.Vertices.SelectMany(v => new[] { v.X, v.Y, v.Z }).Select(Bits).ToArray().ShouldBe(expected);
    }

    [TestCase("triangle.obj")]
    [TestCase("cube-colors-3d.obj")]
    [TestCase("scientific-notation.obj")]
    [TestCase("negative-idx.obj")]
    public void Parse_FixturesWithoutOrigin_AreNotChanged(string fixture)
    {
        var path = Path.Combine("TestData", fixture);

        var plain = new ObjParser().Parse(path);
        var withOrigin = Parse(path, default);

        withOrigin.Vertices.Select(v => (Bits(v.X), Bits(v.Y), Bits(v.Z)))
            .ShouldBe(plain.Vertices.Select(v => (Bits(v.X), Bits(v.Y), Bits(v.Z))));
        withOrigin.Colors.Count.ShouldBe(plain.Colors.Count);
    }
}
