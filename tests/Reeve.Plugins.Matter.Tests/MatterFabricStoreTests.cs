using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter;
using Xunit;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFabricStoreTests
{
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly MatterFabricStore _store;
    private readonly FakePluginHostServices _host;

    public MatterFabricStoreTests()
    {
        _host = new FakePluginHostServices();
        _store = new MatterFabricStore(_instanceId, _host, NullLogger.Instance);
    }

    [Fact]
    public async Task Fabric_SaveAndRetrieve_RoundTrip()
    {
        var fabric = new StoredFabric(
            Guid.NewGuid(),
            "home",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        await _store.SaveFabricAsync(fabric);
        var retrieved = await _store.GetFabricAsync();

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(fabric.Id);
        retrieved.FabricLabel.Should().Be("home");
        retrieved.CreatedAtUtc.Should().BeCloseTo(fabric.CreatedAtUtc, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Fabric_GetFabric_ReturnsNull_WhenNeverSaved()
    {
        var result = await _store.GetFabricAsync();
        result.Should().BeNull();
    }

    [Fact]
    public async Task Fabric_UpdateLastUsedAtUtc_PersistedCorrectly()
    {
        var original = new StoredFabric(Guid.NewGuid(), "home",
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(-1));
        await _store.SaveFabricAsync(original);

        var updated = original with { LastUsedAtUtc = DateTimeOffset.UtcNow };
        await _store.SaveFabricAsync(updated);

        var retrieved = await _store.GetFabricAsync();
        retrieved.Should().NotBeNull();
        retrieved!.LastUsedAtUtc.Should().BeCloseTo(updated.LastUsedAtUtc, TimeSpan.FromSeconds(1));
        retrieved.LastUsedAtUtc.Should().BeAfter(original.LastUsedAtUtc);
    }

    [Fact]
    public async Task Fabric_RecordWithAnUnknownProperty_StillLoads()
    {
        var fabricId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var json =
            """{"id":"11111111-1111-4111-8111-111111111111","label":"home","createdUtc":"2024-01-01T00:00:00+00:00","usedUtc":"2024-01-02T00:00:00+00:00","extraProperty":"AA=="}""";
        await _host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.FabricKeyFor(_instanceId, fabricId), System.Text.Encoding.UTF8.GetBytes(json));

        var retrieved = await _store.GetFabricAsync();

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(fabricId);
        retrieved.FabricLabel.Should().Be("home");
    }

    [Fact]
    public async Task Node_RecordWithAnUnknownProperty_StillLoads()
    {
        var json =
            """{"id":"11111111-1111-4111-8111-111111111111","nodeId":445,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000","extraProperty":"AA=="}""";
        await _host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(_instanceId, 445), System.Text.Encoding.UTF8.GetBytes(json));

        var retrieved = await _store.GetNodeAsync(445UL);

        retrieved.Should().NotBeNull();
        retrieved!.NodeId.Should().Be(445UL);
    }

    [Fact]
    public async Task Node_SaveAndRetrieve_RoundTrip()
    {
        var node = new StoredNode(
            Guid.NewGuid(),
            12345UL,
            0x1234,
            0x5678,
            0xABCDU,
            null,
            DateTimeOffset.UtcNow);

        await _store.SaveNodeAsync(node);
        var retrieved = await _store.GetNodeAsync(node.NodeId);

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(node.Id);
        retrieved.NodeId.Should().Be(12345UL);
        retrieved.VendorId.Should().Be(0x1234);
        retrieved.ProductId.Should().Be(0x5678);
        retrieved.DeviceTypeId.Should().Be(0xABCDU);
        retrieved.LogicalDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task Node_GetNode_ReturnsNull_ForNonExistentNodeId()
    {
        var result = await _store.GetNodeAsync(999999);
        result.Should().BeNull();
    }

    [Fact]
    public async Task Node_LogicalDeviceId_NullPreserved()
    {
        var node = new StoredNode(Guid.NewGuid(), 111UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow);
        await _store.SaveNodeAsync(node);
        var retrieved = await _store.GetNodeAsync(111UL);
        retrieved!.LogicalDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task Node_LogicalDeviceId_NonNull_PreservedOnRoundTrip()
    {
        var logicalId = Guid.NewGuid();
        var node = new StoredNode(Guid.NewGuid(), 222UL, 1, 2, 3U,
            logicalId, DateTimeOffset.UtcNow);
        await _store.SaveNodeAsync(node);
        var retrieved = await _store.GetNodeAsync(222UL);
        retrieved!.LogicalDeviceId.Should().Be(logicalId);
    }

    [Fact]
    public async Task Node_KnownPartsList_PreservedOnRoundTrip()
    {
        var node = new StoredNode(Guid.NewGuid(), 335UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow,
            Endpoints: new ushort[] { 1 }, KnownPartsList: new ushort[] { 1, 2 });
        await _store.SaveNodeAsync(node);

        var retrieved = await _store.GetNodeAsync(335UL);
        retrieved!.KnownPartsList.Should().Equal(new ushort[] { 1, 2 },
            "the raw observed PartsList round-trips independently of the emitted-device Endpoints set");
        retrieved.Endpoints.Should().Equal(new ushort[] { 1 });
    }

    [Fact]
    public async Task Node_RecordWithoutKnownPartsList_DeserializesToNull()
    {
        var node = new StoredNode(Guid.NewGuid(), 336UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow, Endpoints: new ushort[] { 1 });
        await _store.SaveNodeAsync(node);

        var retrieved = await _store.GetNodeAsync(336UL);
        retrieved!.KnownPartsList.Should().BeNull(
            "a record without the field must read back as null so the diff falls back safely");
    }

    [Fact]
    public async Task Node_UniqueId_PreservedOnRoundTrip()
    {
        var node = new StoredNode(Guid.NewGuid(), 333UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow, UniqueId: "unique-xyz");
        await _store.SaveNodeAsync(node);
        var retrieved = await _store.GetNodeAsync(333UL);
        retrieved!.UniqueId.Should().Be("unique-xyz");
    }

    [Fact]
    public async Task Node_UniqueId_NullByDefault_RoundTrips()
    {
        var node = new StoredNode(Guid.NewGuid(), 334UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow);
        await _store.SaveNodeAsync(node);
        var retrieved = await _store.GetNodeAsync(334UL);
        retrieved!.UniqueId.Should().BeNull();
    }

    [Fact]
    public async Task Node_RecordWithoutUniqueId_DeserializesToNull()
    {
        var jsonWithoutField =
            """{"id":"11111111-1111-1111-1111-111111111111","nodeId":444,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000"}""";
        await _host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(_instanceId, 444), System.Text.Encoding.UTF8.GetBytes(jsonWithoutField));

        var retrieved = await _store.GetNodeAsync(444UL);

        retrieved.Should().NotBeNull("a stored node without the uniqueId field must still deserialize");
        retrieved!.UniqueId.Should().BeNull();
        retrieved.NodeId.Should().Be(444UL);
        retrieved.VendorId.Should().Be(1);
    }

    [Fact]
    public async Task Node_FoldedButtonEndpoints_RoundTrip()
    {
        var node = new StoredNode(Guid.NewGuid(), 555UL, 1, 2, 3U, null,
            DateTimeOffset.UtcNow, Endpoints: new ushort[] { 0 }, FoldedButtonEndpoints: new ushort[] { 1, 2 });
        await _store.SaveNodeAsync(node);

        var retrieved = await _store.GetNodeAsync(555UL);

        retrieved!.FoldedButtonEndpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 },
            "the folded-button ordinals are the durable record of which physical button has which index");
    }

    [Fact]
    public async Task Node_FoldedButtonEndpoints_AreSortedOnRead_SoOrdinalsCannotBeRenumbered()
    {
        var json =
            """{"id":"22222222-2222-2222-2222-222222222222","nodeId":556,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000","endpoints":[0],"foldedButtonEndpoints":[3,1,2]}""";
        await _host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(_instanceId, 556), System.Text.Encoding.UTF8.GetBytes(json));

        var retrieved = await _store.GetNodeAsync(556UL);

        retrieved!.FoldedButtonEndpoints.Should().Equal(new ushort[] { 1, 2, 3 },
            "ordinals must be a pure function of the folded endpoint-id SET, in ascending endpoint order");
    }

    [Fact]
    public async Task Node_RecordWithoutFoldedButtonEndpoints_DeserializesToNull()
    {
        var jsonWithoutField =
            """{"id":"33333333-3333-3333-3333-333333333333","nodeId":557,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000","endpoints":[0]}""";
        await _host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(_instanceId, 557), System.Text.Encoding.UTF8.GetBytes(jsonWithoutField));

        var retrieved = await _store.GetNodeAsync(557UL);

        retrieved.Should().NotBeNull("a folded node must still deserialize");
        retrieved!.FoldedButtonEndpoints.Should().BeNull();
        retrieved.Endpoints.Should().Equal(new ushort[] { 0 });
    }

    [Fact]
    public async Task GetNodes_Empty_WhenNoNodesSaved()
    {
        var nodes = await _store.GetNodesAsync();
        nodes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetNodes_ReturnsAllSavedNodes()
    {
        var node1 = new StoredNode(Guid.NewGuid(), 1UL, 1, 1, 1U, null, DateTimeOffset.UtcNow);
        var node2 = new StoredNode(Guid.NewGuid(), 2UL, 2, 2, 2U, null, DateTimeOffset.UtcNow);

        await _store.SaveNodeAsync(node1);
        await _store.SaveNodeAsync(node2);

        var nodes = await _store.GetNodesAsync();
        nodes.Should().HaveCount(2);
        nodes.Select(n => n.NodeId).Should().BeEquivalentTo(new[] { 1UL, 2UL });
    }

    [Fact]
    public async Task RemoveNode_NodeNotRetrievableAfterward()
    {
        var node = new StoredNode(Guid.NewGuid(), 777UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow);
        await _store.SaveNodeAsync(node);

        await _store.RemoveNodeAsync(777UL);

        var retrieved = await _store.GetNodeAsync(777UL);
        retrieved.Should().BeNull("node should not be retrievable after RemoveNodeAsync");
    }

    [Fact]
    public async Task RemoveNode_RemovedFromIndex_GetNodesDoesNotReturnIt()
    {
        var node1 = new StoredNode(Guid.NewGuid(), 10UL, 1, 1, 1U, null, DateTimeOffset.UtcNow);
        var node2 = new StoredNode(Guid.NewGuid(), 20UL, 1, 1, 1U, null, DateTimeOffset.UtcNow);

        await _store.SaveNodeAsync(node1);
        await _store.SaveNodeAsync(node2);
        await _store.RemoveNodeAsync(10UL);

        var nodes = await _store.GetNodesAsync();
        nodes.Should().HaveCount(1);
        nodes.Single().NodeId.Should().Be(20UL);
    }

    [Fact]
    public async Task DeleteFabric_FabricNotRetrievableAfterward()
    {
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await _store.SaveFabricAsync(fabric);

        await _store.DeleteFabricAsync(fabric.Id);

        var retrieved = await _store.GetFabricAsync();
        retrieved.Should().BeNull("fabric should not be retrievable after DeleteFabricAsync");
    }

    [Fact]
    public async Task DeleteFabric_Idempotent_WhenKeyMissing()
    {
        var randomId = Guid.NewGuid();
        await _store.Invoking(s => s.DeleteFabricAsync(randomId)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task DeleteFabric_DoesNotAffectNodeRecords()
    {
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await _store.SaveFabricAsync(fabric);

        var node = new StoredNode(Guid.NewGuid(), 42UL, 1, 2, 3U, null, DateTimeOffset.UtcNow);
        await _store.SaveNodeAsync(node);

        await _store.DeleteFabricAsync(fabric.Id);

        var retrievedFabric = await _store.GetFabricAsync();
        retrievedFabric.Should().BeNull();

        var retrievedNode = await _store.GetNodeAsync(42UL);
        retrievedNode.Should().NotBeNull("node records must be kept after fabric deletion");
    }

    [Fact]
    public async Task SaveFabric_WritesWithSensitiveFlag()
    {
        var fabric = new StoredFabric(
            Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        await _store.SaveFabricAsync(fabric);

        var fabricKey = MatterFabricStore.FabricKeyFor(_instanceId, fabric.Id);
        _host.ObjectStorageFake.GetSensitiveFlag(fabricKey).Should().BeTrue(
            "the fabric record must be written with sensitive=true");
    }

    [Fact]
    public async Task SaveNode_WritesWithSensitiveFlag()
    {
        var node = new StoredNode(
            Guid.NewGuid(), 42UL, 1, 2, 3U, null, DateTimeOffset.UtcNow);

        await _store.SaveNodeAsync(node);

        var nodeKey = MatterFabricStore.NodeKeyFor(_instanceId, node.NodeId);
        _host.ObjectStorageFake.GetSensitiveFlag(nodeKey).Should().BeTrue(
            "the node record must be written with sensitive=true");
    }

    [Fact]
    public async Task SaveNode_IndexWrittenWithoutSensitiveFlag()
    {
        var node = new StoredNode(
            Guid.NewGuid(), 99UL, 1, 2, 3U, null, DateTimeOffset.UtcNow);

        await _store.SaveNodeAsync(node);

        _host.ObjectStorageFake.GetSensitiveFlag(MatterFabricStore.NodeIndexKeyFor(_instanceId)).Should().BeFalse(
            "the node ID index contains no sensitive material and must NOT be encrypted");
    }

    [Fact]
    public void MatterFabricStore_Constructor_DoesNotAccept_IServiceScopeFactory()
    {
        var ctors = typeof(MatterFabricStore).GetConstructors();
        ctors.Should().HaveCount(1);

        var ctorParams = ctors.Single().GetParameters().Select(p => p.ParameterType).ToList();

        ctorParams.Should().NotContain(typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory),
            "MatterFabricStore must NOT use IServiceScopeFactory — scope is managed by IPluginHostServices");
        ctorParams.Should().Contain(typeof(IPluginHostServices),
            "MatterFabricStore must accept IPluginHostServices for host-managed scoping");
    }

    [Fact]
    public async Task A_node_the_index_names_but_cannot_be_read_is_reported()
    {
        var log = new WarningRecordingLogger();
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(_instanceId, host, log);
        await store.SaveNodeAsync(NodeNumbered(1));
        await store.SaveNodeAsync(NodeNumbered(2));
        await host.ObjectStorageFake.PutBytesAsync(
            MatterFabricStore.NodeKeyFor(_instanceId, 2), "}not a record{"u8.ToArray());
        log.Clear();

        var nodes = await store.GetNodesAsync(revalidate: true);

        nodes.Should().ContainSingle().Which.NodeId.Should().Be(1UL);
        log.Warnings.Should().NotBeEmpty("a device that vanishes in silence is one nobody knows to go looking for");
    }

    [Fact]
    public async Task A_fabric_whose_records_all_read_says_nothing()
    {
        var log = new WarningRecordingLogger();
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(_instanceId, host, log);
        await store.SaveNodeAsync(NodeNumbered(1));
        await store.SaveNodeAsync(NodeNumbered(2));
        log.Clear();

        var nodes = await store.GetNodesAsync();

        nodes.Should().HaveCount(2);
        log.Warnings.Should().BeEmpty("the ordinary read runs on every poll tick");
    }

    [Fact]
    public async Task An_index_that_cannot_be_read_is_reported_rather_than_passed_off_as_an_empty_fabric()
    {
        var log = new WarningRecordingLogger();
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(_instanceId, host, log);
        await store.SaveNodeAsync(NodeNumbered(1));
        await host.ObjectStorageFake.PutBytesAsync(
            MatterFabricStore.NodeIndexKeyFor(_instanceId), "}not an index{"u8.ToArray());
        log.Clear();

        var nodes = await store.GetNodesAsync(revalidate: true);

        nodes.Should().BeEmpty();
        log.Warnings.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Node_Dials_KeepUnknownApartFromNone()
    {
        await _store.SaveNodeAsync(NodeNumbered(1));
        await _store.SaveNodeAsync(NodeNumbered(2) with { Dials = [] });
        await _store.SaveNodeAsync(NodeNumbered(3) with { Dials = [new StoredDial(3, 1, 2)] });
        var reread = new MatterFabricStore(_instanceId, _host, NullLogger.Instance);

        (await reread.GetNodeAsync(1))!.Dials.Should().BeNull();
        (await reread.GetNodeAsync(2))!.Dials.Should().BeEmpty();
        (await reread.GetNodeAsync(3))!.Dials.Should().Equal(new StoredDial(3, 1, 2));
    }

    private static StoredNode NodeNumbered(ulong nodeId) =>
        new(Guid.NewGuid(), nodeId, 1, 2, 3U, null, DateTimeOffset.UtcNow);

    private sealed class WarningRecordingLogger : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> _warnings = [];

        public IReadOnlyList<string> Warnings
        {
            get { lock (_warnings) return _warnings.ToArray(); }
        }

        public void Clear()
        {
            lock (_warnings) _warnings.Clear();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            if (logLevel < Microsoft.Extensions.Logging.LogLevel.Warning) return;
            lock (_warnings) _warnings.Add(formatter(state, exception));
        }
    }
}

internal sealed class FakePluginHostServices : IPluginHostServices
{
    public FakeObjectStorage ObjectStorageFake { get; } = new FakeObjectStorage();

    private readonly IObjectStorage _storage;

    public FakePluginHostServices(IObjectStorage? storage = null) => _storage = storage ?? ObjectStorageFake;

    public Microsoft.Extensions.Logging.ILogger Logger => NullLogger.Instance;
    public IPluginAuditSink AuditSink => NullAuditSink.Instance;
    public IDeviceEventSink DeviceEvents => throw new NotImplementedException();
    public Microsoft.Extensions.Caching.Memory.IMemoryCache Cache => throw new NotImplementedException();
    public Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry IssueRegistry => NullIssueRegistry.Instance;
    public IPluginDataProtector DataProtector => throw new NotImplementedException();
    public string ReplicaId => "test-replica";

    public IReadOnlyCollection<string> GrantedPermissions => new[] { PluginPermissions.Storage };
    public PluginDeviceTypeScope GrantedDeviceTypes => PluginDeviceTypeScope.AllTypes;

    public T? TryGet<T>() where T : class
        => typeof(T) == typeof(IObjectStorageAccess)
            ? (T)(object)new FakeObjectStorageAccess(_storage)
            : null;

    private sealed class FakeObjectStorageAccess(IObjectStorage storage) : IObjectStorageAccess
    {
        public IObjectStorage Storage { get; } = storage;
    }
}

internal sealed class FakeObjectStorage : IObjectStorage
{
    private sealed record Entry(byte[] Data, bool Sensitive, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);
    private readonly ConcurrentDictionary<string, Entry> _store = new(StringComparer.Ordinal);
    private long _lastWriteTicks;

    private DateTimeOffset NextWriteTime()
    {
        long last, next;
        do
        {
            last = Interlocked.Read(ref _lastWriteTicks);
            next = Math.Max(DateTimeOffset.UtcNow.UtcTicks, last + 1);
        } while (Interlocked.CompareExchange(ref _lastWriteTicks, next, last) != last);
        return new DateTimeOffset(next, TimeSpan.Zero);
    }

    public bool? GetSensitiveFlag(string key)
        => _store.TryGetValue(key, out var e) ? e.Sensitive : null;

    public IReadOnlyCollection<string> Keys => _store.Keys.ToArray();

    public Action? OnExists { get; set; }
    public Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        OnExists?.Invoke();
        return Task.FromResult(_store.ContainsKey(key));
    }

    public volatile bool FailReads;
    public volatile bool FailWrites;
    public Task? HoldWrites { get; set; }
    public Exception? ReadError { get; set; }

    public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
    {
        if (ReadError is { } error) throw error;
        if (FailReads) throw new IOException("storage is down");
        if (!_store.TryGetValue(key, out var e))
            return Task.FromResult<ObjectMetadata?>(null);
        return Task.FromResult<ObjectMetadata?>(new ObjectMetadata(key, e.Data.LongLength, e.CreatedUtc, e.UpdatedUtc));
    }

    public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
    {
        if (FailReads) throw new IOException("storage is down");
        _store.TryGetValue(key, out var e);
        return Task.FromResult<byte[]?>(e?.Data);
    }

    public async Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null, CancellationToken ct = default)
    {
        if (HoldWrites is { } hold) await hold.WaitAsync(ct);
        if (FailWrites) throw new IOException("storage is down");
        var now = NextWriteTime();
        var sensitive = options?.Sensitive ?? false;
        var bytes = data.ToArray();
        _store.AddOrUpdate(
            key,
            _ => new Entry(bytes, sensitive, now, now),
            (_, existing) => existing with { Data = bytes, Sensitive = sensitive, UpdatedUtc = now });
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        if (!_store.TryGetValue(key, out var e))
            return Task.FromResult<Stream?>(null);
        return Task.FromResult<Stream?>(new MemoryStream(e.Data, writable: false));
    }

    public async Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await source.CopyToAsync(ms, ct).ConfigureAwait(false);
        var bytes = ms.ToArray();
        var now = NextWriteTime();
        var sensitive = options?.Sensitive ?? false;
        _store.AddOrUpdate(
            key,
            _ => new Entry(bytes, sensitive, now, now),
            (_, existing) => existing with { Data = bytes, Sensitive = sensitive, UpdatedUtc = now });
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        => Task.FromResult(_store.TryRemove(key, out _));

    public async IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        foreach (var key in _store.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (keyPrefix is null || key.StartsWith(keyPrefix, StringComparison.Ordinal))
                yield return key;
        }
    }

    public ObjectStorageLimits Limits => new(52_428_800L);
}

