using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Shouldly;
using SilentWave.Obj2Gltf;

namespace Obj2Tiles.Test;

/// <summary>
/// Converter with a position origin: every node that has a mesh carries the origin as its translation, the
/// positions are relative to it, and the options copy that sets the origin keeps every other option.
/// </summary>
public class ConverterPositionOriginTests
{
    private const string TestOutputPath = "TestOutput";

    // Three groups, each a triangle at its own place, around the point of a projected model.
    private const string ThreeGroups =
        "v 1200133.06 8179735.03 47.5\nv 1200134.06 8179735.03 47.5\nv 1200133.06 8179736.03 47.5\n" +
        "v 1200143.56 8179745.53 48.25\nv 1200144.56 8179745.53 48.25\nv 1200143.56 8179746.53 48.25\n" +
        "v 1200163.06 8179765.03 50.75\nv 1200164.06 8179765.03 50.75\nv 1200163.06 8179766.03 50.75\n" +
        "g first\nf 1 2 3\ng second\nf 4 5 6\ng third\nf 7 8 9\n";

    [SetUp]
    public void Setup() => Directory.CreateDirectory(TestOutputPath);

    private static JObject Convert(string testName, string obj, GltfConverterOptions? options)
    {
        var folder = Path.Combine(TestOutputPath, testName);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);

        var objPath = Path.Combine(folder, "model.obj");
        File.WriteAllText(objPath, obj);

        var gltfPath = Path.Combine(folder, "model.gltf");
        Converter.MakeDefault().Convert(objPath, gltfPath, options);

