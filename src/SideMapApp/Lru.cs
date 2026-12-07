namespace SideMapApp;

/// <summary>
/// Keeps the values used most recently, up to <paramref name="keep"/>; past that, the one unused longest goes. For
/// pictures that are cheap to make again but a megabyte or so each.
/// </summary>
public sealed class Lru<TKey, TValue>(int keep) where TKey : notnull
{
    readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> nodes = new();
    readonly LinkedList<(TKey Key, TValue Value)> order = new(); // the most recently used first

    public int Count => nodes.Count;

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (!nodes.TryGetValue(key, out var node))
        {
            value = default!;
            return false;
        }
        order.Remove(node);
        order.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    public TValue this[TKey key]
    {
        set
        {
            if (nodes.Remove(key, out var old)) order.Remove(old);
            nodes[key] = order.AddFirst((key, value));
            while (nodes.Count > keep)
            {
                nodes.Remove(order.Last!.Value.Key);
                order.RemoveLast();
            }
        }
    }
}
