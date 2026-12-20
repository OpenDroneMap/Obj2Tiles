using System.Runtime.InteropServices;

namespace Obj2Tiles.Library;

public static class Extenders
{
    public static int AddIndex<T>(this ICollection<T> collection, T item)
    {
        collection.Add(item);
        return collection.Count - 1;
    }
    
    public static int AddIndex<T>(this Dictionary<T, int> dictionary, T item) where T : notnull
    {
        // One lookup, whether the item is new or not: the splitting calls this for each corner of each face.
        ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary, item, out var exists);

        if (!exists)
            index = dictionary.Count - 1;

        return index;
    }

    /// <summary>
    /// The keys of a dictionary that <see cref="AddIndex{T}(Dictionary{T, int}, T)"/> filled, each at its index.
    /// </summary>
    public static T[] InIndexOrder<T>(this IDictionary<T, int> dictionary)
    {
        var keys = new T[dictionary.Count];
        foreach (var (key, index) in dictionary)
            keys[index] = key;

        return keys;
    }

    /// <summary>
    /// Appends <paramref name="value"/> to <paramref name="list"/> until it has <paramref name="count"/> items:
    /// a per-vertex attribute that only some vertices of a model give (a colour, a normal, a texture coordinate)
    /// is given this default for the others, so the attribute of a vertex stays at the index of the vertex.
    /// </summary>
    public static void PadTo<T>(this List<T> list, int count, T value)
    {
        while (list.Count < count)
            list.Add(value);
    }
}
