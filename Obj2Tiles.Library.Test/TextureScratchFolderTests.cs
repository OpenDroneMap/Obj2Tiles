using System;
using System.IO;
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
    [Test]
    public void ATextureReadThroughAScratchFolder_HasThePixelsOfItsFile_AndItsFileIsDeletedByClear()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Obj2Tiles.Scratch", Guid.NewGuid().ToString("N"));
        var scratch = Path.Combine(folder, "scratch");
        Directory.CreateDirectory(scratch);

        // 1100² pixels of 4 bytes are over the 4 MB from which a buffer gets a file of its own.
        var path = Path.Combine(folder, "texture.png");
        using (var source = new Image<Rgba32>(1100, 1100))
        {
            source.ProcessPixelRows(rows =>
            {
                for (var y = 0; y < rows.Height; y++)
                {
                    var row = rows.GetRowSpan(y);
                    for (var x = 0; x < row.Length; x++)
                        row[x] = new Rgba32((byte)x, (byte)y, (byte)(x ^ y), 255);
                }
            });
            source.SaveAsPng(path);
        }

        try
        {
            TexturesCache.UseScratchFolder(scratch);
            var texture = TexturesCache.GetTexture(path);
            Directory.GetFiles(scratch).Length.ShouldBe(1);

            using var expected = Image.Load<Rgba32>(path);
            texture.ProcessPixelRows(expected, (actualRows, expectedRows) =>
            {
                for (var y = 0; y < expectedRows.Height; y++)
                    actualRows.GetRowSpan(y).SequenceEqual(expectedRows.GetRowSpan(y)).ShouldBeTrue($"row {y}");
            });

            TexturesCache.Clear();
            Directory.GetFiles(scratch).ShouldBeEmpty();
        }
        finally
        {
            TexturesCache.UseScratchFolder(null);
            TexturesCache.Clear();
            Directory.Delete(folder, true);
        }
    }
}
