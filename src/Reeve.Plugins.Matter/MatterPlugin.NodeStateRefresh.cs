using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal async Task RefreshNodeStateAsync(
        StoredNode node, CancellationToken ct, bool skipIfFresh = false, bool resubscribeIfUnproven = true,
        bool memoryMayVouch = true, bool ignoreBackoff = false)
    {
        if (IsRemovedOrUnlisted(node.NodeId)) return;
        if (!_sessionReady)
        {
            return;
        }

        await EnsureStripLoadedAsync(node.NodeId, ct);
        await EnsureCompositionLoadedAsync(node.NodeId, ct);

        await new NodeStateRefresh(this, node, skipIfFresh, resubscribeIfUnproven, memoryMayVouch, ignoreBackoff)
            .RunAsync(ct);
    }

    private static TimeSpan UnreachableBackoffWindow(int failures) =>
        failures >= 32
            ? UnreachableBackoffCap
            : TimeSpan.FromTicks(Math.Min(StatePollInterval.Ticks << failures, UnreachableBackoffCap.Ticks));

    private sealed class NodeStateRefresh(
        MatterPlugin plugin, StoredNode node, bool skipIfFresh, bool resubscribeIfUnproven, bool memoryMayVouch,
        bool ignoreBackoff)
    {
        private DateTimeOffset _now;
        private bool _owesFreshRead;
        private bool _anyRead;
        private bool _anyProbe;
        private bool _stripAnswered;
        private bool _stripReports;
        private bool _peerNotAnswering;

        private ulong NodeId => node.NodeId;

        private IReadOnlyList<ushort> PersistedEndpoints => node.Endpoints is { Length: > 0 } endpoints
            ? endpoints
            : new[] { DefaultApplicationEndpointId };

        private bool CommandPlaneUp => Volatile.Read(ref plugin._commandPlaneDown) == 0;

        public async Task RunAsync(CancellationToken ct)
        {
            _now = plugin._timeProvider.GetUtcNow();
            var owedGeneration = Interlocked.Read(ref plugin._freshReadGeneration);
            _owesFreshRead = plugin.NodeOwesFreshRead(NodeId);

            if (await ServeFromMemoryAsync(ct)) return;

            if (skipIfFresh && !_owesFreshRead && !ignoreBackoff && plugin.InUnreachableBackoffWindow(NodeId, _now))
                return;

            plugin._nodeLastRealReadAt[NodeId] = _now;

            if (node.EndpointInterviews is { Length: > 0 } endpointInterviews)
                await ReadInterviewedEndpointsAsync(endpointInterviews, ct);
            else
                await ReadDefaultEndpointAsync(ct);

            if (_owesFreshRead && CommandPlaneUp)
            {
                plugin._nodeFreshReadGeneration.AddOrUpdate(
                    NodeId, owedGeneration, (_, paid) => Math.Max(paid, owedGeneration));
            }

            if (skipIfFresh && _anyProbe && CommandPlaneUp)
                RecordReachability();

            if (skipIfFresh && resubscribeIfUnproven)
            {
                await plugin.ResubscribeIfSubscriptionUnprovenAsync(NodeId, "poll (stale subscription)", ct);
            }
        }

        private bool NodeIsFresh() =>
            skipIfFresh && memoryMayVouch && !_owesFreshRead && plugin.NodeAnsweredThisGeneration(NodeId) &&
            !plugin.IsRemovedOrUnlisted(NodeId) &&
            plugin.LastLivenessAt(NodeId) is { } lastLive &&
            _now - lastLive < plugin.FreshnessWindowFor(NodeId);

        private async Task<bool> ServeFromMemoryAsync(CancellationToken ct)
        {
            var nodeIsFresh = NodeIsFresh();

            if (nodeIsFresh && plugin._nodeUnreachableBackoff.TryRemove(NodeId, out _))
                plugin.MarkSessionHealthDirty();

            var hasRealReadBaseline = plugin._nodeLastRealReadAt.TryGetValue(NodeId, out var lastRealRead);
            var periodicReadDue = hasRealReadBaseline && _now - lastRealRead >= PeriodicRealReadInterval;

            if (!nodeIsFresh || periodicReadDue) return false;

            plugin._nodeLastRealReadAt.TryAdd(NodeId, _now);

            if (!await ReEmitFromMemoryAsync(ct)) return false;

            await plugin.ResubscribeIfSubscriptionUnprovenAsync(NodeId, "poll (push-fresh fast path)", ct);
            return true;
        }

        private async Task<bool> ReEmitFromMemoryAsync(CancellationToken ct)
        {
            var reEmittedAny = false;
            foreach (var epId in PersistedEndpoints)
            {
                if (plugin.IsNonAnchorStripMember(NodeId, epId)) continue;
                var epSourceId = DeviceSourceId(NodeId, epId);
                if (!plugin._stateAccumulator.HasClusters(epSourceId)) continue;

                var epFriendlyName = FriendlyNameOf(epSourceId);

                if (!plugin.UnchangedSinceLastEmit(epSourceId, epFriendlyName, online: true))
                    await plugin.EmitTypedStateAsync(epSourceId, node.Id, epFriendlyName,
                        rawVendorPayload: null, ct, online: true);
                reEmittedAny = true;
            }

            return reEmittedAny;
        }

        private string FriendlyNameOf(string sourceId) =>
            plugin._deviceFriendlyNames.TryGetValue(sourceId, out var name) ? name : FriendlyNameFor(node);

        private async Task ReadInterviewedEndpointsAsync(
            StoredEndpointInterview[] endpointInterviews, CancellationToken ct)
        {
            var interviewByEp = endpointInterviews.ToDictionary(i => i.EndpointId);

            foreach (var epId in PersistedEndpoints)
                await ReadInterviewedEndpointAsync(epId, interviewByEp, ct);

            if (_stripReports && plugin._stripEndpoints.TryGetValue(NodeId, out var strip))
            {
                var anchorSource = DeviceSourceId(NodeId, strip.Min());
                await plugin.EmitTypedStateAsync(anchorSource, node.Id, plugin.FriendlyNameFor(anchorSource, NodeId),
                    rawVendorPayload: null, ct, online: _stripAnswered);
            }
        }

        private async Task ReadInterviewedEndpointAsync(
            ushort epId, Dictionary<ushort, StoredEndpointInterview> interviewByEp, CancellationToken ct)
        {
            var epSourceId = DeviceSourceId(NodeId, epId);
            var epFriendlyName = FriendlyNameOf(epSourceId);

            IReadOnlyList<uint> clustersToRead;
            if (interviewByEp.TryGetValue(epId, out var interview) && interview.ServerList.Length > 0)
            {
                var serverSet = new HashSet<uint>(interview.ServerList);
                clustersToRead = MatterClusterMapper.ClustersUsedBy(
                    MatterClusterMapper.MappedClusterIds.Where(serverSet.Contains), interview.DeviceTypes);
            }
            else
            {
                clustersToRead = MatterClusterMapper.MappedClusterIds;
            }

            if (plugin._compositions.TryGetValue(NodeId, out var composed))
            {
                clustersToRead = clustersToRead.Where(c => MatterComposition.IsOwnReading(composed, epId, c)).ToList();
            }

            var epAnyRead = await ReadClustersAsync(epId, epSourceId, clustersToRead, ct);
            if (await ReadComposedClustersAsync(epId, ct))
                epAnyRead = true;

            var reportsOffline = epAnyRead
                || ((!node.IsIcd || plugin.NodeHasNoKnownAddress(NodeId)) && clustersToRead.Count > 0);
            if (plugin._stripEndpoints.TryGetValue(NodeId, out var polledStrip) && polledStrip.Contains(epId))
            {
                _stripAnswered |= epAnyRead;
                _stripReports |= reportsOffline;
                return;
            }

            if (reportsOffline)
                await plugin.EmitTypedStateAsync(epSourceId, node.Id, epFriendlyName, rawVendorPayload: null, ct, online: epAnyRead);
        }

        private async Task ReadDefaultEndpointAsync(CancellationToken ct)
        {
            var endpointId = DefaultApplicationEndpointId;
            var deviceSourceId = DeviceSourceId(NodeId, endpointId);
            var friendlyName = FriendlyNameOf(deviceSourceId);

            await ReadClustersAsync(endpointId, deviceSourceId, MatterClusterMapper.MappedClusterIds, ct);

            if (_anyRead || !node.IsIcd || plugin.NodeHasNoKnownAddress(NodeId))
                await plugin.EmitTypedStateAsync(deviceSourceId, node.Id, friendlyName, rawVendorPayload: null, ct, online: _anyRead);
        }

        private async Task<bool> ReadClustersAsync(
            ushort endpointId, string sourceId, IReadOnlyList<uint> clustersToRead, CancellationToken ct)
        {
            var answered = false;
            foreach (var clusterId in clustersToRead)
            {
                if (_peerNotAnswering) break;
                _anyProbe = true;
                var attrJson = await ReadForPollAsync(endpointId, clusterId, ct);
                if (!MatterClusterMapper.HasAnyAttribute(attrJson)) continue;

                answered = true;
                _anyRead = true;
                plugin._stateAccumulator.SeedCluster(sourceId, clusterId, attrJson!);
            }

            return answered;
        }

        private async Task<string?> ReadForPollAsync(ushort endpointId, uint clusterId, CancellationToken ct)
        {
            try
            {
                var response = await plugin.ReadClusterResponseAsync(NodeId, endpointId, clusterId, ct);
                if (response is { ErrorCode: MatterClusterReadErrorCodes.PeerUnreachable or MatterClusterReadErrorCodes.NotReady })
                    _peerNotAnswering = true;
                return response is { Success: true } ? response.AttributeValuesJson : null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return null; }
        }

        private async Task<bool> ReadComposedClustersAsync(ushort epId, CancellationToken ct)
        {
            if (_peerNotAnswering || plugin.CompositionAnchoredAt(NodeId, epId) is not { } composition) return false;

            var answered = false;
            foreach (var (member, cluster) in composition.Members.SelectMany(m => m.Clusters.Select(c => (m.EndpointId, c))))
            {
                if (cluster == MatterClusterMapper.ClusterPowerSource && !MemberServes(member, cluster)) continue;
                _anyProbe = true;
                try
                {
                    var json = await plugin.ReadClusterAsync(NodeId, member, cluster, ct);
                    if (!MatterClusterMapper.HasAnyAttribute(json)) continue;
                    answered = _anyRead = true;
                    plugin._stateAccumulator.SeedCluster(DeviceSourceId(NodeId, member), cluster, json!);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { LogComposedPollReadFailed(plugin._logger, ex, plugin._instanceId, NodeId); }
            }

            return answered;
        }

        private bool MemberServes(ushort endpointId, uint clusterId) =>
            node.EndpointInterviews?.FirstOrDefault(i => i.EndpointId == endpointId)?.ServerList.Contains(clusterId) ?? false;

        private void RecordReachability()
        {
            if (_anyRead)
            {
                if (plugin._nodeUnreachableBackoff.TryRemove(NodeId, out _))
                    plugin.MarkSessionHealthDirty();
                return;
            }

            if (!node.IsIcd) plugin._nodeAnsweredGeneration.TryRemove(NodeId, out _);
            var failures = plugin._nodeUnreachableBackoff.TryGetValue(NodeId, out var prev) ? prev.Failures + 1 : 1;
            var nextBackoff = (failures, _now + UnreachableBackoffWindow(failures));
            if (!plugin._nodeUnreachableBackoff.TryGetValue(NodeId, out var oldBackoff)
                || oldBackoff != nextBackoff)
            {
                plugin._nodeUnreachableBackoff[NodeId] = nextBackoff;
                plugin.MarkSessionHealthDirty();
            }
        }
    }
}
