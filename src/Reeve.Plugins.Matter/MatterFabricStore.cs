using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterFabricStore
{
    public static string PrefixFor(Guid instanceId) => $"matter/{instanceId:D}/";

    public static string FabricKeyFor(Guid instanceId, Guid fabricId) => $"{PrefixFor(instanceId)}fabric/{fabricId}";

    public static string NodeKeyFor(Guid instanceId, ulong nodeId) => $"{PrefixFor(instanceId)}node/{nodeId}";

    public static string NodeIndexKeyFor(Guid instanceId) => $"{PrefixFor(instanceId)}nodes/index";

    private const string FabricPrefix = "fabric/";

    private static readonly PutOptions SensitiveOptions = new(Sensitive: true);

    private readonly IObjectStorage? _storage;
    private readonly ILogger _logger;

    private readonly Guid _instanceId;
    private readonly string _prefix;

    private readonly SemaphoreSlim _indexLock = new(1, 1);

    private readonly TimeProvider _time;

    internal static readonly TimeSpan NodeRevalidationInterval = TimeSpan.FromSeconds(30);

    private sealed record CachedNode(StoredNode Node, NodeStamp? Stamp, DateTimeOffset VerifiedAt);

    private readonly record struct NodeStamp(long SizeBytes, DateTimeOffset UpdatedUtc);

    private readonly object _cacheSync = new();
    private readonly Dictionary<ulong, CachedNode> _nodeCache = [];
    private ulong[]? _cachedIndex;
    private DateTimeOffset _indexVerifiedAt;

    private long _writeEpoch;

    private readonly HashSet<ulong> _everHeld = [];

    private readonly SemaphoreSlim _updateLock = new(1, 1);

    public MatterFabricStore(Guid instanceId, IPluginHostServices host, ILogger logger, TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _instanceId = instanceId;
        _prefix = PrefixFor(instanceId);
        _storage = host.TryGet<IObjectStorageAccess>()?.Storage;
        _logger = logger;
    }

    public bool IsAvailable => _storage is not null;

    private IObjectStorage Storage => _storage
        ?? throw new InvalidOperationException(
            "The Matter plugin requires the 'storage' capability to persist fabric and node credentials. " +
            "Grant 'storage' in the plugin's permissions and reload the plugin.");

    public async Task<StoredFabric?> GetFabricAsync(CancellationToken ct = default)
    {

        await foreach (var key in Storage.ListKeysAsync($"{_prefix}{FabricPrefix}", ct).ConfigureAwait(false))
        {
            var bytes = await Storage.GetBytesAsync(key, ct).ConfigureAwait(false);
            if (bytes is null) continue;

            var dto = Deserialize(bytes, FabricStoreJson.Default.FabricDto);
            if (dto is null) continue;

            return new StoredFabric(
                dto.Id,
                dto.Label ?? string.Empty,
                dto.CreatedUtc,
                dto.UsedUtc);
        }

        return null;
    }

    public async Task DeleteFabricAsync(Guid fabricId, CancellationToken ct = default)
    {
        var key = FabricKeyFor(_instanceId, fabricId);
        await Storage.DeleteAsync(key, ct).ConfigureAwait(false);
    }

    public async Task SaveFabricAsync(StoredFabric fabric, CancellationToken ct = default)
    {

        LogPersistingFabric(_logger, _instanceId, fabric.Id);

        var dto = new FabricDto(
            fabric.Id,
            fabric.FabricLabel,
            fabric.CreatedAtUtc,
            fabric.LastUsedAtUtc);

        var key = FabricKeyFor(_instanceId, fabric.Id);
        var payload = Serialize(dto, FabricStoreJson.Default.FabricDto);
        await Storage.PutBytesAsync(key, payload, SensitiveOptions, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredNode>> GetNodesAsync(CancellationToken ct = default, bool revalidate = false)
    {

        var now = _time.GetUtcNow();
        if (TryServeNodesFromCache(revalidate, now, out var epoch, out var served)) return served;

        var nodeIds = await GetNodeIdIndexAsync(ct).ConfigureAwait(false);
        if (nodeIds.Count == 0)
        {
            lock (_cacheSync) if (epoch == _writeEpoch) ClearNodeCacheLocked();
            return [];
        }

        var nodes = new List<StoredNode>(nodeIds.Count);
        var refreshed = new Dictionary<ulong, CachedNode>(nodeIds.Count);
        var dropped = new List<string>();
        foreach (var nodeId in nodeIds)
        {
            var (entry, failure) = await CheckNodeAsync(nodeId, GetCached(nodeId), now, ct).ConfigureAwait(false);
            if (entry is not null)
            {
                nodes.Add(entry.Node);
                refreshed[nodeId] = entry;
            }
            else dropped.Add(failure ?? "unknown");
        }

        StoreRefreshedNodes(epoch, nodeIds, refreshed, dropped.Count == 0, now);
        ReportDroppedNodes(dropped, nodeIds.Count);
        return nodes;
    }

    private bool TryServeNodesFromCache(
        bool revalidate, DateTimeOffset now, out long epoch, out List<StoredNode> served)
    {
        lock (_cacheSync)
        {
            epoch = _writeEpoch;
            served = [];
            if (revalidate || _cachedIndex is not { } indexed || now - _indexVerifiedAt >= NodeRevalidationInterval)
                return false;

            served = new List<StoredNode>(indexed.Length);
            foreach (var id in indexed)
                if (_nodeCache.TryGetValue(id, out var hit)) served.Add(hit.Node);
            return true;
        }
    }

    private void StoreRefreshedNodes(
        long epoch, IReadOnlyCollection<ulong> nodeIds, Dictionary<ulong, CachedNode> refreshed, bool noneDropped,
        DateTimeOffset now)
    {
        lock (_cacheSync)
        {
            foreach (var id in nodeIds) _everHeld.Add(id);
            if (epoch == _writeEpoch)
            {
                _nodeCache.Clear();
                foreach (var (id, entry) in refreshed) _nodeCache[id] = entry;
                _cachedIndex = nodeIds.ToArray();
                _indexVerifiedAt = noneDropped ? now : DateTimeOffset.MinValue;
            }
            else
            {
                _indexVerifiedAt = DateTimeOffset.MinValue;
            }
        }
    }

    private CachedNode? GetCached(ulong nodeId)
    {
        lock (_cacheSync) return _nodeCache.GetValueOrDefault(nodeId);
    }

    private void ClearNodeCacheLocked()
    {
        _nodeCache.Clear();
        _cachedIndex = null;
        _indexVerifiedAt = DateTimeOffset.MinValue;
    }

    internal void ClearNodeCache()
    {
        lock (_cacheSync)
        {
            _writeEpoch++;
            ClearNodeCacheLocked();
        }
    }

    private async Task<(CachedNode? Entry, string? Failure)> CheckNodeAsync(
        ulong nodeId, CachedNode? cached, DateTimeOffset now, CancellationToken ct)
    {
        var meta = await Storage.GetMetadataAsync(NodeKeyFor(_instanceId, nodeId), ct).ConfigureAwait(false);
        if (meta is null) return (null, "with no stored record");

        var stamp = new NodeStamp(meta.SizeBytes, meta.UpdatedUtc);
        if (cached is { Stamp: { } known } && known == stamp) return (cached with { VerifiedAt = now }, null);

        var (node, failure) = await ReadNodeAsync(nodeId, ct).ConfigureAwait(false);
        return node is null ? (null, failure) : (new CachedNode(node, stamp, now), null);
    }

    private string? _lastDroppedNodesReport;

    private void ReportDroppedNodes(List<string> failures, int indexed)
    {
        var report = failures.Count == 0
            ? null
            : string.Join(", ", failures.GroupBy(f => f, StringComparer.Ordinal)
                .Select(group => $"{group.Count()} {group.Key}"));
        if (report == _lastDroppedNodesReport) return;
        _lastDroppedNodesReport = report;

        if (report is null)
        {
            LogAllNodesRead(_logger, _instanceId, indexed);
            return;
        }

        _logger.LogWarning(
            "[MatterFabricStore:{InstanceId}] {Dropped} of {Indexed} indexed node record(s) did not read and are "
            + "absent from every view of the fabric ({Report}).",
            _instanceId, failures.Count, indexed, report);
    }

    public async Task<StoredNode?> GetNodeAsync(ulong nodeId, CancellationToken ct = default)
        => (await LoadNodeAsync(nodeId, current: false, ct).ConfigureAwait(false))?.Node;

    public async Task<StoredNode?> GetCurrentNodeAsync(ulong nodeId, CancellationToken ct = default)
        => (await LoadNodeAsync(nodeId, current: true, ct).ConfigureAwait(false))?.Node;

    private async Task<CachedNode?> LoadNodeAsync(ulong nodeId, bool current, CancellationToken ct)
    {

        var now = _time.GetUtcNow();
        long epoch;
        CachedNode? cached;
        lock (_cacheSync)
        {
            epoch = _writeEpoch;
            cached = _nodeCache.GetValueOrDefault(nodeId);
            if (!current && cached is not null && now - cached.VerifiedAt < NodeRevalidationInterval) return cached;
        }

        var (entry, _) = await CheckNodeAsync(nodeId, cached, now, ct).ConfigureAwait(false);
        lock (_cacheSync)
        {
            if (entry is null)
            {
                _nodeCache.Remove(nodeId);
                _indexVerifiedAt = DateTimeOffset.MinValue;
            }
            else
            {
                _everHeld.Add(nodeId);
                if (epoch == _writeEpoch) _nodeCache[nodeId] = entry;
            }
        }
        return entry;
    }

    private bool WasHere(ulong nodeId)
    {
        lock (_cacheSync) return _everHeld.Contains(nodeId);
    }

    private const int MaxUpdateAttempts = 3;

    public async Task<StoredNode?> UpdateNodeAsync(
        ulong nodeId, Func<StoredNode, StoredNode?> update, StoredNode? createIfNeverHere = null,
        CancellationToken ct = default)
    {
        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; attempt < MaxUpdateAttempts; attempt++)
            {
                var (retry, node) = await TryUpdateNodeOnceAsync(nodeId, update, createIfNeverHere, ct).ConfigureAwait(false);
                if (!retry) return node;
            }
        }
        finally
        {
            _updateLock.Release();
        }

        throw new IOException($"Node {nodeId} kept changing in storage while it was being updated.");
    }

    private async Task<(bool Retry, StoredNode? Node)> TryUpdateNodeOnceAsync(
        ulong nodeId, Func<StoredNode, StoredNode?> update, StoredNode? createIfNeverHere, CancellationToken ct)
    {
        var knownBefore = WasHere(nodeId);
        var entry = await LoadNodeAsync(nodeId, current: true, ct).ConfigureAwait(false);
        if (entry is null)
            return (false, await CreateNodeAsync(update, createIfNeverHere, knownBefore, ct).ConfigureAwait(false));

        var merged = update(entry.Node);
        if (merged is null) return (false, null);

        var meta = await Storage.GetMetadataAsync(NodeKeyFor(_instanceId, nodeId), ct).ConfigureAwait(false);
        if (meta is null) return (false, null);
        if (entry.Stamp != new NodeStamp(meta.SizeBytes, meta.UpdatedUtc)) return (true, null);

        await SaveNodeAsync(merged, ct).ConfigureAwait(false);
        return (false, merged);
    }

    private async Task<StoredNode?> CreateNodeAsync(
        Func<StoredNode, StoredNode?> update, StoredNode? createIfNeverHere, bool knownBefore, CancellationToken ct)
    {
        if (createIfNeverHere is null || knownBefore) return null;
        var created = update(createIfNeverHere);
        if (created is null) return null;
        await SaveNodeAsync(created, ct).ConfigureAwait(false);
        return created;
    }

    private async Task<(StoredNode? Node, string? Failure)> ReadNodeAsync(ulong nodeId, CancellationToken ct)
    {
        var key = NodeKeyFor(_instanceId, nodeId);
        var bytes = await Storage.GetBytesAsync(key, ct).ConfigureAwait(false);
        if (bytes is null) return (null, "with no stored record");

        var dto = Deserialize(bytes, FabricStoreJson.Default.NodeDto);
        if (dto is null) return (null, "that did not deserialise");

        return (ToStoredNode(dto), null);
    }

    private static StoredNode ToStoredNode(NodeDto dto)
    {
        Guid? logicalDeviceId = dto.LogicalDeviceId == Guid.Empty ? null : dto.LogicalDeviceId;

        return new StoredNode(
            dto.Id,
            dto.NodeId,
            dto.Vendor,
            dto.Product,
            dto.DeviceType,
            logicalDeviceId,
            dto.CommissionedUtc,
            dto.UniqueId,
            dto.Label,
            dto.Endpoints?.Length > 0 ? dto.Endpoints : null,
            ToStoredInterviews(dto),
            dto.IsIcd,
            dto.KnownPartsList?.Length > 0 ? dto.KnownPartsList : null,
            dto.FoldedButtonEndpoints?.Length > 0 ? dto.FoldedButtonEndpoints.Order().ToArray() : null,
            dto.IcdFeatureMap,
            dto.IcdOperatingMode,
            dto.FirstUnresolvedAtUtc,
            ToStoredStructure(dto),
            dto.EndpointsPastWalkCeiling > 0 ? dto.EndpointsPastWalkCeiling : null,
            dto.FoldedSwitchEndpoints?.Length > 0 ? dto.FoldedSwitchEndpoints.Order().ToArray() : null,
            ToStoredCompositions(dto),
            dto.WalkComplete,
            dto.CompositionBuild,
            dto.Dials,
            dto.LastUsedDial);
    }

    private static StoredComposition[]? ToStoredCompositions(NodeDto dto)
    {
        if (dto.Compositions is { Length: > 0 } compositions)
            return compositions
                .Select(c => new StoredComposition(
                    c.Anchor,
                    c.Members.Select(m => new StoredComposedMember(m.EndpointId, m.Clusters, m.DeviceTypes, m.Label)).OrderBy(m => m.EndpointId).ToArray(),
                    c.Kind))
                .OrderBy(c => c.Anchor)
                .ToArray();

        return dto.MeasurementFold is { Members.Length: > 0 } legacy
            ? [new StoredComposition(
                legacy.Anchor,
                legacy.Members.Order()
                    .Select(m => new StoredComposedMember(
                        m, m == legacy.HumidityEndpoint ? [MatterClusterMapper.ClusterRelativeHumidityMeasurement] : []))
                    .ToArray())]
            : null;
    }

    private static StoredEndpointInterview[]? ToStoredInterviews(NodeDto dto)
    {
        if (dto.EndpointInterviews is not { Length: > 0 } interviews) return null;
        return interviews
            .Select(d => new StoredEndpointInterview(
                d.EndpointId,
                d.DeviceTypes ?? Array.Empty<uint>(),
                d.ServerList ?? Array.Empty<uint>(),
                d.BridgedName))
            .ToArray();
    }

    private static StoredEndpointStructure[]? ToStoredStructure(NodeDto dto)
    {
        if (dto.EndpointStructure is not { Length: > 0 } structure) return null;
        return structure
            .Select(d => new StoredEndpointStructure(
                d.EndpointId,
                d.DeviceTypes ?? Array.Empty<uint>(),
                d.ServerList ?? Array.Empty<uint>(),
                d.DescriptorRead,
                d.Outcome ?? MatterEndpointOutcomes.Unreadable,
                ToStoredManufacturerClusters(d.ManufacturerClusters),
                d.Parts))
            .ToArray();
    }

    private static StoredManufacturerCluster[]? ToStoredManufacturerClusters(ManufacturerClusterDto[]? clusters)
    {
        if (clusters is not { Length: > 0 }) return null;
        return clusters
            .Select(m => new StoredManufacturerCluster(
                m.ClusterId,
                m.AttributeIds ?? Array.Empty<uint>(),
                m.AcceptedCommandIds ?? Array.Empty<uint>(),
                m.GeneratedCommandIds ?? Array.Empty<uint>(),
                m.AttributeValuesJson))
            .ToArray();
    }

    private static NodeDto ToNodeDto(StoredNode node) => new(
        node.Id,
        node.NodeId,
        node.VendorId,
        node.ProductId,
        node.DeviceTypeId,
        node.CommissionedAtUtc,
        node.LogicalDeviceId ?? Guid.Empty,
        node.UniqueId,
        node.Label,
        node.Endpoints?.Length > 0 ? node.Endpoints : null,
        ToInterviewDtos(node),
        node.IsIcd,
        node.KnownPartsList?.Length > 0 ? node.KnownPartsList : null,
        node.FoldedButtonEndpoints?.Length > 0 ? node.FoldedButtonEndpoints.Order().ToArray() : null,
        node.IcdFeatureMap,
        node.IcdOperatingMode,
        node.FirstUnresolvedAtUtc,
        ToStructureDtos(node),
        node.EndpointsPastWalkCeiling > 0 ? node.EndpointsPastWalkCeiling : null,
        node.FoldedSwitchEndpoints?.Length > 0 ? node.FoldedSwitchEndpoints.Order().ToArray() : null,
        null,
        node.WalkComplete,
        node.Compositions is { Length: > 0 } compositions
            ? compositions
                .Select(c => new CompositionDto(
                    c.Anchor, c.Members.Select(m => new ComposedMemberDto(m.EndpointId, m.Clusters, m.DeviceTypes, m.Label)).ToArray(), c.Kind))
                .ToArray()
            : null,
        node.Compositions is { Length: > 0 } ? node.CompositionBuild : null,
        node.Dials,
        node.LastUsedDial);

    private static EndpointInterviewDto[]? ToInterviewDtos(StoredNode node)
    {
        if (node.EndpointInterviews is not { Length: > 0 } interviews) return null;
        return interviews
            .Select(i => new EndpointInterviewDto(
                i.EndpointId,
                i.DeviceTypes?.Length > 0 ? i.DeviceTypes : null,
                i.ServerList?.Length > 0 ? i.ServerList : null,
                i.BridgedName))
            .ToArray();
    }

    private static EndpointStructureDto[]? ToStructureDtos(StoredNode node)
    {
        if (node.EndpointStructure is not { Length: > 0 } structure) return null;
        return structure
            .Select(s => new EndpointStructureDto(
                s.EndpointId,
                s.DeviceTypes?.Length > 0 ? s.DeviceTypes : null,
                s.ServerList?.Length > 0 ? s.ServerList : null,
                s.DescriptorRead,
                s.Outcome,
                ToManufacturerClusterDtos(s.ManufacturerClusters),
                s.Parts))
            .ToArray();
    }

    private static ManufacturerClusterDto[]? ToManufacturerClusterDtos(StoredManufacturerCluster[]? clusters)
    {
        if (clusters is not { Length: > 0 }) return null;
        return clusters
            .Select(m => new ManufacturerClusterDto(
                m.ClusterId,
                m.AttributeIds?.Length > 0 ? m.AttributeIds : null,
                m.AcceptedCommandIds?.Length > 0 ? m.AcceptedCommandIds : null,
                m.GeneratedCommandIds?.Length > 0 ? m.GeneratedCommandIds : null,
                m.AttributeValuesJson))
            .ToArray();
    }

    public async Task SaveNodeAsync(StoredNode node, CancellationToken ct = default)
    {

        LogPersistingNode(_logger, _instanceId, node.NodeId);

        var dto = ToNodeDto(node);

        var key = NodeKeyFor(_instanceId, node.NodeId);
        var payload = Serialize(dto, FabricStoreJson.Default.NodeDto);
        lock (_cacheSync) _everHeld.Add(node.NodeId);
        try
        {
            await Storage.PutBytesAsync(key, payload, SensitiveOptions, ct).ConfigureAwait(false);

            await AddNodeIdToIndexAsync(node.NodeId, ct).ConfigureAwait(false);
        }
        catch
        {
            lock (_cacheSync)
            {
                _writeEpoch++;
                _nodeCache.Remove(node.NodeId);
                _indexVerifiedAt = DateTimeOffset.MinValue;
            }
            throw;
        }

        lock (_cacheSync)
        {
            _writeEpoch++;
            _nodeCache[node.NodeId] = new CachedNode(node, Stamp: null, _time.GetUtcNow());
            if (_cachedIndex is { } indexed && Array.IndexOf(indexed, node.NodeId) < 0)
                _cachedIndex = [.. indexed, node.NodeId];
        }
    }

    public async Task RemoveNodeAsync(ulong nodeId, CancellationToken ct = default)
    {
        var key = NodeKeyFor(_instanceId, nodeId);
        try
        {
            await Storage.DeleteAsync(key, ct).ConfigureAwait(false);
            await RemoveNodeIdFromIndexAsync(nodeId, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_cacheSync)
            {
                _writeEpoch++;
                _everHeld.Add(nodeId);
                _nodeCache.Remove(nodeId);
                if (_cachedIndex is { } indexed) _cachedIndex = indexed.Where(id => id != nodeId).ToArray();
            }
        }
    }

    private async Task AddNodeIdToIndexAsync(ulong nodeId, CancellationToken ct)
    {
        await _indexLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await GetNodeIdIndexAsync(ct).ConfigureAwait(false);
            var updated = new HashSet<ulong>(existing) { nodeId };
            var payload = Serialize(updated.ToArray(), FabricStoreJson.Default.UInt64Array);
            await Storage.PutBytesAsync(NodeIndexKeyFor(_instanceId), payload, options: null, ct).ConfigureAwait(false);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private async Task RemoveNodeIdFromIndexAsync(ulong nodeId, CancellationToken ct)
    {
        await _indexLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await GetNodeIdIndexAsync(ct).ConfigureAwait(false);
            var updated = existing.Where(id => id != nodeId).ToArray();
            var payload = Serialize(updated, FabricStoreJson.Default.UInt64Array);
            await Storage.PutBytesAsync(NodeIndexKeyFor(_instanceId), payload, options: null, ct).ConfigureAwait(false);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    internal async Task<IReadOnlyList<ulong>> GetNodeIdIndexAsync(CancellationToken ct)
    {
        var bytes = await Storage.GetBytesAsync(NodeIndexKeyFor(_instanceId), ct).ConfigureAwait(false);
        return DeserializeNodeIndex(bytes);
    }

    private ulong[] DeserializeNodeIndex(byte[]? bytes)
    {
        if (bytes is null)
        {
            LastNodeIndexWasReadable = true;
            return [];
        }

        try
        {
            var ids = JsonSerializer.Deserialize(bytes, FabricStoreJson.Default.UInt64Array);
            _nodeIndexUnreadableReported = false;
            LastNodeIndexWasReadable = true;
            return ids ?? [];
        }
        catch (JsonException ex)
        {
            if (!_nodeIndexUnreadableReported)
            {
                _nodeIndexUnreadableReported = true;
                _logger.LogWarning(ex,
                    "[MatterFabricStore:{InstanceId}] The node index did not read; every commissioned device "
                    + "reads as absent until the next successful write replaces it.", _instanceId);
            }
            LastNodeIndexWasReadable = false;
            return [];
        }
    }

    private bool _nodeIndexUnreadableReported;
    internal bool LastNodeIndexWasReadable { get; private set; } = true;

    private static byte[] Serialize<T>(T value, JsonTypeInfo<T> type)
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, type));

    private static T? Deserialize<T>(byte[] bytes, JsonTypeInfo<T> type)
    {
        try { return JsonSerializer.Deserialize(bytes, type); }
        catch (JsonException) { return default; }
    }

    private sealed record EndpointInterviewDto(
        ushort EndpointId, uint[]? DeviceTypes, uint[]? ServerList, string? BridgedName = null);

    private sealed record ManufacturerClusterDto(
        uint ClusterId,
        uint[]? AttributeIds,
        uint[]? AcceptedCommandIds,
        uint[]? GeneratedCommandIds,
        string? AttributeValuesJson = null);

    private sealed record EndpointStructureDto(
        ushort EndpointId,
        uint[]? DeviceTypes,
        uint[]? ServerList,
        bool DescriptorRead,
        string? Outcome,
        ManufacturerClusterDto[]? ManufacturerClusters = null,
        ushort[]? Parts = null);

    private sealed record FabricDto(
        Guid Id,
        string? Label,
        DateTimeOffset CreatedUtc,
        DateTimeOffset UsedUtc);

    private sealed record NodeDto(
        Guid Id,
        ulong NodeId,
        ushort Vendor,
        ushort Product,
        uint DeviceType,
        DateTimeOffset CommissionedUtc,
        Guid LogicalDeviceId,
        string? UniqueId = null,
        string? Label = null,
        ushort[]? Endpoints = null,
        EndpointInterviewDto[]? EndpointInterviews = null,
        bool IsIcd = false,
        ushort[]? KnownPartsList = null,
        ushort[]? FoldedButtonEndpoints = null,
        uint? IcdFeatureMap = null,
        byte? IcdOperatingMode = null,
        DateTimeOffset? FirstUnresolvedAtUtc = null,
        EndpointStructureDto[]? EndpointStructure = null,
        int? EndpointsPastWalkCeiling = null,
        ushort[]? FoldedSwitchEndpoints = null,
        MeasurementFoldDto? MeasurementFold = null,
        bool? WalkComplete = null,
        CompositionDto[]? Compositions = null,
        string? CompositionBuild = null,
        StoredDial[]? Dials = null,
        ushort? LastUsedDial = null);

    private sealed record MeasurementFoldDto(ushort Anchor, ushort[] Members, ushort HumidityEndpoint);

    private sealed record ComposedMemberDto(ushort EndpointId, uint[] Clusters, uint[]? DeviceTypes = null, string? Label = null);

    private sealed record CompositionDto(ushort Anchor, ComposedMemberDto[] Members, string? Kind = null);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(ulong[]))]
    [JsonSerializable(typeof(FabricDto))]
    [JsonSerializable(typeof(NodeDto))]
    private sealed partial class FabricStoreJson : JsonSerializerContext { }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterFabricStore:{InstanceId}] Persisting fabric record {FabricId}.")]
    private static partial void LogPersistingFabric(ILogger logger, Guid instanceId, Guid fabricId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterFabricStore:{InstanceId}] Persisting node record {NodeId}.")]
    private static partial void LogPersistingNode(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterFabricStore:{InstanceId}] All {Indexed} indexed node record(s) read again.")]
    private static partial void LogAllNodesRead(ILogger logger, Guid instanceId, int indexed);
}