internal sealed class InMemorySettingsStore : IIntegrationSettingsStore
{
    private readonly Dictionary<(string integration, string key), string> _store = new();

    public Task SaveValueAsync<TValue>(string integrationKey, string settingKey, TValue value, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken)
    {
        _store[(integrationKey, settingKey)] = value?.ToString() ?? string.Empty;
        return Task.CompletedTask;
    }

    public Task<TValue?> GetValueAsync<TValue>(string integrationKey, string settingKey, CancellationToken cancellationToken)
    {
        if (_store.TryGetValue((integrationKey, settingKey), out var raw) && !string.IsNullOrEmpty(raw))
        {
            if (typeof(TValue) == typeof(string))
                return Task.FromResult((TValue?)(object?)raw);
        }
        return Task.FromResult(default(TValue?));
    }

    public Task<IReadOnlyDictionary<string, string>> GetInstanceConfigAsync(Guid instanceId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task SaveInstanceConfigAsync(Guid instanceId, IReadOnlyDictionary<string, string> config, IEnumerable<string>? sensitiveFieldNames, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken)
        => Task.CompletedTask;

    public Task DeleteInstanceConfigAsync(Guid instanceId, CancellationToken cancellationToken)
        => Task.CompletedTask;
}

internal sealed class NullAuditSink : IPluginAuditSink
{
    public static readonly NullAuditSink Instance = new();
    public Task WriteAsync(string action, string entityType, Guid? entityId = null, Guid? actorUserId = null, object? metadata = null, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

internal sealed class NullIssueRegistry : Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry
{
    public static readonly NullIssueRegistry Instance = new();
    public Task RaiseIssueAsync(string code, Reeve.PluginAbstractions.Repairs.IssueSeverity severity, string message, string? fixHint = null, string? repairFlowId = null, IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
    public Task ClearIssueAsync(string code, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
