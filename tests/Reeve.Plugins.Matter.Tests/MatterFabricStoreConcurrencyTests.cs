using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFabricStoreConcurrencyTests
{
    private static StoredNode MakeNode(ulong nodeId) =>
        new(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow,
            UniqueId: null, Label: null);

    [Fact]
    public async Task ConcurrentSaveNode_TwoNodes_BothRetainedInIndex()
    {
        var storage = new PairingIndexStorage(new FakeObjectStorage());
        var store = new MatterFabricStore(Guid.NewGuid(), new FakePluginHostServices(storage), NullLogger.Instance);

        storage.ArmRendezvous();
        await Task.WhenAll(
            store.SaveNodeAsync(MakeNode(0xA)),
            store.SaveNodeAsync(MakeNode(0xB)));

        var nodes = await store.GetNodesAsync();
        nodes.Select(n => n.NodeId).Should().BeEquivalentTo(new ulong[] { 0xA, 0xB },
            "concurrent SaveNodeAsync must not lose a node from nodes/index (read-modify-write must be serialised)");
    }

    private sealed class PairingIndexStorage(IObjectStorage inner) : IObjectStorage
    {
        private const string IndexKeySuffix = "nodes/index";
        private static readonly TimeSpan RendezvousTimeout = TimeSpan.FromMilliseconds(500);

        private volatile TaskCompletionSource? _bothRead;
        private int _arrived;

        public void ArmRendezvous()
        {
            _arrived = 0;
            _bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
        {
            var value = await inner.GetBytesAsync(key, ct).ConfigureAwait(false);
            var gate = _bothRead;
            if (gate is not null && key.EndsWith(IndexKeySuffix, StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _arrived) >= 2)
                    gate.TrySetResult();
                await Task.WhenAny(gate.Task, Task.Delay(RendezvousTimeout, ct)).ConfigureAwait(false);
            }
            return value;
        }

        public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null, CancellationToken ct = default)
            => inner.PutBytesAsync(key, data, options, ct);

        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);
        public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default) => inner.GetMetadataAsync(key, ct);
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null, CancellationToken ct = default)
            => inner.PutStreamAsync(key, source, sizeHint, options, ct);
        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => inner.ListKeysAsync(keyPrefix, ct);
        public ObjectStorageLimits Limits => inner.Limits;
    }
}
