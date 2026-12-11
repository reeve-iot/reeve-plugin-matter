using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, StoredMeasurementFold> _measurementFolds = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _measurementFoldVerifiedAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _measurementFoldRetryAt = new();

    private sealed record MeasurementWalkEndpoint(
        ushort EndpointId, MatterMeasurementFold.Role Role, bool Humidity, TypedDiscoveredDevice Discovered,
        IReadOnlyDictionary<uint, string> Attributes,
        Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> Remap);

    private async Task CommitMeasurementFoldAsync(StoredNode node, StoredMeasurementFold? fold, CancellationToken ct)
    {
        try
        {
            await _fabricStore.UpdateNodeAsync(
                node.NodeId,
                stored => SameFold(stored.MeasurementFold, fold) ? null : stored with { MeasurementFold = fold },
                createIfNeverHere: node, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the thermostat fold of node {NodeId}.", _instanceId, node.NodeId);
        }

        if (fold is null) _measurementFolds.TryRemove(node.NodeId, out _);
        else _measurementFolds[node.NodeId] = fold;
        _measurementFoldVerifiedAt[node.NodeId] = _timeProvider.GetUtcNow();
    }

    private static bool SameFold(StoredMeasurementFold? a, StoredMeasurementFold? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.Anchor == b.Anchor && a.HumidityEndpoint == b.HumidityEndpoint && a.Members.SequenceEqual(b.Members);

    private void SyncStoredMeasurementFold(StoredNode current)
    {
        if (current.MeasurementFold is { } stored) _measurementFolds[current.NodeId] = stored;
        else _measurementFolds.TryRemove(current.NodeId, out _);
        _measurementFoldVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private StoredMeasurementFold? KnownMeasurementFold(StoredNode node) =>
        _measurementFolds.TryGetValue(node.NodeId, out var live) ? live
        : _measurementFoldVerifiedAt.ContainsKey(node.NodeId) ? null : node.MeasurementFold;

    private static readonly TimeSpan MeasurementFoldStoreRetryAfter = TimeSpan.FromSeconds(30);

    private Task<bool> EnsureMeasurementFoldLoadedAsync(ulong nodeId, CancellationToken ct, bool current = false) =>
        EnsureStoredFoldAsync(nodeId, current, _measurementFoldVerifiedAt, _measurementFoldRetryAt,
            MeasurementFoldStoreRetryAfter, SyncStoredMeasurementFold, "thermostat fold", ct);

    private async Task<IReadOnlyList<string>?> FoldedMeasurementTargetsAsync(
        MatterClusterSubscribeEvent evt, CancellationToken ct)
    {
        if (evt.EndpointId == RootEndpointId) return null;
        if (!await EnsureMeasurementFoldLoadedAsync(evt.NodeId, ct).ConfigureAwait(false)) return null;
        if (!_measurementFolds.TryGetValue(evt.NodeId, out var fold) || !fold.Members.Contains(evt.EndpointId)) return null;
        return evt.ClusterId == MatterClusterMapper.ClusterRelativeHumidityMeasurement && evt.EndpointId == fold.HumidityEndpoint
            ? [DeviceSourceId(evt.NodeId, fold.Anchor)]
            : [];
    }

    private IReadOnlyDictionary<uint, string> WithFoldedHumidity(
        ulong nodeId, ushort endpointId, IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!_measurementFolds.TryGetValue(nodeId, out var fold) || fold.Anchor != endpointId
            || snapshot.ContainsKey(MatterClusterMapper.ClusterRelativeHumidityMeasurement))
            return snapshot;
        return new Dictionary<uint, string>(snapshot) { [MatterClusterMapper.ClusterRelativeHumidityMeasurement] = "{}" };
    }

    private bool InterviewsFoldMeasurements(StoredNode node, StoredEndpointInterview[] appInterviews)
    {
        if (KnownMeasurementFold(node) is not null) return false;
        var bridgeSeen = appInterviews.Any(iv => IsBridged(iv) || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator));
        var endpoints = appInterviews.Select(iv =>
        {
            var functional = MatterClusterMapper.MappedClusterIds
                .Where(iv.ServerList.Contains)
                .Where(id => id is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
                .ToList();
            var climate = iv.ServerList.Contains(MatterClusterMapper.ClusterThermostat)
                || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeThermostat);
            return new MatterMeasurementFold.Endpoint(
                iv.EndpointId,
                MatterMeasurementFold.Classify(
                    climate, IsBridged(iv), iv.ServerList.Any(MatterClusterClassification.IsManufacturerCluster), functional),
                functional.Contains(MatterClusterMapper.ClusterRelativeHumidityMeasurement));
        }).ToList();
        return MatterMeasurementFold.Decide(bridgeSeen, endpoints) is not null;
    }

    private StoredMeasurementFold? KeepPreviousFold(
        StoredNode node, StoredMeasurementFold? previous, IReadOnlyList<MeasurementWalkEndpoint> held,
        IReadOnlyList<ushort> partsList, HashSet<ushort> noVerdict)
    {
        if (previous is null) return null;

        bool Holds(ushort ep, Func<MeasurementWalkEndpoint, bool> still) =>
            partsList.Contains(ep) && (held.Any(h => h.EndpointId == ep && still(h)) || noVerdict.Contains(ep));
        var members = previous.Members
            .Where(m => Holds(m, h => h.Role == MatterMeasurementFold.Role.Measurement)).ToArray();
        var fold = partsList.Contains(previous.Anchor)
            && Holds(previous.HumidityEndpoint, h => h.Role == MatterMeasurementFold.Role.Measurement && h.Humidity)
            && members.Contains(previous.HumidityEndpoint)
                ? previous with { Members = members }
                : null;
        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Partial interview for node {NodeId}: {Count} endpoint(s) gave no verdict, so "
            + "its thermostat fold is kept as the last complete walk left it.",
            _instanceId, node.NodeId, noVerdict.Count);
        return fold;
    }

    private async Task PublishFoldedEndpointsAsync(
        StoredNode node, IReadOnlyList<MeasurementWalkEndpoint> held, StoredMeasurementFold fold,
        List<string> batteryTargets, CancellationToken ct)
    {
        var humidityJson = held.FirstOrDefault(h => h.EndpointId == fold.HumidityEndpoint)
            ?.Attributes.GetValueOrDefault(MatterClusterMapper.ClusterRelativeHumidityMeasurement);
        var anchorSource = DeviceSourceId(node.NodeId, fold.Anchor);
        foreach (var endpoint in held.Where(h => h.EndpointId == fold.Anchor))
        {
            var input = new Dictionary<uint, string>(endpoint.Attributes);
            if (humidityJson is not null)
                _stateAccumulator.SeedCluster(anchorSource, MatterClusterMapper.ClusterRelativeHumidityMeasurement, humidityJson);
            input[MatterClusterMapper.ClusterRelativeHumidityMeasurement] = humidityJson ?? "{}";
            await PublishHeldEndpointAsync(node, endpoint, endpoint.Remap(input), ct);
        }

        foreach (var endpoint in held.Where(h => h.EndpointId != fold.Anchor))
        {
            if (!fold.Members.Contains(endpoint.EndpointId))
            {
                await PublishHeldEndpointAsync(node, endpoint, endpoint.Discovered, ct);
                continue;
            }

            await RetireFoldedEndpointAsync(node.NodeId, endpoint.EndpointId, batteryTargets, ct);
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            var endpoints = string.Join(",", fold.Members);
            LogThermostatFolded(_logger, _instanceId, node.NodeId, anchorSource, endpoints);
        }
    }

    private async Task<StoredMeasurementFold?> PublishMeasurementEndpointsAsync(
        StoredNode node, IReadOnlyList<MeasurementWalkEndpoint> held, bool bridgeSeen,
        HashSet<ushort> noVerdict, IReadOnlyList<ushort> partsList, List<string> batteryTargets, CancellationToken ct)
    {
        var previous = KnownMeasurementFold(node);
        var fold = noVerdict.Count == 0
            ? MatterMeasurementFold.Decide(
                bridgeSeen, held.Select(h => new MatterMeasurementFold.Endpoint(h.EndpointId, h.Role, h.Humidity)).ToList())
            : KeepPreviousFold(node, previous, held, partsList, noVerdict);

        if (fold is null)
        {
            foreach (var endpoint in held) await PublishHeldEndpointAsync(node, endpoint, endpoint.Discovered, ct);
            if (previous is not null) await CommitMeasurementFoldAsync(node, null, ct);
            return null;
        }

        await CommitMeasurementFoldAsync(node, fold, ct);
        await PublishFoldedEndpointsAsync(node, held, fold, batteryTargets, ct);
        return fold;
    }

    private async Task PublishHeldEndpointAsync(
        StoredNode node, MeasurementWalkEndpoint endpoint, TypedDiscoveredDevice discovered, CancellationToken ct)
    {
        await PublishDiscoveredAsync(discovered, ct);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogEndpointDiscovered(_logger, _instanceId, node.NodeId, endpoint.EndpointId, discovered.GetType().Name, discovered.SourceId);
        }
    }

    private async Task RetireFoldedEndpointAsync(
        ulong nodeId, ushort endpointId, List<string> batteryTargets, CancellationToken ct)
    {
        var sourceId = DeviceSourceId(nodeId, endpointId);
        batteryTargets.Remove(sourceId);
        await _host.DeviceEvents.DeviceRemovedAsync(sourceId, ct);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Thermostat fold: node {NodeId} → {SourceId} with endpoint(s) [{Endpoints}].")]
    private static partial void LogThermostatFolded(ILogger logger, Guid instanceId, ulong nodeId, string sourceId, string endpoints);

}
