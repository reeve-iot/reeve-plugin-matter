using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private async Task<PartsListWalkVerdict> EmitDiscoveryForPartsListAsync(
        StoredNode node, string friendlyName, IReadOnlyList<ushort> partsList,
        string? ep0PowerSourceJson, IReadOnlyList<uint> rootDeviceTypes, StoredEndpointStructure rootStructure,
        CancellationToken ct) =>
        await new PartsListWalk(this, node, friendlyName, partsList, ep0PowerSourceJson, rootDeviceTypes, rootStructure)
            .RunAsync(ct);

    private readonly record struct PartsListWalkVerdict(int EmittedCount, bool Degraded);

    private sealed record WalkedEndpoint(
        ushort Id,
        string SourceId,
        bool DescriptorSucceeded,
        IReadOnlyList<uint> AllDeviceTypes,
        uint DeviceTypeId,
        IReadOnlyList<uint> Advertised,
        HashSet<uint>? AdvertisedSet,
        IReadOnlyList<uint> ProbedClusters,
        StoredManufacturerCluster[]? Manufacturer,
        Dictionary<uint, string> Attributes,
        bool OnOffUnread,
        string FriendlyName,
        string? BridgedName,
        bool ReachedThroughBridge,
        TypedDiscoveredDevice Discovered,
        IReadOnlyList<ushort>? Parts = null,
        string? TagLabel = null,
        SwitchEndpointTag? SwitchTag = null)
    {
        public bool ShapesAsPowerSource => DescriptorSucceeded && MatterPlugin.IsPowerSourceEndpoint(AllDeviceTypes, Attributes.Keys);

        public StoredEndpointStructure Structure(string outcome) => new(
            Id, AllDeviceTypes.ToArray(), Advertised.ToArray(), DescriptorSucceeded, outcome, Manufacturer, Parts?.ToArray());
    }

    private readonly record struct DescriptorRead(string? Json, bool Succeeded, bool WasSlow);

    private sealed class PartsListWalk
    {
        private readonly MatterPlugin _plugin;
        private readonly StoredNode _node;
        private readonly string _friendlyName;
        private readonly IReadOnlyList<ushort> _partsList;
        private readonly string? _ep0PowerSourceJson;
        private readonly List<ushort> _walkable;
        private readonly int _pastCeiling;
        private readonly bool _nodeIsBridge;
        private readonly bool _ep1WasInPartsList;

        private readonly List<ushort> _applicationEndpoints = [];
        private readonly List<string> _observedEndpointTypes = [];
        private readonly List<ushort> _resolvedEndpoints = [];
        private readonly List<StoredEndpointInterview> _endpointInterviews = [];
        private readonly List<StoredEndpointStructure> _endpointStructures;
        private readonly List<string> _batteryTargets = [];
        private BatterySource? _batterySource;
        private StoredEndpointInterview? _utilityBatteryInterview;
        private ushort? _unansweredPowerSourceEndpoint;
        private HashSet<ushort> _batteryEndpoints = [];
        private readonly List<(ushort EndpointId, string FriendlyName, string? SwitchJson)> _buttonEndpoints = [];
        private readonly Dictionary<ushort, SwitchEndpointTag> _switchTags = [];
        private readonly HashSet<ushort> _answeredButUnread = [];
        private readonly List<StripCandidate> _switchCandidates = [];
        private readonly List<WalkedEndpoint> _held = [];
        private readonly List<WalkedEndpoint> _applianceCandidates = [];
        private readonly List<ChannelCandidate> _channelNodes = [];
        private IReadOnlyList<StoredComposition> _channelCompositions = [];
        private readonly Dictionary<ushort, WalkedEndpoint> _candidateEndpoints = [];
        private readonly Dictionary<ushort, IReadOnlyList<ushort>> _bridgedNodeParts = [];
        private readonly Dictionary<ushort, string> _bridgedNodeNames = [];

        private bool _walkWasDegraded;
        private bool _ep1CarriesNoDevice;
        private bool _bridgeSeen;
        private int _consecutiveSilent;
        private ushort[] _stripBefore = [];
        private ushort[]? _foldedButtonEndpoints;
        private StoredDial[]? _dials;
        private HashSet<ushort> _noVerdict = [];
        private IReadOnlyList<StoredComposition> _compositions = [];
        private ushort[]? _switchMembers;
        private bool _keepExistingAggregate;

        public PartsListWalk(
            MatterPlugin plugin, StoredNode node, string friendlyName, IReadOnlyList<ushort> partsList,
            string? ep0PowerSourceJson, IReadOnlyList<uint> rootDeviceTypes, StoredEndpointStructure rootStructure)
        {
            _plugin = plugin;
            _node = node;
            _friendlyName = friendlyName;
            _partsList = partsList;
            _ep0PowerSourceJson = ep0PowerSourceJson;
            _walkable = WalkableParts(partsList);
            _pastCeiling = CountPastWalkCeiling(partsList);
            _endpointStructures = [rootStructure];
            _ep1WasInPartsList = partsList.Contains(DefaultApplicationEndpointId);
            _nodeIsBridge = rootDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
            _bridgeSeen = _nodeIsBridge;
        }

        private ILogger Logger => _plugin._logger;

        private Guid InstanceId => _plugin._instanceId;

        private ulong NodeId => _node.NodeId;

        private int? PastCeilingOrNull => _pastCeiling > 0 ? _pastCeiling : null;

        private bool EveryEndpointRead => !_walkWasDegraded && _noVerdict.Count == 0 && _pastCeiling == 0;

        public async Task<PartsListWalkVerdict> RunAsync(CancellationToken ct)
        {
            WarnPastCeiling();
            await _plugin.EnsureStripLoadedAsync(NodeId, ct, current: true);
            await _plugin.EnsureCompositionLoadedAsync(NodeId, ct, current: true);
            _stripBefore = _plugin.KnownStrip(_node);
            if (_stripBefore.Length > 0) _plugin._stripEndpoints.TryAdd(NodeId, _stripBefore);

            await WalkEndpointsAsync(ct);

            var resolvedSet = _resolvedEndpoints.ToHashSet();
            _noVerdict = _partsList.Where(ep => !resolvedSet.Contains(ep) || _answeredButUnread.Contains(ep)).ToHashSet();

            HoldSeparateCandidates();
            await ComposeEndpointsAsync(ct);
            await FoldSwitchEndpointsAsync(ct);
            await SettleSceneControllerAsync(ct);
            RestoreLastVerdictsOfUnreadEndpoints();
            await PersistAsync(ct);

            if (_endpointStructures.Count > 0 && !_plugin.DescribingOnly) await _plugin.ReapplyVendorPacksAsync(NodeId, ct);

            if (_batteryTargets.Count > 0)
                _plugin.SetBatteryTargets(NodeId, _batteryTargets, _batterySource?.EndpointId ?? RootEndpointId);
            else
                _plugin.ClearBatteryTargets(NodeId);

            if (_batterySource is not null && _batteryTargets.Count == 0 && EveryEndpointRead)
                _plugin._nodesWithoutBatteryTarget[NodeId] = 0;

            if (_unansweredPowerSourceEndpoint is { } waitingOn && _batteryTargets.Count == 0)
                _plugin._nodesAwaitingBatterySource[NodeId] = waitingOn;

            await RetireEndpointOneAsync(ct);

            if (_pastCeiling > 0 || _node.EndpointsPastWalkCeiling > 0)
                await _plugin.SyncPartsListCeilingIssueAsync(ct);

            await _plugin.SyncNoUsableEndpointsIssueAsync(
                _node, _friendlyName, _applicationEndpoints.Count + (_keepExistingAggregate ? 1 : 0),
                _observedEndpointTypes, ct);

            await _plugin.SubscribeNodeAsync(NodeId, ct);

            await EmitEndpointStatesAsync(ct);

            return new PartsListWalkVerdict(_applicationEndpoints.Count, _walkWasDegraded);
        }

        private void WarnPastCeiling()
        {
            if (_pastCeiling <= 0) return;
            Logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} lists {Listed} endpoints in its PartsList; discovery reads "
                + "the first {Ceiling}, so {PastCeiling} endpoint(s) get no device.",
                InstanceId, NodeId, _walkable.Count + _pastCeiling, MaxWalkedEndpoints, _pastCeiling);
        }

        private async Task WalkEndpointsAsync(CancellationToken ct)
        {
            var read = new List<WalkedEndpoint>();
            var stoppedAt = -1;
            for (var walkIndex = 0; walkIndex < _walkable.Count; walkIndex++)
            {
                if (_consecutiveSilent >= SilentEndpointsBeforeStopping)
                {
                    stoppedAt = walkIndex;
                    break;
                }

                read.Add(await ReadEndpointAsync(_walkable[walkIndex], ct));
            }

            SettleBattery(read);
            if (_batterySource is null) NoteUnansweredPowerSource(read);
            foreach (var endpoint in read)
                await PlaceEndpointAsync(AttachBattery(endpoint), ct);
            await SettleApplianceChannelsAsync(stoppedAt >= 0, ct);

            if (stoppedAt >= 0) StopWalk(stoppedAt);
        }

        private async Task SettleApplianceChannelsAsync(bool walkCut, CancellationToken ct)
        {
            if (_applianceCandidates.Count == 0) return;
            var complete = !walkCut && !_walkWasDegraded && _pastCeiling == 0 && !_bridgeSeen;
            var nodes = _channelNodes.Append(ChannelCandidate.Of(RootEndpointId, [], [], _partsList)).ToList();
            var decided = complete ? MatterAbsorption.Decide(nodes) : [];
            var present = _applianceCandidates.Select(c => c.Id).ToHashSet();
            var previous = _plugin.KnownCompositions(_node)
                .Where(MatterAbsorption.IsAbsorbed)
                .Where(c => present.Contains(c.Anchor) || c.Members.Any(m => present.Contains(m.EndpointId)))
                .ToList();
            var chosen = complete ? decided : previous;
            var adopted = chosen.SelectMany(c => c.Members.Select(m => m.EndpointId).Append(c.Anchor)).ToHashSet();

            var labelled = new List<StoredComposition>();
            foreach (var composition in chosen)
            {
                var members = new List<StoredComposedMember>();
                foreach (var member in composition.Members)
                {
                    var walked = _applianceCandidates.FirstOrDefault(c => c.Id == member.EndpointId);
                    var label = walked is null
                        ? member.Label
                        : await _plugin.ReadEndpointLabelAsync(NodeId, walked.Id, walked.Advertised, ct) ?? walked.TagLabel;
                    members.Add(member with { Label = label });
                }

                labelled.Add(composition with { Members = [.. members] });
            }

            _channelCompositions = labelled;
            foreach (var candidate in _applianceCandidates)
            {
                if (adopted.Contains(candidate.Id))
                {
                    RegisterDevice(candidate);
                    _held.Add(candidate);
                }
                else
                {
                    PlaceOrdinaryEndpoint(candidate);
                }
            }
        }

        private bool IsPowerSourceEndpoint(WalkedEndpoint endpoint) => !_bridgeSeen && endpoint.ShapesAsPowerSource;

        private void SettleBattery(IReadOnlyList<WalkedEndpoint> read)
        {
            if (_ep0PowerSourceJson != null)
            {
                _batterySource = new BatterySource(RootEndpointId, _ep0PowerSourceJson);
            }
            else if (!_bridgeSeen)
            {
                var sources = read
                    .Where(e => IsPowerSourceEndpoint(e)
                        && MatterClusterMapper.PowerSourceHasBattery(e.Attributes[MatterClusterMapper.ClusterPowerSource]))
                    .ToList();
                if (sources.Count == 0) return;
                var chosenSource = ChooseBatterySource(sources.Select(e =>
                    new BatterySource(e.Id, e.Attributes[MatterClusterMapper.ClusterPowerSource])))!.Value;
                if (sources.Count > 1)
                    LogSeveralBatteryPowerSources(Logger, InstanceId, NodeId, chosenSource.EndpointId, sources.Count);
                var chosen = sources.First(e => e.Id == chosenSource.EndpointId);
                _batterySource = chosenSource;
                _utilityBatteryInterview = new StoredEndpointInterview(
                    chosen.Id, chosen.AllDeviceTypes.ToArray(), chosen.Advertised.ToArray());
            }

            if (_batterySource is not { } source) return;
            var applicationEndpoints = read
                .Where(e => e.Attributes.Count > 0 && !IsPowerSourceEndpoint(e))
                .Select(e => new BatteryCandidate(e.Id, e.Attributes.ContainsKey(MatterClusterMapper.ClusterPowerSource)))
                .ToList();
            _batteryEndpoints = BatteryTargetEndpoints(source, applicationEndpoints);
        }

        private void NoteUnansweredPowerSource(IReadOnlyList<WalkedEndpoint> read)
        {
            if (_bridgeSeen) return;
            var waiting = read.Where(e => e.DescriptorSucceeded
                    && MatterClusterMapper.IsPowerSourceDeviceTypeList(e.AllDeviceTypes)
                    && e.Advertised.Contains(MatterClusterMapper.ClusterPowerSource)
                    && !e.Attributes.ContainsKey(MatterClusterMapper.ClusterPowerSource)
                    && e.Advertised.Where(MatterClusterMapper.IsMappedCluster)
                        .All(id => id is MatterClusterMapper.ClusterPowerSource or MatterClusterMapper.ClusterDescriptor))
                .OrderBy(e => e.Id)
                .FirstOrDefault();
            if (waiting is null) return;

            _unansweredPowerSourceEndpoint = waiting.Id;
            _utilityBatteryInterview = new StoredEndpointInterview(
                waiting.Id, waiting.AllDeviceTypes.ToArray(), waiting.Advertised.ToArray());
        }

        private WalkedEndpoint AttachBattery(WalkedEndpoint endpoint)
        {
            if (_batterySource is not { } source || !_batteryEndpoints.Contains(endpoint.Id)) return endpoint;

            endpoint.Attributes[MatterClusterMapper.ClusterPowerSource] = source.PowerSourceJson;
            _plugin._stateAccumulator.SeedCluster(
                endpoint.SourceId, MatterClusterMapper.ClusterPowerSource, source.PowerSourceJson);
            _batteryTargets.Add(endpoint.SourceId);
            return endpoint with
            {
                Discovered = MapEndpoint(
                    endpoint.SourceId, endpoint.FriendlyName, endpoint.Attributes, endpoint.AllDeviceTypes,
                    endpoint.DeviceTypeId),
            };
        }

        private string? AggregateBatteryJson => _batterySource switch
        {
            null => null,
            { IsRoot: true } root => root.PowerSourceJson,
            { } utility => _buttonEndpoints.Any(b => _batteryEndpoints.Contains(b.EndpointId))
                ? utility.PowerSourceJson
                : null,
        };

        private void StopWalk(int walkIndex)
        {
            var notRead = _walkable.Skip(walkIndex).ToList();
            _walkWasDegraded = true;
            _endpointStructures.AddRange(notRead.Select(ep => new StoredEndpointStructure(
                ep, [], [], DescriptorRead: false, MatterEndpointOutcomes.NotRead)));
            Logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} stopped answering during its PartsList walk: "
                + "{Silent} endpoints in a row answered nothing, slowly, so the remaining {NotRead} were not read. "
                + "Their devices are kept; a later walk reads them.",
                InstanceId, NodeId, _consecutiveSilent, notRead.Count);
        }

        private async Task<WalkedEndpoint> ReadEndpointAsync(ushort endpointId, CancellationToken ct)
        {
            var sourceId = DeviceSourceId(NodeId, endpointId);
            var descriptor = await ReadDescriptorAsync(endpointId, ct);
            var allDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(descriptor.Json);
            NoteDescriptor(endpointId, descriptor.Succeeded, allDeviceTypes);
            var deviceTypeId = MatterClusterMapper.TryParseDescriptorDeviceType(descriptor.Json, out var parsedType)
                ? parsedType
                : _node.DeviceTypeId;
            var advertised = MatterClusterMapper.ParseServerList(descriptor.Json);
            var manufacturer = await _plugin.ProbeManufacturerClustersAsync(NodeId, endpointId, advertised, ct);

            var advertisedSet = advertised.Count > 0 ? new HashSet<uint>(advertised) : null;
            var clustersToProbe = MatterClusterMapper.ClustersUsedBy(ClustersToProbe(advertisedSet), allDeviceTypes);
            var attributes = await _plugin.ProbeMappedClustersAsync(NodeId, endpointId, sourceId, clustersToProbe, ct);

            var onOffUnread = NoteAnsweredButUnread(endpointId, descriptor.Succeeded, advertisedSet, attributes);

            var silent = !descriptor.Succeeded && attributes.Count == 0 && descriptor.WasSlow;
            _consecutiveSilent = silent ? _consecutiveSilent + 1 : 0;

            if (descriptor.Succeeded && advertisedSet is not null)
                _plugin.EvictUnadvertisedClusters(attributes, sourceId, advertisedSet);
            attributes.Remove(MatterClusterMapper.ClusterDescriptor);

            var isBridged = NoteBridge(endpointId, descriptor, allDeviceTypes, advertisedSet, attributes);
            var bridgedName = isBridged ? await ReadBridgedNameAsync(endpointId, attributes, ct) : null;
            if (!string.IsNullOrEmpty(bridgedName)) _bridgedNodeNames[endpointId] = bridgedName;
            var friendlyName = isBridged ? EndpointFriendlyName(_friendlyName, bridgedName) : _friendlyName;

            var discovered = MapEndpoint(sourceId, friendlyName, attributes, allDeviceTypes, deviceTypeId);
            return new WalkedEndpoint(
                endpointId, sourceId, descriptor.Succeeded, allDeviceTypes, deviceTypeId, advertised, advertisedSet,
                clustersToProbe, manufacturer, attributes, onOffUnread, friendlyName, bridgedName, isBridged, discovered,
                descriptor.Succeeded ? MatterClusterMapper.ParsePartsList(descriptor.Json) : null,
                MatterApplianceChannelLabels.TagLabel(descriptor.Json),
                MatterDials.ReadTag(descriptor.Json));
        }

        private bool NoteAnsweredButUnread(
            ushort endpointId, bool descriptorSucceeded, HashSet<uint>? advertisedSet, Dictionary<uint, string> attributes)
        {
            bool Unread(uint cluster) =>
                descriptorSucceeded && advertisedSet?.Contains(cluster) == true && !attributes.ContainsKey(cluster);

            var onOffUnread = Unread(MatterClusterMapper.ClusterOnOff);
            if (onOffUnread || Unread(MatterClusterMapper.ClusterSwitch)) MarkAnsweredButUnread(endpointId);
            return onOffUnread;
        }

        private bool NoteBridge(
            ushort endpointId, DescriptorRead descriptor, IReadOnlyList<uint> allDeviceTypes,
            HashSet<uint>? advertisedSet, Dictionary<uint, string> attributes)
        {
            var isBridged = advertisedSet?.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation) == true
                || attributes.ContainsKey(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);
            _bridgeSeen |= isBridged;
            if (descriptor.Succeeded && (isBridged || allDeviceTypes.Contains(MatterClusterMapper.DeviceTypeBridgedNode)))
                _bridgedNodeParts[endpointId] = MatterClusterMapper.ParsePartsList(descriptor.Json);
            return isBridged;
        }

        private async Task<DescriptorRead> ReadDescriptorAsync(ushort endpointId, CancellationToken ct)
        {
            var startedAt = _plugin._timeProvider.GetUtcNow();
            var json = await _plugin.ReadClusterOrNullAsync(NodeId, endpointId, MatterClusterMapper.ClusterDescriptor, ct);
            var succeeded = MatterClusterMapper.HasAnyAttribute(json);
            var wasSlow = _plugin._timeProvider.GetUtcNow() - startedAt >= SlowReadThreshold;
            return new DescriptorRead(json, succeeded, wasSlow);
        }

        private void NoteDescriptor(ushort endpointId, bool succeeded, IReadOnlyList<uint> allDeviceTypes)
        {
            if (succeeded)
                _resolvedEndpoints.Add(endpointId);
            else
                _walkWasDegraded = true;

            _bridgeSeen |= allDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
            if (!succeeded) return;
            _observedEndpointTypes.Add(allDeviceTypes.Count > 0
                ? $"ep{endpointId}: {string.Join(" + ", allDeviceTypes.Select(DescribeDeviceType))}"
                : $"ep{endpointId}: no device type advertised");
        }

        private async Task<string?> ReadBridgedNameAsync(
            ushort endpointId, Dictionary<uint, string> attributes, CancellationToken ct)
        {
            var bridgedJson = attributes.Remove(MatterClusterMapper.ClusterBridgedDeviceBasicInformation, out var known)
                ? known
                : await _plugin.ReadClusterOrNullAsync(
                    NodeId, endpointId, MatterClusterMapper.ClusterBridgedDeviceBasicInformation, ct);
            return RecordedBridgedName(bridgedJson, _node, endpointId);
        }

        private void MarkAnsweredButUnread(ushort endpointId)
        {
            _walkWasDegraded = true;
            _answeredButUnread.Add(endpointId);
        }

        private WalkedEndpoint InheritBridgedNodeName(WalkedEndpoint endpoint)
        {
            if (!string.IsNullOrEmpty(endpoint.BridgedName) || !_bridgeSeen) return endpoint;
            var owners = MatterComposition.BridgedNodeOwners(_bridgedNodeParts);
            if (!owners.TryGetValue(endpoint.Id, out var owner) || owner == endpoint.Id
                || !_bridgedNodeNames.TryGetValue(owner, out var name))
                return endpoint;
            return endpoint with
            {
                BridgedName = name,
                FriendlyName = name,
                Discovered = MapEndpoint(
                    endpoint.SourceId, name, endpoint.Attributes, endpoint.AllDeviceTypes, endpoint.DeviceTypeId),
            };
        }

        private async Task PlaceEndpointAsync(WalkedEndpoint endpoint, CancellationToken ct)
        {
            endpoint = InheritBridgedNodeName(endpoint);
            if (IsPowerSourceEndpoint(endpoint))
            {
                await RecordPowerSourceEndpointAsync(endpoint, ct);
                return;
            }

            var candidate = ChannelCandidate.Of(endpoint.Id, endpoint.AllDeviceTypes, endpoint.Advertised, endpoint.Parts);
            _channelNodes.Add(candidate);
            if (!_nodeIsBridge && !endpoint.ReachedThroughBridge && endpoint.DescriptorSucceeded
                && MatterAbsorption.Participates(candidate))
            {
                _applianceCandidates.Add(endpoint);
                return;
            }

            PlaceOrdinaryEndpoint(endpoint);
        }

        private void PlaceOrdinaryEndpoint(WalkedEndpoint endpoint)
        {
            if (endpoint.Attributes.Count == 0)
            {
                RecordUtilityEndpoint(endpoint);
                return;
            }

            _plugin.CacheSwitchFeatureMap(NodeId, endpoint.Id, endpoint.Attributes);

            if (endpoint.Discovered is DiscoveredSceneControllerDevice && !_nodeIsBridge && !endpoint.ReachedThroughBridge)
            {
                FoldButton(endpoint);
                return;
            }

            if (endpoint.OnOffUnread && _stripBefore.Contains(endpoint.Id))
            {
                _endpointStructures.Add(endpoint.Structure(MatterEndpointOutcomes.Device));
                return;
            }

            RegisterDevice(endpoint);

            if (IsSingleChannelPlug(endpoint.Discovered) && !endpoint.ReachedThroughBridge)
            {
                _switchCandidates.Add(new StripCandidate(endpoint.Id, endpoint.Discovered, endpoint.Advertised));
                _candidateEndpoints[endpoint.Id] = endpoint;
                return;
            }

            _held.Add(endpoint);
        }

        private async Task RecordPowerSourceEndpointAsync(WalkedEndpoint endpoint, CancellationToken ct)
        {
            if (endpoint.Id == DefaultApplicationEndpointId) _ep1CarriesNoDevice = true;
            await _plugin.RetirePowerSourceEndpointDeviceAsync(endpoint.SourceId, ct);
            _endpointStructures.Add(endpoint.Structure(MatterEndpointOutcomes.PowerSource));
        }

        private void RecordUtilityEndpoint(WalkedEndpoint endpoint)
        {
            var advertisedApplicationClusters =
                endpoint.ProbedClusters.Any(id => id != MatterClusterMapper.ClusterDescriptor);
            if (endpoint.DescriptorSucceeded && advertisedApplicationClusters)
                MarkAnsweredButUnread(endpoint.Id);

            if (endpoint.Id == DefaultApplicationEndpointId)
                _ep1CarriesNoDevice = !advertisedApplicationClusters;

            _endpointStructures.Add(endpoint.Structure(endpoint.DescriptorSucceeded
                ? MatterEndpointOutcomes.Utility
                : MatterEndpointOutcomes.Unreadable));
            LogUtilityEndpointSkipped(Logger, InstanceId, endpoint.Id, NodeId);
        }

        private void FoldButton(WalkedEndpoint endpoint)
        {
            _buttonEndpoints.Add((endpoint.Id, endpoint.FriendlyName,
                endpoint.Attributes.GetValueOrDefault(MatterClusterMapper.ClusterSwitch)));
            if (endpoint.SwitchTag is { } tag) _switchTags[endpoint.Id] = tag;
            _batteryTargets.Remove(endpoint.SourceId);
            _endpointStructures.Add(endpoint.Structure(MatterEndpointOutcomes.Folded));
            LogSceneControllerButtonFolded(Logger, InstanceId, NodeId, endpoint.Id, NodeId);
        }

        private void RegisterDevice(WalkedEndpoint endpoint)
        {
            _plugin._deviceFriendlyNames[endpoint.SourceId] = endpoint.FriendlyName;
            _plugin._deviceTypeIds[endpoint.SourceId] = ClassifiedDeviceTypeId(endpoint.AllDeviceTypes, endpoint.DeviceTypeId);
            _plugin._knownClassifiedSources[endpoint.SourceId] = 0;
            _applicationEndpoints.Add(endpoint.Id);

            if (endpoint.Advertised.Count > 0 || endpoint.AllDeviceTypes.Count > 0)
            {
                _endpointInterviews.Add(new StoredEndpointInterview(
                    EndpointId: endpoint.Id,
                    DeviceTypes: endpoint.AllDeviceTypes.ToArray(),
                    ServerList: endpoint.Advertised.ToArray(),
                    BridgedName: endpoint.BridgedName));
            }

            _endpointStructures.Add(endpoint.Structure(MatterEndpointOutcomes.Device));
        }

        private ushort GroupOf(ushort endpointId) =>
            !_bridgeSeen ? RootEndpointId
            : _bridgedNodeOwners.TryGetValue(endpointId, out var owner) ? owner
            : endpointId;

        private IReadOnlyDictionary<ushort, ushort> _bridgedNodeOwners = new Dictionary<ushort, ushort>();

        private bool _stampsRunningBuild;

        private async Task ComposeEndpointsAsync(CancellationToken ct)
        {
            _bridgedNodeOwners = MatterComposition.BridgedNodeOwners(_bridgedNodeParts);
            var groupingKnown = !_bridgeSeen || _noVerdict.All(ep =>
                _answeredButUnread.Contains(ep) || _bridgedNodeOwners.TryGetValue(ep, out var owner) && owner != ep);
            (_compositions, _stampsRunningBuild) = await _plugin.PublishHeldEndpointsAsync(
                _node, _held, GroupOf, groupingKnown, _noVerdict, _partsList, _channelCompositions, ct);

            var members = MatterComposition.RetiredEndpoints(_compositions);
            _applicationEndpoints.RemoveAll(members.Contains);
            _endpointInterviews.RemoveAll(iv => members.Contains(iv.EndpointId));
            Reclassify(
                row => members.Contains(row.EndpointId) && row.Outcome == MatterEndpointOutcomes.Device,
                MatterEndpointOutcomes.Component);
        }

        private void HoldSeparateCandidates()
        {
            if (_switchCandidates.Count == 0
                || !_plugin.StripStaysSeparate(_node, _switchCandidates, _bridgeSeen, _noVerdict)) return;
            _held.AddRange(_switchCandidates.Select(c => _candidateEndpoints[c.EndpointId]));
            _switchCandidates.Clear();
        }

        private async Task FoldSwitchEndpointsAsync(CancellationToken ct)
        {
            _switchMembers = await _plugin.PublishSwitchEndpointsAsync(
                _node, _switchCandidates, _bridgeSeen, _noVerdict, _partsList, _batteryTargets, ct);
            if (_switchMembers is not { } folded) return;

            Reclassify(
                row => row.EndpointId != folded.Min() && folded.Contains(row.EndpointId)
                    && row.Outcome == MatterEndpointOutcomes.Device,
                MatterEndpointOutcomes.Channel);
        }

        private void Reclassify(Func<StoredEndpointStructure, bool> applies, string outcome)
        {
            for (var i = 0; i < _endpointStructures.Count; i++)
            {
                var row = _endpointStructures[i];
                if (applies(row))
                    _endpointStructures[i] = row with { Outcome = outcome };
            }
        }

        private async Task SettleSceneControllerAsync(CancellationToken ct)
        {
            _keepExistingAggregate = _buttonEndpoints.Count > 0 && _noVerdict.Count > 0
                && _plugin.NodeHasFoldedSceneControllerAggregate(_node);
            if (_keepExistingAggregate)
            {
                KeepExistingAggregate();
            }
            else if (_buttonEndpoints.Count > 0)
            {
                await EmitSceneControllerAggregateAsync(ct);
            }
            else if (EveryEndpointRead && !_plugin.DescribingOnly && _plugin.NodeHasFoldedSceneControllerAggregate(_node))
            {
                await RetireSceneControllerAggregateAsync(ct);
            }
            else if (!_plugin._buttonEndpointOrdinals.ContainsKey(NodeId))
            {
                _plugin._buttonEndpointOrdinals.TryRemove(NodeId, out _);
            }
            else
            {
                Logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Degraded interview for folded scene controller {NodeId}: no button "
                    + "endpoints readable this pass — KEEPING the existing button-ordinal map so presses keep routing "
                    + "to {SourceId}. A later successful re-interview replaces it.",
                    InstanceId, NodeId, DeviceSourceId(NodeId, RootEndpointId));
            }
        }

        private async Task RetireSceneControllerAggregateAsync(CancellationToken ct)
        {
            var source = DeviceSourceId(NodeId, RootEndpointId);
            await _plugin._host.DeviceEvents.DeviceRemovedAsync(source, ct);
            _plugin.ForgetFoldedAggregate(NodeId, source);
            _foldedButtonEndpoints = [];
            _dials = [];
        }

        private void KeepExistingAggregate()
        {
            if (AggregateBatteryJson != null)
                _batteryTargets.Add(DeviceSourceId(NodeId, RootEndpointId));
            Logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Partial interview for folded scene controller {NodeId}: {Unread} "
                + "endpoint(s) gave no reading, so {SourceId} and its button routing are kept as they were.",
                InstanceId, NodeId, _noVerdict.Count, DeviceSourceId(NodeId, RootEndpointId));
        }

        private async Task EmitSceneControllerAggregateAsync(CancellationToken ct)
        {
            _dials = _noVerdict.Count == 0 ? MatterDials.Recognise(_switchTags) : null;
            var folded = await _plugin.EmitFoldedSceneControllerAggregateAsync(
                _node, _friendlyName, _buttonEndpoints, _dials ?? [], AggregateBatteryJson,
                ordinalsAreAuthoritative: true, ct);
            _foldedButtonEndpoints = folded.FoldedButtonEndpoints;
            if (AggregateBatteryJson != null)
                _batteryTargets.Add(folded.SourceId);
            _applicationEndpoints.Add(RootEndpointId);
        }

        private void RestoreLastVerdictsOfUnreadEndpoints()
        {
            var previousStructure = new Dictionary<ushort, StoredEndpointStructure>();
            foreach (var previous in _node.EndpointStructure ?? []) previousStructure.TryAdd(previous.EndpointId, previous);
            for (var i = 0; i < _endpointStructures.Count; i++)
            {
                var row = _endpointStructures[i];
                if (row.Outcome is not (MatterEndpointOutcomes.Device or MatterEndpointOutcomes.Folded
                        or MatterEndpointOutcomes.Channel or MatterEndpointOutcomes.Component)
                    && _noVerdict.Contains(row.EndpointId)
                    && previousStructure.TryGetValue(row.EndpointId, out var lastVerdict))
                    _endpointStructures[i] = lastVerdict;
            }
        }

        private async Task PersistAsync(CancellationToken ct)
        {
            var stored = true;
            if (_applicationEndpoints.Count > 0)
                stored = await PersistWalkAsync(ct);
            else if (_endpointStructures.Count > 0)
                stored = await PersistStructureAsync(ct);

            if (_foldedButtonEndpoints is null) return;

            _plugin.SeedLastUsedDial(_node);
            _plugin.CommitDials(NodeId, _dials, stored);
        }

        private async Task<bool> PersistWalkAsync(CancellationToken ct)
        {
            AddEp0BatteryInterviewIfPresent(_endpointInterviews, _ep0PowerSourceJson);
            if (_utilityBatteryInterview is { } utilityInterview) _endpointInterviews.Add(utilityInterview);
            var keptEndpoints = _node.Endpoints?.Where(ep =>
                _noVerdict.Contains(ep)
                || ((_keepExistingAggregate || _foldedButtonEndpoints is null) && ep == RootEndpointId)) ?? [];
            var keptInterviews = _node.EndpointInterviews?.Where(iv =>
                _noVerdict.Contains(iv.EndpointId)
                && _endpointInterviews.All(fresh => fresh.EndpointId != iv.EndpointId)) ?? [];
            try
            {
                await _plugin._fabricStore.UpdateNodeAsync(
                    NodeId, baseNode => WalkResult(baseNode, keptEndpoints, keptInterviews), createIfNeverHere: _node,
                    ct: ct);
                if (_stampsRunningBuild && _compositions.Count > 0) _plugin._compositionBuilds[NodeId] = RunningBuild;
                return true;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                Logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Could not persist Endpoints/Interviews for node {NodeId} — removal fallback will use [1].",
                    InstanceId, NodeId);
                return false;
            }
        }

        private StoredNode WalkResult(
            StoredNode baseNode, IEnumerable<ushort> keptEndpoints, IEnumerable<StoredEndpointInterview> keptInterviews) =>
            baseNode with
            {
                Endpoints = _applicationEndpoints.Union(keptEndpoints).ToArray(),
                EndpointInterviews = _endpointInterviews.Count > 0 || keptInterviews.Any()
                    ? _endpointInterviews.Concat(keptInterviews).ToArray()
                    : null,
                KnownPartsList = _resolvedEndpoints.Count > 0 ? _resolvedEndpoints.ToArray() : null,
                FoldedButtonEndpoints = _foldedButtonEndpoints ?? baseNode.FoldedButtonEndpoints,
                Dials = _foldedButtonEndpoints is null ? baseNode.Dials : _dials,
                LastUsedDial = KeptLastUsedDial(baseNode),
                Compositions = _compositions.Count > 0 ? _compositions.ToArray() : null,
                CompositionBuild = _compositions.Count == 0 ? null : _stampsRunningBuild ? MatterPlugin.RunningBuild : baseNode.CompositionBuild,
                EndpointStructure = _endpointStructures.Count > 0 ? _endpointStructures.ToArray() : baseNode.EndpointStructure,
                EndpointsPastWalkCeiling = PastCeilingOrNull,
                WalkComplete = EveryEndpointRead,
            };

        private int? KeptLastUsedDial(StoredNode stored)
        {
            var used = _plugin._lastUsedDials.TryGetValue(NodeId, out var remembered) ? remembered : stored.LastUsedDial;
            return _foldedButtonEndpoints is null || _dials is null || used <= _dials.Length ? used : null;
        }

        private async Task<bool> PersistStructureAsync(CancellationToken ct)
        {
            try
            {
                await _plugin._fabricStore.UpdateNodeAsync(NodeId, stored => stored with
                {
                    EndpointStructure = _endpointStructures.ToArray(),
                    Dials = _foldedButtonEndpoints is null ? stored.Dials : _dials,
                    LastUsedDial = KeptLastUsedDial(stored),
                    EndpointsPastWalkCeiling = PastCeilingOrNull,
                    WalkComplete = EveryEndpointRead,
                }, createIfNeverHere: _node, ct: ct);
                return true;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                Logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Could not persist the endpoint structure for node {NodeId}.",
                    InstanceId, NodeId);
                return false;
            }
        }

        private async Task RetireEndpointOneAsync(CancellationToken ct)
        {
            var ep1Absent = !_ep1WasInPartsList
                && !_buttonEndpoints.Any(b => b.EndpointId == DefaultApplicationEndpointId);
            if (!(ep1Absent || _ep1CarriesNoDevice) || _plugin.DescribingOnly) return;

            var ep1SourceId = DeviceSourceId(NodeId, DefaultApplicationEndpointId);
            if (Logger.IsEnabled(LogLevel.Information))
            {
                LogEndpointOneRemoval(
                    Logger, InstanceId, NodeId, _ep1WasInPartsList ? "utility endpoint" : "not in PartsList", ep1SourceId);
            }

            var stripKeepsEp1 = _stripBefore.Length > 0 && _stripBefore.Min() == DefaultApplicationEndpointId
                && _switchMembers is not null;
            if (!stripKeepsEp1) await _plugin._host.DeviceEvents.DeviceRemovedAsync(ep1SourceId, ct);
            _plugin._stateAccumulator.Remove(ep1SourceId);
            _plugin._lastEmitted.TryRemove(ep1SourceId, out _);
            _plugin._deviceFriendlyNames.TryRemove(ep1SourceId, out _);
            _plugin._deviceTypeIds.TryRemove(ep1SourceId, out _);
            _plugin._knownClassifiedSources[ep1SourceId] = 0;
            _plugin.ForgetRoomPublication(ep1SourceId);
        }

        private async Task EmitEndpointStatesAsync(CancellationToken ct)
        {
            foreach (var epId in _applicationEndpoints)
            {
                if (_plugin.IsNonAnchorStripMember(NodeId, epId)) continue;
                var epSourceId = DeviceSourceId(NodeId, epId);
                var epFriendlyName = _plugin._deviceFriendlyNames.TryGetValue(epSourceId, out var name) ? name : _friendlyName;
                await _plugin.EmitTypedStateAsync(epSourceId, _node.Id, epFriendlyName, rawVendorPayload: null, ct);
            }
        }
    }
}
