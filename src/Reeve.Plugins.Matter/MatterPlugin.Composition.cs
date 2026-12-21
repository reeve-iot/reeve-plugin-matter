using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, StoredComposition[]> _compositions = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _compositionVerifiedAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _compositionRetryAt = new();

    private static readonly TimeSpan CompositionStoreRetryAfter = TimeSpan.FromSeconds(30);

    internal static readonly string RunningBuild =
        typeof(MatterPlugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(MatterPlugin).Assembly.GetName().Version?.ToString() ?? "unknown";

    private readonly ConcurrentDictionary<ulong, string?> _compositionBuilds = new();

    private async Task CommitCompositionsAsync(
        StoredNode node, IReadOnlyList<StoredComposition> compositions, CancellationToken ct)
    {
        var fold = compositions.Count > 0 ? compositions.OrderBy(c => c.Anchor).ToArray() : null;
        string? build = null;
        try
        {
            await _fabricStore.UpdateNodeAsync(
                node.NodeId,
                stored =>
                {
                    build = fold is null ? null : stored.CompositionBuild;
                    return SameCompositions(stored.Compositions, fold) && stored.CompositionBuild == build
                        ? null
                        : stored with { Compositions = fold, CompositionBuild = build };
                },
                createIfNeverHere: node, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the composed devices of node {NodeId}.", _instanceId, node.NodeId);
        }

        if (fold is null) _compositions.TryRemove(node.NodeId, out _);
        else _compositions[node.NodeId] = fold;
        _compositionBuilds[node.NodeId] = build;
        _compositionVerifiedAt[node.NodeId] = _timeProvider.GetUtcNow();
    }

    private static bool SameCompositions(StoredComposition[]? a, StoredComposition[]? b) =>
        (a ?? []).Length == (b ?? []).Length
        && (a ?? []).Zip(b ?? []).All(pair => pair.First.Anchor == pair.Second.Anchor
            && pair.First.Members.Length == pair.Second.Members.Length
            && pair.First.Members.Zip(pair.Second.Members).All(m =>
                m.First.EndpointId == m.Second.EndpointId && m.First.Clusters.SequenceEqual(m.Second.Clusters)
                && (m.First.DeviceTypes ?? []).SequenceEqual(m.Second.DeviceTypes ?? [])
                && m.First.Label == m.Second.Label)
            && pair.First.Kind == pair.Second.Kind);

    private void SyncStoredCompositions(StoredNode current)
    {
        if (current.Compositions is { Length: > 0 } stored) _compositions[current.NodeId] = stored;
        else _compositions.TryRemove(current.NodeId, out _);
        _compositionBuilds[current.NodeId] = current.CompositionBuild;
        _compositionVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private string? KnownCompositionBuild(StoredNode node) =>
        _compositionBuilds.TryGetValue(node.NodeId, out var live) ? live
        : _compositionVerifiedAt.ContainsKey(node.NodeId) ? null : node.CompositionBuild;

    private StoredComposition[] KnownCompositions(StoredNode node) =>
        _compositions.TryGetValue(node.NodeId, out var live) ? live
        : _compositionVerifiedAt.ContainsKey(node.NodeId) ? [] : node.Compositions ?? [];

    private Task<bool> EnsureCompositionLoadedAsync(ulong nodeId, CancellationToken ct, bool current = false) =>
        EnsureStoredFoldAsync(nodeId, current, _compositionVerifiedAt, _compositionRetryAt,
            CompositionStoreRetryAfter, SyncStoredCompositions, "composed devices", ct);

    private StoredComposition? CompositionAnchoredAt(ulong nodeId, ushort endpointId) =>
        _compositions.TryGetValue(nodeId, out var all) ? all.FirstOrDefault(c => c.Anchor == endpointId) : null;

    private bool IsComposedAnchor(string sourceId) =>
        TryParseDeviceAddress(sourceId, out var nodeId, out var endpointId) && CompositionAnchoredAt(nodeId, endpointId) is not null;

    private IReadOnlyList<string> DevicesShowing(ulong nodeId, string updatedSource, uint clusterId)
    {
        if (!_compositions.TryGetValue(nodeId, out var all)
            || !TryParseDeviceAddress(updatedSource, out _, out var endpointId))
            return [updatedSource];

        return MatterComposition.DeviceShowing(all, endpointId, clusterId) is { } device ? [DeviceSourceId(nodeId, device)] : [];
    }

    private IReadOnlyList<string>? RetiredEndpointDevices(ulong nodeId, ushort endpointId)
    {
        if (!_compositions.TryGetValue(nodeId, out var all)
            || !MatterComposition.RetiredEndpoints(all).Contains(endpointId))
            return null;
        return all.Where(c => c.Members.Any(m => m.EndpointId == endpointId))
            .Select(c => DeviceSourceId(nodeId, c.Anchor)).ToList();
    }

    private long ComposedStateVersion(string sourceId)
    {
        var own = _stateAccumulator.VersionOf(sourceId);
        return TryParseDeviceAddress(sourceId, out var nodeId, out var endpointId)
            && CompositionAnchoredAt(nodeId, endpointId) is { } composition
                ? composition.Members.Select(m => _stateAccumulator.VersionOf(DeviceSourceId(nodeId, m.EndpointId))).Append(own).Max()
                : own;
    }

    private IReadOnlyDictionary<uint, string> OwnReadings(
        ulong nodeId, ushort endpointId, IReadOnlyDictionary<uint, string> snapshot) =>
        _compositions.TryGetValue(nodeId, out var all) ? MatterComposition.OwnReadings(all, endpointId, snapshot) : snapshot;

    private IEnumerable<ComposedMember> MembersOf(ulong nodeId, StoredComposition? composition) =>
        (composition?.Members ?? []).Select(m =>
        {
            var snapshot = _stateAccumulator.Snapshot(DeviceSourceId(nodeId, m.EndpointId));
            return new ComposedMember(
                m.EndpointId, m.Clusters.Where(snapshot.ContainsKey).ToDictionary(c => c, c => snapshot[c]));
        });

    private CanonicalDevice? TranslateState(
        Guid deviceId, string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> snapshot, bool online,
        uint deviceTypeId)
    {
        if (!TryParseDeviceAddress(sourceId, out var nodeId, out var endpointId))
            return MatterStateTranslator.Translate(deviceId, sourceId, friendlyName, snapshot, online, DateTimeOffset.UtcNow, deviceTypeId);

        var composition = CompositionAnchoredAt(nodeId, endpointId);
        if (composition is not null && MatterAbsorption.IsChannelComposition(composition)
            && MatterClusterMapper.ApplianceClassToken(deviceTypeId) is { } classToken)
        {
            return new ApplianceDevice(deviceId, sourceId, friendlyName, online, DateTimeOffset.UtcNow,
                DeviceClass: classToken,
                IsOn: MatterStrips.ReadOn(snapshot),
                UnmappedProperties: WithMemberUnmapped(
                    MatterStateTranslator.Translate(
                        deviceId, sourceId, friendlyName, snapshot, online, DateTimeOffset.UtcNow, deviceTypeId)?.UnmappedProperties,
                    MemberUnmappedState(deviceId, friendlyName, online, nodeId, composition)))
            {
                Channels = MatterApplianceChannelView.State(ChannelSourcesOf(nodeId, composition, served: true)),
            };
        }

        if (composition is not null && MatterAbsorption.IsMemberComposition(composition))
            return ComposedMemberState(deviceId, sourceId, friendlyName, snapshot, online, deviceTypeId, nodeId, composition);

        var memberTypes = (composition?.Members ?? []).ToDictionary(m => m.EndpointId, m => m.DeviceTypes ?? []);
        CanonicalDevice? Map(ushort endpoint, IReadOnlyDictionary<uint, string> clusters) =>
            MatterStateTranslator.Translate(
                deviceId, sourceId, friendlyName, clusters, online, DateTimeOffset.UtcNow,
                endpoint == endpointId ? deviceTypeId : ClassifiedMemberType(memberTypes[endpoint]));
        return MatterComposition.Project(
            Map, MergeSensors, device => device is SensorDevice, endpointId, OwnReadings(nodeId, endpointId, snapshot), MembersOf(nodeId, composition));
    }

    private static CanonicalDevice? MergeSensors(CanonicalDevice first, CanonicalDevice second) =>
        first is SensorDevice a && second is SensorDevice b ? MatterDeviceFields.Merge(a, b) : null;

    private static TypedDiscoveredDevice? MergeDiscoveredSensors(TypedDiscoveredDevice first, TypedDiscoveredDevice second) =>
        first is DiscoveredSensorDevice a && second is DiscoveredSensorDevice b ? MatterDeviceFields.Merge(a, b) : null;

    private static uint ClassifiedMemberType(IReadOnlyList<uint> deviceTypes) =>
        deviceTypes.Count > 0 ? ClassifiedDeviceTypeId(deviceTypes, deviceTypes[0]) : 0u;

    private TypedDiscoveredDevice ProjectComposedDiscovery(
        ulong nodeId, string sourceId, string friendlyName, IReadOnlyList<uint> deviceTypes, uint deviceTypeId,
        IReadOnlyDictionary<uint, string> snapshot, StoredComposition? composition)
    {
        if (composition is not null && MatterAbsorption.IsChannelComposition(composition)
            && MatterClusterMapper.ApplianceClassToken(deviceTypeId) is { } classToken)
        {
            return new DiscoveredApplianceDevice(sourceId, friendlyName, null,
                DeviceClass: new DiscoveredEnumFeature("device_class", "Device Class", false, [classToken]),
                IsOn: snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff)
                    ? new DiscoveredToggleFeature(MatterClusterMapper.OnOffFeatureId, MatterClusterMapper.OnOffLabel, true)
                    : null,
                UnmappedProperties: WithMemberUnmapped(
                    MapEndpoint(sourceId, friendlyName, snapshot, deviceTypes, deviceTypeId).UnmappedProperties,
                    MemberUnmappedDiscovery(nodeId, friendlyName, composition)))
            {
                Channels = MatterApplianceChannelView.Channels(ChannelSourcesOf(nodeId, composition, served: false)),
            };
        }

        if (composition is not null && MatterAbsorption.IsMemberComposition(composition))
        {
            var flat = MergedWithMembers(nodeId, composition, snapshot, served: false);
            var host = MapEndpoint(sourceId, friendlyName, flat, deviceTypes, deviceTypeId);
            return host with
            {
                UnmappedProperties = WithMemberUnmapped(host.UnmappedProperties, MemberUnmappedDiscovery(nodeId, friendlyName, composition)),
            };
        }

        var anchor = composition?.Anchor ?? (TryParseDeviceAddress(sourceId, out _, out var endpointId) ? endpointId : RootEndpointId);
        var memberTypes = (composition?.Members ?? []).ToDictionary(m => m.EndpointId, m => m.DeviceTypes ?? []);
        TypedDiscoveredDevice? Map(ushort endpoint, IReadOnlyDictionary<uint, string> clusters) =>
            endpoint == anchor
                ? MapEndpoint(sourceId, friendlyName, clusters, deviceTypes, deviceTypeId)
                : MapEndpoint(sourceId, friendlyName, clusters, memberTypes[endpoint], 0);
        var members = (composition?.Members ?? []).Select(m =>
        {
            var held = _stateAccumulator.Snapshot(DeviceSourceId(nodeId, m.EndpointId));
            return new ComposedMember(m.EndpointId, m.Clusters.ToDictionary(c => c, c => held.GetValueOrDefault(c) ?? "{}"));
        });
        return MatterComposition.Project(
            Map, MergeDiscoveredSensors, device => device is DiscoveredSensorDevice, anchor, OwnReadings(nodeId, anchor, snapshot), members)!;
    }

    private IReadOnlyList<ApplianceChannelSource> ChannelSourcesOf(ulong nodeId, StoredComposition composition, bool served) =>
        composition.Members.Select(m =>
        {
            var held = _stateAccumulator.Snapshot(DeviceSourceId(nodeId, m.EndpointId));
            return new ApplianceChannelSource(
                m.EndpointId, m.Label,
                m.Clusters.Where(c => served ? held.ContainsKey(c) : true).ToDictionary(c => c, c => held.GetValueOrDefault(c) ?? "{}"));
        }).ToList();

    private TypedDiscoveredDevice WithMemberReplacements(TypedDiscoveredDevice discovered)
    {
        if (!TryParseDeviceAddress(discovered.SourceId, out var nodeId, out var endpointId)
            || !_compositions.TryGetValue(nodeId, out var all)
            || CompositionAnchoredAt(nodeId, endpointId) is not { } composition)
            return discovered;

        var retiredEndpoints = MatterComposition.RetiredEndpoints(all);
        var asChannels = MatterAbsorption.IsChannelComposition(composition);
        var strip = asChannels && _stripEndpoints.TryGetValue(nodeId, out var folded) ? folded : [];
        var stripSource = strip.Length > 0 ? DeviceSourceId(nodeId, strip.Min()) : null;
        var retired = composition.Members.Where(m => retiredEndpoints.Contains(m.EndpointId)).Select(m =>
            asChannels
                ? new SourceChannelReplacement(
                    strip.Contains(m.EndpointId) ? stripSource! : DeviceSourceId(nodeId, m.EndpointId),
                    OldChannelSourceId: null, discovered.SourceId, m.EndpointId)
                { OldChannelNumber = strip.Contains(m.EndpointId) ? m.EndpointId : PreCompositionChannelNumber }
                : new SourceChannelReplacement(
                    DeviceSourceId(nodeId, m.EndpointId), OldChannelSourceId: null, discovered.SourceId, PreCompositionChannelNumber));
        return discovered with { Replacements = (discovered.Replacements ?? []).Concat(retired).Distinct().ToList() };
    }

    private const int PreCompositionChannelNumber = 1;

    private bool StructureComposesChannels(StoredNode node)
    {
        if (node.EndpointsPastWalkCeiling > 0) return false;
        var rows = node.EndpointStructure ?? [];
        if (rows.Any(r => r.Outcome == MatterEndpointOutcomes.NotRead)) return false;
        var candidates = rows
            .Select(r => ChannelCandidate.Of(r.EndpointId, r.DeviceTypes, r.ServerList, r.Parts))
            .Append(ChannelCandidate.Of(RootEndpointId, [], [], node.KnownPartsList ?? rows.Select(r => r.EndpointId).ToArray()))
            .ToList();
        if (!candidates.Any(c => MatterAbsorption.IsHostType(c.DeviceTypes)) || !candidates.Any(c => !MatterAbsorption.IsHostType(c.DeviceTypes) && MatterAbsorption.Participates(c)))
            return false;
        if (rows.Any(r => r.EndpointId != RootEndpointId && r.DescriptorRead && r.Parts is null)) return true;
        var known = KnownCompositions(node).Where(MatterAbsorption.IsAbsorbed).OrderBy(c => c.Anchor).ThenBy(c => c.Kind, StringComparer.Ordinal).ToList();
        var decided = MatterAbsorption.Decide(candidates);
        return decided.Count != known.Count
            || decided.Zip(known).Any(p => p.First.Anchor != p.Second.Anchor || p.First.Kind != p.Second.Kind
                || !p.First.Members.Select(m => m.EndpointId).SequenceEqual(p.Second.Members.Select(m => m.EndpointId)));
    }

    private bool InterviewsCompose(StoredNode node, StoredEndpointInterview[] appInterviews)
    {
        if (StructureComposesChannels(node)) return true;
        if (KnownCompositions(node).Length > 0) return KnownCompositionBuild(node) != RunningBuild;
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
            Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> mapWithoutContext = input =>
                MatterClusterMapper.Map(sourceId, "-", input, 0u);
            return new ComposableEndpoint(
                iv.EndpointId,
                map(clusters) is DiscoveredSensorDevice && !iv.ServerList.Any(MatterClusterClassification.IsManufacturerCluster),
                clusters, readings, map, mapWithoutContext, iv.DeviceTypes,
                iv.ServerList.Length > 0 ? iv.ServerList.ToHashSet() : null);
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
            input => MapEndpoint(endpoint.SourceId, endpoint.FriendlyName, input, endpoint.AllDeviceTypes, endpoint.DeviceTypeId),
            input => MapEndpoint(endpoint.SourceId, endpoint.FriendlyName, input, [], 0),
            endpoint.AllDeviceTypes.Count > 0 ? endpoint.AllDeviceTypes : [endpoint.DeviceTypeId],
            endpoint.AdvertisedSet);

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

    private async Task<(IReadOnlyList<StoredComposition> Compositions, bool StampsRunningBuild)> PublishHeldEndpointsAsync(
        StoredNode node, IReadOnlyList<WalkedEndpoint> held, Func<ushort, ushort> groupOf, bool groupingKnown,
        HashSet<ushort> noVerdict, IReadOnlyList<ushort> partsList, IReadOnlyList<StoredComposition> channelCompositions,
        CancellationToken ct)
    {
        var previous = KnownCompositions(node).Where(c => !MatterAbsorption.IsAbsorbed(c)).ToArray();
        var channelEndpoints = channelCompositions.SelectMany(c => c.Members.Select(m => m.EndpointId).Append(c.Anchor)).ToHashSet();
        var readingHeld = held.Where(h => !channelEndpoints.Contains(h.Id)).ToList();
        var unfinished = noVerdict.Select(groupOf).ToHashSet();
        bool Unfinished(ushort endpoint) => !groupingKnown || unfinished.Contains(groupOf(endpoint));
        var decided = readingHeld.Where(h => !Unfinished(h.Id))
            .GroupBy(h => groupOf(h.Id))
            .SelectMany(g => DecideGroup(node, g));
        var kept = groupingKnown && unfinished.Count == 0
            ? []
            : KeepPreviousCompositions(node, previous.Where(c => Unfinished(c.Anchor)).ToArray(), readingHeld, partsList, noVerdict);
        var compositions = decided.Concat(kept).Concat(channelCompositions).OrderBy(c => c.Anchor).ToList();

        if (compositions.Count > 0 || KnownCompositions(node).Length > 0) await CommitCompositionsAsync(node, compositions, ct);
        var stamps = compositions.Count > 0
            && ((groupingKnown && unfinished.Count == 0) || kept.Count == 0 || KnownCompositionBuild(node) == RunningBuild);

        var retired = MatterComposition.RetiredEndpoints(compositions);
        foreach (var endpoint in held.Where(h => !retired.Contains(h.Id)))
        {
            var composition = compositions.FirstOrDefault(c => c.Anchor == endpoint.Id);
            var discovered = composition is null
                ? endpoint.Discovered
                : ComposedDiscovery(node, endpoint, composition);
            await PublishHeldEndpointAsync(node, endpoint, discovered, ct);
            if (composition is not null && _logger.IsEnabled(LogLevel.Information))
                LogDeviceComposed(
                    _logger, _instanceId, node.NodeId, endpoint.SourceId,
                    string.Join(",", composition.Members.Select(m => m.EndpointId)));
        }

        foreach (var member in held.Where(h => retired.Contains(h.Id))) ForgetMemberSource(member.SourceId);
        return (compositions, stamps);
    }

    private TypedDiscoveredDevice ComposedDiscovery(
        StoredNode node, WalkedEndpoint anchor, StoredComposition composition) =>
        ProjectComposedDiscovery(
            node.NodeId, anchor.SourceId, anchor.FriendlyName, anchor.AllDeviceTypes, anchor.DeviceTypeId,
            anchor.Attributes, composition);

    private async Task PublishHeldEndpointAsync(
        StoredNode node, WalkedEndpoint endpoint, TypedDiscoveredDevice discovered, CancellationToken ct)
    {
        await PublishDiscoveredAsync(discovered, ct);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogEndpointDiscovered(_logger, _instanceId, node.NodeId, endpoint.Id, discovered.GetType().Name, discovered.SourceId);
        }
    }

    private void ForgetMemberSource(string sourceId)
    {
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
