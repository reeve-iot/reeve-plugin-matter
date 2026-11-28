using System.Collections.Concurrent;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

internal sealed class InstrumentedObjectStorage(IObjectStorage inner) : IObjectStorage
{
    public Func<Exception>? ReadFault { get; set; }

    public Func<string, Task>? BeforePut { get; set; }

    public ConcurrentQueue<string> Reads { get; } = new();

    public int ReadsOf(string key) => Reads.Count(k => string.Equals(k, key, StringComparison.Ordinal));

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);

    public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default) =>
        ReadFault is { } fault ? Task.FromException<ObjectMetadata?>(fault()) : inner.GetMetadataAsync(key, ct);

    public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
    {
        Reads.Enqueue(key);
        return ReadFault is { } fault ? Task.FromException<byte[]?>(fault()) : inner.GetBytesAsync(key, ct);
    }

    public async Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null,
        CancellationToken ct = default)
    {
        if (BeforePut is { } before) await before(key);
        await inner.PutBytesAsync(key, data, options, ct);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);

    public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null,
        CancellationToken ct = default) => inner.PutStreamAsync(key, source, sizeHint, options, ct);

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);

    public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default) =>
        inner.ListKeysAsync(keyPrefix, ct);

    public ObjectStorageLimits Limits => inner.Limits;
}
