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
/// killed. A buffer's file is deleted when the buffer is disposed.
/// </summary>
internal sealed class MappedFileMemoryAllocator(string folder, MemoryAllocator small) : MemoryAllocator
{
    // A smaller buffer is not worth a file: a texture of 1024² pixels or less, or a decoder's rows.
    private const long SmallestMappedBytes = 4L << 20;

    // The largest buffer in one file, which is ImageSharp's limit for a single buffer; an image larger than
    // this is split over several.
    protected override int GetBufferCapacityInBytes() => 1 << 30;

    public override IMemoryOwner<T> Allocate<T>(int length, AllocationOptions options = AllocationOptions.None)
    {
        // A new file reads as zeros, which AllocationOptions.Clean asks for.
        var bytes = (long)length * Unsafe.SizeOf<T>();
        return bytes < SmallestMappedBytes || RuntimeHelpers.IsReferenceOrContainsReferences<T>()
            ? small.Allocate<T>(length, options)
            : new MappedFileBuffer<T>(folder, length);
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

            // The space is taken on the disk now, so a full disk fails here with an IOException rather than
            // later with a SIGBUS when a page of the mapping is first written. The file is deleted when the
            // mapping is closed (DeleteOnClose), which is also when a platform that locks a mapped file lets it go.
            var stream = new FileStream(Path.Combine(folder, $"{Guid.NewGuid():N}.pixels"), new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.DeleteOnClose,
                BufferSize = 0,
                PreallocationSize = bytes
            });

            try
            {
                _file = MemoryMappedFile.CreateFromFile(stream, null, bytes, MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None, leaveOpen: false);
            }
            catch
            {
                stream.Dispose();
                throw;
            }

            try
            {
                _view = _file.CreateViewAccessor(0, bytes, MemoryMappedFileAccess.ReadWrite);
                byte* pointer = null;
                _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
                _pointer = pointer + _view.PointerOffset;
            }
            catch
            {
                _view?.Dispose();
                _file.Dispose();
                throw;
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

            // The view is closed before the file, whose closing deletes it.
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
        }
    }
}
