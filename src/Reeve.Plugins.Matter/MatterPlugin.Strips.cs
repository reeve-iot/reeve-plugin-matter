using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, ushort[]> _stripEndpoints = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _stripStoreVerifiedAt = new();

    private readonly record struct StripCandidate(ushort EndpointId, TypedDiscoveredDevice Device, IReadOnlyList<uint> Advertised);

    private static bool IsSingleChannelPlug(TypedDiscoveredDevice device) =>
        device is DiscoveredSwitchDevice { Channels.Count: 1 } or DiscoveredOutletDevice { Channels.Count: 1 };

    private sealed class DescribeCapture
    {
        public Dictionary<string, (TypedDiscoveredDevice Base, TypedDiscoveredDevice Described, string? Signature)> Devices { get; }
            = new(StringComparer.Ordinal);
    }

    private readonly AsyncLocal<DescribeCapture?> _describeCapture = new();

    private bool DescribingOnly => _describeCapture.Value is not null;

    private async Task CommitStripAsync(StoredNode node, IReadOnlyCollection<ushort>? members, CancellationToken ct)
    {
        var fold = members is { Count: > 0 } ? members.Order().ToArray() : null;
        try
        {
            await _fabricStore.UpdateNodeAsync(
                node.NodeId,
                stored => (stored.FoldedSwitchEndpoints ?? []).SequenceEqual(fold ?? [])
                    ? null
                    : stored with { FoldedSwitchEndpoints = fold },
                createIfNeverHere: node, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the switch channels of node {NodeId}.", _instanceId, node.NodeId);
        }

        if (fold is null) _stripEndpoints.TryRemove(node.NodeId, out _);
        else _stripEndpoints[node.NodeId] = fold;
        _stripStoreVerifiedAt[node.NodeId] = _timeProvider.GetUtcNow();
    }

    private static readonly TimeSpan StripStoreRetryAfter = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _stripStoreRetryAt = new();

    private Task<bool> EnsureStripLoadedAsync(ulong nodeId, CancellationToken ct, bool current = false) =>
        EnsureStoredFoldAsync(nodeId, current, _stripStoreVerifiedAt, _stripStoreRetryAt, StripStoreRetryAfter,
            SyncStoredStrip, "switch channels", ct);

    private async Task<bool> EnsureStoredFoldAsync(
        ulong nodeId, bool current, ConcurrentDictionary<ulong, DateTimeOffset> verifiedAt,
        ConcurrentDictionary<ulong, DateTimeOffset> retryAt, TimeSpan retryAfter, Action<StoredNode> sync, string what,
        CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var seen = verifiedAt.TryGetValue(nodeId, out var at);
        if (seen && !current && now - at < MatterFabricStore.NodeRevalidationInterval) return true;
        if (retryAt.TryGetValue(nodeId, out var notBefore) && now < notBefore) return seen;
        verifiedAt.TryGetValue(nodeId, out var stampBefore);
        try
        {
            var node = current
                ? await _fabricStore.GetCurrentNodeAsync(nodeId, ct).ConfigureAwait(false)
                : await _fabricStore.GetNodeAsync(nodeId, ct).ConfigureAwait(false);
            verifiedAt.TryGetValue(nodeId, out var stampAfter);
            if (node is not null && stampAfter == stampBefore) sync(node);
            verifiedAt[nodeId] = _timeProvider.GetUtcNow();
            retryAt.TryRemove(nodeId, out _);
            return true;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            retryAt[nodeId] = _timeProvider.GetUtcNow() + retryAfter;
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Could not load node {NodeId} to look for its {What}.",
                _instanceId, nodeId, what);
            return seen;
        }
    }

    private void SyncStoredStrip(StoredNode current)
    {
        if (current.FoldedSwitchEndpoints is { Length: > 0 } stored) _stripEndpoints[current.NodeId] = stored;
        else _stripEndpoints.TryRemove(current.NodeId, out _);
        _stripStoreVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private bool TryGetStrip(string sourceId, out ulong nodeId, out ushort[] members)
    {
        members = [];
        return TryParseDeviceAddress(sourceId, out nodeId, out var endpointId)
            && _stripEndpoints.TryGetValue(nodeId, out members!)
            && members.Contains(endpointId);
    }

    private bool IsNonAnchorStripMember(ulong nodeId, ushort endpointId) =>
        _stripEndpoints.TryGetValue(nodeId, out var members)
        && endpointId != members.Min() && members.Contains(endpointId);

    private long StateVersionOf(string sourceId) =>
        TryGetStrip(sourceId, out var nodeId, out var members) && sourceId == DeviceSourceId(nodeId, members.Min())
            ? members.Max(ep => _stateAccumulator.VersionOf(DeviceSourceId(nodeId, ep)))
            : ComposedStateVersion(sourceId);

    private ushort[] KnownStrip(StoredNode node) =>
        _stripEndpoints.TryGetValue(node.NodeId, out var live) ? live
        : _stripStoreVerifiedAt.ContainsKey(node.NodeId) ? [] : node.FoldedSwitchEndpoints ?? [];

    private static bool StripFolds(
        IReadOnlyList<StripCandidate> candidates, bool previouslyFolded, bool nodeLooksBridged, bool complete) =>
        complete && !nodeLooksBridged
        && (candidates.Count >= 2 || (candidates.Count == 1 && previouslyFolded));

    private bool StripStaysSeparate(
        StoredNode node, IReadOnlyList<StripCandidate> candidates, bool nodeLooksBridged, HashSet<ushort> noVerdict) =>
        !(noVerdict.Count > 0 && KnownStrip(node).Length > 0)
        && !StripFolds(candidates, KnownStrip(node).Length > 0, nodeLooksBridged, noVerdict.Count == 0);

    private async Task<ushort[]?> PublishSwitchEndpointsAsync(
        StoredNode node, IReadOnlyList<StripCandidate> candidates, bool nodeLooksBridged,
        HashSet<ushort> noVerdict, IReadOnlyList<ushort> partsList, List<string> batteryTargets, CancellationToken ct)
    {
        var previous = KnownStrip(node);
        var complete = noVerdict.Count == 0;

        if (!complete && previous.Length > 0)
        {
            var kept = partsList.Contains(previous.Min()) ? previous.Where(partsList.Contains).ToArray() : previous;
            await CommitStripAsync(node, kept, ct);
            RedirectMembersToAnchor(node.NodeId, kept, batteryTargets);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Partial interview for node {NodeId}: {Count} endpoint(s) gave no verdict, so "
                + "its switch channels are kept as the last complete walk left them.",
                _instanceId, node.NodeId, noVerdict.Count);
            return kept;
        }

        var fold = StripFolds(candidates, previous.Length > 0, nodeLooksBridged, complete);

        if (!fold)
        {
            foreach (var candidate in candidates)
            {
                await PublishDiscoveredAsync(candidate.Device, ct);
                LogEndpointDiscovered(
                    _logger, _instanceId, node.NodeId, candidate.EndpointId, candidate.Device.GetType().Name, candidate.Device.SourceId);
            }

            if (previous.Length > 0) await CommitStripAsync(node, null, ct);
            return null;
        }

        var ordered = candidates.OrderBy(c => c.EndpointId).ToList();
        var members = new List<MatterStripMember>(ordered.Count);
        foreach (var candidate in ordered)
        {
            var label = await ReadEndpointLabelAsync(node.NodeId, candidate.EndpointId, candidate.Advertised, ct);
            members.Add(new MatterStripMember(
                candidate.EndpointId, label ?? string.Empty,
                (candidate.Device as DiscoveredOutletDevice)?.Channels.FirstOrDefault()?.Members));
        }

        TypedDiscoveredDevice strip = ordered[0].Device switch
        {
            DiscoveredOutletDevice outlet => MatterStrips.Build(node.NodeId, outlet, members, previous),
            DiscoveredSwitchDevice plain when ordered.Any(c => c.Device is DiscoveredOutletDevice) =>
                MatterStrips.BuildAsOutlet(node.NodeId, plain, members, previous),
            DiscoveredSwitchDevice plain => MatterStrips.Build(node.NodeId, plain, members, previous),
            var other => throw new InvalidOperationException($"{other.GetType().Name} cannot be folded into a strip."),
        };
        var endpoints = ordered.Select(c => c.EndpointId).ToArray();

        RedirectMembersToAnchor(node.NodeId, endpoints, batteryTargets);
        _lastEmitted.TryRemove(strip.SourceId, out _);
        await PublishDiscoveredAsync(strip, ct);

        await CommitStripAsync(node, endpoints, ct);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            var channels = string.Join(",", endpoints);
            LogSwitchChannels(_logger, _instanceId, node.NodeId, strip.SourceId, endpoints.Length, channels);
        }
        return endpoints;
    }

    private void RedirectMembersToAnchor(ulong nodeId, ushort[] members, List<string> batteryTargets)
    {
        var anchorSource = DeviceSourceId(nodeId, members.Min());
        foreach (var member in members.Where(ep => ep != members.Min()))
        {
            var memberSource = DeviceSourceId(nodeId, member);
            _lastPublishedBase.TryRemove(memberSource, out _);
            _publishedVendorSignature.TryRemove(memberSource, out _);
            _vendorDecorationIssues.TryRemove(memberSource, out _);
            _lastEmitted.TryRemove(memberSource, out _);
            ForgetRoomPublication(memberSource);
            if (batteryTargets.Remove(memberSource) && !batteryTargets.Contains(anchorSource))
                batteryTargets.Add(anchorSource);
        }
    }

    private async Task<string?> ReadEndpointLabelAsync(
        ulong nodeId, ushort endpointId, IReadOnlyList<uint> advertised, CancellationToken ct)
    {
        async Task<string?> ReadAsync(uint clusterId)
        {
            if (!advertised.Contains(clusterId)) return null;
            try
            {
                return await ReadClusterAsync(nodeId, endpointId, clusterId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return null;
            }
        }

        return MatterStrips.PickLabel(
            await ReadAsync(MatterStrips.ClusterUserLabel), await ReadAsync(MatterStrips.ClusterFixedLabel));
    }

    private async Task EmitStripStateAsync(
        ulong nodeId, ushort[] members, Guid deviceId, string? rawVendorPayload, bool online, CancellationToken ct)
    {
        var anchorSource = DeviceSourceId(nodeId, members.Min());
        var version = StateVersionOf(anchorSource);
        Func<ushort, IReadOnlyDictionary<uint, string>> snapshotOf = ep => _stateAccumulator.Snapshot(DeviceSourceId(nodeId, ep));
        var channels = MatterStrips.ChannelsOf(members, snapshotOf);
        var outletChannels = MatterStrips.OutletChannelsOf(
            members, snapshotOf, ep => _deviceTypeIds.TryGetValue(DeviceSourceId(nodeId, ep), out var type) ? type : 0u);
        if (channels is null || outletChannels is null)
        {
            LogStateHeldBack(_logger, _instanceId, anchorSource);
            return;
        }

        Metrics?.StateEmitted(online);
        var startedAt = _timeProvider.GetUtcNow();
        var friendlyName = FriendlyNameFor(anchorSource, nodeId);
        var deviceTypeId = _deviceTypeIds.TryGetValue(anchorSource, out var dt) ? dt : 0u;
        var anchorSnapshot = _stateAccumulator.Snapshot(anchorSource);
        var translated = MatterStateTranslator.Translate(
            deviceId, anchorSource, friendlyName, anchorSnapshot, online: online, lastUpdateUtc: DateTimeOffset.UtcNow,
            deviceTypeId: deviceTypeId);
        if (translated is not (null or SwitchDevice or OutletDevice))
        {
            LogStateHeldBack(_logger, _instanceId, anchorSource);
            return;
        }

        var anyPlug = members.Any(ep => MatterStateTranslator.Translate(
            deviceId, DeviceSourceId(nodeId, ep), friendlyName, _stateAccumulator.Snapshot(DeviceSourceId(nodeId, ep)),
            online, DateTimeOffset.UtcNow,
            _deviceTypeIds.TryGetValue(DeviceSourceId(nodeId, ep), out var memberType) ? memberType : 0u) is OutletDevice);
        CanonicalDevice state = translated switch
        {
            OutletDevice outlet => outlet with { Channels = outletChannels, Power = null },
            SwitchDevice sw when anyPlug => new OutletDevice(
                deviceId, anchorSource, friendlyName, online, DateTimeOffset.UtcNow, outletChannels, null,
                UnmappedProperties: sw.UnmappedProperties),
            SwitchDevice sw => sw with { Channels = channels },
            _ when anyPlug => new OutletDevice(deviceId, anchorSource, friendlyName, online, DateTimeOffset.UtcNow, outletChannels, null),
            _ => new SwitchDevice(deviceId, anchorSource, friendlyName, online, DateTimeOffset.UtcNow, channels),
        };

        state = ApplyVendorState(anchorSource, state, anchorSnapshot);
        await _host.DeviceEvents.DeviceStateChangedAsync(anchorSource, state, rawVendorPayload, ct);
        RecordEmitted(anchorSource, version, online, friendlyName, deviceTypeId, sensor: false, startedAt);
    }

    private async Task<bool> TryEmitAsStripAsync(
        string sourceId, Guid deviceId, string? rawVendorPayload, bool online, bool load, CancellationToken ct)
    {
        if (!TryParseDeviceAddress(sourceId, out var nodeId, out _)) return false;
        if (load && !await EnsureStripLoadedAsync(nodeId, ct)) return true;
        if (!TryGetStrip(sourceId, out _, out var members)) return false;
        await EmitStripStateAsync(nodeId, members, deviceId, rawVendorPayload, online, ct);
        return true;
    }

    private async Task SendStripCommandAsync(
        ulong nodeId, ushort[] members, string deviceSourceId, DeviceCommand command, CancellationToken ct)
    {
        var anchorSource = DeviceSourceId(nodeId, members.Min());
        if (deviceSourceId != anchorSource)
            throw new MatterCommandNotTranslatableException(
                $"'{deviceSourceId}' is a channel of '{anchorSource}' now; address that device. Nothing was sent.");

        var targets = MatterStrips.ResolveCommand(command, members);
        var writesByEndpoint = targets.Select(target =>
        {
            var endpointSource = DeviceSourceId(nodeId, target.EndpointId);
            var snapshot = _stateAccumulator.Snapshot(endpointSource);
            var writes = new List<MatterCommandTranslator.ClusterWrite>();
            if (target.On is { } on)
                writes.Add(new MatterCommandTranslator.ClusterWrite(MatterClusterMapper.ClusterOnOff, 0, on ? "true" : "false"));
            if (target.Brightness is { } brightness)
            {
                var deviceTypeId = _deviceTypeIds.TryGetValue(endpointSource, out var type) ? type : 0u;
                writes.AddRange(MatterOutletBrightness.Write(deviceTypeId, snapshot, brightness));
            }

            return (target.EndpointId, Writes: writes, Snapshot: snapshot);
        }).ToList();
        RefuseWhatEndpointsDoNotAccept(
            deviceSourceId, writesByEndpoint.Select(t => (t.EndpointId, (IReadOnlyList<MatterCommandTranslator.ClusterWrite>)t.Writes,
                (IReadOnlyList<MatterCommandTranslator.ClusterInvoke>)[], t.Snapshot)));

        foreach (var (endpointId, writes, _) in writesByEndpoint)
        foreach (var write in writes)
            await WriteClusterAttributeAsync(nodeId, endpointId, write.ClusterId, write.AttributeId, write.ValueJson, ct);

        await ReadBackAndEmitAsync(nodeId, ct);
    }

    private static void RefuseWhatEndpointsDoNotAccept(
        string deviceSourceId,
        IEnumerable<(ushort EndpointId, IReadOnlyList<MatterCommandTranslator.ClusterWrite> Writes,
            IReadOnlyList<MatterCommandTranslator.ClusterInvoke> Invokes, IReadOnlyDictionary<uint, string> Snapshot)> targets)
    {
        var refusals = targets
            .SelectMany(target => MatterWireConformance.Refusals(
                target.Writes, target.Invokes, colorIsTemperatureOnly: false, target.Snapshot)
                .Select(refusal => $"endpoint {target.EndpointId}: {refusal}"))
            .ToArray();
        if (refusals.Length > 0)
            throw new MatterCommandNotTranslatableException(
                $"Typed command for {deviceSourceId} needs {string.Join("; ", refusals)}. The device does not offer it, "
                + "so none of the command's standard values was sent.");
    }

    private bool InterviewsFoldSwitches(StoredNode node, StoredEndpointInterview[] appInterviews)
    {
        if (KnownStrip(node).Length > 0) return true;
        if (appInterviews.Any(iv => IsBridged(iv) || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator)))
            return false;

        var plugs = new List<TypedDiscoveredDevice>();
        foreach (var iv in appInterviews)
        {
            var sourceId = DeviceSourceId(node.NodeId, iv.EndpointId);
            var snapshot = _stateAccumulator.Snapshot(sourceId);
            var mapped = iv.DeviceTypes.Length > 0
                ? MatterClusterMapper.Map(sourceId, "-", snapshot, iv.DeviceTypes)
                : MatterClusterMapper.Map(sourceId, "-", snapshot, node.DeviceTypeId);
            if (IsSingleChannelPlug(mapped)) plugs.Add(mapped);
        }

        return plugs.Count >= 2;
    }

    public bool SupportsRedescribe => true;

    public async ValueTask<RedescribeResult> RedescribeDeviceAsync(
        string sourceId, RedescribeOptions options, CancellationToken ct)
    {
        if (!TryParseDeviceAddress(sourceId, out var nodeId, out _))
            return new RedescribeResult.NotSupported($"'{sourceId}' is not a Matter device source id.");

        if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
            return new RedescribeResult.NotOwner();
        if (!_sessionReady) return new RedescribeResult.NotOwner();

        var capture = new DescribeCapture();
        _describeCapture.Value = capture;
        bool known;
        try
        {
            known = await ReinterviewNodeAsync(nodeId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MatterAdapterNotConnectedException or MatterCommandFailedException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new RedescribeResult.Unreachable($"Node {nodeId} could not be interviewed: {ex.Message}");
        }
        finally
        {
            _describeCapture.Value = null;
        }

        if (known && !capture.Devices.ContainsKey(sourceId)
            && RetiredEndpointDevices(nodeId, TryParseDeviceAddress(sourceId, out _, out var endpointId) ? endpointId : RootEndpointId)
                is { Count: > 0 } composedInto)
        {
            foreach (var anchor in composedInto.Where(capture.Devices.ContainsKey))
                await PublishDiscoveredAsync(capture.Devices[anchor].Base, ct).ConfigureAwait(false);
        }

        if (!known || !capture.Devices.ContainsKey(sourceId))
            return new RedescribeResult.Unreachable($"Node {nodeId} did not describe {sourceId}.");

        foreach (var (source, entry) in capture.Devices)
        {
            _lastPublishedBase[source] = entry.Base;
            RecordPublishedVendorSignature(source, entry.Signature);
            _lastEmitted.TryRemove(source, out _);
        }

        return new RedescribeResult.Described(capture.Devices.Values.Select(d => d.Described).ToList());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Multi-endpoint: node {NodeId} endpoint {EndpointId} discovered as {DeviceType} ({SourceId}).")]
    private static partial void LogEndpointDiscovered(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, string deviceType, string sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Switch channels: node {NodeId} → {SourceId} with {Count} channel(s) [{Endpoints}].")]
    private static partial void LogSwitchChannels(ILogger logger, Guid instanceId, ulong nodeId, string sourceId, int count, string endpoints);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] {SourceId}: state held back until every channel has reported.")]
    private static partial void LogStateHeldBack(ILogger logger, Guid instanceId, string sourceId);

}