internal static class MatterFabricLabels
{
    public const string Reeve = "Reeve";
}

public sealed record StoredFabric(
    Guid Id,
    string FabricLabel,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastUsedAtUtc);

public sealed record StoredEndpointInterview(
    ushort EndpointId,
    uint[] DeviceTypes,
    uint[] ServerList,
    string? BridgedName = null);

public static class MatterEndpointOutcomes
{
    public const string Root = "root";

    public const string Device = "device";

    public const string Utility = "utility";

    public const string Folded = "folded";

    public const string Channel = "channel";

    public const string Component = "component";

    public const string PowerSource = "power-source";

    public const string Unreadable = "unreadable";

    public const string NotRead = "not-read";
}

public sealed record StoredManufacturerCluster(
    uint ClusterId,
    uint[] AttributeIds,
    uint[] AcceptedCommandIds,
    uint[] GeneratedCommandIds,
    string? AttributeValuesJson = null);

public sealed record StoredEndpointStructure(
    ushort EndpointId,
    uint[] DeviceTypes,
    uint[] ServerList,
    bool DescriptorRead,
    string Outcome,
    StoredManufacturerCluster[]? ManufacturerClusters = null,
    [property: System.Text.Json.Serialization.JsonIgnore] ushort[]? Parts = null);

public sealed record StoredNode(
    Guid Id,
    ulong NodeId,
    ushort VendorId,
    ushort ProductId,
    uint DeviceTypeId,
    Guid? LogicalDeviceId,
    DateTimeOffset CommissionedAtUtc,
    string? UniqueId = null,
    string? Label = null,
    ushort[]? Endpoints = null,
    StoredEndpointInterview[]? EndpointInterviews = null,
    bool IsIcd = false,
    ushort[]? KnownPartsList = null,
    ushort[]? FoldedButtonEndpoints = null,
    uint? IcdFeatureMap = null,
    byte? IcdOperatingMode = null,
    DateTimeOffset? FirstUnresolvedAtUtc = null,
    StoredEndpointStructure[]? EndpointStructure = null,
    int? EndpointsPastWalkCeiling = null,
    ushort[]? FoldedSwitchEndpoints = null,
    StoredComposition[]? Compositions = null,
    bool? WalkComplete = null,
    string? CompositionBuild = null,
    StoredDial[]? Dials = null,
    ushort? LastUsedDial = null);

public sealed record StoredDial(ushort Push, ushort Clockwise, ushort CounterClockwise);

public sealed record StoredComposedMember(
    ushort EndpointId, uint[] Clusters, uint[]? DeviceTypes = null, string? Label = null);

public sealed record StoredComposition(ushort Anchor, StoredComposedMember[] Members, string? Kind = null);
