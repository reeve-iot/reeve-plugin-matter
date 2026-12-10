using System.Collections;

namespace Reeve.Plugins.Matter;

internal sealed class MatterSnapshotProbe(IReadOnlyDictionary<uint, string> inner)
    : IReadOnlyDictionary<uint, string>
{
    private readonly HashSet<uint> _consulted = [];

    public IReadOnlyCollection<uint> GetConsulted() => _consulted.ToArray();

    private void Note(uint clusterId) => _consulted.Add(clusterId);

    public bool TryGetValue(uint key, out string value)
    {
        Note(key);
        return inner.TryGetValue(key, out value!);
    }

    public bool ContainsKey(uint key)
    {
        Note(key);
        return inner.ContainsKey(key);
    }

    public string this[uint key]
    {
        get
        {
            Note(key);
            return inner[key];
        }
    }

    public IEnumerable<uint> Keys => throw Unrecordable(nameof(Keys));

    public IEnumerable<string> Values => throw Unrecordable(nameof(Values));

    public int Count => throw Unrecordable(nameof(Count));

    public IEnumerator<KeyValuePair<uint, string>> GetEnumerator() => throw Unrecordable(nameof(GetEnumerator));

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static NotSupportedException Unrecordable(string member) => new(
        $"A command translation reached the device snapshot through {member}, which records no cluster id. "
        + "The derivation would then miss that cluster and never read it. Look clusters up by id instead.");
}
