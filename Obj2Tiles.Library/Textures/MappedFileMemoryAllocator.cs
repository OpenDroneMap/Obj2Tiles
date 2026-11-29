using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;

namespace Obj2Tiles.Library.Textures;

/// <summary>
/// An ImageSharp memory allocator that puts each large buffer in a file of its own in <paramref name="folder"/>,
/// mapped into memory, and the smaller ones in <paramref name="small"/>. An image decoded through it holds its
/// pixels in pages of a file, which the kernel keeps in memory while they are read and can drop under memory
/// pressure (writing them to the file first) and read again, where memory of the process's own could only go
/// to swap. Under a container's memory limit the pages count, but are reclaimed instead of the process being
/// killed. A buffer's file is gone once the buffer is disposed, and on Linux and macOS as soon as it is mapped.
/// A buffer that cannot have its file (a full disk, a tmpfs at its size limit, a folder that cannot be
/// written) is taken from <paramref name="small"/>, in memory, as without a scratch folder.
/// </summary>
internal sealed class MappedFileMemoryAllocator(string folder, MemoryAllocator small) : MemoryAllocator
{
    // A smaller buffer is not worth a file: a texture of 1024² pixels or less, or a decoder's rows.
    private const long SmallestMappedBytes = 4L << 20;

    // Windows cannot delete a file while it is mapped; Linux and macOS can, and the mapping keeps its pages.
    private static bool DeleteWhenMapped => !OperatingSystem.IsWindows();

    private int _warnedInMemory;

    // The largest buffer in one file, which is ImageSharp's limit for a single buffer; an image larger than
    // this is split over several.
    protected override int GetBufferCapacityInBytes() => 1 << 30;

    public override IMemoryOwner<T> Allocate<T>(int length, AllocationOptions options = AllocationOptions.None)
    {
        var bytes = (long)length * Unsafe.SizeOf<T>();
        if (bytes < SmallestMappedBytes || RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            return small.Allocate<T>(length, options);

        try
        {
            // A new file reads as zeros, which AllocationOptions.Clean asks for.
            return new MappedFileBuffer<T>(folder, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The run needs no more memory than it did before textures were kept in files, so it goes on
            // rather than failing: the pages that do not fit on the disk are held in memory instead.
            if (Interlocked.Exchange(ref _warnedInMemory, 1) == 0)
                Console.WriteLine($" !> Cannot keep decoded textures in '{folder}' ({ex.Message}); keeping them in memory");
            return small.Allocate<T>(length, options);
        }
    }

    public override void ReleaseRetainedResources() => small.ReleaseRetainedResources();

    private sealed unsafe class MappedFileBuffer<T> : MemoryManager<T> where T : struct
    {
        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;
        private readonly byte* _pointer;
        private readonly int _length;
        private bool _disposed;

        public MappedFileBuffer(string folder, int length)
        {
            _length = length;
            var bytes = (long)length * Unsafe.SizeOf<T>();
            var path = Path.Combine(folder, $"{Guid.NewGuid():N}.pixels");

            // The space is taken on the disk now, so a full disk fails here with an IOException rather than
            // later with a SIGBUS when a page of the mapping is first written (the FileStream deletes the file
            // it made when that fails). Where a mapped file can be deleted it is deleted once mapped, below, so
            // a run that is killed leaves no file behind; on Windows it is deleted when the mapping is closed
            // (DeleteOnClose).
            var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = DeleteWhenMapped ? FileOptions.None : FileOptions.DeleteOnClose,
                BufferSize = 0,
                PreallocationSize = bytes
            });

            var acquired = false;
            try
            {
                _file = MemoryMappedFile.CreateFromFile(stream, null, bytes, MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None, leaveOpen: false);
                _view = _file.CreateViewAccessor(0, bytes, MemoryMappedFileAccess.ReadWrite);
                byte* pointer = null;
                _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
                acquired = true;
                _pointer = pointer + _view.PointerOffset;

                if (DeleteWhenMapped)
                    File.Delete(path);
            }
            catch
            {
                if (acquired)
                    _view!.SafeMemoryMappedViewHandle.ReleasePointer();
                _view?.Dispose();
                if (_file != null)
                    _file.Dispose();
                else
                    stream.Dispose();
                if (DeleteWhenMapped)
                    TryDelete(path);
                throw;
            }
        }

        // The file of a buffer that failed: the error that made it fail is the one worth reporting, and the
        // run deletes its scratch folder in the end.
        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        public override Span<T> GetSpan() => new(_pointer, _length);

        // The mapping never moves, so pinning has nothing to do.
        public override MemoryHandle Pin(int elementIndex = 0) =>
            new(_pointer + (long)elementIndex * Unsafe.SizeOf<T>());

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed)
                return;
            _disposed = true;

            // The view is closed before the file, whose closing deletes it on Windows.
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
        }
    }
}
