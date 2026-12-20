using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Shouldly;

namespace Obj2Tiles.Library.Test;

/// <summary>
/// The full collection that the stages ask for where they drop much memory.
/// </summary>
public class HeapGarbageTests
{
    private const int Size = 64 << 20;

    [SetUp]
    public void SetUp() => Collect();

    private static void Collect() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

    private static long LastFullCollection => GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;

    private static byte[] NewArray(long size)
    {
        var array = new byte[size];
        array.AsSpan().Fill(1);
        return array;
    }

    // An inlined method has no frame of its own, and the array would stay reachable from the frame of the test.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DroppedArray() => new(NewArray(Size));

    [Test]
    public void CollectAfterGrowth_OfAHeapThatGrew_FreesTheGarbageOnce()
    {
        // Enough growth whatever other tests have left in the heap, and live, so that only the collection of the array that
        // is dropped is in question.
        var growth = Math.Max(Size, 2 * GC.GetGCMemoryInfo(GCKind.FullBlocking).HeapSizeBytes);

        // The runtime may collect all on its own for arrays as large as these.
        GC.TryStartNoGCRegion(2 * growth).ShouldBeTrue();
        var dropped = DroppedArray();
        var live = NewArray(growth);
        GC.EndNoGCRegion();

        HeapGarbage.CollectAfterGrowth(Size / 2).ShouldBeTrue();
        dropped.IsAlive.ShouldBeFalse();
        HeapGarbage.CollectAfterGrowth(Size / 2).ShouldBeFalse("the heap has not grown since the collection");

        GC.KeepAlive(live);
    }

    [Test]
    public void CollectAfterGrowth_OfAHeapThatGrewLess_DoesNotCollect()
    {
        var lastCollection = LastFullCollection;

        HeapGarbage.CollectAfterGrowth(Size).ShouldBeFalse();
        HeapGarbage.CollectAfterGrowth().ShouldBeFalse("a small model has no collection");

        LastFullCollection.ShouldBe(lastCollection);
    }

    [Test]
    public void CollectAfterGrowth_OfAHeapThatGrewByLessThanHalfOfItsLiveObjects_DoesNotCollect()
    {
        var live = NewArray(4 * Size);
        Collect();
        var dropped = DroppedArray();

        HeapGarbage.CollectAfterGrowth(Size / 2).ShouldBeFalse("a collection costs time in proportion to the live objects");

        GC.KeepAlive(live);
        GC.KeepAlive(dropped);
    }

    [Test]
    public void CollectDropped_OfALargeHeap_FreesTheGarbageWhateverTheGrowth()
    {
        var live = NewArray(4 * Size);
        Collect();
        var dropped = DroppedArray();

        HeapGarbage.CollectDropped(4 * Size).ShouldBeTrue();
        dropped.IsAlive.ShouldBeFalse();
        GC.KeepAlive(live);
    }

    [Test]
    public void CollectDropped_OfASmallHeap_DoesNotCollect()
    {
        var lastCollection = LastFullCollection;

        HeapGarbage.CollectDropped().ShouldBeFalse();

        LastFullCollection.ShouldBe(lastCollection);
    }
}
