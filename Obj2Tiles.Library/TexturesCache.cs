using System.Collections.Concurrent;
using Obj2Tiles.Library.Textures;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Obj2Tiles.Library;

public static class TexturesCache
{
    private static readonly ConcurrentDictionary<string, Lazy<Image<Rgba32>>> Textures = new();
    private static readonly ConcurrentDictionary<string, Lazy<Image<Rgba32>>> NormalMaps = new();

    // The tone map of each colour texture, by its full path. They outlive Clear(): the textures of a
    // model are read again after it (the root tile of the tileset) and must look the same.
    private static readonly ConcurrentDictionary<string, Lazy<ToneMap>> ToneMaps = new();
    private static readonly object ModelLock = new();

    // How the shared textures are decoded: into memory, or into files once UseScratchFolder is called.
    private static DecoderOptions _decoding = new();

    // The largest image a copy (LoadAtSize) is decoded whole into memory for, an 8192² one of 4 bytes a pixel: a
    // copy lives only until it is resized and written, and its caller reads one per processor at once, so this
    // bounds their memory without writing every copy to the scratch folder first. A larger one is decoded there.
    private const long LargestCopyInMemory = 8192L * 8192 * 4;

    /// <summary>
    /// Keeps the pixels of the textures read from now on in files in <paramref name="folder"/>, mapped into
    /// memory, rather than in memory (see <see cref="MappedFileMemoryAllocator"/>): the split stage reads every
    /// page of a large model, and decoded they can take several times the memory of the mesh. The folder must
    /// be on a disk, not a file system held in memory such as /tmp often is. A texture's file is gone once
    /// the texture is disposed, by <see cref="Clear"/>; a texture that cannot have its file (the disk is full)
    /// is kept in memory. Null keeps them in memory again.
    /// </summary>
    // NOTE: the kernel writes the mapped pages back to the disk once enough are dirty, even with memory to spare:
    // a GitHub runner's slow disk made a run 17 % longer with four 8192² textures and 27 % with sixteen (2-3 % on
    // NVMe). The CLI's --textures-in-memory skips this call for such hosts. To choose by itself, keep the first
    // textures in memory up to a share of the memory limit (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) and
    // map only the rest.
    public static void UseScratchFolder(string? folder)
    {
        if (folder == null)
        {
            _decoding = new DecoderOptions();
            return;
        }

        var configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = new MappedFileMemoryAllocator(folder, Configuration.Default.MemoryAllocator);
        _decoding = new DecoderOptions { Configuration = configuration };
    }

    /// <summary>
    /// Makes the colour textures of one model share one tone map: the samples wider than 8 bits of all of
    /// them are measured together, the first time one of them is read, so the textures of the model keep
    /// one brightness from one atlas to the next. Textures that already have a tone map keep it.
    /// </summary>
    public static void AddModel(IEnumerable<string> colourTextures)
    {
        var paths = colourTextures.Select(Path.GetFullPath).Distinct().ToArray();
        lock (ModelLock)
        {
            var shared = new Lazy<ToneMap>(() => MeasureToneMap(paths));
            foreach (var path in paths)
                ToneMaps.TryAdd(path, shared);
        }
    }

    /// <summary>
    /// The colour texture at <paramref name="path"/>, read once and shared. Tiles read it from several threads
    /// at once, which is safe because nothing writes to it after it is read: callers copy pixels out of it
    /// and never mutate it.
    /// </summary>
    public static Image<Rgba32> GetTexture(string path) =>
        Textures.GetOrAdd(path, p => new Lazy<Image<Rgba32>>(() =>
            TiffSamples.TryRead(p, () => ToneMapOf(p), _decoding.Configuration) ?? Image.Load<Rgba32>(_decoding, p))).Value;

    /// <summary>
    /// A new copy of the colour texture at <paramref name="path"/>, for the caller to dispose: in the pixel
    /// format of the file, or 8 bit RGBA when its samples are brought to 8 bits here. With
    /// <paramref name="sizeOf"/> it has the size that function gives for the size of the file (null: the
    /// size of the file); see <see cref="LoadAtSize"/>. A TIFF read by its samples (multispectral and thermal
    /// models) is read in the scratch folder when there is one, whatever its size.
    /// </summary>
    public static Image ReadTexture(string path, Func<Size, Size?>? sizeOf = null) =>
        TiffSamples.TryRead(path, () => ToneMapOf(path), _decoding.Configuration) is { } samples
            ? ResizeTo(samples, sizeOf?.Invoke(samples.Size))
            : LoadAtSize(path, sizeOf);

    /// <summary>
    /// The image at <paramref name="path"/>, for the caller to dispose, at the size <paramref name="sizeOf"/>
    /// gives for the size of the file (null: the size of the file). A JPEG is decoded at a reduced scale of
    /// its blocks rather than decoded whole and then resized, so an 8192 px texture brought down to a 256 px
    /// one is never held at full size. Other formats are decoded whole first: in memory up to 8192² pixels,
    /// and a larger image in the scratch folder when there is one (<see cref="UseScratchFolder"/>).
    /// </summary>
    public static Image LoadAtSize(string path, Func<Size, Size?>? sizeOf = null)
    {
        var fileSize = Image.Identify(path).Size;
        var configuration = (long)fileSize.Width * fileSize.Height * 4 > LargestCopyInMemory
            ? _decoding.Configuration
            : Configuration.Default;

        if (sizeOf?.Invoke(fileSize) is not { } size)
            return Image.Load(new DecoderOptions { Configuration = configuration }, path);

        // The decoder fits the image inside the size, keeping its aspect; ResizeTo makes it exact.
        return ResizeTo(Image.Load(new DecoderOptions { Configuration = configuration, TargetSize = size }, path), size);
    }

    private static Image ResizeTo(Image image, Size? size)
    {
        if (size is { } s && image.Size != s)
            image.Mutate(x => x.Resize(s.Width, s.Height));
        return image;
    }

    /// <summary>
    /// The normal map at <paramref name="path"/>, read once and shared like <see cref="GetTexture"/>. Its
    /// samples hold directions, not brightness, so they are never tone mapped.
    /// </summary>
    public static Image<Rgba32> GetNormalMap(string path) =>
        NormalMaps.GetOrAdd(path, p => new Lazy<Image<Rgba32>>(() => Image.Load<Rgba32>(_decoding, p))).Value;

    /// <summary>
    /// Disposes the textures read so far, deleting their files when they are in a scratch folder; the tone
    /// maps of the models are kept.
    /// </summary>
    public static void Clear()
    {
        foreach (var cache in new[] { Textures, NormalMaps })
        {
            foreach (var lazy in cache.Values)
                if (lazy.IsValueCreated)
                    lazy.Value.Dispose();
            cache.Clear();
        }
    }

    // A texture read without its model (AddModel) is a model of its own.
    private static ToneMap ToneMapOf(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!ToneMaps.ContainsKey(fullPath))
            AddModel([fullPath]);
        return ToneMaps[fullPath].Value;
    }

    private static ToneMap MeasureToneMap(IEnumerable<string> paths)
    {
        var samples = new SampleHistogram();
        var measured = 0;
        foreach (var path in paths)
            if (File.Exists(path) && TiffSamples.TryAddSamples(path, samples))
                measured++;

        var toneMap = ToneMap.Stretch(samples);
        if (measured > 0)
            Console.WriteLine($" ?> Tone map of {measured} texture(s) with samples wider than 8 bits: {toneMap}");
        return toneMap;
    }
}
