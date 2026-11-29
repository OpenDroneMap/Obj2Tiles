using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Shouldly;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Obj2Tiles.Library.Test;

/// <summary>
/// With a scratch folder, the shared textures keep their pixels in files there, mapped into memory, so the
/// decoded pages of a model need not fit in memory (TexturesCache.UseScratchFolder).
/// </summary>
public class TextureScratchFolderTests
{
    private string _folder = null!;
    private string _texture = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "Obj2Tiles.Scratch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);

        // 1100² pixels of 4 bytes are over the 4 MB from which a buffer gets a file of its own.
        _texture = Path.Combine(_folder, "texture.png");
        using var source = new Image<Rgba32>(1100, 1100);
        source.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                    row[x] = new Rgba32((byte)x, (byte)y, (byte)(x ^ y), 255);
            }
        });
        source.SaveAsPng(_texture);
    }

    [TearDown]
    public void TearDown()
    {
        TexturesCache.UseScratchFolder(null);
        TexturesCache.Clear();
        Directory.Delete(_folder, true);
    }

    [Test]
    public void ATextureReadThroughAScratchFolder_HasThePixelsOfItsFile_AndItsFileIsGoneAfterClear()
    {
        var scratch = Path.Combine(_folder, "scratch");
        Directory.CreateDirectory(scratch);
        TexturesCache.UseScratchFolder(scratch);

        var texture = TexturesCache.GetTexture(_texture);
        if (OperatingSystem.IsWindows())
        {
            // Windows cannot delete a mapped file: it is deleted when the mapping is closed.
            Directory.GetFiles(scratch).Length.ShouldBe(1);
        }
        else
        {
            // Deleted as soon as it is mapped, so a run that is killed leaves no file behind.
            Directory.GetFiles(scratch).ShouldBeEmpty();
            if (OperatingSystem.IsLinux())
                MappedFilesIn(scratch).Length.ShouldBe(1);
        }

        ShouldHaveThePixelsOfItsFile(texture);

        TexturesCache.Clear();
        Directory.GetFiles(scratch).ShouldBeEmpty();
        if (OperatingSystem.IsLinux())
            MappedFilesIn(scratch).ShouldBeEmpty();
    }

    [Test]
    public void ATextureThatCannotHaveItsFile_IsReadIntoMemory()
    {
        // A scratch folder that cannot hold the file, as a full disk: the run goes on as without one.
        var missing = Path.Combine(_folder, "missing");
        TexturesCache.UseScratchFolder(missing);

        var texture = TexturesCache.GetTexture(_texture);

        ShouldHaveThePixelsOfItsFile(texture);
        Directory.Exists(missing).ShouldBeFalse();
        if (OperatingSystem.IsLinux())
            MappedFilesIn(missing).ShouldBeEmpty();
    }

    private void ShouldHaveThePixelsOfItsFile(Image<Rgba32> texture)
    {
        using var expected = Image.Load<Rgba32>(_texture);
        texture.ProcessPixelRows(expected, (actualRows, expectedRows) =>
        {
            for (var y = 0; y < expectedRows.Height; y++)
                actualRows.GetRowSpan(y).SequenceEqual(expectedRows.GetRowSpan(y)).ShouldBeTrue($"row {y}");
        });
    }

    // The files of folder mapped into this process, deleted or not (Linux lists them in /proc/self/maps).
    private static string[] MappedFilesIn(string folder) =>
        File.ReadLines("/proc/self/maps")
            .Select(line => line.IndexOf('/') is var start and >= 0 ? line[start..] : "")
            .Where(path => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Distinct()
            .ToArray();
}
