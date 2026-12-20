using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private sealed record RootRead(
        StoredNode Node,
        IReadOnlyList<ushort> PartsList,
        IReadOnlyList<uint> ServerList,
        IReadOnlyList<uint> DeviceTypes,
        string? Ep0PowerSourceJson,
        StoredEndpointStructure Structure);

    internal async Task EmitDiscoveryForNodeAsync(StoredNode node, string friendlyName, CancellationToken ct)
    {
        if (!_sessionReady)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Discovery for node {NodeId} was skipped — no live adapter session, so "
                + "no device was created for it yet. The session-established re-emit retries this on reconnect.",
                _instanceId, node.NodeId);
            return;
        }

        var root = await ReadRootAsync(node, ct);

        if (root.PartsList.Count > 0)
        {
            await EmitDiscoveryForWalkedNodeAsync(root, friendlyName, ct);
            return;
        }

        if (await KeepFoldsOfNodeWithoutPartsListAsync(root.Node, ct)) return;

        await new SingleEndpointDiscovery(this, root, friendlyName).RunAsync(ct);
    }

    private async Task<RootRead> ReadRootAsync(StoredNode node, CancellationToken ct)
    {
        var rootDescriptorJson = await ReadClusterOrNullAsync(
            node.NodeId, RootEndpointId, MatterClusterMapper.ClusterDescriptor, ct);

        var partsList = MatterClusterMapper.ParsePartsList(rootDescriptorJson);

        var rootServerList = MatterClusterMapper.ParseServerList(rootDescriptorJson);
        var isIcd = rootServerList.Contains(MatterClusterMapper.ClusterIcdManagement);
        if (isIcd && !node.IsIcd)
            node = node with { IsIcd = true };

        if (isIcd)
            node = await StampIcdModeAsync(node, ct).ConfigureAwait(false);

        var rootDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(rootDescriptorJson);
        var ep0PowerSourceJson = await ReadEp0BatteryPowerSourceAsync(node.NodeId, rootServerList, rootDeviceTypes, ct);
        var rootStructure = RootStructureOf(rootDescriptorJson, rootServerList, rootDeviceTypes, node.EndpointStructure);
        return new RootRead(node, partsList, rootServerList, rootDeviceTypes, ep0PowerSourceJson, rootStructure);
    }

    private async Task EmitDiscoveryForWalkedNodeAsync(RootRead root, string friendlyName, CancellationToken ct)
    {
        var node = root.Node;
        var walk = await EmitDiscoveryForPartsListAsync(
            node, friendlyName, root.PartsList, root.Ep0PowerSourceJson, root.DeviceTypes, root.Structure, ct);

        if (walk.EmittedCount > 0 || !walk.Degraded)
        {
            MarkNodeReinterviewReady(node.NodeId);
            return;
        }

        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Degraded PartsList walk for node {NodeId}: no endpoint produced a "
            + "device and at least one could not be read, so nothing was re-typed — keeping the destructive-repair "
            + "gate CLOSED. A re-interview for this node defers until a readable pass re-types it.",
            _instanceId, node.NodeId);
    }

    private async Task<bool> KeepFoldsOfNodeWithoutPartsListAsync(StoredNode node, CancellationToken ct)
    {
        await EnsureStripLoadedAsync(node.NodeId, ct, current: true);
        if (KnownStrip(node) is { Length: > 0 } knownStrip)
        {
            await CommitStripAsync(node, knownStrip, ct);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} gave no PartsList, so its switch channels [{Endpoints}] are "
                + "kept as the last complete walk left them and nothing was re-published.",
                _instanceId, node.NodeId, string.Join(",", knownStrip));
            await SubscribeNodeAsync(node.NodeId, ct);
            return true;
        }

        await EnsureCompositionLoadedAsync(node.NodeId, ct, current: true);
        if (KnownCompositions(node) is { Length: > 0 } knownCompositions)
        {
            await CommitCompositionsAsync(node, knownCompositions, ct);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} gave no PartsList, so its composed devices are kept as the last "
                + "complete walk left them and nothing was re-published.",
                _instanceId, node.NodeId);
            await SubscribeNodeAsync(node.NodeId, ct);
            return true;
        }

        return false;
    }

    private sealed class SingleEndpointDiscovery
    {
        private const ushort EndpointId = DefaultApplicationEndpointId;

        private readonly MatterPlugin _plugin;
        private readonly RootRead _root;
        private readonly string _friendlyName;
        private readonly string _sourceId;
        private StoredNode _node;

        private bool _descriptorSucceeded;
        private IReadOnlyList<uint> _advertised = [];
        private HashSet<uint>? _advertisedSet;
        private IReadOnlyList<uint> _allDeviceTypes = [];
        private uint _deviceTypeId;
        private Dictionary<uint, string> _attributes = [];
        private string? _bridgedName;
        private string _endpointName = "";

        public SingleEndpointDiscovery(MatterPlugin plugin, RootRead root, string friendlyName)
        {
            _plugin = plugin;
            _root = root;
            _node = root.Node;
            _friendlyName = friendlyName;
            _sourceId = DeviceSourceId(root.Node.NodeId, EndpointId);
        }

        private ILogger Logger => _plugin._logger;

        private Guid InstanceId => _plugin._instanceId;

        private ulong NodeId => _node.NodeId;

        public async Task RunAsync(CancellationToken ct)
        {
            await ReadDescriptorAsync(ct);
            _attributes = await _plugin.ProbeMappedClustersAsync(
                NodeId, EndpointId, _sourceId,
                MatterClusterMapper.ClustersUsedBy(ClustersToProbe(_advertisedSet), _allDeviceTypes), ct);
            ApplySecondChanceDescriptor();

            if (_descriptorSucceeded && _advertisedSet is not null)
                _plugin.EvictUnadvertisedClusters(_attributes, _sourceId, _advertisedSet);

            _attributes.Remove(MatterClusterMapper.ClusterDescriptor);
            AttachRootBattery();

            if (_attributes.Count == 0 && await SettledWithoutMappedClustersAsync(ct)) return;

            _plugin.CacheSwitchFeatureMap(NodeId, EndpointId, _attributes);
            await ResolveEndpointNameAsync(ct);
            var discovered = MapEndpoint(_sourceId, _endpointName, _attributes, _allDeviceTypes, _deviceTypeId);

            if (FoldsAsSceneController(discovered))
            {
                await _plugin.EmitFoldedSceneControllerFromSingleEndpointAsync(
                    _node, _friendlyName, EndpointId,
                    _attributes.GetValueOrDefault(MatterClusterMapper.ClusterSwitch),
                    _root.Ep0PowerSourceJson, _root.ServerList, _root.DeviceTypes, _advertised, ct);
                return;
            }

            if (_plugin.NodeHasFoldedSceneControllerAggregate(_node))
            {
                await KeepSceneControllerAggregateAsync(discovered, ct);
                return;
            }

            await PublishAsync(discovered, ct);
            await PersistInterviewAsync(ct);

            await _plugin.RetractNoUsableEndpointsIssueAsync(NodeId, ct);

            await _plugin.SubscribeNodeAsync(NodeId, ct);

            _plugin.MarkNodeReinterviewReady(NodeId);

            await _plugin.EmitTypedStateAsync(_sourceId, _node.Id, _endpointName, rawVendorPayload: null, ct);
        }

        private async Task ReadDescriptorAsync(CancellationToken ct)
        {
            var descriptorJson = await _plugin.ReadClusterOrNullAsync(
                NodeId, EndpointId, MatterClusterMapper.ClusterDescriptor, ct);
            _descriptorSucceeded = MatterClusterMapper.HasAnyAttribute(descriptorJson);

            _advertised = MatterClusterMapper.ParseServerList(descriptorJson);
            _allDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(descriptorJson);
            _deviceTypeId = MatterClusterMapper.TryParseDescriptorDeviceType(descriptorJson, out var descDeviceType)
                ? descDeviceType
                : _node.DeviceTypeId;
            _advertisedSet = _advertised.Count > 0 ? new HashSet<uint>(_advertised) : null;
        }

        private void ApplySecondChanceDescriptor()
        {
            if (_descriptorSucceeded
                || !_attributes.TryGetValue(MatterClusterMapper.ClusterDescriptor, out var probeDescriptorJson))
                return;

            if (MatterClusterMapper.TryParseDescriptorDeviceType(probeDescriptorJson, out var probeDeviceType))
                _deviceTypeId = probeDeviceType;
            var probeAllDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(probeDescriptorJson);
            if (probeAllDeviceTypes.Count > 0)
                _allDeviceTypes = probeAllDeviceTypes;

            var probeServerList = MatterClusterMapper.ParseServerList(probeDescriptorJson);
            if (probeServerList.Count == 0) return;

            var probeServerSet = new HashSet<uint>(probeServerList) { MatterClusterMapper.ClusterDescriptor };
            var evicted = _plugin.EvictUnadvertisedClusters(_attributes, _sourceId, probeServerSet);
            LogSecondChanceDescriptor(Logger, InstanceId, NodeId, _deviceTypeId, probeServerList.Count, evicted);
        }

        private void AttachRootBattery()
        {
            var ep0PowerSourceJson = _root.Ep0PowerSourceJson;
            if (ep0PowerSourceJson != null && _attributes.Count > 0
                && !_attributes.ContainsKey(MatterClusterMapper.ClusterPowerSource))
            {
                _attributes[MatterClusterMapper.ClusterPowerSource] = ep0PowerSourceJson;
                _plugin._stateAccumulator.SeedCluster(_sourceId, MatterClusterMapper.ClusterPowerSource, ep0PowerSourceJson);
                _plugin.SetBatteryTargets(NodeId, new[] { _sourceId });
            }
            else if (!_plugin.NodeHasFoldedSceneControllerAggregate(_node))
            {
                _plugin.ClearBatteryTargets(NodeId);
            }
        }

        private async Task<bool> SettledWithoutMappedClustersAsync(CancellationToken ct)
        {
            if (_plugin._knownClassifiedSources.ContainsKey(_sourceId))
            {
                Logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} endpoint {Endpoint} exposed no mapped clusters on "
                    + "re-interview (all probes timed out{Cause}); keeping last-known classification.",
                    InstanceId, NodeId, EndpointId, _plugin.UnreadableCauseNote(_node));
                return true;
            }

            if (_node.Endpoints is { Length: > 0 } settledEndpoints && !settledEndpoints.Contains(EndpointId))
            {
                if (Logger.IsEnabled(LogLevel.Information))
                {
                    var cause = _plugin.UnreadableCauseNote(_node);
                    var settled = string.Join(",", settledEndpoints);
                    LogNoMappedClustersEndpointSettled(Logger, InstanceId, NodeId, EndpointId, cause, settled);
                }
                await _plugin.SubscribeNodeAsync(NodeId, ct);
                return true;
            }

            LogNoMappedClustersUnknownDevice(Logger, InstanceId, NodeId, EndpointId);
            return false;
        }

        private async Task ResolveEndpointNameAsync(CancellationToken ct)
        {
            if (_advertised.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation))
            {
                var bridgedJson = await _plugin.ReadClusterOrNullAsync(
                    NodeId, EndpointId, MatterClusterMapper.ClusterBridgedDeviceBasicInformation, ct);
                _bridgedName = RecordedBridgedName(bridgedJson, _node, EndpointId);
            }

            _endpointName = EndpointFriendlyName(_friendlyName, _bridgedName);
        }

        private bool FoldsAsSceneController(TypedDiscoveredDevice discovered)
        {
            var nodeIsBridgeRoot = _root.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
            var endpointIsBridged = _advertised.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation)
                || _attributes.ContainsKey(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);
            var wouldShrinkAggregate = _plugin.NodeHasFoldedSceneControllerAggregate(_node)
                && (!_plugin._buttonEndpointOrdinals.TryGetValue(NodeId, out var knownButtons) || knownButtons.Count > 1);
            return discovered is DiscoveredSceneControllerDevice && !nodeIsBridgeRoot && !endpointIsBridged
                && !wouldShrinkAggregate;
        }

        private async Task KeepSceneControllerAggregateAsync(TypedDiscoveredDevice discovered, CancellationToken ct)
        {
            Logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Degraded blind pass for folded scene controller {NodeId}: endpoint "
                + "{EndpointId} classified as {DeviceType} with {ClusterCount} mapped cluster(s) and EP0 exposed no "
                + "PartsList — NOT emitting {SourceId}; keeping the {AggregateSourceId} aggregate and its button "
                + "routing. A later readable pass re-emits.",
                InstanceId, NodeId, EndpointId, discovered.GetType().Name, _attributes.Count,
                _sourceId, DeviceSourceId(NodeId, RootEndpointId));
            await _plugin.SubscribeNodeAsync(NodeId, ct);
        }

        private async Task PublishAsync(TypedDiscoveredDevice discovered, CancellationToken ct)
        {
            _plugin._deviceFriendlyNames[_sourceId] = _endpointName;
            _plugin._deviceTypeIds[_sourceId] = ClassifiedDeviceTypeId(_allDeviceTypes, _deviceTypeId);
            if (_attributes.Count > 0)
                _plugin._knownClassifiedSources[_sourceId] = 0;

            await _plugin.PublishDiscoveredAsync(discovered, ct);

            if (Logger.IsEnabled(LogLevel.Information))
            {
                LogDiscoveryEmitted(
                    Logger, InstanceId, NodeId, _sourceId, discovered.GetType().Name, _attributes.Count);
            }
        }

        private async Task PersistInterviewAsync(CancellationToken ct)
        {
            if (!_node.IsIcd && _advertised.Contains(MatterClusterMapper.ClusterIcdManagement))
                _node = _node with { IsIcd = true };

            if (_advertised.Count == 0 && _allDeviceTypes.Count == 0) return;

            var toPersist = new List<StoredEndpointInterview>
            {
                new(EndpointId: EndpointId,
                    DeviceTypes: _allDeviceTypes.ToArray(),
                    ServerList: _advertised.ToArray(),
                    BridgedName: _bridgedName),
            };
            AddEp0BatteryInterviewIfPresent(toPersist, _root.Ep0PowerSourceJson, _root.ServerList, _root.DeviceTypes);

            var singleEndpointStructure = new[]
            {
                _root.Structure,
                new StoredEndpointStructure(
                    EndpointId,
                    _allDeviceTypes.ToArray(),
                    _advertised.ToArray(),
                    DescriptorRead: _descriptorSucceeded,
                    MatterEndpointOutcomes.Device,
                    await _plugin.ProbeManufacturerClustersAsync(NodeId, EndpointId, _advertised, ct)),
            };
            await _plugin.PersistEndpointInterviewsAsync(
                _node, toPersist.ToArray(), singleEndpointStructure, walkComplete: _descriptorSucceeded && _attributes.Count > 0, ct);
        }
    }

    private async Task<string?> ReadClusterOrNullAsync(
        ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        try
        {
            return await ReadClusterAsync(nodeId, endpointId, clusterId, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static IReadOnlyList<uint> ClustersToProbe(HashSet<uint>? advertisedSet) =>
        advertisedSet is null
            ? MatterClusterMapper.MappedClusterIds
            : MatterClusterMapper.MappedClusterIds.Where(advertisedSet.Contains).ToList();

    private async Task<Dictionary<uint, string>> ProbeMappedClustersAsync(
        ulong nodeId, ushort endpointId, string sourceId, IReadOnlyList<uint> clustersToProbe, CancellationToken ct)
    {
        var clusterAttributes = new Dictionary<uint, string>();
        foreach (var clusterId in clustersToProbe)
        {
            var attrJson = await ReadClusterOrNullAsync(nodeId, endpointId, clusterId, ct);
            if (!MatterClusterMapper.HasAnyAttribute(attrJson)) continue;
            clusterAttributes[clusterId] = attrJson!;
            _stateAccumulator.SeedCluster(sourceId, clusterId, attrJson!);
        }

        return clusterAttributes;
    }

    private int EvictUnadvertisedClusters(
        Dictionary<uint, string> clusterAttributes, string sourceId, HashSet<uint> advertisedSet)
    {
        var phantoms = clusterAttributes.Keys
            .Where(id => id != MatterClusterMapper.ClusterDescriptor && !advertisedSet.Contains(id))
            .ToList();
        foreach (var phantomId in phantoms)
        {
            clusterAttributes.Remove(phantomId);
            _stateAccumulator.EvictCluster(sourceId, phantomId);
        }

        return phantoms.Count;
    }

    private static TypedDiscoveredDevice MapEndpoint(
        string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> clusterAttributes,
        IReadOnlyList<uint> allDeviceTypes, uint deviceTypeId) =>
        allDeviceTypes.Count > 0
            ? MatterClusterMapper.Map(sourceId, friendlyName, clusterAttributes, allDeviceTypes)
            : MatterClusterMapper.Map(sourceId, friendlyName, clusterAttributes, deviceTypeId);
}