        return JObject.Parse(File.ReadAllText(gltfPath));
    }

    private static JToken[] MeshNodes(JObject gltf) => gltf["nodes"]!.Where(n => n["mesh"] != null).ToArray();

    [Test]
    public void Convert_WithOrigin_EveryNodeOfAMultiGroupModelHasTheTranslation()
    {
        var gltf = Convert(nameof(Convert_WithOrigin_EveryNodeOfAMultiGroupModelHasTheTranslation), ThreeGroups,
            new GltfConverterOptions { PositionOrigin = new PositionOrigin(1200148, 8179750, 0) });

        var nodes = MeshNodes(gltf);
        nodes.Length.ShouldBe(3);

        foreach (var node in nodes)
            GltfContent.TranslationOf(node).ShouldBe([1200148d, 8179750d, 0d]);
    }

    [Test]
    public void Convert_WithOriginOnOneAxis_TheTranslationHasTheZerosToo()
    {
        var gltf = Convert(nameof(Convert_WithOriginOnOneAxis_TheTranslationHasTheZerosToo), ThreeGroups,
            new GltfConverterOptions { PositionOrigin = new PositionOrigin(0, 8179750, 0) });

        foreach (var node in MeshNodes(gltf))
            GltfContent.TranslationOf(node).ShouldBe([0d, 8179750d, 0d]);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Convert_WithoutOrigin_NodesHaveNoTranslation(bool withOptions)
    {
        var gltf = Convert($"{nameof(Convert_WithoutOrigin_NodesHaveNoTranslation)}_{withOptions}", ThreeGroups,
            withOptions ? new GltfConverterOptions() : null);

        foreach (var node in gltf["nodes"]!)
            node["translation"].ShouldBeNull();
        gltf.ToString().ShouldNotContain("translation");
    }

    [Test]
    public void Convert_WithOrigin_AccessorMinAndMaxAreTheShiftedFloats()
    {
        var gltf = Convert(nameof(Convert_WithOrigin_AccessorMinAndMaxAreTheShiftedFloats), ThreeGroups,
            new GltfConverterOptions { PositionOrigin = new PositionOrigin(1200148, 8179750, 0) });

        var accessors = gltf["meshes"]!.SelectMany(m => m["primitives"]!)
            .Select(p => gltf["accessors"]![p["attributes"]!["POSITION"]!.Value<int>()]!).ToArray();
        accessors.Length.ShouldBe(3);

        // x and y are the doubles of the text minus the origin; z has no origin and is the float of the text.
        var expected = new[]
        {
            (Min: new[] { 1200133.06 - 1200148, 8179735.03 - 8179750, 47.5 }, Max: new[] { 1200134.06 - 1200148, 8179736.03 - 8179750, 47.5 }),
            (Min: new[] { 1200143.56 - 1200148, 8179745.53 - 8179750, 48.25 }, Max: new[] { 1200144.56 - 1200148, 8179746.53 - 8179750, 48.25 }),
            (Min: new[] { 1200163.06 - 1200148, 8179765.03 - 8179750, 50.75 }, Max: new[] { 1200164.06 - 1200148, 8179766.03 - 8179750, 50.75 }),
        };

        for (var i = 0; i < 3; i++)
        {
            expected[i].Min.Select(v => (float)v).ToArray().ShouldBe(accessors[i]["min"]!.Select(v => v.Value<float>()).ToArray());
            expected[i].Max.Select(v => (float)v).ToArray().ShouldBe(accessors[i]["max"]!.Select(v => v.Value<float>()).ToArray());
        }
    }

    [Test]
    public void WithPositionOrigin_KeepsEveryOtherOption()
    {
        var source = new GltfConverterOptions();

        // Every option gets a value other than its default, found by reflection, so an option added later is
        // covered without a change here (and one of a type that is not handled fails the test).
        var settable = typeof(GltfConverterOptions).GetProperties()
            .Where(p => p is { CanRead: true, CanWrite: true } && p.Name != nameof(GltfConverterOptions.PositionOrigin)).ToArray();
        settable.ShouldNotBeEmpty();

        foreach (var property in settable)
            property.SetValue(source, NonDefaultValue(property));

        var origin = new PositionOrigin(1200148, 8179750, 0);
        var copy = source.WithPositionOrigin(origin);

        copy.ShouldNotBeSameAs(source);
        copy.PositionOrigin.ShouldBe(origin);

        foreach (var property in settable)
            property.GetValue(copy).ShouldBe(property.GetValue(source), $"option {property.Name} was not kept");
    }

    [Test]
    public void WithPositionOrigin_DoesNotChangeTheSourceInstance()
    {
        var source = new GltfConverterOptions { UnlitMaterials = true, Ktx2Threads = 3 };

        source.WithPositionOrigin(new PositionOrigin(1, 2, 3));

        source.PositionOrigin.ShouldBe(default);
        source.PositionOrigin.IsZero.ShouldBeTrue();
        source.UnlitMaterials.ShouldBeTrue();
        source.Ktx2Threads.ShouldBe(3);
    }

    [Test]
    public void WithPositionOrigin_AConversionWithTheCopyKeepsTheOtherOptions()
    {
        var gltf = Convert(nameof(WithPositionOrigin_AConversionWithTheCopyKeepsTheOtherOptions), ThreeGroups,
            new GltfConverterOptions { UnlitMaterials = true }.WithPositionOrigin(new PositionOrigin(1200148, 8179750, 0)));

        gltf["extensionsUsed"]!.Select(e => e.Value<string>()).ShouldContain("KHR_materials_unlit");
        GltfContent.TranslationOf(MeshNodes(gltf)[0]).ShouldBe([1200148d, 8179750d, 0d]);
    }

    [Test]
    public void PositionOrigin_IsZeroOnlyWhenEveryAxisIs()
    {
        default(PositionOrigin).IsZero.ShouldBeTrue();
        new PositionOrigin(0, 0, 0).IsZero.ShouldBeTrue();
        new PositionOrigin(1, 0, 0).IsZero.ShouldBeFalse();
        new PositionOrigin(0, -1, 0).IsZero.ShouldBeFalse();
        new PositionOrigin(0, 0, 0.5).IsZero.ShouldBeFalse();
    }

    private static object? NonDefaultValue(PropertyInfo property)
    {
        var type = property.PropertyType;
        var current = property.GetValue(new GltfConverterOptions());

        if (type == typeof(bool)) return !(bool)current!;
        if (type == typeof(int)) return (int)current! + 7;
        if (type == typeof(double)) return (double)current! + 0.5;
        if (type == typeof(float)) return (float)current! + 0.5f;
        if (type == typeof(string)) return "value-of-" + property.Name;
        if (type == typeof(Encoding)) return Encoding.UTF32;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().First(v => !v.Equals(current));

        throw new NotSupportedException($"teach NonDefaultValue the type of option {property.Name}: {type}");
    }
}
