using System.Collections;
using System.Collections.Concurrent;

namespace Reeve.Plugins.Matter;

internal sealed class CheckpointMap<TKey, TValue>(Action changed, IEqualityComparer<TKey>? comparer = null)
    : IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TValue> _items = new(comparer ?? EqualityComparer<TKey>.Default);

    public TValue this[TKey key]
    {
        get => _items[key];
        set { _items[key] = value; changed(); }
    }

    public IEnumerable<TKey> Keys => _items.Keys;
    public IEnumerable<TValue> Values => _items.Values;
    public int Count => _items.Count;
    public bool IsEmpty => _items.IsEmpty;
    public bool ContainsKey(TKey key) => _items.ContainsKey(key);
    public bool TryGetValue(TKey key, out TValue value) => _items.TryGetValue(key, out value!);
    public bool TryRemove(TKey key, out TValue value)
    {
        var removed = _items.TryRemove(key, out value!);
        if (removed) changed();
        return removed;
    }
    public TValue GetOrAdd(TKey key, TValue value)
    {
        while (true)
        {
            if (_items.TryAdd(key, value))
            {
                changed();
                return value;
            }
            if (_items.TryGetValue(key, out var existing))
                return existing;
        }
    }
    public TValue AddOrUpdate(TKey key, TValue add, Func<TKey, TValue, TValue> update)
    {
        var result = _items.AddOrUpdate(key, add, update);
        changed();
        return result;
    }
    public void Clear()
    {
        if (_items.IsEmpty) return;
        _items.Clear();
        changed();
    }
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
