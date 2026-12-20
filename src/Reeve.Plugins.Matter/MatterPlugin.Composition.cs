using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, StoredComposition[]> _compositions = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _compositionVerifiedAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _compositionRetryAt = new();

    private static readonly TimeSpan CompositionStoreRetryAfter = TimeSpan.FromSeconds(30);

    private async Task CommitCompositionsAsync(
        StoredNode node, IReadOnlyList<StoredComposition> compositions, CancellationToken ct)
    {
        var fold = compositions.Count > 0 ? compositions.OrderBy(c => c.Anchor).ToArray() : null;
        try
        {
            await _fabricStore.UpdateNodeAsync(
                node.NodeId,
                stored => SameCompositions(stored.Compositions, fold) ? null : stored with { Compositions = fold },
                createIfNeverHere: node, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the composed devices of node {NodeId}.", _instanceId, node.NodeId);
        }

        if (fold is null) _compositions.TryRemove(node.NodeId, out _);
        else _compositions[node.NodeId] = fold;
        _compositionVerifiedAt[node.NodeId] = _timeProvider.GetUtcNow();
    }

    private static bool SameCompositions(StoredComposition[]? a, StoredComposition[]? b) =>
        (a ?? []).Length == (b ?? []).Length
        && (a ?? []).Zip(b ?? []).All(pair => pair.First.Anchor == pair.Second.Anchor
            && pair.First.Members.Length == pair.Second.Members.Length
            && pair.First.Members.Zip(pair.Second.Members).All(m =>
                m.First.EndpointId == m.Second.EndpointId && m.First.Clusters.SequenceEqual(m.Second.Clusters)));

    private void SyncStoredCompositions(StoredNode current)
    {
        if (current.Compositions is { Length: > 0 } stored) _compositions[current.NodeId] = stored;
        else _compositions.TryRemove(current.NodeId, out _);
        _compositionVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private StoredComposition[] KnownCompositions(StoredNode node) =>
        _compositions.TryGetValue(node.NodeId, out var live) ? live
        : _compositionVerifiedAt.ContainsKey(node.NodeId) ? [] : node.Compositions ?? [];

    private Task<bool> EnsureCompositionLoadedAsync(ulong nodeId, CancellationToken ct, bool current = false) =>
        EnsureStoredFoldAsync(nodeId, current, _compositionVerifiedAt, _compositionRetryAt,
            CompositionStoreRetryAfter, SyncStoredCompositions, "composed devices", ct);

    private StoredComposition? CompositionAnchoredAt(ulong nodeId, ushort endpointId) =>
        _compositions.TryGetValue(nodeId, out var all) ? all.FirstOrDefault(c => c.Anchor == endpointId) : null;

    private async Task<IReadOnlyList<string>?> ComposedTargetsAsync(MatterClusterSubscribeEvent evt, CancellationToken ct)
    {
        if (evt.EndpointId == RootEndpointId) return null;
        if (!await EnsureCompositionLoadedAsync(evt.NodeId, ct).ConfigureAwait(false)) return null;
        if (!_compositions.TryGetValue(evt.NodeId, out var all)) return null;

        var holder = all.FirstOrDefault(c =>
            c.Members.Any(m => m.EndpointId == evt.EndpointId && m.Clusters.Contains(evt.ClusterId)));
        if (holder is not null) return [DeviceSourceId(evt.NodeId, holder.Anchor)];
        return MatterComposition.RetiredEndpoints(all).Contains(evt.EndpointId) ? [] : null;
    }

    private IReadOnlyList<string>? RetiredEndpointDevices(ulong nodeId, ushort endpointId)
    {
        if (!_compositions.TryGetValue(nodeId, out var all)
            || !MatterComposition.RetiredEndpoints(all).Contains(endpointId))
            return null;
        return all.Where(c => c.Members.Any(m => m.EndpointId == endpointId))
            .Select(c => DeviceSourceId(nodeId, c.Anchor)).ToList();
    }

    private IReadOnlyDictionary<uint, string> WithComposedClusters(
        ulong nodeId, ushort endpointId, IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!_compositions.TryGetValue(nodeId, out var all)) return snapshot;
        var moved = MatterComposition.ReadingsMovedElsewhere(all, endpointId);
        var merged = snapshot.Where(c => !moved.Contains(c.Key)).ToDictionary();
        if (CompositionAnchoredAt(nodeId, endpointId) is { } composition)
            foreach (var cluster in composition.Members.SelectMany(m => m.Clusters)) merged.TryAdd(cluster, "{}");
        return merged;
    }

    private TypedDiscoveredDevice WithMemberReplacements(TypedDiscoveredDevice discovered)
    {
        if (!TryParseDeviceAddress(discovered.SourceId, out var nodeId, out var endpointId)
            || !_compositions.TryGetValue(nodeId, out var all)
            || CompositionAnchoredAt(nodeId, endpointId) is not { } composition)
            return discovered;

        var retiredEndpoints = MatterComposition.RetiredEndpoints(all);
        var retired = composition.Members.Where(m => retiredEndpoints.Contains(m.EndpointId)).Select(m =>
            new SourceChannelReplacement(
                DeviceSourceId(nodeId, m.EndpointId), OldChannelSourceId: null, discovered.SourceId, PreCompositionChannelNumber));
        return discovered with { Replacements = (discovered.Replacements ?? []).Concat(retired).Distinct().ToList() };
    }

    private const int PreCompositionChannelNumber = 1;

    private bool InterviewsCompose(StoredNode node, StoredEndpointInterview[] appInterviews)
    {
        if (KnownCompositions(node).Length > 0) return false;
        if (appInterviews.Any(iv => IsBridged(iv) || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator)))
            return false;

        var endpoints = appInterviews.Select(iv =>
        {
            var sourceId = DeviceSourceId(node.NodeId, iv.EndpointId);
            var snapshot = _stateAccumulator.Snapshot(sourceId);
            IReadOnlyDictionary<uint, string> clusters = snapshot;
            IReadOnlyDictionary<uint, string> readings = snapshot
                .Where(c => iv.ServerList.Contains(c.Key) || iv.ServerList.Length == 0).ToDictionary();
            Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> map = input => iv.DeviceTypes.Length > 0
                ? MatterClusterMapper.Map(sourceId, "-", input, iv.DeviceTypes)
                : MatterClusterMapper.Map(sourceId, "-", input, node.DeviceTypeId);
            return new ComposableEndpoint(
                iv.EndpointId,
                map(clusters) is DiscoveredSensorDevice && !iv.ServerList.Any(MatterClusterClassification.IsManufacturerCluster),
                clusters, readings, map);
        }).ToList();
        return MatterComposition.Decide(endpoints).Count > 0;
    }

    private static bool IsMeasurementEndpoint(WalkedEndpoint endpoint) =>
        endpoint.Discovered is DiscoveredSensorDevice
        && !endpoint.Advertised.Any(MatterClusterClassification.IsManufacturerCluster);

    private static ComposableEndpoint Composable(WalkedEndpoint endpoint, IReadOnlyList<uint> readingClusters) =>
        new(endpoint.Id,
            IsMeasurementEndpoint(endpoint),
            endpoint.Attributes,
            readingClusters.ToDictionary(id => id, id => endpoint.Attributes.GetValueOrDefault(id, "{}")),
            input => MapEndpoint(endpoint.SourceId, endpoint.FriendlyName, input, endpoint.AllDeviceTypes, endpoint.DeviceTypeId));

    private static IReadOnlyList<uint> ReadingClustersOf(WalkedEndpoint endpoint) =>
        (endpoint.AdvertisedSet is { } advertised
            ? MatterClusterMapper.MappedClusterIds.Where(advertised.Contains)
            : endpoint.Attributes.Keys)
        .Where(MatterComposition.IsReadingCluster)
        .ToList();

    private IReadOnlyList<StoredComposition> KeepPreviousCompositions(
        StoredNode node, StoredComposition[] previous, IReadOnlyList<WalkedEndpoint> held,
        IReadOnlyList<ushort> partsList, HashSet<ushort> noVerdict)
    {
        bool Holds(ushort ep, Func<WalkedEndpoint, bool> still) =>
            partsList.Contains(ep) && (held.Any(h => h.Id == ep && still(h)) || noVerdict.Contains(ep));
        var trimmed = previous
            .Where(c => Holds(c.Anchor, _ => true))
            .Select(c => c with { Members = c.Members.Where(m => Holds(m.EndpointId, IsMeasurementEndpoint)).ToArray() })
            .ToList();
        var memberIds = trimmed.SelectMany(c => c.Members.Select(m => m.EndpointId)).ToHashSet();
        var kept = trimmed.Where(c => c.Members.Length > 0 || memberIds.Contains(c.Anchor)).ToList();
        if (previous.Length > 0)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Partial interview for node {NodeId}: {Count} endpoint(s) gave no verdict, so "
                + "its composed devices are kept as the last complete walk left them.",
                _instanceId, node.NodeId, noVerdict.Count);
        }

        return kept;
    }

    private IReadOnlyList<StoredComposition> DecideGroup(StoredNode node, IEnumerable<WalkedEndpoint> group)
    {
        try
        {
            return MatterComposition.Decide(group.Select(h => Composable(h, ReadingClustersOf(h))).ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not compose the endpoints of node {NodeId}; they stay separate devices.",
                _instanceId, node.NodeId);
            return [];
        }
    }

    private async Task<IReadOnlyList<StoredComposition>> PublishHeldEndpointsAsync(
        StoredNode node, IReadOnlyList<WalkedEndpoint> held, Func<ushort, ushort> groupOf,
        HashSet<ushort> noVerdict, IReadOnlyList<ushort> partsList, List<string> batteryTargets, CancellationToken ct)
    {
        var previous = KnownCompositions(node);
        var unfinished = noVerdict.Select(groupOf).ToHashSet();
        var decided = held.Where(h => !unfinished.Contains(groupOf(h.Id)))
            .GroupBy(h => groupOf(h.Id))
            .SelectMany(g => DecideGroup(node, g));
        var kept = unfinished.Count == 0
            ? []
            : KeepPreviousCompositions(
                node, previous.Where(c => unfinished.Contains(groupOf(c.Anchor))).ToArray(), held, partsList, noVerdict);
        var compositions = decided.Concat(kept).OrderBy(c => c.Anchor).ToList();

        if (compositions.Count > 0 || previous.Length > 0) await CommitCompositionsAsync(node, compositions, ct);

        var retired = MatterComposition.RetiredEndpoints(compositions);
        foreach (var endpoint in held.Where(h => !retired.Contains(h.Id)))
        {
            var composition = compositions.FirstOrDefault(c => c.Anchor == endpoint.Id);
            var discovered = composition is null
                ? endpoint.Discovered
                : ComposedDiscovery(endpoint, compositions, composition, held, batteryTargets);
            await PublishHeldEndpointAsync(node, endpoint, discovered, ct);
            if (composition is not null && _logger.IsEnabled(LogLevel.Information))
                LogDeviceComposed(
                    _logger, _instanceId, node.NodeId, endpoint.SourceId,
                    string.Join(",", composition.Members.Select(m => m.EndpointId)));
        }

        foreach (var member in held.Where(h => retired.Contains(h.Id))) ForgetMemberSource(member.SourceId, batteryTargets);
        return compositions;
    }

    private TypedDiscoveredDevice ComposedDiscovery(
        WalkedEndpoint anchor, IReadOnlyList<StoredComposition> compositions, StoredComposition composition,
        IReadOnlyList<WalkedEndpoint> held, List<string> batteryTargets)
    {
        var input = new Dictionary<uint, string>(anchor.Attributes);
        foreach (var moved in MatterComposition.ReadingsMovedElsewhere(compositions, anchor.Id))
        {
            input.Remove(moved);
            _stateAccumulator.EvictCluster(anchor.SourceId, moved);
        }

        var retired = MatterComposition.RetiredEndpoints(compositions);
        foreach (var member in composition.Members)
        {
            var source = held.FirstOrDefault(h => h.Id == member.EndpointId);
            foreach (var cluster in member.Clusters)
            {
                var json = source?.Attributes.GetValueOrDefault(cluster);
                if (!input.TryAdd(cluster, json ?? "{}")) continue;
                if (json is not null) _stateAccumulator.SeedCluster(anchor.SourceId, cluster, json);
            }

            if (source is null || !retired.Contains(source.Id) || !batteryTargets.Remove(source.SourceId)
                || batteryTargets.Contains(anchor.SourceId)) continue;
            batteryTargets.Add(anchor.SourceId);
            if (source.Attributes.GetValueOrDefault(MatterClusterMapper.ClusterPowerSource) is not { } powerSource) continue;
            if (input.TryAdd(MatterClusterMapper.ClusterPowerSource, powerSource))
                _stateAccumulator.SeedCluster(anchor.SourceId, MatterClusterMapper.ClusterPowerSource, powerSource);
        }

        return MapEndpoint(anchor.SourceId, anchor.FriendlyName, input, anchor.AllDeviceTypes, anchor.DeviceTypeId);
    }

    private async Task PublishHeldEndpointAsync(
        StoredNode node, WalkedEndpoint endpoint, TypedDiscoveredDevice discovered, CancellationToken ct)
    {
        await PublishDiscoveredAsync(discovered, ct);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogEndpointDiscovered(_logger, _instanceId, node.NodeId, endpoint.Id, discovered.GetType().Name, discovered.SourceId);
        }
    }

    private void ForgetMemberSource(string sourceId, List<string> batteryTargets)
    {
        batteryTargets.Remove(sourceId);
        _stateAccumulator.Remove(sourceId);
        _lastEmitted.TryRemove(sourceId, out _);
        _deviceFriendlyNames.TryRemove(sourceId, out _);
        _deviceTypeIds.TryRemove(sourceId, out _);
        _knownClassifiedSources.TryRemove(sourceId, out _);
        _lastPublishedBase.TryRemove(sourceId, out _);
        _publishedVendorSignature.TryRemove(sourceId, out _);
        _vendorDecorationIssues.TryRemove(sourceId, out _);
        ForgetRoomPublication(sourceId);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Composed device: node {NodeId} → {SourceId}, absorbing endpoint(s) [{Endpoints}].")]
    private static partial void LogDeviceComposed(ILogger logger, Guid instanceId, ulong nodeId, string sourceId, string endpoints);
}
