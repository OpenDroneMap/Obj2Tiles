namespace Obj2Tiles.Library;

/// <summary>
/// Hands the memory of dropped objects back to the system, for the stages that drop gigabytes of them. The garbage
/// collector seldom collects the old objects of a large heap on its own: a process that split a model of 15 million
/// triangles took 20 GiB for less than 8 GiB of live objects.
/// </summary>
public static class HeapGarbage
{
    // The growth of the heap that a full collection is worth. One costs up to two seconds for a model of 15 million
    // triangles, whose stages drop tens of gibibytes. The heap of a model of less than about two million triangles
    // does not grow by this much, so a small model has no collection.
    private const long GrowthForCollection = 3L << 30;

    private static readonly object CollectionLock = new();

    /// <summary>
    /// Collects all garbage if the heap has grown enough since the last full collection: by three gibibytes, or by half
    /// of what that collection left if that is more, so that the time of the collections stays a small part of the
    /// time that fills the heap. To be called where much of the growth is known to be garbage; it costs next to nothing
    /// if it does not collect. Returns whether it collected.
    /// </summary>
    public static bool CollectAfterGrowth() => CollectAfterGrowth(GrowthForCollection);

    /// <summary>
    /// Collects all garbage if the heap is large, whatever it has grown by since the last full collection: to be called
    /// where most of a large heap has just been dropped. Returns whether it collected.
    /// </summary>
    public static bool CollectDropped() => CollectDropped(GrowthForCollection);

    internal static bool CollectAfterGrowth(long growth) => CollectIf(() =>
    {
        var sizeAfterLastCollection = GC.GetGCMemoryInfo(GCKind.FullBlocking).HeapSizeBytes;

        return GC.GetTotalMemory(false) - sizeAfterLastCollection >= Math.Max(growth, sizeAfterLastCollection / 2);
    });

    internal static bool CollectDropped(long size) => CollectIf(() => GC.GetTotalMemory(false) >= size);

    private static bool CollectIf(Func<bool> worthwhile)
    {
        if (!worthwhile())
            return false;

        // Of the threads that find it worthwhile at the same time, only the first collects.
        lock (CollectionLock)
        {
            if (!worthwhile())
                return false;

            // Aggressive: gives the freed memory back to the system rather than keeping it for later.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            return true;
        }
    }
}
