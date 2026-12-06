using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Reeve.Adapters.Protocol;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Cameras;
using Reeve.PluginAbstractions.Devices;
using Reeve.PluginAbstractions.Diagnostics;
using Reeve.PluginAbstractions.Navigation;
using Reeve.PluginAbstractions.Onboarding;
using Reeve.PluginAbstractions.Views;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
    : IInputPlugin, IOutputPlugin, IPluginDiagnostics, IPluginDiagnosticsView, IDeviceSourceRemovalHandler,
      IInstanceActionFlowProvider, IPluginViewProvider, IPluginNavigationProvider,
      IDeviceOnboardingProvider, IAdapterDataFrameIngestor, ICameraWebRtcSource, ICameraPlaneIngestSource
{
    private const string AdapterType = "matter";

    internal const string AdapterWorkloadId = "matter-adapter";

    internal const ushort DefaultApplicationEndpointId = 1;

    internal const ushort RootEndpointId = 0;

    internal const uint OnOffCommandOff = 0x00;
    internal const uint OnOffCommandOn = 0x01;
    internal const uint OnOffCommandToggle = 0x02;

    internal const uint PtzCommandMptzSetPosition = 0x00;
    internal const uint PtzCommandMptzMoveToPreset = 0x02;

    internal const uint AttrLevelControlCurrentLevel = 0x0000;
    internal const uint AttrColorControlCurrentHue = 0x0000;
    internal const uint AttrColorControlCurrentSaturation = 0x0001;
    internal const uint AttrColorControlColorTemperatureMireds = 0x0007;
    internal const uint AttrColorControlCurrentX = 0x0003;
    internal const uint AttrColorControlCurrentY = 0x0004;
    internal const uint LevelControlCommandMoveToLevel = 0x00;
    internal const uint LevelControlCommandMoveToLevelWithOnOff = 0x04;
    internal const uint ColorControlCommandMoveToHueAndSaturation = 0x06;
    internal const uint ColorControlCommandMoveToColor = 0x07;
    internal const uint ColorControlCommandMoveToColorTemperature = 0x0A;
    internal const uint ColorControlOptionExecuteIfOff = 0x01;

    internal const uint AttrDoorLockTargetState = 0x0000;
    internal const uint DoorLockCommandLockDoor = 0x00;
    internal const uint DoorLockCommandUnlockDoor = 0x01;
    internal const uint DoorLockCommandUnboltDoor = 0x27;

    internal const uint AttrWindowCoveringMotion = 0x0001;
    internal const uint AttrWindowCoveringTargetLiftPercent100ths = 0x000B;
    internal const uint AttrWindowCoveringTargetTiltPercent100ths = 0x000C;
    internal const uint WindowCoveringCommandUpOrOpen = 0x00;
    internal const uint WindowCoveringCommandDownOrClose = 0x01;
    internal const uint WindowCoveringCommandStopMotion = 0x02;
    internal const uint WindowCoveringCommandGoToLiftPercentage = 0x05;
    internal const uint WindowCoveringCommandGoToTiltPercentage = 0x08;

    internal const uint AttrValveTargetState = 0x0001;
    internal const uint ValveCommandOpen = 0x00;
    internal const uint ValveCommandClose = 0x01;

    private const string EmptyCommandPayload = "{}";

    internal const string RawAttributeCommandPrefix = "cluster/";

    private static MatterProtocolJson Wire => MatterProtocolJson.Default;

    private readonly Guid _instanceId;
    private readonly IPluginHostServices _host;
    private readonly ILogger _logger;
    private readonly MatterFabricStore _fabricStore;
    private readonly MatterImportedThreadNetworkStore _importedThreadNetworkStore;

    private readonly MatterKvStore _kvStore;

    private readonly TimeProvider _timeProvider;

    private IWorkloadCommandSender? _commandSender;

    private static string WorkloadId => AdapterWorkloadId;

    private static readonly TimeSpan DiscoverAwaitTimeout = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan CommissionAwaitTimeout = TimeSpan.FromSeconds(210);
    internal const int SetupPayloadCommissionTimeoutSeconds = 180;
    private static readonly TimeSpan DecommissionAwaitTimeout = TimeSpan.FromSeconds(30);


    internal static readonly TimeSpan ClusterReadAwaitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ThreadDatasetAwaitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ClusterInvokeAwaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FabricResetAwaitTimeout = CommissionAwaitTimeout + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OpenWindowAwaitTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan CameraOfferAwaitTimeout = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan OtaReadAwaitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OtaControlAwaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OtaCheckAwaitTimeout = TimeSpan.FromSeconds(150);

    internal static TimeSpan IdentityReadAttemptBudget => ClusterReadAwaitTimeout;

    internal const int IdentityReadAttempts = 3;

    private static readonly TimeSpan IdentityReadRetryBackoff = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan IdentityBackfillRetryInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan IdentityBackfillMaxRetryInterval = TimeSpan.FromHours(12);

    private readonly ConcurrentDictionary<ulong, (DateTimeOffset NextAttempt, TimeSpan Interval)> _identityBackfillThrottle = new();
    private readonly ConcurrentDictionary<ulong, byte> _removedNodeIds = new();

    private readonly MatterDeviceStateAccumulator _stateAccumulator = new();

    private readonly CheckpointMap<string, string> _deviceFriendlyNames;

    private readonly CheckpointMap<string, uint> _deviceTypeIds;

    private static uint ClassifiedDeviceTypeId(IReadOnlyList<uint> deviceTypes, uint primary)
        => MatterClusterMapper.TryResolveClassifyingDeviceType(deviceTypes, out var deviceTypeId)
            ? deviceTypeId
            : primary;

    private readonly ConcurrentDictionary<string, byte> _knownClassifiedSources = new(StringComparer.Ordinal);

    private static readonly TimeSpan PushFreshnessWindow = TimeSpan.FromMinutes(10);

    private const int GrantedIntervalGraceMultiplier = 2;

    private readonly CheckpointMap<ulong, TimeSpan> _nodeGrantedMaxInterval;

    private IReadOnlyList<StoredNode> _lastSweptNodes = [];

    private readonly HashSet<ulong> _removedSinceSweptNodes = [];

    private readonly object _sweptNodesGate = new();

    private readonly object _sessionOwnershipStateGate = new();
    private WorkloadSessionOwnership? _lastResolvedSessionOwnership;
    private readonly MatterLatchedIssue _threadCertificateIssue = new("matter_border_router_certificate_untrusted");
    private readonly MatterLatchedIssue _bleCertificateIssue = new("matter_ble_proxy_certificate_untrusted");
    private readonly MatterLatchedIssue _blePlaintextIssue = new("matter_ble_proxy_plaintext_refused");

    private void RememberSweptNodes(IReadOnlyList<StoredNode> nodes, bool allowEmpty = false)
    {
        if (nodes.Count == 0 && !allowEmpty) return;

        lock (_sweptNodesGate)
        {
            _lastSweptNodes = _removedSinceSweptNodes.Count == 0
                ? nodes
                : nodes.Where(n => !_removedSinceSweptNodes.Contains(n.NodeId)).ToArray();
            _removedSinceSweptNodes.Clear();
        }
    }

    private void ResetIssueLatchesOnSessionBind()
    {
        _threadCertificateIssue.Forget();
        _bleCertificateIssue.Forget();
        _blePlaintextIssue.Forget();
    }

    private async Task ForgetNodeStateOfAbsentNodesAsync(IReadOnlyList<StoredNode> nodes, CancellationToken ct,
        bool allowEmpty = false)
    {
        if (nodes.Count == 0 && !allowEmpty) return;
        var present = nodes.Select(n => n.NodeId).ToHashSet();
        var absentIssueNodes = new List<ulong>();
        foreach (var (id, _) in _nodesExposingNothing)
            if (!present.Contains(id)) absentIssueNodes.Add(id);
        void ForgetAbsent<TValue>(IEnumerable<KeyValuePair<ulong, TValue>> map)
        {
            foreach (var (id, _) in map)
                if (!present.Contains(id)) ForgetNodeState(id);
        }
        void ForgetAbsentSources<TValue>(IEnumerable<KeyValuePair<string, TValue>> map)
        {
            foreach (var (sourceId, _) in map)
                if (TryGetNodeIdFromSourceId(sourceId, out var id) && !present.Contains(id)) ForgetNodeState(id);
        }
        ForgetAbsent(_nodeGrantedMaxInterval);
        ForgetAbsent(_nodeLivenessAt);
        ForgetAbsent(_nodePushFreshness);
        ForgetAbsent(_lastObservedNodeFreshness);
        ForgetAbsent(_lastObservedNoKnownAddress);
        ForgetAbsent(_nodeUnreachableBackoff);
        ForgetAbsent(_nodeReachability);
        ForgetAbsent(_identityBackfillThrottle);
        ForgetAbsent(_reinterviewReadyNodes);
        ForgetAbsent(_reEmitOutcomes);
        ForgetAbsent(_unresolvedSince);
        ForgetAbsent(_unreachableWarned);
        ForgetAbsent(_noRouteNamed);
        ForgetAbsent(_lastResubscribeAt);
        ForgetAbsent(_checkinResubscribesWithoutProof);
        ForgetAbsent(_lastCheckinResubscribeAt);
        ForgetAbsent(_nodeLastRealReadAt);
        ForgetAbsent(_nodeFreshReadGeneration);
        ForgetAbsent(_nodeAnsweredGeneration);
        ForgetAbsent(_nodeBatteryTargets);
        ForgetAbsent(_foldedAggregatesEmitted);
        ForgetAbsent(_buttonEndpointOrdinals);
        ForgetAbsent(_vendorPlans);
        ForgetAbsent(_nodesExposingNothing);
        ForgetAbsentSources(_publishedVendorSignature);
        ForgetAbsentSources(_vendorDecorationIssues);
        ForgetAbsentSources(_roomRepublishGates);
        foreach (var (key, _) in _switchFeatureMap)
            if (!present.Contains(key.NodeId)) ForgetNodeState(key.NodeId);
        foreach (var (key, _) in _lastSwitchEventNumber)
            if (!present.Contains(key.NodeId)) ForgetNodeState(key.NodeId);
        foreach (var (key, _) in _lastLoggedEventNumber)
            if (!present.Contains(key.NodeId)) ForgetNodeState(key.NodeId);
        ForgetAbsentSources(_lastEmitted);
        ForgetAbsentSources(_deviceFriendlyNames);
        ForgetAbsentSources(_deviceTypeIds);
        ForgetAbsentSources(_knownClassifiedSources);
        ForgetAbsentSources(_publishedRoomTokens);
        foreach (var (key, _) in _vendorStateTargets)
            if (!present.Contains(key.NodeId)) ForgetNodeState(key.NodeId);
        foreach (var (sourceId, _) in _lastPublishedBase)
            if (TryGetNodeIdFromSourceId(sourceId, out var nodeId) && !present.Contains(nodeId)) ForgetNodeState(nodeId);
        lock (_partsListDebounceGate)
            foreach (var (id, _) in _partsListDebounce)
                if (!present.Contains(id)) ForgetNodeState(id);
        lock (_reinterviewDebounceGate)
            foreach (var (id, _) in _reinterviewDebounce)
                if (!present.Contains(id)) ForgetNodeState(id);
        foreach (var (removedId, _) in _removedNodeIds)
            if (!present.Contains(removedId)) _removedNodeIds.TryRemove(removedId, out _);
        foreach (var id in absentIssueNodes)
            await WriteNoUsableEndpointsIssueAsync(id, ct).ConfigureAwait(false);
    }

    private void ForgetNodeState(ulong nodeId)
    {
        _nodePushFreshness.TryRemove(nodeId, out _);
        _nodeLivenessAt.TryRemove(nodeId, out _);
        _lastObservedNodeFreshness.TryRemove(nodeId, out _);
        _lastObservedNoKnownAddress.TryRemove(nodeId, out _);
        _nodeGrantedMaxInterval.TryRemove(nodeId, out _);
        _identityBackfillThrottle.TryRemove(nodeId, out _);
        _nodeUnreachableBackoff.TryRemove(nodeId, out _);
        _nodeFreshReadGeneration.TryRemove(nodeId, out _);
        _nodeAnsweredGeneration.TryRemove(nodeId, out _);
        _reinterviewReadyNodes.TryRemove(nodeId, out _);
        _reEmitOutcomes.TryRemove(nodeId, out _);
        _nodeReachability.TryRemove(nodeId, out _);
        _unresolvedSince.TryRemove(nodeId, out _);
        _unreachableWarned.TryRemove(nodeId, out _);
        _noRouteNamed.TryRemove(nodeId, out _);
        lock (_partsListDebounceGate)
            if (_partsListDebounce.TryRemove(nodeId, out var parts)) parts.Timer.Dispose();
        lock (_reinterviewDebounceGate)
            if (_reinterviewDebounce.TryRemove(nodeId, out var interview)) interview.Dispose();
        _lastResubscribeAt.TryRemove(nodeId, out _);
        _checkinResubscribesWithoutProof.TryRemove(nodeId, out _);
        _lastCheckinResubscribeAt.TryRemove(nodeId, out _);
        _nodeLastRealReadAt.TryRemove(nodeId, out _);
        _nodeBatteryTargets.TryRemove(nodeId, out _);
        _foldedAggregatesEmitted.TryRemove(nodeId, out _);
        if (_buttonEndpointOrdinals.TryRemove(nodeId, out var buttons))
            foreach (var endpoint in buttons)
            {
                _switchFeatureMap.TryRemove((nodeId, endpoint), out _);
                _lastSwitchEventNumber.TryRemove((nodeId, endpoint), out _);
            }
        foreach (var (key, _) in _lastLoggedEventNumber)
            if (key.NodeId == nodeId) _lastLoggedEventNumber.TryRemove(key, out _);
        foreach (var (key, _) in _switchFeatureMap)
            if (key.NodeId == nodeId) _switchFeatureMap.TryRemove(key, out _);
        foreach (var (key, _) in _lastSwitchEventNumber)
            if (key.NodeId == nodeId) _lastSwitchEventNumber.TryRemove(key, out _);
        var prefix = nodeId.ToString(CultureInfo.InvariantCulture) + ":";
        foreach (var (key, _) in _lastEmitted)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _lastEmitted.TryRemove(key, out _);
        foreach (var (key, _) in _deviceFriendlyNames)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _deviceFriendlyNames.TryRemove(key, out _);
        foreach (var (key, _) in _deviceTypeIds)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _deviceTypeIds.TryRemove(key, out _);
        foreach (var (key, _) in _knownClassifiedSources)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _knownClassifiedSources.TryRemove(key, out _);
        _nodesExposingNothing.TryRemove(nodeId, out _);
        foreach (var (key, _) in _publishedVendorSignature)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _publishedVendorSignature.TryRemove(key, out _);
        foreach (var (key, _) in _vendorDecorationIssues)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _vendorDecorationIssues.TryRemove(key, out _);
        foreach (var (key, _) in _roomRepublishGates)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) _roomRepublishGates.TryRemove(key, out _);
        foreach (var (key, _) in _publishedRoomTokens)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) ForgetRoomPublication(key);
        _stateAccumulator.RemoveNode(nodeId);
        _stripEndpoints.TryRemove(nodeId, out _);
        _stripStoreVerifiedAt.TryRemove(nodeId, out _);
        _stripStoreRetryAt.TryRemove(nodeId, out _);
        _measurementFolds.TryRemove(nodeId, out _);
        _measurementFoldVerifiedAt.TryRemove(nodeId, out _);
        _measurementFoldRetryAt.TryRemove(nodeId, out _);
        ForgetVendorPackStateFor(nodeId);
        ForgetSweptNode(nodeId);
        MarkSessionHealthDirty();
    }

    private static bool TryGetNodeIdFromSourceId(string sourceId, out ulong nodeId)
    {
        var separator = sourceId.IndexOf(':');
        if (separator > 0 && ulong.TryParse(sourceId.AsSpan(0, separator), out nodeId)) return true;
        nodeId = 0;
        return false;
    }

    private void ForgetSweptNode(ulong nodeId)
    {
        lock (_sweptNodesGate)
        {
            _removedSinceSweptNodes.Add(nodeId);
            _lastSweptNodes = _lastSweptNodes.Where(n => n.NodeId != nodeId).ToArray();
        }
    }

    private IReadOnlyList<StoredNode> LastSweptNodes()
    {
        lock (_sweptNodesGate) return _lastSweptNodes;
    }

    private readonly IPluginDistributedCache? _healthCache;
    private readonly MatterSharingCodeReadMarker _sharingCodeMarker;
    private readonly MatterCommissionCommandMarker _commissionMarker;

    private volatile bool _healthDirty;
    private readonly ConcurrentDictionary<ulong, bool> _lastObservedNodeFreshness = new();
    private readonly ConcurrentDictionary<ulong, bool> _lastObservedNoKnownAddress = new();

    private DateTimeOffset _lastHealthPublishAt = DateTimeOffset.MinValue;

    private DateTimeOffset _lastNotHolderVerdictAt = DateTimeOffset.MinValue;

    private static readonly TimeSpan SessionHealthFlushInterval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan SessionHealthHeartbeat = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan SessionHealthStaleAfter = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan SessionHealthTtl = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan WarningRepeatInterval = TimeSpan.FromMinutes(1);

    private void WarnOccasionally(ref long lastAtTicks, DateTimeOffset now, string template, params object?[] args)
    {
        var previous = Volatile.Read(ref lastAtTicks);
        if (previous != 0 && now.UtcTicks - previous < WarningRepeatInterval.Ticks) return;
        if (Interlocked.CompareExchange(ref lastAtTicks, now.UtcTicks, previous) != previous) return;

#pragma warning disable CA2254
        _logger.LogWarning(template, args);
#pragma warning restore CA2254
    }

    private void MarkSessionHealthDirty() => _healthDirty = true;

    private void SetHealth(PluginHealthStatus status, string? message)
    {
        if (_healthStatus == status && string.Equals(_healthMessage, message, StringComparison.Ordinal)) return;
        _healthStatus = status;
        _healthMessage = message;
        MarkSessionHealthDirty();
    }

    private void RecordGrantedMaxInterval(ulong nodeId, ushort grantedSeconds)
    {
        if (grantedSeconds == 0) return;

        if (_removedNodeIds.ContainsKey(nodeId)) return;
        var granted = TimeSpan.FromSeconds(grantedSeconds);
        var previous = _nodeGrantedMaxInterval.TryGetValue(nodeId, out var known) ? known : (TimeSpan?)null;
        if (previous != granted) _nodeGrantedMaxInterval[nodeId] = granted;
        if (previous != granted) MarkSessionHealthDirty();

        if (previous != granted)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId}: publisher granted a {Granted:0}s report interval "
                + "against our requested 300s; freshness window for this node is now {Window:0}s.",
                _instanceId, nodeId, granted.TotalSeconds, FreshnessWindowFor(nodeId).TotalSeconds);
        }
    }

    private TimeSpan FreshnessWindowFor(ulong nodeId) =>
        FreshnessWindowFromGrant(
            _nodeGrantedMaxInterval.TryGetValue(nodeId, out var granted) ? (int)granted.TotalSeconds : null);

    private static TimeSpan FreshnessWindowFromGrant(int? grantedSeconds)
    {
        if (grantedSeconds is not { } seconds || seconds <= 0)
            return PushFreshnessWindow;

        var derived = TimeSpan.FromSeconds(seconds) * GrantedIntervalGraceMultiplier;
        return derived > PushFreshnessWindow ? derived : PushFreshnessWindow;
    }
    private const int DoorLockTimedInvokeTimeoutMs = 10_000;
    private static readonly TimeSpan WriteResponseTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ResubscribeThrottle = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckinResubscribeThrottle = TimeSpan.FromSeconds(60);

    private enum ResubscribeTrigger
    {
        Poll,

        IcdCheckin,
    }

    private const int UnprovenResubscribeWarnThreshold = 3;
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _nodePushFreshness = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _lastResubscribeAt = new();
    private static readonly TimeSpan CheckinRunWindow = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<ulong, int> _checkinResubscribesWithoutProof = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _lastCheckinResubscribeAt = new();

    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _nodeLivenessAt = new();

    private static readonly TimeSpan PeriodicRealReadInterval = TimeSpan.FromMinutes(4);
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _nodeLastRealReadAt = new();

    private readonly CheckpointMap<ulong, IReadOnlyList<string>> _nodeBatteryTargets;

    private static readonly TimeSpan PartsListDebounceWindow = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<ulong, (ITimer Timer, string? LatestValueJson)> _partsListDebounce = new();
    private readonly object _partsListDebounceGate = new();
    private volatile Task _lastPartsListRewalkTask = Task.CompletedTask;

    private static readonly TimeSpan ReinterviewDebounceWindow = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<ulong, ITimer> _reinterviewDebounce = new();
    private readonly object _reinterviewDebounceGate = new();
    private volatile Task _lastReinterviewTask = Task.CompletedTask;

    private readonly CheckpointMap<(ulong NodeId, ushort EndpointId), ulong> _lastSwitchEventNumber;

    private readonly CheckpointMap<(ulong NodeId, ushort EndpointId), uint> _switchFeatureMap;

    private readonly CheckpointMap<ulong, IReadOnlyList<ushort>> _buttonEndpointOrdinals;

    private readonly CheckpointMap<ulong, byte> _foldedAggregatesEmitted;

    private readonly ConcurrentDictionary<(ulong NodeId, ushort EndpointId, uint ClusterId, uint EventId), ulong>
        _lastLoggedEventNumber = new();

    private const byte ClusterEventPriorityCritical = 2;

    private MatterThreadStatusEvent? _lastThreadStatus;
    private DateTimeOffset _lastEventAt = DateTimeOffset.MinValue;

    private readonly ConcurrentDictionary<ulong, (MatterNodeReachability Report, DateTimeOffset ReceivedAt)>
        _nodeReachability = new();

    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _unresolvedSince = new();

    private static readonly TimeSpan NodeReachabilityTtl = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<ulong, byte> _unreachableWarned = new();

    private readonly ConcurrentDictionary<ulong, byte> _noRouteNamed = new();

    private bool? _lastOnlineState;

    private static readonly TimeSpan WatchdogSilenceThreshold = TimeSpan.FromSeconds(90);

    private DateTimeOffset _lastAdapterMessageAt = DateTimeOffset.MinValue;

    private bool _adapterMessageEverReceived;

    internal Task? LastFabricVerification { get; private set; }

    private int _awaitingSessionAnnouncement;

    private int _fabricVerificationInFlight;
    private int _fabricVerificationWanted;

    private volatile bool _sessionReady;
    private readonly SemaphoreSlim _startLock = new(1, 1);

    private volatile bool _storedNodesInterviewed;
    private volatile bool _reconnectReEmitIssueRaised = true;

    private int _bootRaceReEmitAttempts;
    private const int MaxBootRaceReEmitRetries = 20;

    internal const int MaxSessionEstablishedReEmitAttempts = 6;
    private static readonly TimeSpan SessionEstablishedReEmitBaseDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SessionEstablishedReEmitMaxDelay = TimeSpan.FromSeconds(8);

    private static readonly EventId ReconnectReEmitUnsettledEvent = new(3401, "MatterReconnectReEmitUnsettled");
    private const string ReconnectReEmitUnsettledIssueCode = "matter_reconnect_reemit_unsettled";

    private int _sessionEpoch;

    internal Task? LastSessionEstablishedReEmit { get; private set; }

#pragma warning disable CS0649
    private Func<int, CancellationToken, Task>? _sessionReEmitBackoffForTests;
#pragma warning restore CS0649

    private enum ReEmitOutcome { Settled, Retry, Unreachable }

    internal enum ReEmitScope
    {
        All,
        Retryable,
        Unsettled,
    }

    private readonly ConcurrentDictionary<ulong, ReEmitOutcome> _reEmitOutcomes = new();

    private volatile bool _nodesAwaitingFastRetry = true;

    private readonly ConcurrentDictionary<ulong, byte> _reinterviewReadyNodes = new();

    private int _commandPlaneDown;

    private long _lastAdapterMessageTicks;

    private int _reEmitInFlight;

    private readonly AsyncLocal<bool> _inReEmitPass = new();

    private int _pendingReconnectReEmit;

    private CancellationTokenSource _lifetimeCts = new();

    private MatterMetrics? _metrics;
    internal MatterMetrics? Metrics => Volatile.Read(ref _metrics);

    private volatile bool _disposed;

    private void DisposeMetrics() => Interlocked.Exchange(ref _metrics, null)?.Dispose();

    internal void RecordCommission(bool success) => Metrics?.Commission(success);

    private bool _lastAdapterOnline = true;

    private static readonly TimeSpan StatePollInterval = TimeSpan.FromSeconds(45);
    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;

    private Task? _healthPublishTask;

    private static readonly TimeSpan UnreachableBackoffCap = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<ulong, (int Failures, DateTimeOffset NextAttemptAtUtc)> _nodeUnreachableBackoff = new();

    private PluginHealthStatus _healthStatus = PluginHealthStatus.Unknown;
    private string? _healthMessage;
    private DateTimeOffset _healthCheckedAt = DateTimeOffset.UtcNow;

    private const string AwaitingFirstHeartbeatMessage = "Matter adapter session ready; awaiting first adapter heartbeat.";
    private const string AdapterReachableMessage = "Matter adapter reachable.";

    private string? _threadDegradedMessage;

    public MatterPlugin(Guid instanceId, IReadOnlyDictionary<string, string> config, IPluginHostServices host,
        TimeProvider? timeProvider = null)
    {
        _instanceId = instanceId;
        _host = host;
        _logger = host.Logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _commissioningRuns = new MatterCommissioningRuns(() => _timeProvider.GetUtcNow());
        SharingCodeRuns = new MatterCommissioningRuns(() => _timeProvider.GetUtcNow());
        ThreadRepairRuns = new MatterCommissioningRuns(() => _timeProvider.GetUtcNow());
        _deviceFriendlyNames = new(MarkObservationCheckpointChanged, StringComparer.Ordinal);
        _deviceTypeIds = new(MarkObservationCheckpointChanged, StringComparer.Ordinal);
        _nodeGrantedMaxInterval = new(MarkObservationCheckpointChanged);
        _nodeBatteryTargets = new(MarkObservationCheckpointChanged);
        _lastSwitchEventNumber = new(MarkObservationCheckpointChanged);
        _switchFeatureMap = new(MarkObservationCheckpointChanged);
        _buttonEndpointOrdinals = new(MarkObservationCheckpointChanged);
        _foldedAggregatesEmitted = new(MarkObservationCheckpointChanged);
        _vendorStateTargets = new(MarkObservationCheckpointChanged);
        _fabricStore = new MatterFabricStore(instanceId, host, _logger, _timeProvider);
        _importedThreadNetworkStore = new MatterImportedThreadNetworkStore(instanceId,
            host.TryGet<IObjectStorageAccess>()?.Storage, host.DataProtector, _logger);
        _kvStore = new MatterKvStore(instanceId, host.TryGet<IObjectStorageAccess>()?.Storage, _logger);
        _healthCache = host.TryGet<IPluginDistributedCache>();
        _sharingCodeMarker = new MatterSharingCodeReadMarker(instanceId, _healthCache,
            host.TryGet<IObjectStorageAccess>()?.Storage, _timeProvider, _logger);
        _commissionMarker = new MatterCommissionCommandMarker(instanceId, _healthCache,
            host.TryGet<IObjectStorageAccess>()?.Storage, _timeProvider, _logger);

        _vendorPackSources = ParseVendorPackSources(config);
        _metrics = new MatterMetrics(instanceId: instanceId.ToString());
    }

    internal MatterThreadStatusEvent? LastThreadStatus => _lastThreadStatus;
    internal MatterFabricStore FabricStore => _fabricStore;
    internal MatterKvStore KvStore => _kvStore;
    internal ILogger HostLogger => _logger;

    internal bool IsReadyForReinterview => _sessionReady && _storedNodesInterviewed;

    internal bool IsNodeReadyForReinterview(ulong nodeId) =>
        _sessionReady && _reinterviewReadyNodes.ContainsKey(nodeId);

    private void MarkNodeReinterviewReady(ulong nodeId)
    {
        _reinterviewReadyNodes[nodeId] = 0;

        _reEmitOutcomes.TryAdd(nodeId, ReEmitOutcome.Settled);
    }

    private void ResetReinterviewReadiness()
    {
        _reinterviewReadyNodes.Clear();
        _reEmitOutcomes.Clear();
        _storedNodesInterviewed = false;
        _nodesAwaitingFastRetry = true;
    }

    internal void UseCommandSenderForTests(IWorkloadCommandSender sender)
    {
        _commandSender = sender;
        _sessionReady = true;
        ResetIssueLatchesOnSessionBind();
        Interlocked.Increment(ref _sessionEpoch);
        ForgetLoadedVendorSchema();
        Interlocked.Exchange(ref _bootRaceReEmitAttempts, 0);
    }

    private async Task<TResponse> SendAdapterOpAsync<TRequest, TResponse>(
        string commandKind, Guid correlationId, TRequest request, JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TResponse> responseType, TimeSpan timeout, CancellationToken ct,
        bool cancelAdapterOnAbort = false, CancellationToken abort = default)
    {
        var sender = _commandSender;
        if (!_sessionReady || sender is null)
            throw new MatterAdapterNotConnectedException(
                "The Matter adapter workload session is not ready (the workloads.command capability may not be granted).");

        var command = MatterAdapterSessionFrames.ToCommand(commandKind, request, requestType, correlationId);

        if (cancelAdapterOnAbort && (abort.CanBeCanceled ? abort : ct).IsCancellationRequested)
            throw new OperationCanceledException(abort.CanBeCanceled ? abort : ct);

        using var adapterCancel = cancelAdapterOnAbort
            ? (abort.CanBeCanceled ? abort : ct).Register(() => _ = RequestAdapterCancelAsync(commandKind, correlationId))
            : default;

        var result = await sender.SendAdapterCommandAndAwaitAsync(WorkloadId, command, timeout, ct).ConfigureAwait(false);

        if (ct.IsCancellationRequested && result.Outcome != WorkloadCommandAwaitOutcome.Completed)
            throw new OperationCanceledException(ct);

        switch (result.Outcome)
        {
            case WorkloadCommandAwaitOutcome.Completed:
                MarkAdapterReachableFromOp();
                var typed = MatterAdapterSessionFrames.ReadPayload(result.Response?.PayloadJson, responseType);
                if (typed is null)
                {
                    throw new MatterCommandFailedException(DescribeUnusableResponse(commandKind, correlationId, result.Response));
                }
                return typed;

            case WorkloadCommandAwaitOutcome.Timeout:
                if (!AdapterSpokeWithinWatchdogWindow())
                {
                    MarkCommandPlaneDown();
                    NoteAdapterFailureForWalk();
                }
                throw new TimeoutException(
                    $"The adapter did not respond to '{commandKind}' within {timeout.TotalSeconds:0}s (correlationId={correlationId}).");

            case WorkloadCommandAwaitOutcome.NoSession:
                MarkCommandPlaneDown();
                NoteAdapterFailureForWalk();
                throw new MatterAdapterNotConnectedException(
                    $"The Matter adapter has no live gateway session — '{commandKind}' cannot be delivered.");

            case WorkloadCommandAwaitOutcome.NoTarget:
                NoteAdapterFailureForWalk();
                throw new MatterAdapterNotConnectedException(
                    $"No Matter adapter workload is owned by this plugin instance — '{commandKind}' has no target.");

            case WorkloadCommandAwaitOutcome.SendFailed:
            default:
                MarkCommandPlaneDown();
                NoteAdapterFailureForWalk();
                throw new MatterCommandFailedException(
                    $"Failed to send '{commandKind}' to the Matter adapter (correlationId={correlationId}).");
        }
    }

    private async Task RequestAdapterCancelAsync(string commandKind, Guid targetCorrelationId)
    {
        var sender = _commandSender;
        if (!_sessionReady || sender is null) return;

        try
        {
            using var bound = new CancellationTokenSource(AdapterCancelDispatchTimeout, _timeProvider);
            var cancelId = Guid.NewGuid();
            var cancel = MatterAdapterSessionFrames.ToCommand(
                MatterAdapterSessionFrames.ControlCommandKinds.CancelCommand,
                new MatterCancelCommandRequest(cancelId, targetCorrelationId), Wire.MatterCancelCommandRequest, cancelId);
            var dispatch = await sender.SendAdapterCommandAsync(WorkloadId, cancel, bound.Token).ConfigureAwait(false);
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Asked the adapter to stop '{CommandKind}' ({CorrelationId}): {Outcome}.",
                _instanceId, commandKind, targetCorrelationId, dispatch.Outcome);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Could not ask the adapter to stop '{CommandKind}'.", _instanceId, commandKind);
        }
    }

    private static readonly TimeSpan AdapterCancelDispatchTimeout = TimeSpan.FromSeconds(5);

    private static string DescribeUnusableResponse(string commandKind, Guid correlationId, AdapterCommandResponse? response)
    {
        if (response is not { Success: false })
        {
            return $"The adapter returned an unreadable response for '{commandKind}' (correlationId={correlationId}).";
        }

        var code = string.IsNullOrWhiteSpace(response.ErrorCode) ? "unspecified" : response.ErrorCode;
        var detail = string.IsNullOrWhiteSpace(response.ErrorMessage) ? "no message given" : response.ErrorMessage;
        return $"The adapter refused '{commandKind}' [{code}]: {detail} (correlationId={correlationId}).";
    }

    private async Task SendAdapterOpFireAndForgetAsync<TRequest>(
        string commandKind, Guid correlationId, TRequest request, JsonTypeInfo<TRequest> requestType, CancellationToken ct)
    {
        var sender = _commandSender;
        if (!_sessionReady || sender is null)
        {
            NoteAdapterFailureForWalk();
            return;
        }

        var command = MatterAdapterSessionFrames.ToCommand(commandKind, request, requestType, correlationId);
        var dispatch = await sender.SendAdapterCommandAsync(WorkloadId, command, ct).ConfigureAwait(false);

        if (dispatch.Outcome is not (WorkloadCommandDispatchOutcome.Delivered or WorkloadCommandDispatchOutcome.PartialDelivered))
            NoteAdapterFailureForWalk();
    }

    public Task StartAsync(CancellationToken cancellationToken) => StartAsync(cancellationToken, commandSenderOverride: null);

    internal async Task StartAsync(CancellationToken cancellationToken, IWorkloadCommandSender? commandSenderOverride)
    {
        await _startLock.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _sessionReady) return;

            if (!_fabricStore.IsAvailable)
            {
                SetMissingCapabilityHealth("storage", "persist fabric and node credentials");
                return;
            }

            await ReadImportedThreadNetworkAsync(cancellationToken).ConfigureAwait(false);

            var sender = commandSenderOverride ?? _host.TryGet<IWorkloadCommandSender>();
            if (sender is null)
            {
                SetMissingCapabilityHealth("workloads.command", "send commands to the Matter adapter workload");
                return;
            }

            _commandSender = sender;
            _sessionReady = true;
            await ReconcileNoDeviceIssuesAsync(cancellationToken).ConfigureAwait(false);
            ResetIssueLatchesOnSessionBind();
            Interlocked.Exchange(ref _bootRaceReEmitAttempts, 0);
            var sessionEpoch = Interlocked.Increment(ref _sessionEpoch);

            ResetReinterviewReadiness();

            if (_lifetimeCts.IsCancellationRequested)
            {
                _lifetimeCts.Dispose();
                _lifetimeCts = new CancellationTokenSource();
            }
            if (Metrics is null) Volatile.Write(ref _metrics, new MatterMetrics(instanceId: _instanceId.ToString()));
            var lifetimeToken = _lifetimeCts.Token;

            _healthStatus = PluginHealthStatus.Degraded;
            _healthMessage = AwaitingFirstHeartbeatMessage;
            MarkSessionHealthDirty();
            _healthCheckedAt = DateTimeOffset.UtcNow;
            Volatile.Write(ref _awaitingSessionAnnouncement, 1);

            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Session-plane command sender bound for the adapter workload.",
                _instanceId);

            LastSessionEstablishedReEmit = Task.Run(
                () => RunSessionEstablishedReEmitAsync(sessionEpoch, lifetimeToken), CancellationToken.None);

            ForgetLoadedVendorSchema();
            PushVendorSchemaInBackground(lifetimeToken);

            if (_pollingTask is null)
            {
                _pollingCts = new CancellationTokenSource();
                _pollingTask = Task.Run(() => RunStatePollingLoopAsync(_pollingCts.Token), CancellationToken.None);
                _healthPublishTask = Task.Run(
                    () => RunSessionHealthPublishLoopAsync(_pollingCts.Token), CancellationToken.None);
                _vendorPackTask = Task.Run(() => RunVendorPackLoopAsync(_pollingCts.Token), CancellationToken.None);
            }
        }
        finally
        {
            _startLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;

        try
        {
            await StopPollingAsync();
        }
        finally
        {
            await ReleaseVendorPackLeaseAsync();
        }

        await _startLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _sessionReady = false;
            _commandSender = null;
            DisposeMetrics();
        }
        finally
        {
            _startLock.Release();
        }

        ResetReinterviewReadiness();

        CancelLifetime();
        await SettleBackgroundTaskAsync(LastSessionEstablishedReEmit).ConfigureAwait(false);
        await SettleBackgroundTaskAsync(LastFabricVerification).ConfigureAwait(false);
        await SettleBackgroundTaskAsync(LastVendorSchemaPush).ConfigureAwait(false);
        ReleaseInMemoryNodeState();

        SetHealth(PluginHealthStatus.Unknown, "Stopped.");
        _healthCheckedAt = DateTimeOffset.UtcNow;
    }

    private void CancelLifetime()
    {
        try { _lifetimeCts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public PluginHealthReport GetHealth() =>
        new(_healthStatus, _healthMessage, _healthCheckedAt);

    private void SetMissingCapabilityHealth(string capability, string purpose)
    {
        SetHealth(PluginHealthStatus.Degraded,
            $"The '{capability}' capability is not granted; grant it in the plugin's permissions and " +
            $"reload (Matter needs it to {purpose}).");
        _healthCheckedAt = DateTimeOffset.UtcNow;
        _logger.LogWarning("[MatterPlugin:{InstanceId}] '{Capability}' capability not granted — cannot start.",
            _instanceId, capability);
    }

    private bool HandleAdapterHealthAsync(string payload)
    {
        ClearWatchdogDegradedIfActive();
        _lastAdapterMessageAt = _timeProvider.GetUtcNow();
        Interlocked.Exchange(ref _lastAdapterMessageTicks, _lastAdapterMessageAt.UtcTicks);
        _adapterMessageEverReceived = true;

        var transitionedToOnline = false;
        try
        {
            var health = DeserializeAdapterPayload(payload, MatterPluginWireJson.Default.AdapterHealthMessage);
            if (health is null) return false;

            var isOnline = health.Status == AdapterStatus.Online;
            var isOffline = health.Status == AdapterStatus.Offline;

            if (isOnline && !_lastAdapterOnline)
                transitionedToOnline = true;
            _lastAdapterOnline = isOnline;

            if (isOffline)
            {
                SetHealth(PluginHealthStatus.Degraded, "Matter adapter is offline. Check that the adapter workload is running.");
                _healthCheckedAt = DateTimeOffset.UtcNow;
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Adapter health watchdog: adapter offline.",
                    _instanceId);
            }
            else if (health.Status == AdapterStatus.Degraded)
            {
                SetHealth(PluginHealthStatus.Degraded,
                    $"Matter adapter is degraded: {health.LastErrorMessage ?? "see adapter logs."}");
                _healthCheckedAt = DateTimeOffset.UtcNow;
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Adapter health watchdog: adapter degraded. Error: {Error}",
                    _instanceId, health.LastErrorMessage);
            }
            else if (isOnline && _healthStatus == PluginHealthStatus.Degraded)
            {
                SetHealth(PluginHealthStatus.Healthy, "Matter adapter online.");
                _healthCheckedAt = DateTimeOffset.UtcNow;
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Adapter health watchdog: adapter online.",
                    _instanceId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Adapter health watchdog: failed to parse health payload.",
                _instanceId);
            return false;
        }

        return transitionedToOnline;
    }

    private async Task<WorkloadSessionOwnership> ResolveSessionOwnershipAsync(CancellationToken ct)
    {
        var sender = _commandSender;
        if (sender is null)
            return TrackSessionOwnership(WorkloadSessionOwnership.Unknown);

        try
        {
            return TrackSessionOwnership(await sender.GetSessionOwnershipAsync(WorkloadId, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Could not resolve adapter session ownership; treating as Unknown (fail-open).",
                _instanceId);
            return TrackSessionOwnership(WorkloadSessionOwnership.Unknown);
        }
    }

    private WorkloadSessionOwnership TrackSessionOwnership(WorkloadSessionOwnership ownership)
    {
        var beganLocalTenure = false;
        lock (_sessionOwnershipStateGate)
        {
            if (ownership != WorkloadSessionOwnership.Unknown)
            {
                beganLocalTenure = ownership == WorkloadSessionOwnership.Local
                    && _lastResolvedSessionOwnership != WorkloadSessionOwnership.Local;
                _lastResolvedSessionOwnership = ownership;
            }
        }
        if (beganLocalTenure)
        {
            ResetThreadNetworkOwnershipState();
            _threadCertificateIssue.Forget();
        }
        return ownership;
    }

    private async Task<bool> ShouldDriveFleetSweepAsync(CancellationToken ct)
        => ShouldDriveFleetSweep(await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false));

    private WorkloadSessionOwnership? _lastAnnouncedSweepOwnership;

    private bool ShouldDriveFleetSweep(WorkloadSessionOwnership ownership)
    {
        AnnounceSweepOwnershipChange(ownership);
        return ownership is not (WorkloadSessionOwnership.Remote or WorkloadSessionOwnership.NoSession);
    }

    private void AnnounceSweepOwnershipChange(WorkloadSessionOwnership ownership)
    {
        if (_lastAnnouncedSweepOwnership == ownership) return;
        _lastAnnouncedSweepOwnership = ownership;

        if (ownership == WorkloadSessionOwnership.Remote)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] The adapter session for workload {WorkloadId} is now held by a PEER "
                + "replica. This one stands its fleet-wide sweep down and receives no adapter frames at all, so "
                + "its diagnostics view reports subscription, reachability and Thread status from the owner's "
                + "published snapshot rather than from its own memory. Commands still route to the owner.",
                _instanceId, WorkloadId);
            return;
        }

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] This replica now drives the fleet-wide sweep for workload {WorkloadId} "
            + "(ownership: {Ownership}). It publishes session health for the others to render only while it is "
            + "the replica the adapter's frames arrive at.",
            _instanceId, WorkloadId, ownership);
    }

    private async Task RunSessionEstablishedReEmitAsync(int epoch, CancellationToken ct)
    {
        try
        {
            for (var attempt = 0; attempt < MaxSessionEstablishedReEmitAttempts; attempt++)
            {
                if (ct.IsCancellationRequested || !_sessionReady || Volatile.Read(ref _sessionEpoch) != epoch)
                    return;

                if (!await ShouldDriveFleetSweepAsync(ct).ConfigureAwait(false))
                    return;

                try
                {
                    await ReEmitDiscoveryForStoredNodesAsync(
                        epoch, ct, attempt == 0 ? ReEmitScope.All : ReEmitScope.Retryable).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (MatterAdapterNotConnectedException ex)
                {
                    _logger.LogDebug(ex,
                        "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} hit a not-connected adapter; backing off.",
                        _instanceId, attempt + 1);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex,
                        "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} failed; backing off.",
                        _instanceId, attempt + 1);
                }

                if (_storedNodesInterviewed) return;

                if (!_nodesAwaitingFastRetry)
                {
                    _logger.LogInformation(
                        "[MatterPlugin:{InstanceId}] Session-established discovery re-emit settled every reachable node; "
                        + "the rest are unreachable and are retried by the state poll on its unreachable backoff.",
                        _instanceId);
                    return;
                }

                if (attempt + 1 >= MaxSessionEstablishedReEmitAttempts)
                    break;
                try
                {
                    var backoff = _sessionReEmitBackoffForTests;
                    if (backoff is not null)
                        await backoff(attempt, ct).ConfigureAwait(false);
                    else
                        await Task.Delay(SessionEstablishedReEmitDelay(attempt), _timeProvider, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
            }

            _logger.LogWarning(ReconnectReEmitUnsettledEvent,
                "[MatterPlugin:{InstanceId}] Session-established discovery re-emit did not durably settle every stored "
                + "node after {Attempts} attempts; the state-poll loop keeps retrying at its slower cadence for a limited number of passes.",
                _instanceId, MaxSessionEstablishedReEmitAttempts);

            if (!ct.IsCancellationRequested && _sessionReady && !_storedNodesInterviewed)
            {
                await SafeRaiseReconnectReEmitUnsettledIssueAsync(ct).ConfigureAwait(false);
                if (_storedNodesInterviewed) await SafeClearReconnectReEmitUnsettledIssueAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested
                && _sessionReady
                && Volatile.Read(ref _sessionEpoch) == epoch
                && Interlocked.Exchange(ref _pendingReconnectReEmit, 0) == 1)
            {
                OnCommandPlaneReachabilityRegainedFromOp();
            }
        }
    }

    private async Task SafeRaiseReconnectReEmitUnsettledIssueAsync(CancellationToken ct)
    {
        _reconnectReEmitIssueRaised = true;
        try
        {
            await _host.IssueRegistry.RaiseIssueAsync(
                ReconnectReEmitUnsettledIssueCode,
                Reeve.PluginAbstractions.Repairs.IssueSeverity.Warning,
                "The Matter adapter session was re-established, but discovery could not be re-emitted for every "
                + "commissioned device (some devices did not respond). Live state for those devices may be stale "
                + "until they respond.",
                fixHint: "Check that the affected devices are powered on, and for Thread devices that your Thread border router "
                    + "is online and a Thread source is configured (threadSource). "
                    + "The state poll retries for about 15 minutes; if the issue is still raised after that, run "
                    + "\"Restart Matter Adapter\" for the restart steps or re-interview the affected node.",
                repairFlowId: "matter_restart_adapter",
                cancellationToken: ct).ConfigureAwait(false);
            _reconnectReEmitIssueRaised = true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Failed to raise the stuck-reconnect issue (best-effort).", _instanceId);
        }
    }

    private async Task SafeClearReconnectReEmitUnsettledIssueAsync()
    {
        if (!_reconnectReEmitIssueRaised) return;
        try
        {
            await _host.IssueRegistry.ClearIssueAsync(ReconnectReEmitUnsettledIssueCode, _lifetimeCts.Token)
                .ConfigureAwait(false);
            _reconnectReEmitIssueRaised = false;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Failed to clear the stuck-reconnect issue (best-effort).", _instanceId);
        }
    }

    private static TimeSpan SessionEstablishedReEmitDelay(int attempt)
    {
        var scaled = TimeSpan.FromTicks(SessionEstablishedReEmitBaseDelay.Ticks * (1L << Math.Min(attempt, 20)));
        return scaled < SessionEstablishedReEmitMaxDelay ? scaled : SessionEstablishedReEmitMaxDelay;
    }

    internal void CheckAdapterWatchdog(bool peerOwnsSession = false)
    {
        if (!_adapterMessageEverReceived) return;

        if (peerOwnsSession)
        {
            if (IsWatchdogSilenceDegraded())
            {
                SetHealth(PluginHealthStatus.Healthy, PeerOwnedSessionMessage);
                _healthCheckedAt = _timeProvider.GetUtcNow();
            }
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var silenceDuration = now - _lastAdapterMessageAt;
        if (silenceDuration >= WatchdogSilenceThreshold)
        {
            SetHealth(PluginHealthStatus.Degraded,
                "No Matter adapter heartbeat. Check that the adapter workload is running and connected.");
            _healthCheckedAt = now;
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Watchdog: no adapter message for {Seconds} s.",
                _instanceId, silenceDuration.TotalSeconds);
        }
    }

    private const string PeerOwnedSessionMessage =
        "Matter adapter session is held by another replica; that replica reports its health.";

    private bool IsWatchdogSilenceDegraded() =>
        _healthStatus == PluginHealthStatus.Degraded &&
        _healthMessage is not null &&
        _healthMessage.StartsWith("No Matter adapter heartbeat.", StringComparison.Ordinal);

    private void ClearWatchdogDegradedIfActive()
    {
        if (IsWatchdogSilenceDegraded())
        {
            SetHealth(PluginHealthStatus.Healthy, "Matter adapter heartbeat resumed.");
            _healthCheckedAt = _timeProvider.GetUtcNow();
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Watchdog cleared — adapter messages resumed.",
                _instanceId);
        }
    }

    private void MarkAdapterReachableFromOp()
    {
        var wasFirst = !_adapterMessageEverReceived;
        _lastAdapterMessageAt = _timeProvider.GetUtcNow();
        Interlocked.Exchange(ref _lastAdapterMessageTicks, _lastAdapterMessageAt.UtcTicks);
        _adapterMessageEverReceived = true;

        if (Interlocked.Exchange(ref _commandPlaneDown, 0) == 1)
        {
            if (Volatile.Read(ref _reEmitInFlight) == 0 || NarrowSweepInFlight())
            {
                StartNewGeneration();
                OnCommandPlaneReachabilityRegainedFromOp();
            }
            else if (!_inReEmitPass.Value)
            {
                StartNewGeneration();
                ResetIssueLatchesOnSessionBind();
                Interlocked.Exchange(ref _pendingReconnectReEmit, 1);
            }
        }

        ClearWatchdogDegradedIfActive();

        if (_healthStatus == PluginHealthStatus.Degraded &&
            string.Equals(_healthMessage, AwaitingFirstHeartbeatMessage, StringComparison.Ordinal))
        {
            SetHealth(PluginHealthStatus.Healthy, AdapterReachableMessage);
            _healthCheckedAt = _timeProvider.GetUtcNow();
            if (wasFirst)
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] First successful adapter operation — health recovered to Healthy.",
                    _instanceId);
        }
    }

    private void DrainPendingReconnectReEmit(CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !_sessionReady || Volatile.Read(ref _pendingReconnectReEmit) == 0) return;
        if (Volatile.Read(ref _reEmitInFlight) != 0 && !NarrowSweepInFlight()) return;
        if (Interlocked.Exchange(ref _pendingReconnectReEmit, 0) == 1) OnCommandPlaneReachabilityRegainedFromOp();
    }

    private void RequestFabricVerification()
    {
        CancellationToken lifetimeToken;
        try
        {
            if (_lifetimeCts.IsCancellationRequested) return;
            lifetimeToken = _lifetimeCts.Token;
        }
        catch (ObjectDisposedException) { return; }

        Interlocked.Exchange(ref _fabricVerificationWanted, 1);
        if (Interlocked.CompareExchange(ref _fabricVerificationInFlight, 1, 0) != 0) return;
        LastFabricVerification = Task.Run(() => RunFabricVerificationPassesAsync(lifetimeToken), CancellationToken.None);
    }

    private async Task RunFabricVerificationPassesAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Interlocked.Exchange(ref _fabricVerificationWanted, 0) == 1)
            {
                if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
                {
                    _logger.LogDebug(
                        "[MatterPlugin:{InstanceId}] A peer replica holds the adapter session; it owns the startup verification.",
                        _instanceId);
                    continue;
                }

                try { await RestoreImportedThreadNetworkAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Could not restore the imported Thread network before the startup verification.", _instanceId);
                }

                try { await VerifyStoredFabricAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[MatterPlugin:{InstanceId}] Could not verify device reachability on adapter startup.", _instanceId);
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            Volatile.Write(ref _fabricVerificationInFlight, 0);
            if (Volatile.Read(ref _fabricVerificationWanted) == 1) RequestFabricVerification();
        }
    }

    private void MarkCommandPlaneDown() => Interlocked.Exchange(ref _commandPlaneDown, 1);

    private const string ReconnectTriggerCommandPlaneEdge = "command-plane down→up edge";
    private const string ReconnectTriggerAdapterAnnounced = "the adapter announced a fresh process";

    private string? _lastAdapterProcessId;
    private readonly object _adapterStartedGate = new();

    private long _freshReadGeneration;
    private readonly ConcurrentDictionary<ulong, long> _nodeFreshReadGeneration = new();
    private readonly ConcurrentDictionary<ulong, long> _nodeAnsweredGeneration = new();

    private bool NodeOwesFreshRead(ulong nodeId) =>
        _nodeFreshReadGeneration.GetValueOrDefault(nodeId) < Interlocked.Read(ref _freshReadGeneration);

    private bool NodeAnsweredThisGeneration(ulong nodeId) =>
        _nodeAnsweredGeneration.TryGetValue(nodeId, out var answered)
        && answered >= Interlocked.Read(ref _freshReadGeneration);

    private void MarkNodeAnswered(ulong nodeId, long generation) =>
        _nodeAnsweredGeneration.AddOrUpdate(nodeId, generation, (_, known) => Math.Max(known, generation));

    private int _sessionAbsenceObserved;

    private void ObserveSessionAbsence(WorkloadSessionOwnership ownership)
    {
        if (ownership == WorkloadSessionOwnership.NoSession)
        {
            if (Interlocked.Exchange(ref _sessionAbsenceObserved, 1) == 0) StartNewGeneration();
        }
        else if (ownership != WorkloadSessionOwnership.Unknown)
        {
            Interlocked.Exchange(ref _sessionAbsenceObserved, 0);
        }
    }

    private void StartNewGeneration()
    {
        Interlocked.Increment(ref _freshReadGeneration);
        _lastEmitted.Clear();
        _nodePushFreshness.Clear();
        _nodeLivenessAt.Clear();
        MarkObservationCheckpointChanged();
        MarkSessionHealthDirty();
    }

    private string? _ownerAdapterProcessId;

    private bool OnAdapterStarted(MatterAdapterStartedEvent started)
    {
        var newProcess = ApplyAdapterStarted(started);

        Interlocked.Exchange(ref _commandPlaneDown, 0);
        ResetIssueLatchesOnSessionBind();
        RunAdapterStartedEffects();
        return newProcess;
    }

    private bool ApplyAdapterStarted(MatterAdapterStartedEvent started)
    {
        lock (_adapterStartedGate)
        {
            StartNewGeneration();
            Interlocked.Exchange(ref _sessionAbsenceObserved, 0);

            if (string.Equals(_lastAdapterProcessId, started.ProcessId, StringComparison.Ordinal))
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] The adapter connected again (same process) — frames sent while it was "
                    + "away were dropped, so nothing remembered vouches for a device any more.", _instanceId);
                return false;
            }

            var first = _lastAdapterProcessId is null;
            _lastAdapterProcessId = started.ProcessId;
            MarkObservationCheckpointChanged();
            MarkSessionHealthDirty();

            ForgetLoadedVendorSchema();

            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Adapter announced a {Which} process (version {Version}, started {StartedAt:O}) — "
                + "it holds no subscriptions, so every stored node must be re-subscribed.",
                _instanceId, first ? "newly-seen" : "RESTARTED", started.Version ?? "unknown", started.StartedAtUtc);

            ForgetCachedThreadDataset();
        }

        return true;
    }

    private void RunAdapterStartedEffects()
    {
        if (Volatile.Read(ref _reEmitInFlight) == 0 || NarrowSweepInFlight())
        {
            OnCommandPlaneReachabilityRegainedFromOp(ReconnectTriggerAdapterAnnounced);
        }
        else
        {
            Interlocked.Exchange(ref _pendingReconnectReEmit, 1);
        }
    }

    internal async Task<MatterThreadStatusEvent?> ThreadStatusAsSeenAsync(CancellationToken ct) =>
        await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote
            ? (await ReadFreshPublishedSessionHealthAsync(ct).ConfigureAwait(false))?.ThreadStatus
            : _lastThreadStatus;

    private bool AdapterSpokeWithinWatchdogWindow()
    {
        var ticks = Interlocked.Read(ref _lastAdapterMessageTicks);
        if (ticks <= 0)
        {
            return false;
        }

        return _timeProvider.GetUtcNow() - new DateTimeOffset(ticks, TimeSpan.Zero) < WatchdogSilenceThreshold;
    }

    private void OnCommandPlaneReachabilityRegainedFromOp(string trigger = ReconnectTriggerCommandPlaneEdge)
    {
        if (!_sessionReady) return;

        CancellationToken lifetimeToken;
        try
        {
            if (_lifetimeCts.IsCancellationRequested) return;
            lifetimeToken = _lifetimeCts.Token;
        }
        catch (ObjectDisposedException) { return; }

        Interlocked.Exchange(ref _pendingReconnectReEmit, 0);

        var epoch = Interlocked.Increment(ref _sessionEpoch);
        ResetIssueLatchesOnSessionBind();
        ResetReinterviewReadiness();
        Interlocked.Exchange(ref _bootRaceReEmitAttempts, 0);
        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Adapter reachable again ({Trigger}) — launching a "
            + "session-established discovery re-emit so subscriptions are re-issued and the destructive-repair gate "
            + "re-opens per node once each node settles.",
            _instanceId, trigger);
        var flow = ExecutionContext.SuppressFlow();
        try
        {
            LastSessionEstablishedReEmit = Task.Run(
                () => RunSessionEstablishedReEmitAsync(epoch, lifetimeToken), CancellationToken.None);

            PushVendorSchemaInBackground(lifetimeToken);
        }
        finally
        {
            flow.Undo();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopPollingAsync();
        }
        finally
        {
            await ReleaseVendorPackLeaseAsync();
        }

        lock (_partsListDebounceGate)
        {
            foreach (var entry in _partsListDebounce.Values)
                entry.Timer.Dispose();
            _partsListDebounce.Clear();
        }

        lock (_reinterviewDebounceGate)
        {
            foreach (var timer in _reinterviewDebounce.Values)
                timer.Dispose();
            _reinterviewDebounce.Clear();
        }

        await _startLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _disposed = true;
            _sessionReady = false;
            _commandSender = null;
            DisposeMetrics();
        }
        finally
        {
            _startLock.Release();
        }

        ResetReinterviewReadiness();

        CancelLifetime();
        await SettleBackgroundTaskAsync(LastSessionEstablishedReEmit).ConfigureAwait(false);
        await SettleBackgroundTaskAsync(LastFabricVerification).ConfigureAwait(false);
        await SettleBackgroundTaskAsync(LastVendorSchemaPush).ConfigureAwait(false);
        ReleaseInMemoryNodeState();

        _vendorSchemaGate.Dispose();
        _lifetimeCts.Dispose();
    }

    private void ReleaseInMemoryNodeState()
    {
        _fabricStore.ClearNodeCache();
        _lastEmitted.Clear();
    }

    private static async Task SettleBackgroundTaskAsync(Task? task)
    {
        if (task is null) return;
        try { await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false); }
        catch { }
    }

    private async Task StopPollingAsync()
    {
        var cts = _pollingCts;
        var task = _pollingTask;
        var publishTask = _healthPublishTask;
        var vendorPackTask = _vendorPackTask;
        _pollingCts = null;
        _pollingTask = null;
        _healthPublishTask = null;
        _vendorPackTask = null;
        if (cts is null) return;

        try
        {
            await cts.CancelAsync();
            if (task is not null)
            {
                await task;
            }
            if (publishTask is not null)
            {
                await publishTask;
            }
            if (vendorPackTask is not null)
            {
                await vendorPackTask;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[MatterPlugin:{InstanceId}] State-poll loop ended with an error during shutdown.", _instanceId);
        }
        finally
        {
            cts.Dispose();
        }
    }

    public async Task TriggerResyncAsync(CancellationToken cancellationToken)
    {
        if (!_sessionReady)
            throw new MatterAdapterNotConnectedException("The Matter adapter workload session is not ready.");

        await ReEmitDiscoveryForStoredNodesAsync(cancellationToken);
        DrainPendingReconnectReEmit(cancellationToken);

        _logger.LogInformation("[MatterPlugin:{InstanceId}] Resync triggered — re-issued cluster subscriptions and re-emitted discovery.", _instanceId);
    }

    public async Task SendDeviceCommandAsync(
        string deviceSourceId,
        string commandName,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        if (!_sessionReady)
            throw new MatterAdapterNotConnectedException("The Matter adapter session is not connected.");

        if (!TryParseDeviceAddress(deviceSourceId, out var nodeId, out var endpointId))
        {
            throw new ArgumentException(
                $"Invalid Matter device source ID '{deviceSourceId}'. Expected the device address to lead with nodeId:endpointId.",
                nameof(deviceSourceId));
        }

        if (!TryParseRawAttributeSelector(commandName, out var clusterId, out var attributeId))
        {
            throw new ArgumentException(
                $"Cannot resolve the Matter cluster/attribute to write. Provide the raw-property selector " +
                $"as the command name in the form '{RawAttributeCommandPrefix}{{clusterId}}/attribute/{{attributeId}}' " +
                $"(decimal or 0x-hex).",
                nameof(commandName));
        }

        if (!MatterClusterMapper.IsMappedCluster(clusterId))
        {
            throw new InvalidOperationException(MatterClusterMapper.RejectUnsupportedCluster(clusterId));
        }

        await WriteClusterAttributeAsync(nodeId, endpointId, clusterId, attributeId, payloadJson, cancellationToken);
    }

    private static readonly TimeSpan OwnershipBudgetForCommand = TimeSpan.FromSeconds(2);

    private long _lastOwnershipBudgetWarningTicks;

    private async Task<WorkloadSessionOwnership> ResolveSessionOwnershipForCommandAsync(CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(OwnershipBudgetForCommand);
        try
        {
            return await ResolveSessionOwnershipAsync(budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            WarnOccasionally(ref _lastOwnershipBudgetWarningTicks, _timeProvider.GetUtcNow(),
                "[MatterPlugin:{InstanceId}] The host is not answering who owns the adapter session within "
                + "{BudgetSeconds}s; commands are translated as if this replica could not be placed.",
                _instanceId, (long)OwnershipBudgetForCommand.TotalSeconds);
            return WorkloadSessionOwnership.Unknown;
        }
    }

    private IReadOnlyCollection<uint> ClustersConsultedBy(
        DeviceCommand command, IReadOnlyDictionary<uint, string> state)
    {
        try
        {
            return MatterCommandTranslator.ClustersConsultedBy(command, state);
        }
        catch (NotSupportedException ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] A {DeviceType} translation reaches the device snapshot in a way the "
                + "derivation cannot record, so no cluster was read for it.", _instanceId, command.DeviceType);
            return [];
        }
    }

    private static string[] Withheld(IReadOnlyList<WithheldValue> withheld, WithheldReason reason) =>
        withheld.Where(value => value.Reason == reason).Select(value => value.Key).ToArray();

    private const int ReadRoundsPerCommand = 3;

    private async Task<IReadOnlyDictionary<uint, string>> StateForCommandAsync(
        string deviceSourceId, ulong nodeId, ushort endpointId, DeviceCommand command, CancellationToken ct)
    {
        IReadOnlyDictionary<uint, string> state = _stateAccumulator.Snapshot(deviceSourceId);

        if (ClustersConsultedBy(command, state).Count == 0) return state;

        var ownership = await ResolveSessionOwnershipForCommandAsync(ct);

        var replicated = ownership == WorkloadSessionOwnership.Remote && await ObservationIsCurrentAsync(ct);

        var holed = _observationIncomplete;

        var vouchesForItsOwnState = !((ownership == WorkloadSessionOwnership.Remote && !replicated) || holed);

        var asked = new HashSet<uint>();
        var rounds = 0;

        while (true)
        {
            var toRead = new List<uint>();
            foreach (var clusterId in ClustersConsultedBy(command, state))
            {
                var canVouch = vouchesForItsOwnState && state.ContainsKey(clusterId);
                if (!canVouch && asked.Add(clusterId)) toRead.Add(clusterId);
            }

            if (toRead.Count == 0) break;

            if (rounds++ == ReadRoundsPerCommand)
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Command for {SourceId}: the read budget ran out with {Count} "
                    + "cluster(s) still unread, so it is translated against less than it asked for.",
                    _instanceId, deviceSourceId, toRead.Count);
                break;
            }

            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Command for {SourceId}: reading {Count} cluster(s) it is translated "
                + "against and this replica cannot vouch for.", _instanceId, deviceSourceId, toRead.Count);

            var overlay = new Dictionary<uint, string>(state);
            foreach (var clusterId in toRead)
            {
                var json = await ReadOneForCommandAsync(nodeId, endpointId, clusterId, ct);

                if (!MatterClusterMapper.HasAnyAttribute(json)) continue;

                overlay[clusterId] = json!;
            }

            state = overlay;
        }

        return state;
    }

    private async Task<string?> ReadOneForCommandAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        try
        {
            return await ReadClusterAsync(nodeId, endpointId, clusterId, ct);
        }
        catch (Exception ex) when (ex is MatterAdapterNotConnectedException or MatterCommandFailedException)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Could not read cluster {ClusterId} for a command on node {NodeId}.",
                _instanceId, clusterId, nodeId);
            return null;
        }
    }

    public bool SupportsTypedCommands => true;

    public async Task SendDeviceCommandAsync(
        string deviceSourceId,
        DeviceCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!_sessionReady)
            throw new MatterAdapterNotConnectedException("The Matter adapter session is not connected.");

        if (!TryParseDeviceAddress(deviceSourceId, out var nodeId, out var endpointId))
        {
            throw new ArgumentException(
                $"Invalid Matter device source ID '{deviceSourceId}'. Expected the device address to lead with nodeId:endpointId.",
                nameof(deviceSourceId));
        }

        var rest = await SendVendorValuesAsync(deviceSourceId, nodeId, command.Values, cancellationToken);
        if (rest.Count != command.Values.Count)
        {
            if (rest.Count == 0) return;
            command = command with { Values = rest };
        }

        if (command.DeviceType is DeviceType.Switch or DeviceType.Outlet)
        {
            if (!await EnsureStripLoadedAsync(nodeId, cancellationToken))
                throw new MatterCommandNotTranslatableException(
                    $"Node {nodeId} could not be checked for switch channels, so '{deviceSourceId}' was not sent anything.");
            if (TryGetStrip(deviceSourceId, out _, out var stripMembers))
            {
                await SendStripCommandAsync(nodeId, stripMembers, deviceSourceId, command, cancellationToken);
                return;
            }
        }

        var deviceSnapshot = await StateForCommandAsync(
            deviceSourceId, nodeId, endpointId, command, cancellationToken);
        var writes = MatterCommandTranslator.Translate(command, deviceSnapshot);
        var invokes = MatterCommandTranslator.TranslateInvokes(command, deviceSnapshot);

        var withheld = MatterCommandTranslator.ValuesWithheldFromTheWire(command, deviceSnapshot);
        var withheldKeys = withheld.Select(value => value.Key).ToHashSet(StringComparer.Ordinal);

        var unserved = command.Values
            .Where(value => !withheldKeys.Contains(value.Key)
                && !MatterCommandTranslator.ReachesTheWire(command.DeviceType, value, deviceSnapshot))
            .Select(value => value.Key)
            .ToArray();

        if ((writes.Count == 0 && invokes.Count == 0) || unserved.Length > 0)
        {
            var missing = unserved.Length == 0 ? "(the whole command)" : string.Join(", ", unserved);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) did not reach the wire — " +
                "unserved capabilities: {Unserved}. Accumulated clusters for the device: {ClusterCount}.",
                _instanceId, deviceSourceId, command.DeviceType, missing, deviceSnapshot.Count);
            throw new MatterCommandNotTranslatableException(
                $"Typed command for {deviceSourceId} ({command.DeviceType}) produced no Matter write for {missing}. "
                + (deviceSnapshot.Count == 0
                    ? "This plugin instance holds no accumulated state for the device, so a value that converts "
                      + "against the device's own range cannot be translated."
                    : $"The device's accumulated state covers {deviceSnapshot.Count} cluster(s)."));
        }

        var refusedMidRun = Withheld(withheld, WithheldReason.RefusedMidRun);
        if (refusedMidRun.Length > 0)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) carried out its verb but "
                + "withheld {Withheld}: the device cannot take that setting in the state the verb leaves it in, so "
                + "it never reached the wire and has to be set again once the run ends.",
                _instanceId, deviceSourceId, command.DeviceType, string.Join(", ", refusedMidRun));
        }

        var nothingSelected = Withheld(withheld, WithheldReason.NothingSelected);
        if (nothingSelected.Length > 0)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) carried out its verb "
                + "without {Withheld}: the picker held no selection, which beside a verb is the interface echoing "
                + "reported state rather than a resident choosing, so the device keeps what it already had.",
                _instanceId, deviceSourceId, command.DeviceType, string.Join(", ", nothingSelected));
        }

        var colorIsCTOnly = MatterCommandTranslator.ColorIsTemperatureOnly(command, deviceSnapshot);

        var hueWrite = writes.FirstOrDefault(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == AttrColorControlCurrentHue);
        var satWrite = writes.FirstOrDefault(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == AttrColorControlCurrentSaturation);
        if (!colorIsCTOnly &&
            hueWrite.ValueJson is not null && satWrite.ValueJson is not null &&
            TryParseUintValue(hueWrite.ValueJson, out var zclHue) && TryParseUintValue(satWrite.ValueJson, out var zclSat))
        {
            var hsPayload = $"{{\"0\":{zclHue},\"1\":{zclSat},\"2\":0,\"3\":{ColorControlOptionExecuteIfOff},\"4\":{ColorControlOptionExecuteIfOff}}}";
            await InvokeCommandAsync(nodeId, endpointId, MatterClusterMapper.ClusterColorControl, ColorControlCommandMoveToHueAndSaturation, hsPayload, cancellationToken);
            writes = writes.Where(w => !(w.ClusterId == MatterClusterMapper.ClusterColorControl &&
                (w.AttributeId == AttrColorControlCurrentHue || w.AttributeId == AttrColorControlCurrentSaturation))).ToList();
        }
        else if (colorIsCTOnly && (hueWrite.ValueJson is not null || satWrite.ValueJson is not null))
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] ColorControl colour command skipped for {SourceId} — " +
                "device FeatureMap indicates CT-only (no HS or XY capability); " +
                "sending MoveToHueAndSaturation/MoveToColor to a CT-only device results in UNSUPPORTED_COMMAND.",
                _instanceId, deviceSourceId);
            writes = writes.Where(w => !(w.ClusterId == MatterClusterMapper.ClusterColorControl &&
                (w.AttributeId == AttrColorControlCurrentHue || w.AttributeId == AttrColorControlCurrentSaturation))).ToList();
        }

        var xWrite = writes.FirstOrDefault(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == AttrColorControlCurrentX);
        var yWrite = writes.FirstOrDefault(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == AttrColorControlCurrentY);
        if (!colorIsCTOnly &&
            xWrite.ValueJson is not null && yWrite.ValueJson is not null &&
            TryParseUintValue(xWrite.ValueJson, out var colorX) && TryParseUintValue(yWrite.ValueJson, out var colorY))
        {
            var payload = $"{{\"0\":{colorX},\"1\":{colorY},\"2\":0,\"3\":{ColorControlOptionExecuteIfOff},\"4\":{ColorControlOptionExecuteIfOff}}}";
            await InvokeCommandAsync(nodeId, endpointId, MatterClusterMapper.ClusterColorControl, ColorControlCommandMoveToColor, payload, cancellationToken);
            writes = writes.Where(w => !(w.ClusterId == MatterClusterMapper.ClusterColorControl &&
                (w.AttributeId == AttrColorControlCurrentX || w.AttributeId == AttrColorControlCurrentY))).ToList();
        }
        else if (colorIsCTOnly && (xWrite.ValueJson is not null || yWrite.ValueJson is not null))
        {
            if (hueWrite.ValueJson is null && satWrite.ValueJson is null)
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] ColorControl XY colour command skipped for {SourceId} — " +
                    "device FeatureMap indicates CT-only (no XY capability).",
                    _instanceId, deviceSourceId);
            }
            writes = writes.Where(w => !(w.ClusterId == MatterClusterMapper.ClusterColorControl &&
                (w.AttributeId == AttrColorControlCurrentX || w.AttributeId == AttrColorControlCurrentY))).ToList();
        }

        if (colorIsCTOnly &&
            command.Values.Any(v => v.Kind == Reeve.Contracts.Devices.Canonical.CapabilityKind.Color))
        {
            throw new MatterCommandNotTranslatableException(
                $"Typed command for {deviceSourceId} ({command.DeviceType}) produced no Matter write for its "
                + "colour value: the device's ColorControl FeatureMap reports colour temperature only, so "
                + "hue/saturation and X/Y have nowhere to go.");
        }

        foreach (var write in writes)
        {
            if (write.ClusterId != MatterClusterMapper.ClusterOnOff &&
                TryMapWriteToCommand(write.ClusterId, write.AttributeId, write.ValueJson, out var cmdId, out var cmdJson))
            {
                var timedMs = write.ClusterId == MatterClusterMapper.ClusterDoorLock
                    ? (int?)DoorLockTimedInvokeTimeoutMs : null;
                await InvokeCommandAsync(nodeId, endpointId, write.ClusterId, cmdId, cmdJson, cancellationToken, timedMs);
                continue;
            }

            await WriteClusterAttributeAsync(nodeId, endpointId, write.ClusterId, write.AttributeId, write.ValueJson, cancellationToken);
        }

        try
        {
            foreach (var invoke in invokes)
            {
                var responseJson = await InvokeCommandForResponseAsync(
                    nodeId, endpointId, invoke.ClusterId, invoke.CommandId, invoke.CommandJson, cancellationToken);

                if (DescribeRvcRefusal(invoke.ClusterId, invoke.CommandId, responseJson) is { } refusal)
                {
                    throw new MatterCommandFailedException($"Node {nodeId} refused the command: {refusal}");
                }
            }
        }
        finally
        {
            await ReadBackAndEmitAsync(nodeId, cancellationToken);
        }
    }

    private async Task ReadBackAndEmitAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var node = await _fabricStore.GetNodeAsync(nodeId, ct).ConfigureAwait(false);
            if (node is not null)
            {
                await RefreshNodeStateAsync(node, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[MatterPlugin:{InstanceId}] Post-command state read-back failed for node {NodeId}.", _instanceId, nodeId);
        }
    }

    internal async Task WriteClusterAttributeAsync(
        ulong nodeId,
        ushort endpointId,
        uint clusterId,
        uint attributeId,
        string valueJson,
        CancellationToken cancellationToken)
    {
        if (clusterId == MatterClusterMapper.ClusterOnOff &&
            TryMapOnOffWriteToCommand(valueJson, out var commandId))
        {
            await InvokeCommandAsync(nodeId, endpointId, clusterId, commandId, EmptyCommandPayload, cancellationToken);
            return;
        }

        var wrappedValueJson = MatterCommandTranslator.WrapAttributeValueForWrite(clusterId, attributeId, valueJson);

        var correlationId = Guid.NewGuid();
        var request = new MatterClusterWriteRequest(
            CorrelationId: correlationId,
            NodeId: nodeId,
            EndpointId: endpointId,
            ClusterId: clusterId,
            AttributeId: attributeId,
            ValueJson: wrappedValueJson);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ok = false;
        try
        {
            MatterClusterWriteResponse response;
            try
            {
                response = await SendAdapterOpAsync(
                    MatterAdapterSessionFrames.CommandKinds.ClusterWrite, correlationId, request, Wire.MatterClusterWriteRequest, Wire.MatterClusterWriteResponse, WriteResponseTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new MatterCommandFailedException(
                    $"Cluster write for node {nodeId} cluster 0x{clusterId:X4} did not receive a response within "
                    + $"{WriteResponseTimeout.TotalSeconds:0}s — the adapter may be offline.");
            }
            if (!response.Success)
            {
                throw new MatterCommandFailedException(
                    FormatClusterError(
                        $"Cluster write failed for node {nodeId} cluster 0x{clusterId:X4}: {response.ErrorMessage ?? response.ErrorCode ?? "unknown error"}",
                        response.ImStatus, response.ClusterStatus));
            }
            ok = true;
        }
        finally
        {
            Metrics?.CommandLatency("write", ok, stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    internal static bool TryMapOnOffWriteToCommand(string valueJson, out uint commandId)
    {
        commandId = 0;
        if (string.IsNullOrWhiteSpace(valueJson)) return false;
        var trimmed = valueJson.Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            commandId = OnOffCommandOn;
            return true;
        }
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            commandId = OnOffCommandOff;
            return true;
        }
        return false;
    }

    internal static bool TryMapWriteToCommand(uint clusterId, uint attributeId, string valueJson, out uint commandId, out string commandJson)
    {
        commandId = 0;
        commandJson = EmptyCommandPayload;

        if (clusterId == MatterClusterMapper.ClusterOnOff && TryMapOnOffWriteToCommand(valueJson, out commandId))
        {
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterLevelControl &&
            attributeId == AttrLevelControlCurrentLevel &&
            TryParseUintValue(valueJson, out var level))
        {
            commandId = LevelControlCommandMoveToLevelWithOnOff;
            commandJson = $"{{\"0\":{level},\"1\":0,\"2\":0,\"3\":0}}";
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterColorControl &&
            attributeId == AttrColorControlColorTemperatureMireds &&
            TryParseUintValue(valueJson, out var mireds))
        {
            commandId = ColorControlCommandMoveToColorTemperature;
            commandJson = $"{{\"0\":{mireds},\"1\":0,\"2\":{ColorControlOptionExecuteIfOff},\"3\":{ColorControlOptionExecuteIfOff}}}";
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement &&
            attributeId == MatterCommandTranslator.AttrPtzMptzPosition)
        {
            commandId = PtzCommandMptzSetPosition;
            commandJson = valueJson;
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement &&
            attributeId == MatterCommandTranslator.AttrPtzMptzPresets &&
            TryParseUintValue(valueJson, out var presetId))
        {
            commandId = PtzCommandMptzMoveToPreset;
            commandJson = $"{{\"0\":{presetId}}}";
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterDoorLock &&
            attributeId == AttrDoorLockTargetState &&
            TryParseUintValue(valueJson, out var lockTarget))
        {
            commandId = lockTarget switch
            {
                MatterCommandTranslator.LockTargetLockDoor => DoorLockCommandLockDoor,
                MatterCommandTranslator.LockTargetUnboltDoor => DoorLockCommandUnboltDoor,
                _ => DoorLockCommandUnlockDoor,
            };
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterWindowCovering &&
            attributeId == AttrWindowCoveringMotion &&
            TryParseUintValue(valueJson, out var motion))
        {
            commandId = motion switch
            {
                0 => WindowCoveringCommandUpOrOpen,
                1 => WindowCoveringCommandDownOrClose,
                _ => WindowCoveringCommandStopMotion,
            };
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterWindowCovering &&
            attributeId == AttrWindowCoveringTargetLiftPercent100ths &&
            TryParseUintValue(valueJson, out var lift))
        {
            commandId = WindowCoveringCommandGoToLiftPercentage;
            commandJson = $"{{\"0\":{lift}}}";
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterWindowCovering &&
            attributeId == AttrWindowCoveringTargetTiltPercent100ths &&
            TryParseUintValue(valueJson, out var tilt))
        {
            commandId = WindowCoveringCommandGoToTiltPercentage;
            commandJson = $"{{\"0\":{tilt}}}";
            return true;
        }

        if (clusterId == MatterClusterMapper.ClusterValveConfigurationAndControl &&
            attributeId == AttrValveTargetState &&
            TryParseUintValue(valueJson, out var valveTarget))
        {
            commandId = valveTarget == 0 ? ValveCommandClose : ValveCommandOpen;
            return true;
        }

        return false;
    }

    internal static bool TryParseUintValue(string valueJson, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(valueJson)) return false;
        return long.TryParse(valueJson.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    internal async Task<StoredNode> ResolveIdentityAndDedupeAsync(StoredNode node, CancellationToken ct)
    {
        var vendorId = node.VendorId;
        var productId = node.ProductId;
        var uniqueId = node.UniqueId;

        if (await TryReadNodeIdentityAsync(node.NodeId, ct).ConfigureAwait(false) is { } identity)
        {
            if (identity.VendorId != 0) vendorId = identity.VendorId;
            if (identity.ProductId != 0) productId = identity.ProductId;
            if (!string.IsNullOrWhiteSpace(identity.UniqueId)) uniqueId = identity.UniqueId;
        }

        var logicalId = node.LogicalDeviceId;
        if (!string.IsNullOrWhiteSpace(uniqueId))
        {
            var existing = await _fabricStore.GetNodesAsync(ct, revalidate: true);
            foreach (var old in existing)
            {
                if (old.NodeId == node.NodeId) continue;
                if (!string.Equals(old.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase)) continue;

                logicalId ??= old.LogicalDeviceId;
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Node {OldNodeId} shares UniqueID with freshly-commissioned {NewNodeId} — removing stale duplicate.",
                    _instanceId, old.NodeId, node.NodeId);
                await RemoveNodeLocallyAsync(old.NodeId, ct);
            }
        }

        return node with { VendorId = vendorId, ProductId = productId, UniqueId = uniqueId, LogicalDeviceId = logicalId };
    }

    private readonly record struct MatterNodeIdentity(ushort VendorId, ushort ProductId, string? UniqueId);

    private async Task<MatterNodeIdentity?> TryReadNodeIdentityAsync(ulong nodeId, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= IdentityReadAttempts; attempt++)
        {
            string reason;
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(IdentityReadAttemptBudget);
                var json = await ReadClusterAsync(
                    nodeId, RootEndpointId, MatterClusterMapper.ClusterBasicInformation, readCts.Token)
                    .ConfigureAwait(false);

                if (json is null)
                {
                    reason = "the adapter returned no data (the read failed, or its own read timeout expired)";
                }
                else if (TryParseBasicInformation(json, out var v, out var p, out var u))
                {
                    return new MatterNodeIdentity(v, p, u);
                }
                else
                {
                    reason = "the read succeeded but carried no VendorID (0x0002) / ProductID (0x0004) / UniqueID (0x0012)";
                    _logger.LogDebug(
                        "[MatterPlugin:{InstanceId}] BasicInformation payload for node {NodeId} yielded no identity fields: {Payload}",
                        _instanceId, nodeId, json);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                reason = $"the read did not complete within {IdentityReadAttemptBudget.TotalSeconds:0}s";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] BasicInformation read threw for node {NodeId} (attempt {Attempt}/{Attempts}).",
                    _instanceId, nodeId, attempt, IdentityReadAttempts);
                reason = ex.GetType().Name;
            }

            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Could not resolve identity for node {NodeId} on attempt {Attempt}/{Attempts}: {Reason}.",
                _instanceId, nodeId, attempt, IdentityReadAttempts, reason);

            if (attempt < IdentityReadAttempts)
            {
                await Task.Delay(IdentityReadRetryBackoff * attempt, _timeProvider, ct).ConfigureAwait(false);
            }
        }

        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Identity left unresolved for node {NodeId} after {Attempts} attempt(s). "
            + "Vendor/product stay 0x0000 and the node has no UniqueID, so a re-pair of this same physical device "
            + "will NOT be recognised as a duplicate until a later backfill succeeds.",
            _instanceId, nodeId, IdentityReadAttempts);
        return null;
    }

    private static bool IdentityIsUnresolved(StoredNode node)
        => node.VendorId == 0 || string.IsNullOrWhiteSpace(node.UniqueId);

    private bool IsIdentityBackfillDue(StoredNode node)
        => IdentityIsUnresolved(node)
           && (!_identityBackfillThrottle.TryGetValue(node.NodeId, out var throttle)
               || _timeProvider.GetUtcNow() >= throttle.NextAttempt);

    internal async Task BackfillIdentityIfUnresolvedAsync(StoredNode node, CancellationToken ct)
    {
        if (_removedNodeIds.ContainsKey(node.NodeId) || !IdentityIsUnresolved(node)) return;

        var now = _timeProvider.GetUtcNow();
        var interval = IdentityBackfillRetryInterval;
        if (_identityBackfillThrottle.TryGetValue(node.NodeId, out var throttle))
        {
            if (now < throttle.NextAttempt) return;
            interval = throttle.Interval < IdentityBackfillMaxRetryInterval
                ? TimeSpan.FromTicks(Math.Min(throttle.Interval.Ticks * 2, IdentityBackfillMaxRetryInterval.Ticks))
                : IdentityBackfillMaxRetryInterval;
        }
        _identityBackfillThrottle[node.NodeId] = (now + interval, interval);

        try
        {
            var resolved = await ResolveIdentityAndDedupeAsync(node, ct).ConfigureAwait(false);
            if (resolved.VendorId == node.VendorId
                && resolved.ProductId == node.ProductId
                && string.Equals(resolved.UniqueId, node.UniqueId, StringComparison.Ordinal))
            {
                return;
            }

            var repaired = await _fabricStore.UpdateNodeAsync(node.NodeId, baseNode => baseNode with
            {
                VendorId = resolved.VendorId,
                ProductId = resolved.ProductId,
                UniqueId = resolved.UniqueId,
                LogicalDeviceId = baseNode.LogicalDeviceId ?? resolved.LogicalDeviceId,
            }, ct: ct).ConfigureAwait(false);
            if (repaired is null) return;

            if (!IdentityIsUnresolved(repaired))
            {
                _identityBackfillThrottle.TryRemove(node.NodeId, out _);
            }

            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Backfilled identity for node {NodeId}: vendor 0x{VendorId:X4}, "
                + "product 0x{ProductId:X4}, UniqueID {UniqueIdState}.",
                _instanceId, node.NodeId, resolved.VendorId, resolved.ProductId,
                string.IsNullOrWhiteSpace(resolved.UniqueId) ? "still absent" : "resolved");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Identity backfill failed for node {NodeId}.", _instanceId, node.NodeId);
        }
    }

    internal static bool TryParseBasicInformation(string? attributeJson, out ushort vendorId, out ushort productId, out string? uniqueId)
    {
        vendorId = 0;
        productId = 0;
        uniqueId = null;
        if (string.IsNullOrWhiteSpace(attributeJson)) return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(attributeJson);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var root = doc.RootElement;

            if (root.TryGetProperty("2", out var v) && TryReadUShortAttribute(v, out var vv)) vendorId = vv;
            if (root.TryGetProperty("4", out var p) && TryReadUShortAttribute(p, out var pp)) productId = pp;
            if (root.TryGetProperty("18", out var u))
            {
                uniqueId = u.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => u.GetString(),
                    System.Text.Json.JsonValueKind.Number => u.GetRawText(),
                    _ => null,
                };
                uniqueId = string.IsNullOrWhiteSpace(uniqueId) ? null : uniqueId.Trim();
            }

            return vendorId != 0 || productId != 0 || !string.IsNullOrEmpty(uniqueId);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static bool TryReadUShortAttribute(System.Text.Json.JsonElement el, out ushort value)
    {
        value = 0;
        switch (el.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Number:
                if (el.TryGetUInt16(out value)) return true;
                if (el.TryGetDouble(out var d) && d >= 0 && d <= ushort.MaxValue) { value = (ushort)d; return true; }
                return false;
            case System.Text.Json.JsonValueKind.String:
                var s = el.GetString()?.Trim();
                if (string.IsNullOrEmpty(s)) return false;
                var styles = System.Globalization.NumberStyles.Integer;
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; styles = System.Globalization.NumberStyles.HexNumber; }
                return ushort.TryParse(s, styles, System.Globalization.CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    private void ForgetRoomPublication(string sourceId)
    {
        _publishedRoomTokens.TryRemove(sourceId, out _);
        if (_roomRepublishGates.TryRemove(sourceId, out var gate)) gate.Dispose();
    }

    private static string RoomTokenKey(IReadOnlyCollection<string>? idTaggedTokens) =>
        idTaggedTokens is null ? "\u0001" : string.Join('\u0000', idTaggedTokens.OrderBy(t => t, StringComparer.Ordinal));

    private async Task PublishDiscoveredAsync(TypedDiscoveredDevice discovered, CancellationToken ct)
    {
        if (_describeCapture.Value is { } capture)
        {
            var (described, describedSignature) = await DecorateWithVendorPacksAsync(discovered, ct);
            capture.Devices[discovered.SourceId] = (discovered, described, describedSignature);
            return;
        }

        _lastPublishedBase[discovered.SourceId] = discovered;
        var (decorated, signature) = await DecorateWithVendorPacksAsync(discovered, ct);
        await _host.DeviceEvents.DeviceDiscoveredAsync(decorated, ct);
        RecordPublishedVendorSignature(discovered.SourceId, signature);

        if (discovered is DiscoveredVacuumDevice vacuum)
        {
            var roomTokens = vacuum.SelectedAreas?.Options?.Select(o => $"{o.Token}\u0002{o.SourceId}").ToArray();
            _publishedRoomTokens[vacuum.SourceId] = RoomTokenKey(roomTokens);
        }
    }

    private async Task RepublishRoomsIfChangedAsync(
        string deviceSourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, CancellationToken ct)
    {
        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterServiceArea, out var serviceAreaJson)) return;

        if (!_publishedRoomTokens.TryGetValue(deviceSourceId, out var published)) return;

        var areas = MatterServiceAreas.Read(serviceAreaJson);
        var roomTokens = areas.Tokens.Count == 0 ? null : areas.Tokens.Select(t => $"{t}\u0002{areas.IdFor(t)}").ToArray();
        var tokens = RoomTokenKey(roomTokens);
        if (string.Equals(published, tokens, StringComparison.Ordinal)) return;

        var gate = _roomRepublishGates.GetOrAdd(deviceSourceId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (!_publishedRoomTokens.TryGetValue(deviceSourceId, out published)) return;
            if (string.Equals(published, tokens, StringComparison.Ordinal)) return;

            var discovered = MatterClusterMapper.Map(
                deviceSourceId, friendlyName, snapshot,
                [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

            try
            {
                await PublishDiscoveredAsync(discovered, ct);
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] {SourceId}: service areas changed, descriptor re-published.",
                    _instanceId, deviceSourceId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] {SourceId}: re-publishing the room picker failed; retrying next poll.",
                    _instanceId, deviceSourceId);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static string? DescribeRvcRefusal(uint clusterId, uint commandId, string? responseJson) => clusterId switch
    {
        MatterClusterMapper.ClusterServiceArea => MatterServiceAreas.ReadSelectAreasFailure(responseJson),
        MatterClusterMapper.ClusterRvcRunMode or MatterClusterMapper.ClusterRvcCleanMode
            => MatterRvcResponses.ReadModeChangeFailure(responseJson),
        MatterClusterMapper.ClusterRvcOperationalState
            when (commandId is MatterCommandTranslator.CommandOperationalPause
                    or MatterCommandTranslator.CommandOperationalGoHome)
                && MatterRvcResponses.IsAlreadyInThatState(responseJson) => null,
        MatterClusterMapper.ClusterRvcOperationalState
            => MatterRvcResponses.ReadOperationalFailure(responseJson),
        _ => null,
    };

    internal async Task InvokeCommandAsync(
        ulong nodeId,
        ushort endpointId,
        uint clusterId,
        uint commandId,
        string commandJson,
        CancellationToken cancellationToken,
        int? timedInvokeTimeoutMs = null)
    {
        await InvokeCommandForResponseAsync(
            nodeId, endpointId, clusterId, commandId, commandJson, cancellationToken, timedInvokeTimeoutMs);
    }

    internal async Task<string?> InvokeCommandForResponseAsync(
        ulong nodeId,
        ushort endpointId,
        uint clusterId,
        uint commandId,
        string commandJson,
        CancellationToken cancellationToken,
        int? timedInvokeTimeoutMs = null)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterInvokeRequest(
            CorrelationId: correlationId,
            NodeId: nodeId,
            EndpointId: endpointId,
            ClusterId: clusterId,
            CommandId: commandId,
            CommandJson: commandJson,
            TimedInvokeTimeoutMs: timedInvokeTimeoutMs);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ok = false;
        try
        {
            var response = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.ClusterInvoke, correlationId, request, Wire.MatterClusterInvokeRequest, Wire.MatterClusterInvokeResponse, ClusterInvokeAwaitTimeout, cancellationToken);
            if (!response.Success)
            {
                throw new MatterCommandFailedException(
                    FormatClusterError(
                        $"Cluster invoke failed for node {nodeId} cluster 0x{clusterId:X4} command 0x{commandId:X2}: {response.ErrorMessage ?? response.ErrorCode ?? "unknown error"}",
                        response.ImStatus, response.ClusterStatus));
            }
            ok = true;
            return response.ResponseJson;
        }
        finally
        {
            Metrics?.CommandLatency("invoke", ok, stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    internal async Task<MatterDiscoverResponse> DiscoverAsync(int? timeoutSeconds, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDiscoverRequest(correlationId, timeoutSeconds);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, (timeoutSeconds ?? 30) + 5));
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.Discover, correlationId, request, Wire.MatterDiscoverRequest, Wire.MatterDiscoverResponse, timeout, ct);
    }

    internal async Task<MatterCommissionResponse> CommissionAsync(
        string setupPayload,
        string? nodeLabel,
        CancellationToken ct,
        string? wifiSsid = null,
        string? wifiPassphrase = null,
        CancellationToken abort = default,
        string? flowId = null)
    {
        _logger.LogInformation("[MatterPlugin:{InstanceId}] Starting commissioning for node label: {NodeLabel} (wifi={HasWifi}).",
            _instanceId, nodeLabel ?? "(unlabeled)", string.IsNullOrEmpty(wifiSsid) ? "no" : "yes");

        var correlationId = Guid.NewGuid();
        var request = new MatterCommissionRequest(
            correlationId, setupPayload, nodeLabel, TimeoutSeconds: SetupPayloadCommissionTimeoutSeconds,
            WifiSsid: wifiSsid, WifiPassphrase: wifiPassphrase);
        if (flowId is null)
            return await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.Commission, correlationId, request, Wire.MatterCommissionRequest, Wire.MatterCommissionResponse, CommissionAwaitTimeout, ct,
                cancelAdapterOnAbort: true, abort: abort);

        await _commissionMarker.RecordAsync(flowId, correlationId, ct).ConfigureAwait(false);
        try
        {
            if (CommissioningRuns.WasFlowEnded(flowId) || await _commissionMarker.WasEndedAsync(flowId, ct).ConfigureAwait(false))
            {
                CommissioningRuns.RequestStop(flowId, MatterCommissionActionFlow.StopAborted);
                throw new OperationCanceledException();
            }
            return await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.Commission, correlationId, request, Wire.MatterCommissionRequest, Wire.MatterCommissionResponse, CommissionAwaitTimeout, ct,
                cancelAdapterOnAbort: true, abort: abort).ConfigureAwait(false);
        }
        finally { await _commissionMarker.ClearAsync(flowId, correlationId).ConfigureAwait(false); }
    }

    internal async ValueTask StopCommissioningOfEndedFlowAsync(string flowId, CancellationToken ct)
    {
        if (CommissioningRuns.Has(flowId))
        {
            CommissioningRuns.RequestStop(flowId, MatterCommissionActionFlow.StopAborted);
            return;
        }

        CommissioningRuns.MarkFlowEnded(flowId);
        await _commissionMarker.MarkEndedAsync(flowId, ct).ConfigureAwait(false);
        if (await _commissionMarker.ReadAsync(flowId, ct).ConfigureAwait(false) is not { } correlationId) return;
        await RequestAdapterCancelAsync(MatterAdapterSessionFrames.CommandKinds.Commission, correlationId).ConfigureAwait(false);
    }

    internal async Task<MatterDecommissionResponse> DecommissionAsync(ulong nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDecommissionRequest(correlationId, nodeId);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.Decommission, correlationId, request, Wire.MatterDecommissionRequest, Wire.MatterDecommissionResponse, DecommissionAwaitTimeout, ct);
    }

    internal async Task<MatterOtaAvailableResponse> OtaAvailableAsync(ulong? nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOtaAvailableRequest(correlationId, nodeId);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OtaAvailable, correlationId, request, Wire.MatterOtaAvailableRequest, Wire.MatterOtaAvailableResponse, OtaReadAwaitTimeout, ct);
    }

    internal async Task<MatterOtaCheckResponse> OtaCheckAsync(ulong nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOtaCheckRequest(correlationId, nodeId);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OtaCheck, correlationId, request, Wire.MatterOtaCheckRequest, Wire.MatterOtaCheckResponse, OtaCheckAwaitTimeout, ct);
    }

    internal async Task<MatterOtaStartResponse> OtaStartAsync(
        ulong nodeId, uint targetSoftwareVersion, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOtaStartRequest(correlationId, nodeId, targetSoftwareVersion);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OtaStart, correlationId, request, Wire.MatterOtaStartRequest, Wire.MatterOtaStartResponse, OtaControlAwaitTimeout, ct);
    }

    internal async Task<MatterOtaStatusResponse> OtaStatusAsync(ulong? nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOtaStatusRequest(correlationId, nodeId);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OtaStatus, correlationId, request, Wire.MatterOtaStatusRequest, Wire.MatterOtaStatusResponse, OtaReadAwaitTimeout, ct);
    }

    internal async Task<MatterOtaCancelResponse> OtaCancelAsync(ulong nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOtaCancelRequest(correlationId, nodeId);
        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OtaCancel, correlationId, request, Wire.MatterOtaCancelRequest, Wire.MatterOtaCancelResponse, OtaControlAwaitTimeout, ct);
    }

    public string OnboardingKind => "matter";

    public string DisplayName => "Matter";

    public async Task<OnboardingContext> GetContextAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var importedRead = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
        var imported = importedRead.Network;
        var knownStatus = await ThreadStatusAsSeenAsync(ct).ConfigureAwait(false);
        if (imported is not null
            && knownStatus?.Source is MatterThreadSources.None or MatterThreadSources.Imported)
        {
            _importedThreadNetwork = imported;
            return new OnboardingContext { Thread = new ThreadOperationalDataset(imported.DatasetTlv, null) };
        }

        if (Volatile.Read(ref _cachedThreadDataset) is { } cached)
        {
            MaybeRefreshThreadDatasetInBackground();
            return new OnboardingContext { Thread = cached };
        }

        var corr = Guid.NewGuid();
        var req = new MatterGetThreadDatasetRequest(corr);
        var epoch = Volatile.Read(ref _threadDatasetEpoch);
        try
        {
            var resp = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.GetThreadDataset, corr, req, Wire.MatterGetThreadDatasetRequest, Wire.MatterGetThreadDatasetResponse, ThreadDatasetAwaitTimeout, ct);

            var tlv = resp.OperationalDatasetTlv;
            if (resp.Success && !string.IsNullOrWhiteSpace(tlv))
            {
                var dataset = new ThreadOperationalDataset(tlv, resp.BorderAgentId);
                StoreThreadDataset(dataset, epoch);
                return new OnboardingContext { Thread = dataset };
            }

            if (resp.ErrorCode == MatterThreadDatasetErrorCodes.ThreadDisabled)
            {
                ForgetCachedThreadDataset();
                return new OnboardingContext();
            }

            return new OnboardingContext();
        }
        catch (Exception ex) when (
            ex is MatterAdapterNotConnectedException or TimeoutException or MatterCommandFailedException)
        {
            return new OnboardingContext();
        }
    }

    private ThreadOperationalDataset? _cachedThreadDataset;

    private long _threadDatasetRefreshDueAt;

    private int _threadDatasetRefreshing;

    private static readonly TimeSpan ThreadDatasetRefreshAfter = TimeSpan.FromHours(1);

    private static readonly TimeSpan ThreadDatasetRetryAfter = TimeSpan.FromMinutes(5);

    private int _threadDatasetEpoch;
    private readonly object _threadDatasetGate = new();

    private void StoreThreadDataset(ThreadOperationalDataset dataset, int readStartedAtEpoch)
    {
        lock (_threadDatasetGate)
        {
            if (_threadDatasetEpoch != readStartedAtEpoch) return;
            Volatile.Write(ref _cachedThreadDataset, dataset);
        }

        ScheduleThreadDatasetRefresh(ThreadDatasetRefreshAfter);
    }

    private void ForgetCachedThreadDataset()
    {
        lock (_threadDatasetGate)
        {
            _threadDatasetEpoch++;
            Volatile.Write(ref _cachedThreadDataset, null);
        }
    }

    private void DropCachedThreadDatasetIfStale(MatterThreadStatusEvent status, string? previousName = null)
    {
        var unconfigured = status.Source == MatterThreadSources.None;
        var before = status.NetworkName is not null
            ? Volatile.Read(ref _cachedThreadDataset) is { } cached
                ? MatterThreadDatasetTlv.NetworkNameOf(cached.OperationalDatasetTlv)
                : previousName
            : null;
        var renamed = status.NetworkName is { } now && before is not null
            && !string.Equals(now, before, StringComparison.Ordinal);
        if (unconfigured || renamed) ForgetCachedThreadDataset();
    }

    private void ScheduleThreadDatasetRefresh(TimeSpan delay) =>
        Volatile.Write(
            ref _threadDatasetRefreshDueAt,
            Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency));

    private void MaybeRefreshThreadDatasetInBackground()
    {
        if (Stopwatch.GetTimestamp() < Volatile.Read(ref _threadDatasetRefreshDueAt))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _threadDatasetRefreshing, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(RefreshThreadDatasetAsync, CancellationToken.None);
    }

    private async Task RefreshThreadDatasetAsync()
    {
        var epoch = Volatile.Read(ref _threadDatasetEpoch);
        try
        {
            var corr = Guid.NewGuid();
            var resp = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.GetThreadDataset, corr,
                new MatterGetThreadDatasetRequest(corr), Wire.MatterGetThreadDatasetRequest, Wire.MatterGetThreadDatasetResponse, ThreadDatasetAwaitTimeout, CancellationToken.None);

            if (resp.Success && !string.IsNullOrWhiteSpace(resp.OperationalDatasetTlv))
            {
                StoreThreadDataset(new ThreadOperationalDataset(resp.OperationalDatasetTlv, resp.BorderAgentId), epoch);
                return;
            }

            if (resp.ErrorCode == MatterThreadDatasetErrorCodes.ThreadDisabled)
            {
                ForgetCachedThreadDataset();
                return;
            }

            ScheduleThreadDatasetRefresh(ThreadDatasetRetryAfter);
        }
        catch (Exception ex) when (
            ex is MatterAdapterNotConnectedException or TimeoutException or MatterCommandFailedException)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] Thread dataset refresh did not complete ({Fault}); serving the cached "
                + "dataset and retrying later.", _instanceId, ex.GetType().Name);
            ScheduleThreadDatasetRefresh(ThreadDatasetRetryAfter);
        }
        finally
        {
            Volatile.Write(ref _threadDatasetRefreshing, 0);
        }
    }

    public async Task<CommissionResult> CompleteOnboardingAsync(
        OnboardingResult result, OnboardingContext context, CancellationToken ct)
    {
        if (!uint.TryParse(result.Passcode, NumberStyles.None, CultureInfo.InvariantCulture, out var passcode))
            return new CommissionResult(string.Empty, string.Empty, CommissionStatus.Failed);

        var corr = Guid.NewGuid();
        var req = new MatterCommissionByAddressRequest(
            corr, result.NetworkLocation.IpAddress, result.NetworkLocation.Port, passcode,
            Discriminator: null, NodeLabel: null, TimeoutSeconds: null);

        var resp = await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.CommissionByAddress, corr, req, Wire.MatterCommissionByAddressRequest, Wire.MatterCommissionByAddressResponse, CommissionAwaitTimeout, ct,
            cancelAdapterOnAbort: true);

        if (!resp.Success)
        {
            if (resp.ErrorCode == MatterCommissionErrorCodes.Busy)
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] By-address commission refused: another pairing was still running on the controller.",
                    _instanceId);
            else if (MatterCommissionFailureText.For(resp.ErrorCode, resp.ErrorMessage) is { } failure)
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] By-address commission failed ({ErrorCode}): {Failure}",
                    _instanceId, resp.ErrorCode, failure);
            await AuditOnboardingAsync("matter.commissioning.failed", "PluginInstance", null,
                new { nodeId = resp.NodeId, errorCode = resp.ErrorCode, path = "by-address" }, ct);
            return new CommissionResult(
                resp.NodeId == 0 ? string.Empty : resp.NodeId.ToString(CultureInfo.InvariantCulture),
                FabricId: string.Empty,
                CommissionStatus.Failed);
        }

        var enrolled = await EnrollCommissionedNodeAsync(resp, ct);
        if (enrolled is null)
        {
            await AuditOnboardingAsync("matter.commissioning.failed", "PluginInstance", null,
                new { nodeId = resp.NodeId, errorCode = "not_recorded", path = "by-address" }, ct);
            return new CommissionResult(
                resp.NodeId.ToString(CultureInfo.InvariantCulture),
                FabricId: string.Empty,
                CommissionStatus.Failed);
        }

        await AuditOnboardingAsync("matter.commissioning.succeeded", "MatterNode", enrolled.Id,
            new
            {
                nodeId = enrolled.NodeId,
                vendorId = enrolled.VendorId,
                productId = enrolled.ProductId,
                deviceTypeId = enrolled.DeviceTypeId,
                path = "by-address",
            }, ct);
        return new CommissionResult(
            resp.NodeId.ToString(CultureInfo.InvariantCulture),
            FabricId: string.Empty,
            CommissionStatus.Commissioned);
    }

    private async Task AuditOnboardingAsync(string action, string entityType, Guid? entityId, object metadata, CancellationToken ct)
    {
        try
        {
            await _host.AuditSink.WriteAsync(action, entityType, entityId, metadata: metadata, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] The onboarding audit entry {Action} could not be written.",
                _instanceId, action);
        }
    }

    private async Task RecordFabricForEnrollmentAsync(CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var created = new StoredFabric(Guid.NewGuid(), MatterFabricLabels.Reeve, now, now);
        try
        {
            await _fabricStore.SaveFabricAsync(created, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Could not record the Matter fabric after onboarding; "
                + "the node is enrolled without it.", _instanceId);
            return;
        }

        try
        {
            await _host.AuditSink.WriteAsync("matter.fabric.created", "MatterFabric", created.Id,
                metadata: new { fabricLabel = MatterFabricLabels.Reeve }, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] The Matter fabric was recorded after onboarding but "
                + "its audit entry could not be written.", _instanceId);
        }
    }

    private async Task<StoredNode?> EnrollCommissionedNodeAsync(MatterCommissionByAddressResponse resp, CancellationToken ct)
    {
        StoredNode node;
        try
        {
            var fabric = await _fabricStore.GetFabricAsync(ct);
            if (fabric is null) await RecordFabricForEnrollmentAsync(ct);

            node = new StoredNode(
                Guid.NewGuid(),
                resp.NodeId,
                resp.VendorId,
                resp.ProductId,
                resp.DeviceTypeId,
                LogicalDeviceId: null,
                DateTimeOffset.UtcNow);

            node = await ResolveIdentityAndDedupeAsync(node, ct);
            _removedNodeIds.TryRemove(node.NodeId, out _);
            await _fabricStore.SaveNodeAsync(node, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "[MatterPlugin:{InstanceId}] Node {NodeId} was paired by address but its record could not be saved, so " +
                "Reeve does not know it while it holds this fabric. Remove it with \"Remove device\" (Node ID not " +
                "listed) or factory-reset it, then pair it again.", _instanceId, resp.NodeId);
            return null;
        }

        try
        {
            await EmitDiscoveryAfterCommissionAsync(node, node.Label, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Discovery after onboarding failed for node {NodeId}; the node is " +
                "recorded and a later resync emits it again.", _instanceId, resp.NodeId);
        }

        return node;
    }

    private void MarkSubscriptionAlive(ulong nodeId, DateTimeOffset now)
    {
        if (_removedNodeIds.ContainsKey(nodeId)) return;
        MarkNodeAnswered(nodeId, Interlocked.Read(ref _freshReadGeneration));
        var wasFresh = _nodePushFreshness.TryGetValue(nodeId, out var previous)
            && now - previous < FreshnessWindowFor(nodeId);
        _nodePushFreshness[nodeId] = now;
        _nodeLivenessAt[nodeId] = now;
        if (!wasFresh) MarkSessionHealthDirty();
    }

    private DateTimeOffset? LastLivenessAt(ulong nodeId)
    {
        var haveLive = _nodeLivenessAt.TryGetValue(nodeId, out var live);
        var havePush = _nodePushFreshness.TryGetValue(nodeId, out var push);
        return (haveLive, havePush) switch
        {
            (true, true) => live > push ? live : push,
            (true, false) => live,
            (false, true) => push,
            _ => null,
        };
    }

    private async Task<bool> ResubscribeIfSubscriptionUnprovenAsync(
        ulong nodeId, string reason, CancellationToken ct, ResubscribeTrigger trigger = ResubscribeTrigger.Poll)
    {
        if (_removedNodeIds.ContainsKey(nodeId)) return false;

        var now = _timeProvider.GetUtcNow();

        if (trigger != ResubscribeTrigger.IcdCheckin
            && _nodePushFreshness.TryGetValue(nodeId, out var lastPush)
            && now - lastPush < FreshnessWindowFor(nodeId))
        {
            return false;
        }

        var throttle = trigger == ResubscribeTrigger.IcdCheckin ? CheckinResubscribeThrottle : ResubscribeThrottle;
        var lastResub = _lastResubscribeAt.TryGetValue(nodeId, out var lr) ? lr : DateTimeOffset.MinValue;
        if (now - lastResub < throttle)
            return false;

        _lastResubscribeAt[nodeId] = now;
        _logger.LogDebug(
            "[MatterPlugin:{InstanceId}] Node {NodeId}: no subscription traffic within the freshness window; "
            + "re-establishing the wildcard subscription (trigger: {Reason}).",
            _instanceId, nodeId, reason);

        if (trigger == ResubscribeTrigger.IcdCheckin)
        {
            var previous = _lastCheckinResubscribeAt.TryGetValue(nodeId, out var lc) ? lc : DateTimeOffset.MinValue;
            _lastCheckinResubscribeAt[nodeId] = now;
            var attempts = now - previous < CheckinRunWindow
                ? _checkinResubscribesWithoutProof.AddOrUpdate(nodeId, 1, static (_, n) => n + 1)
                : _checkinResubscribesWithoutProof[nodeId] = 1;

            if (attempts >= UnprovenResubscribeWarnThreshold
                && attempts % UnprovenResubscribeWarnThreshold == 0)
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId}: {Attempts} ICD check-ins in a row, each one "
                    + "meaning the device still has no subscription with us — its subscription is not "
                    + "establishing, so ALL of its push events (button presses, lock operations, sensor "
                    + "triggers) are being lost. Check the adapter log for "
                    + "'Subscription error (node=0x{NodeIdHex:X})'.",
                    _instanceId, nodeId, attempts, nodeId);
            }
        }

        await SubscribeNodeAsync(nodeId, ct);
        return true;
    }

    internal async Task SubscribeNodeAsync(ulong nodeId, CancellationToken ct)
    {
        if (DescribingOnly) return;
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterSubscribeRequest(
            correlationId,
            nodeId,
            EndpointId: MatterWildcard.EndpointId,
            ClusterId: MatterWildcard.ClusterId,
            AttributeIds: null,
            MinIntervalFloorSeconds: 1,
            MaxIntervalCeilingSeconds: 300,
            IncludeEvents: true);
        await SendAdapterOpFireAndForgetAsync(
            MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe, correlationId, request, Wire.MatterClusterSubscribeRequest, ct);
    }

    internal async Task SubscribeClusterAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterSubscribeRequest(correlationId, nodeId, endpointId, clusterId);
        await SendAdapterOpFireAndForgetAsync(
            MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe, correlationId, request, Wire.MatterClusterSubscribeRequest, ct);
    }

    internal async Task<string?> ReadClusterAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        var response = await ReadClusterResponseAsync(nodeId, endpointId, clusterId, ct);
        return response is { Success: true } ? response.AttributeValuesJson : null;
    }

    private async Task<MatterClusterReadResponse?> ReadClusterResponseAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterReadRequest(correlationId, nodeId, endpointId, clusterId, AttributeIds: null);
        var generation = Interlocked.Read(ref _freshReadGeneration);

        MatterClusterReadResponse response;
        try
        {
            response = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.ClusterRead, correlationId, request, Wire.MatterClusterReadRequest, Wire.MatterClusterReadResponse, ClusterReadAwaitTimeout, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(response.AttributeStatusesJson))
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] ReadCluster: node={NodeId} ep={EndpointId} cluster=0x{ClusterId:X4} — " +
                "adapter reported per-attribute IM statuses (some attributes may be UNSUPPORTED — check the cluster/attribute mapping): {StatusesJson}",
                _instanceId, nodeId, endpointId, clusterId, response.AttributeStatusesJson);
        }

        if (response.Success) MarkNodeAnswered(nodeId, generation);
        return response;
    }

    private async Task<string?> ReadEp0BatteryPowerSourceAsync(
        ulong nodeId, IReadOnlyList<uint> rootServerList, IReadOnlyList<uint> rootDeviceTypes, CancellationToken ct)
    {
        if (rootDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator)
            || !rootServerList.Contains(MatterClusterMapper.ClusterPowerSource))
            return null;

        try
        {
            var ps = await ReadClusterAsync(nodeId, RootEndpointId, MatterClusterMapper.ClusterPowerSource, ct);
            if (MatterClusterMapper.PowerSourceHasBatPercent(ps) || MatterClusterMapper.PowerSourceHasBatChargeLevel(ps))
                return ps;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

        return null;
    }

    private async Task<StoredNode> StampIcdModeAsync(StoredNode node, CancellationToken ct)
    {
        string? icdJson;
        try
        {
            icdJson = await ReadClusterAsync(node.NodeId, RootEndpointId, MatterClusterMapper.ClusterIcdManagement, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return node;
        }

        var featureMap = MatterClusterMapper.ReadUintAttribute(icdJson, IcdAttributeFeatureMap);
        var operatingMode = MatterClusterMapper.ReadUintAttribute(icdJson, IcdAttributeOperatingMode);
        if (featureMap is null && operatingMode is null)
            return node;

        var stamped = node with
        {
            IcdFeatureMap = featureMap ?? node.IcdFeatureMap,
            IcdOperatingMode = operatingMode is { } mode and <= byte.MaxValue ? (byte)mode : node.IcdOperatingMode,
        };

        if (stamped.IcdFeatureMap != node.IcdFeatureMap || stamped.IcdOperatingMode != node.IcdOperatingMode)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} is a {Kind} intermittently connected device "
                + "(featureMap 0x{FeatureMap:X}, operatingMode {Mode}). {CheckIn}",
                _instanceId, node.NodeId, IcdKind(stamped), stamped.IcdFeatureMap ?? 0, stamped.IcdOperatingMode,
                IcdSupportsCheckIn(stamped)
                    ? "It can send Check-Ins."
                    : "It sends no Check-Ins by design — silence between polls is not a fault.");
        }

        return stamped;
    }

    private const uint IcdAttributeFeatureMap = 0xFFFC;

    private const uint IcdAttributeOperatingMode = 0x0008;

    private const uint IcdFeatureLongIdleTimeSupport = 1u << 2;

    private static bool IcdSupportsCheckIn(StoredNode node) =>
        (node.IcdFeatureMap & IcdFeatureLongIdleTimeSupport) != 0;

    private static string IcdKind(StoredNode node) => node switch
    {
        { IcdFeatureMap: null, IcdOperatingMode: null } => "ICD",
        { IcdOperatingMode: 1 } => "LIT",
        _ when IcdSupportsCheckIn(node) => "LIT-capable",
        _ => "SIT",
    };

    private static void AddEp0BatteryInterviewIfPresent(
        List<StoredEndpointInterview> interviews, string? ep0PowerSourceJson,
        IReadOnlyList<uint>? rootServerList = null, IReadOnlyList<uint>? rootDeviceTypes = null)
    {
        if (ep0PowerSourceJson is null) return;
        if (interviews.Any(iv => iv.EndpointId == RootEndpointId)) return;

        var serverList = rootServerList is { Count: > 0 } && rootServerList.Contains(MatterClusterMapper.ClusterPowerSource)
            ? rootServerList.ToArray()
            : new[] { MatterClusterMapper.ClusterPowerSource };
        interviews.Add(new StoredEndpointInterview(
            EndpointId: RootEndpointId,
            DeviceTypes: rootDeviceTypes?.ToArray() ?? Array.Empty<uint>(),
            ServerList: serverList));
    }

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

        string? rootDescriptorJson = null;
        try
        {
            rootDescriptorJson = await ReadClusterAsync(node.NodeId, RootEndpointId, MatterClusterMapper.ClusterDescriptor, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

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

        if (partsList.Count > 0)
        {
            var walk = await EmitDiscoveryForPartsListAsync(
                node, friendlyName, partsList, ep0PowerSourceJson, rootDeviceTypes, rootStructure, ct);

            if (walk.EmittedCount > 0 || !walk.Degraded)
            {
                MarkNodeReinterviewReady(node.NodeId);
            }
            else
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Degraded PartsList walk for node {NodeId}: no endpoint produced a "
                    + "device and at least one could not be read, so nothing was re-typed — keeping the destructive-repair "
                    + "gate CLOSED. A re-interview for this node defers until a readable pass re-types it.",
                    _instanceId, node.NodeId);
            }

            return;
        }

        await EnsureStripLoadedAsync(node.NodeId, ct, current: true);
        if (KnownStrip(node) is { Length: > 0 } knownStrip)
        {
            await CommitStripAsync(node, knownStrip, ct);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} gave no PartsList, so its switch channels [{Endpoints}] are "
                + "kept as the last complete walk left them and nothing was re-published.",
                _instanceId, node.NodeId, string.Join(",", knownStrip));
            await SubscribeNodeAsync(node.NodeId, ct);
            return;
        }

        await EnsureMeasurementFoldLoadedAsync(node.NodeId, ct, current: true);
        if (KnownMeasurementFold(node) is { } knownFold)
        {
            await CommitMeasurementFoldAsync(node, knownFold, ct);
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} gave no PartsList, so its thermostat fold is kept as the last "
                + "complete walk left it and nothing was re-published.",
                _instanceId, node.NodeId);
            await SubscribeNodeAsync(node.NodeId, ct);
            return;
        }

        var endpointId = DefaultApplicationEndpointId;
        var deviceSourceId = DeviceSourceId(node.NodeId, endpointId);

        string? descriptorJson = null;
        var dedicatedDescriptorSucceeded = false;
        try
        {
            descriptorJson = await ReadClusterAsync(node.NodeId, endpointId, MatterClusterMapper.ClusterDescriptor, ct);
            dedicatedDescriptorSucceeded = MatterClusterMapper.HasAnyAttribute(descriptorJson);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        var advertised = MatterClusterMapper.ParseServerList(descriptorJson);
        var allDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(descriptorJson);
        var deviceTypeId = MatterClusterMapper.TryParseDescriptorDeviceType(descriptorJson, out var descDeviceType)
            ? descDeviceType
            : node.DeviceTypeId;

        var advertisedSet = advertised.Count > 0 ? new HashSet<uint>(advertised) : null;
        var clustersToProbe = advertisedSet is null
            ? MatterClusterMapper.MappedClusterIds
            : MatterClusterMapper.MappedClusterIds.Where(advertisedSet.Contains).ToList();

        var clusterAttributes = new Dictionary<uint, string>();
        foreach (var clusterId in clustersToProbe)
        {
            string? attrJson;
            try
            {
                attrJson = await ReadClusterAsync(node.NodeId, endpointId, clusterId, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                continue;
            }

            if (MatterClusterMapper.HasAnyAttribute(attrJson))
            {
                clusterAttributes[clusterId] = attrJson!;
                _stateAccumulator.SeedCluster(deviceSourceId, clusterId, attrJson!);
            }
        }

        if (!dedicatedDescriptorSucceeded &&
            clusterAttributes.TryGetValue(MatterClusterMapper.ClusterDescriptor, out var probeDescriptorJson))
        {
            if (MatterClusterMapper.TryParseDescriptorDeviceType(probeDescriptorJson, out var probeDeviceType))
                deviceTypeId = probeDeviceType;
            var probeAllDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(probeDescriptorJson);
            if (probeAllDeviceTypes.Count > 0)
                allDeviceTypes = probeAllDeviceTypes;

            var probeServerList = MatterClusterMapper.ParseServerList(probeDescriptorJson);
            if (probeServerList.Count > 0)
            {
                var probeServerSet = new HashSet<uint>(probeServerList) { MatterClusterMapper.ClusterDescriptor };
                var phantomKeys = clusterAttributes.Keys
                    .Where(id => id != MatterClusterMapper.ClusterDescriptor && !probeServerSet.Contains(id))
                    .ToList();
                foreach (var phantomId in phantomKeys)
                {
                    clusterAttributes.Remove(phantomId);
                    _stateAccumulator.EvictCluster(deviceSourceId, phantomId);
                }

                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Second-chance Descriptor for node {NodeId}: deviceType=0x{DeviceType:X4}, " +
                    "ServerList={ServerListCount} entries, evicted {EvictedCount} phantom cluster(s).",
                    _instanceId, node.NodeId, deviceTypeId, probeServerList.Count, phantomKeys.Count);
            }
        }

        if (dedicatedDescriptorSucceeded && advertisedSet is not null)
        {
            var extraPhantoms = clusterAttributes.Keys
                .Where(id => id != MatterClusterMapper.ClusterDescriptor && !advertisedSet.Contains(id))
                .ToList();
            foreach (var phantomId in extraPhantoms)
            {
                clusterAttributes.Remove(phantomId);
                _stateAccumulator.EvictCluster(deviceSourceId, phantomId);
            }
        }

        clusterAttributes.Remove(MatterClusterMapper.ClusterDescriptor);

        if (ep0PowerSourceJson != null && clusterAttributes.Count > 0
            && !clusterAttributes.ContainsKey(MatterClusterMapper.ClusterPowerSource))
        {
            clusterAttributes[MatterClusterMapper.ClusterPowerSource] = ep0PowerSourceJson;
            _stateAccumulator.SeedCluster(deviceSourceId, MatterClusterMapper.ClusterPowerSource, ep0PowerSourceJson);
            _nodeBatteryTargets[node.NodeId] = new[] { deviceSourceId };
        }
        else if (!NodeHasFoldedSceneControllerAggregate(node))
        {
            _nodeBatteryTargets.TryRemove(node.NodeId, out _);
        }

        if (clusterAttributes.Count == 0)
        {
            if (_knownClassifiedSources.ContainsKey(deviceSourceId))
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} endpoint {Endpoint} exposed no mapped clusters on "
                    + "re-interview (all probes timed out{Cause}); keeping last-known classification.",
                    _instanceId, node.NodeId, endpointId, UnreadableCauseNote(node));
                return;
            }

            if (node.Endpoints is { Length: > 0 } settledEndpoints && !settledEndpoints.Contains(endpointId))
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} exposed no mapped clusters on endpoint {Endpoint}{Cause}, "
                    + "and a readable pass put its device(s) on [{Settled}] — emitting nothing here.",
                    _instanceId, node.NodeId, endpointId, UnreadableCauseNote(node), string.Join(",", settledEndpoints));
                await SubscribeNodeAsync(node.NodeId, ct);
                return;
            }

            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} exposed no mapped clusters on endpoint {Endpoint}; " +
                "emitting an unknown device so the source still resolves.",
                _instanceId, node.NodeId, endpointId);
        }

        CacheSwitchFeatureMap(node.NodeId, endpointId, clusterAttributes);

        string? bridgedName = null;
        if (advertised.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation))
        {
            string? bridgedJson = null;
            try
            {
                bridgedJson = await ReadClusterAsync(
                    node.NodeId, endpointId, MatterClusterMapper.ClusterBridgedDeviceBasicInformation, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            bridgedName = RecordedBridgedName(bridgedJson, node, endpointId);
        }
        var endpointName = EndpointFriendlyName(friendlyName, bridgedName);

        var discovered = allDeviceTypes.Count > 0
            ? MatterClusterMapper.Map(deviceSourceId, endpointName, clusterAttributes, allDeviceTypes)
            : MatterClusterMapper.Map(deviceSourceId, endpointName, clusterAttributes, deviceTypeId);

        var nodeIsBridgeRoot = rootDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
        var endpointIsBridged = advertised.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation)
            || clusterAttributes.ContainsKey(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);
        var wouldShrinkAggregate = NodeHasFoldedSceneControllerAggregate(node)
            && (!_buttonEndpointOrdinals.TryGetValue(node.NodeId, out var knownButtons) || knownButtons.Count > 1);
        if (discovered is DiscoveredSceneControllerDevice && !nodeIsBridgeRoot && !endpointIsBridged
            && !wouldShrinkAggregate)
        {
            await EmitFoldedSceneControllerFromSingleEndpointAsync(
                node, friendlyName, endpointId,
                clusterAttributes.GetValueOrDefault(MatterClusterMapper.ClusterSwitch),
                ep0PowerSourceJson, rootServerList, rootDeviceTypes, advertised, ct);
            return;
        }

        if (NodeHasFoldedSceneControllerAggregate(node))
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Degraded blind pass for folded scene controller {NodeId}: endpoint "
                + "{EndpointId} classified as {DeviceType} with {ClusterCount} mapped cluster(s) and EP0 exposed no "
                + "PartsList — NOT emitting {SourceId}; keeping the {AggregateSourceId} aggregate and its button "
                + "routing. A later readable pass re-emits.",
                _instanceId, node.NodeId, endpointId, discovered.GetType().Name, clusterAttributes.Count,
                deviceSourceId, DeviceSourceId(node.NodeId, RootEndpointId));
            await SubscribeNodeAsync(node.NodeId, ct);
            return;
        }

        _deviceFriendlyNames[deviceSourceId] = endpointName;
        _deviceTypeIds[deviceSourceId] = ClassifiedDeviceTypeId(allDeviceTypes, deviceTypeId);
        if (clusterAttributes.Count > 0)
            _knownClassifiedSources[deviceSourceId] = 0;

        await PublishDiscoveredAsync(discovered, ct);

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Emitted discovery for node {NodeId} as {SourceId} ({DeviceType}) with {ClusterCount} mapped cluster(s).",
            _instanceId, node.NodeId, deviceSourceId, discovered.GetType().Name, clusterAttributes.Count);

        if (!node.IsIcd && advertised.Contains(MatterClusterMapper.ClusterIcdManagement))
            node = node with { IsIcd = true };

        if (advertised.Count > 0 || allDeviceTypes.Count > 0)
        {
            var toPersist = new List<StoredEndpointInterview>
            {
                new(EndpointId: endpointId,
                    DeviceTypes: allDeviceTypes.ToArray(),
                    ServerList: advertised.ToArray(),
                    BridgedName: bridgedName),
            };
            AddEp0BatteryInterviewIfPresent(toPersist, ep0PowerSourceJson, rootServerList, rootDeviceTypes);

            var singleEndpointStructure = new[]
            {
                rootStructure,
                new StoredEndpointStructure(
                    endpointId,
                    allDeviceTypes.ToArray(),
                    advertised.ToArray(),
                    DescriptorRead: dedicatedDescriptorSucceeded,
                    MatterEndpointOutcomes.Device,
                    await ProbeManufacturerClustersAsync(node.NodeId, endpointId, advertised, ct)),
            };
            await PersistEndpointInterviewsAsync(node, toPersist.ToArray(), singleEndpointStructure, ct);
        }

        await RetractNoUsableEndpointsIssueAsync(node.NodeId, ct);

        await SubscribeNodeAsync(node.NodeId, ct);

        MarkNodeReinterviewReady(node.NodeId);

        await EmitTypedStateAsync(deviceSourceId, node.Id, endpointName, rawVendorPayload: null, ct);
    }

    private const string NoDeviceIssueCode = "matter_node_exposes_no_device";

    private readonly ConcurrentDictionary<ulong, string> _nodesExposingNothing = new();
    private readonly SemaphoreSlim _noDeviceIssueGate = new(1, 1);
    private string NoDeviceIssueLedgerKey => $"reeve/matter-no-device-issues/{_instanceId:D}";
    private bool _noDeviceLedgerUnreadableReported;

    private static string DescribeDeviceType(uint deviceTypeId) => deviceTypeId switch
    {
        MatterClusterMapper.DeviceTypeAggregator => $"0x{deviceTypeId:X4} (Aggregator — a bridge hub)",
        0x0016u => $"0x{deviceTypeId:X4} (Root Node)",
        _ => $"0x{deviceTypeId:X4}",
    };

    private async Task SyncNoUsableEndpointsIssueAsync(
        StoredNode node, string friendlyName, int emittedCount, IReadOnlyList<string> observed, CancellationToken ct)
    {
        if (emittedCount > 0)
        {
            await RetractNoUsableEndpointsIssueAsync(node.NodeId, ct).ConfigureAwait(false);
            return;
        }

        var what = observed.Count > 0
            ? string.Join(", ", observed)
            : "no endpoint answered its Descriptor read";
        _nodesExposingNothing[node.NodeId] = $"\"{friendlyName}\" (node {node.NodeId}) — {what}";

        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Node {NodeId} (\"{FriendlyName}\") joined the fabric but exposes no "
            + "usable device: {Observed}. No device was created — this is the node's own topology, not a failed "
            + "interview. A bridge with no children reports exactly this until something is paired to it.",
            _instanceId, node.NodeId, friendlyName, what);

        await WriteNoUsableEndpointsIssueAsync(node.NodeId, ct).ConfigureAwait(false);
    }

    private async Task RetractNoUsableEndpointsIssueAsync(ulong nodeId, CancellationToken ct)
    {
        _nodesExposingNothing.TryRemove(nodeId, out _);
        await WriteNoUsableEndpointsIssueAsync(nodeId, ct).ConfigureAwait(false);
    }

    private async Task WriteNoUsableEndpointsIssueAsync(ulong nodeId, CancellationToken ct)
    {
        var acquired = false;
        try
        {
            await _noDeviceIssueGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            if (!_nodesExposingNothing.TryGetValue(nodeId, out var affected))
            {
                await _host.IssueRegistry.ClearIssueAsync(
                    NoDeviceIssueCode, NoDeviceIssueSubject(nodeId), ct).ConfigureAwait(false);
                await RemoveNoDeviceIssueSubjectAsync(nodeId, ct).ConfigureAwait(false);
                return;
            }

            if (_removedNodeIds.ContainsKey(nodeId))
            {
                _nodesExposingNothing.TryRemove(nodeId, out _);
                await _host.IssueRegistry.ClearIssueAsync(
                    NoDeviceIssueCode, NoDeviceIssueSubject(nodeId), ct).ConfigureAwait(false);
                await RemoveNoDeviceIssueSubjectAsync(nodeId, ct).ConfigureAwait(false);
                return;
            }
            await AddNoDeviceIssueSubjectAsync(nodeId, ct).ConfigureAwait(false);
            await _host.IssueRegistry.RaiseIssueAsync(
                    new Reeve.PluginAbstractions.Repairs.IssueReport
                    {
                        Code = NoDeviceIssueCode,
                        Severity = Reeve.PluginAbstractions.Repairs.IssueSeverity.Warning,
                        Subject = NoDeviceIssueSubject(nodeId),
                        Message = $"A commissioned device exposes nothing Reeve can use: {affected}.",
                        FixHint = "This node is on the Matter fabric and healthy — it simply advertises no controllable "
                            + "function, so no device was created for it.\n\n"
                            + "The usual cause is a bridge (Aggregator) with nothing paired behind it: some cameras and "
                            + "hubs join Matter only to bridge other manufacturers' devices, and expose none of their own "
                            + "features — video in particular is never available this way. Pair child devices to it in the "
                            + "vendor's app and they will appear here.\n\n"
                            + "If you expected this device itself to appear, check whether it supports Matter for its own "
                            + "functions; if not, remove it to keep the fabric tidy.",
                    }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not sync the '{Code}' issue for node {NodeId}.",
                _instanceId, NoDeviceIssueCode, nodeId);
        }
        finally
        {
            if (acquired) _noDeviceIssueGate.Release();
        }
    }

    private async Task ReconcileNoDeviceIssuesAsync(CancellationToken ct)
    {
        try
        {
            var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
            if (storage is null) return;
            var subjects = await ReadNoDeviceIssueSubjectsAsync(ct).ConfigureAwait(false);
            var nodeIds = await _fabricStore.GetNodeIdIndexAsync(ct).ConfigureAwait(false);
            if (!_fabricStore.LastNodeIndexWasReadable) return;
            var present = nodeIds.ToHashSet();
            foreach (var nodeId in subjects)
            {
                if (present.Contains(nodeId)) continue;
                await WriteNoUsableEndpointsIssueAsync(nodeId, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Could not reconcile removed no-device issues.", _instanceId);
        }
    }

    private async Task<HashSet<ulong>> ReadNoDeviceIssueSubjectsAsync(CancellationToken ct)
    {
        var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
        if (storage is null) return [];
        var bytes = await storage.GetBytesAsync(NoDeviceIssueLedgerKey, ct).ConfigureAwait(false);
        if (bytes is null) return [];
        try
        {
            var subjects = JsonSerializer.Deserialize(bytes, MatterPluginWireJson.Default.HashSetUInt64);
            _noDeviceLedgerUnreadableReported = false;
            return subjects ?? [];
        }
        catch (JsonException ex)
        {
            if (!_noDeviceLedgerUnreadableReported)
            {
                _noDeviceLedgerUnreadableReported = true;
                _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] The no-device issue ledger did not read; treating it as empty.", _instanceId);
            }
            return [];
        }
    }

    private async Task AddNoDeviceIssueSubjectAsync(ulong nodeId, CancellationToken ct)
    {
        var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
        if (storage is null) throw new InvalidOperationException("Object storage is unavailable.");
        var subjects = await ReadNoDeviceIssueSubjectsAsync(ct).ConfigureAwait(false);
        if (!subjects.Add(nodeId)) return;
        await storage.PutBytesAsync(NoDeviceIssueLedgerKey,
            JsonSerializer.SerializeToUtf8Bytes(subjects, MatterPluginWireJson.Default.HashSetUInt64), new PutOptions(Sensitive: false), ct)
            .ConfigureAwait(false);
    }

    private async Task RemoveNoDeviceIssueSubjectAsync(ulong nodeId, CancellationToken ct)
    {
        var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
        if (storage is null) return;
        var subjects = await ReadNoDeviceIssueSubjectsAsync(ct).ConfigureAwait(false);
        if (!subjects.Remove(nodeId)) return;
        await storage.PutBytesAsync(NoDeviceIssueLedgerKey,
            JsonSerializer.SerializeToUtf8Bytes(subjects, MatterPluginWireJson.Default.HashSetUInt64), new PutOptions(Sensitive: false), ct)
            .ConfigureAwait(false);
    }

    private static string NoDeviceIssueSubject(ulong nodeId) =>
        "matter-node:" + nodeId.ToString(CultureInfo.InvariantCulture);

    internal const int MaxWalkedEndpoints = 1024;

    private const int SilentEndpointsBeforeStopping = 2;

    private static readonly TimeSpan SlowReadThreshold = ClusterReadAwaitTimeout / 3;

    private static StoredEndpointStructure RootStructureOf(
        string? rootDescriptorJson, IReadOnlyList<uint> serverList, IReadOnlyList<uint> deviceTypes,
        StoredEndpointStructure[]? previous)
    {
        if (MatterClusterMapper.HasAnyAttribute(rootDescriptorJson))
            return new(RootEndpointId, deviceTypes.ToArray(), serverList.ToArray(), DescriptorRead: true,
                MatterEndpointOutcomes.Root);
        return previous?.FirstOrDefault(e => e.EndpointId == RootEndpointId && e.Outcome == MatterEndpointOutcomes.Root)
            ?? new(RootEndpointId, [], [], DescriptorRead: false, MatterEndpointOutcomes.Unreadable);
    }

    private static List<ushort> WalkableParts(IReadOnlyList<ushort> partsList) =>
        partsList.Distinct().Take(MaxWalkedEndpoints).ToList();

    private static int CountPastWalkCeiling(IReadOnlyList<ushort> partsList) =>
        Math.Max(0, partsList.Distinct().Count() - MaxWalkedEndpoints);

    internal const string PartsListPastCeilingIssueCode = "matter_parts_list_past_walk_ceiling";

    private readonly SemaphoreSlim _ceilingIssueGate = new(1, 1);

    private async Task SyncPartsListCeilingIssueAsync(CancellationToken ct)
    {
        await _ceilingIssueGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var affected = (await _fabricStore.GetNodesAsync(ct).ConfigureAwait(false))
                .Where(n => n.EndpointsPastWalkCeiling > 0)
                .OrderBy(n => n.NodeId)
                .Select(n => $"\"{FriendlyNameFor(n)}\" (node {n.NodeId}) lists {n.EndpointsPastWalkCeiling} more")
                .ToList();
            if (affected.Count == 0)
            {
                await _host.IssueRegistry.ClearIssueAsync(PartsListPastCeilingIssueCode, ct).ConfigureAwait(false);
                return;
            }

            await _host.IssueRegistry.RaiseIssueAsync(
                PartsListPastCeilingIssueCode,
                Reeve.PluginAbstractions.Repairs.IssueSeverity.Warning,
                $"Discovery reads at most {MaxWalkedEndpoints} endpoints per Matter node, and "
                + $"{(affected.Count == 1 ? "a node lists" : $"{affected.Count} nodes list")} more: "
                + $"{string.Join("; ", affected)}. The devices on those endpoints were not created.",
                fixHint:
                    "A bridge this large is usually better split: expose its devices through two bridges, or "
                    + "narrow what it exposes, so each lists fewer endpoints than the limit.\n\n"
                    + "A list far beyond any real bridge points at the node's firmware reporting a malformed "
                    + "PartsList; the Endpoints view shows which endpoints were read.",
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not sync the '{Code}' issue.",
                _instanceId, PartsListPastCeilingIssueCode);
        }
        finally
        {
            _ceilingIssueGate.Release();
        }
    }

    private async Task<PartsListWalkVerdict> EmitDiscoveryForPartsListAsync(
        StoredNode node, string friendlyName, IReadOnlyList<ushort> partsList,
        string? ep0PowerSourceJson, IReadOnlyList<uint> rootDeviceTypes, StoredEndpointStructure rootStructure,
        CancellationToken ct)
    {
        var walkable = WalkableParts(partsList);
        var pastCeiling = CountPastWalkCeiling(partsList);
        if (pastCeiling > 0)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} lists {Listed} endpoints in its PartsList; discovery reads "
                + "the first {Ceiling}, so {PastCeiling} endpoint(s) get no device.",
                _instanceId, node.NodeId, walkable.Count + pastCeiling, MaxWalkedEndpoints, pastCeiling);
        }

        var applicationEndpoints = new List<ushort>();
        var walkWasDegraded = false;
        var observedEndpointTypes = new List<string>();
        var resolvedEndpoints = new List<ushort>();
        var endpointInterviews = new List<StoredEndpointInterview>();
        var endpointStructures = new List<StoredEndpointStructure> { rootStructure };
        var ep1WasInPartsList = partsList.Contains(DefaultApplicationEndpointId);
        var ep1CarriesNoDevice = false;
        var batteryTargets = new List<string>();

        var nodeIsBridge = rootDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
        var buttonEndpoints = new List<(ushort EndpointId, string FriendlyName, string? SwitchJson)>();
        ushort[]? foldedButtonEndpoints = null;

        var consecutiveSilent = 0;
        var answeredButUnread = new HashSet<ushort>();
        var switchCandidates = new List<StripCandidate>();
        var bridgeSeen = nodeIsBridge;
        await EnsureStripLoadedAsync(node.NodeId, ct, current: true);
        await EnsureMeasurementFoldLoadedAsync(node.NodeId, ct, current: true);
        var stripBefore = KnownStrip(node);
        var measurementEndpoints = new List<MeasurementWalkEndpoint>();

        for (var walkIndex = 0; walkIndex < walkable.Count; walkIndex++)
        {
            var childEndpointId = walkable[walkIndex];
            if (consecutiveSilent >= SilentEndpointsBeforeStopping)
            {
                var notRead = walkable.Skip(walkIndex).ToList();
                walkWasDegraded = true;
                endpointStructures.AddRange(notRead.Select(ep => new StoredEndpointStructure(
                    ep, [], [], DescriptorRead: false, MatterEndpointOutcomes.NotRead)));
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} stopped answering during its PartsList walk: "
                    + "{Silent} endpoints in a row answered nothing, slowly, so the remaining {NotRead} were not read. "
                    + "Their devices are kept; a later walk reads them.",
                    _instanceId, node.NodeId, consecutiveSilent, notRead.Count);
                break;
            }

            var childSourceId = DeviceSourceId(node.NodeId, childEndpointId);

            string? childDescriptorJson = null;
            var childDescriptorSucceeded = false;
            var descriptorReadStartedAt = _timeProvider.GetUtcNow();
            try
            {
                childDescriptorJson = await ReadClusterAsync(
                    node.NodeId, childEndpointId, MatterClusterMapper.ClusterDescriptor, ct);
                childDescriptorSucceeded = MatterClusterMapper.HasAnyAttribute(childDescriptorJson);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            var descriptorReadWasSlow = _timeProvider.GetUtcNow() - descriptorReadStartedAt >= SlowReadThreshold;

            if (childDescriptorSucceeded)
                resolvedEndpoints.Add(childEndpointId);
            else
                walkWasDegraded = true;

            var childAllDeviceTypes = MatterClusterMapper.ParseDescriptorDeviceTypes(childDescriptorJson);
            bridgeSeen |= childAllDeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator);
            if (childDescriptorSucceeded)
            {
                observedEndpointTypes.Add(childAllDeviceTypes.Count > 0
                    ? $"ep{childEndpointId}: {string.Join(" + ", childAllDeviceTypes.Select(DescribeDeviceType))}"
                    : $"ep{childEndpointId}: no device type advertised");
            }
            var childDeviceTypeId = MatterClusterMapper.TryParseDescriptorDeviceType(
                childDescriptorJson, out var cdt) ? cdt : node.DeviceTypeId;

            var childAdvertised = MatterClusterMapper.ParseServerList(childDescriptorJson);

            var childManufacturer = await ProbeManufacturerClustersAsync(
                node.NodeId, childEndpointId, childAdvertised, ct);
            void RecordEndpointStructure(string outcome) => endpointStructures.Add(new StoredEndpointStructure(
                childEndpointId,
                childAllDeviceTypes.ToArray(),
                childAdvertised.ToArray(),
                childDescriptorSucceeded,
                outcome,
                childManufacturer));

            var childAdvertisedSet = childAdvertised.Count > 0 ? new HashSet<uint>(childAdvertised) : null;
            var childClustersToProbe = childAdvertisedSet is null
                ? MatterClusterMapper.MappedClusterIds
                : MatterClusterMapper.MappedClusterIds.Where(childAdvertisedSet.Contains).ToList();

            var childClusterAttributes = new Dictionary<uint, string>();
            foreach (var clusterId in childClustersToProbe)
            {
                string? attrJson;
                try
                {
                    attrJson = await ReadClusterAsync(node.NodeId, childEndpointId, clusterId, ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }

                if (MatterClusterMapper.HasAnyAttribute(attrJson))
                {
                    childClusterAttributes[clusterId] = attrJson!;
                    _stateAccumulator.SeedCluster(childSourceId, clusterId, attrJson!);
                }
            }

            var onOffUnread = childDescriptorSucceeded && childAdvertisedSet?.Contains(MatterClusterMapper.ClusterOnOff) == true
                && !childClusterAttributes.ContainsKey(MatterClusterMapper.ClusterOnOff);
            if (onOffUnread)
            {
                walkWasDegraded = true;
                answeredButUnread.Add(childEndpointId);
            }

            var silent = !childDescriptorSucceeded && childClusterAttributes.Count == 0 && descriptorReadWasSlow;
            consecutiveSilent = silent ? consecutiveSilent + 1 : 0;

            if (childDescriptorSucceeded && childAdvertisedSet is not null)
            {
                var extraPhantoms = childClusterAttributes.Keys
                    .Where(id => id != MatterClusterMapper.ClusterDescriptor && !childAdvertisedSet.Contains(id))
                    .ToList();
                foreach (var phantomId in extraPhantoms)
                {
                    childClusterAttributes.Remove(phantomId);
                    _stateAccumulator.EvictCluster(childSourceId, phantomId);
                }
            }

            childClusterAttributes.Remove(MatterClusterMapper.ClusterDescriptor);

            var childFriendlyName = friendlyName;
            string? childBridgedName = null;
            var childIsBridged = childAdvertisedSet?.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation) == true
                || childClusterAttributes.ContainsKey(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);
            bridgeSeen |= childIsBridged;
            if (childAdvertisedSet?.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation) == true
                || childClusterAttributes.ContainsKey(MatterClusterMapper.ClusterBridgedDeviceBasicInformation))
            {
                string? bridgedJson = null;
                if (childClusterAttributes.TryGetValue(MatterClusterMapper.ClusterBridgedDeviceBasicInformation, out var existingBridged))
                {
                    bridgedJson = existingBridged;
                }
                else
                {
                    try
                    {
                        bridgedJson = await ReadClusterAsync(node.NodeId, childEndpointId,
                            MatterClusterMapper.ClusterBridgedDeviceBasicInformation, ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }

                childBridgedName = RecordedBridgedName(bridgedJson, node, childEndpointId);
                childFriendlyName = EndpointFriendlyName(friendlyName, childBridgedName);

                childClusterAttributes.Remove(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);
            }

            if (ep0PowerSourceJson != null && childClusterAttributes.Count > 0
                && !childClusterAttributes.ContainsKey(MatterClusterMapper.ClusterPowerSource))
            {
                childClusterAttributes[MatterClusterMapper.ClusterPowerSource] = ep0PowerSourceJson;
                _stateAccumulator.SeedCluster(childSourceId, MatterClusterMapper.ClusterPowerSource, ep0PowerSourceJson);
                batteryTargets.Add(childSourceId);
            }

            var childDiscovered = childAllDeviceTypes.Count > 0
                ? MatterClusterMapper.Map(childSourceId, childFriendlyName, childClusterAttributes, childAllDeviceTypes)
                : MatterClusterMapper.Map(childSourceId, childFriendlyName, childClusterAttributes, childDeviceTypeId);

            if (childClusterAttributes.Count == 0)
            {
                var childAdvertisedApplicationClusters =
                    childClustersToProbe.Any(id => id != MatterClusterMapper.ClusterDescriptor);
                if (childDescriptorSucceeded && childAdvertisedApplicationClusters)
                {
                    walkWasDegraded = true;
                    answeredButUnread.Add(childEndpointId);
                }

                if (childEndpointId == DefaultApplicationEndpointId)
                {
                    ep1CarriesNoDevice = !childAdvertisedApplicationClusters;
                }

                RecordEndpointStructure(childDescriptorSucceeded
                    ? MatterEndpointOutcomes.Utility
                    : MatterEndpointOutcomes.Unreadable);
                _logger.LogDebug(
                    "[MatterPlugin:{InstanceId}] Skipping utility-only endpoint {EndpointId} on node {NodeId} (no mapped clusters).",
                    _instanceId, childEndpointId, node.NodeId);
                continue;
            }

            CacheSwitchFeatureMap(node.NodeId, childEndpointId, childClusterAttributes);

            if (childDiscovered is DiscoveredSceneControllerDevice && !nodeIsBridge && !childIsBridged)
            {
                buttonEndpoints.Add((childEndpointId, childFriendlyName,
                    childClusterAttributes.GetValueOrDefault(MatterClusterMapper.ClusterSwitch)));
                batteryTargets.Remove(childSourceId);
                RecordEndpointStructure(MatterEndpointOutcomes.Folded);
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Scene-controller fold: node {NodeId} button endpoint {EndpointId} "
                    + "collected for aggregate {AggregateNodeId}:0 (not emitted per-endpoint).",
                    _instanceId, node.NodeId, childEndpointId, node.NodeId);
                continue;
            }

            if (onOffUnread && stripBefore.Contains(childEndpointId))
            {
                RecordEndpointStructure(MatterEndpointOutcomes.Device);
                continue;
            }

            _deviceFriendlyNames[childSourceId] = childFriendlyName;
            _deviceTypeIds[childSourceId] = ClassifiedDeviceTypeId(childAllDeviceTypes, childDeviceTypeId);
            _knownClassifiedSources[childSourceId] = 0;
            applicationEndpoints.Add(childEndpointId);

            if (childAdvertised.Count > 0 || childAllDeviceTypes.Count > 0)
            {
                endpointInterviews.Add(new StoredEndpointInterview(
                    EndpointId: childEndpointId,
                    DeviceTypes: childAllDeviceTypes.ToArray(),
                    ServerList: childAdvertised.ToArray(),
                    BridgedName: childBridgedName));
            }

            RecordEndpointStructure(MatterEndpointOutcomes.Device);
            var functionalClusters = (childAdvertisedSet is not null
                    ? MatterClusterMapper.MappedClusterIds.Where(childAdvertisedSet.Contains)
                    : childClusterAttributes.Keys)
                .Where(id => id is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
                .ToHashSet();
            var foldRole = MatterMeasurementFold.Classify(
                childDiscovered is DiscoveredClimateDevice, childIsBridged,
                childAdvertised.Any(MatterClusterClassification.IsManufacturerCluster), functionalClusters);
            if (foldRole != MatterMeasurementFold.Role.Other)
            {
                var remapName = childFriendlyName;
                var remapTypes = childAllDeviceTypes;
                var remapType = childDeviceTypeId;
                measurementEndpoints.Add(new MeasurementWalkEndpoint(
                    childEndpointId, foldRole,
                    functionalClusters.Contains(MatterClusterMapper.ClusterRelativeHumidityMeasurement),
                    childDiscovered, childClusterAttributes,
                    input => remapTypes.Count > 0
                        ? MatterClusterMapper.Map(childSourceId, remapName, input, remapTypes)
                        : MatterClusterMapper.Map(childSourceId, remapName, input, remapType)));
                continue;
            }

            if (childDiscovered is DiscoveredSwitchDevice { Channels.Count: 1 } childSwitch && !childIsBridged)
            {
                switchCandidates.Add(new StripCandidate(childEndpointId, childSwitch, childAdvertised));
                continue;
            }

            await PublishDiscoveredAsync(childDiscovered, ct);
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Multi-endpoint: node {NodeId} endpoint {EndpointId} discovered as {DeviceType} ({SourceId}).",
                _instanceId, node.NodeId, childEndpointId, childDiscovered.GetType().Name, childSourceId);
        }

        var resolvedSet = resolvedEndpoints.ToHashSet();
        var noVerdict = partsList.Where(ep => !resolvedSet.Contains(ep) || answeredButUnread.Contains(ep)).ToHashSet();

        var measurementFold = await PublishMeasurementEndpointsAsync(
            node, measurementEndpoints, bridgeSeen, noVerdict, partsList, batteryTargets, ct);
        if (measurementFold is not null)
        {
            applicationEndpoints.RemoveAll(ep => measurementFold.Members.Contains(ep));
            endpointInterviews.RemoveAll(iv => measurementFold.Members.Contains(iv.EndpointId));
            for (var i = 0; i < endpointStructures.Count; i++)
            {
                var row = endpointStructures[i];
                if (measurementFold.Members.Contains(row.EndpointId) && row.Outcome == MatterEndpointOutcomes.Device)
                    endpointStructures[i] = row with { Outcome = MatterEndpointOutcomes.Component };
            }
        }

        var switchMembers = await PublishSwitchEndpointsAsync(
            node, switchCandidates, bridgeSeen, noVerdict, partsList, batteryTargets, ct);
        if (switchMembers is { } foldedSwitches)
        {
            for (var i = 0; i < endpointStructures.Count; i++)
            {
                var row = endpointStructures[i];
                if (row.EndpointId != foldedSwitches.Min() && foldedSwitches.Contains(row.EndpointId)
                    && row.Outcome == MatterEndpointOutcomes.Device)
                    endpointStructures[i] = row with { Outcome = MatterEndpointOutcomes.Channel };
            }
        }

        var keepExistingAggregate = buttonEndpoints.Count > 0 && noVerdict.Count > 0
            && NodeHasFoldedSceneControllerAggregate(node);
        if (keepExistingAggregate)
        {
            if (ep0PowerSourceJson != null)
                batteryTargets.Add(DeviceSourceId(node.NodeId, RootEndpointId));
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Partial interview for folded scene controller {NodeId}: {Unread} "
                + "endpoint(s) gave no reading, so {SourceId} and its button routing are kept as they were.",
                _instanceId, node.NodeId, noVerdict.Count, DeviceSourceId(node.NodeId, RootEndpointId));
        }
        else if (buttonEndpoints.Count > 0)
        {
            var folded = await EmitFoldedSceneControllerAggregateAsync(
                node, friendlyName, buttonEndpoints, ep0PowerSourceJson, ordinalsAreAuthoritative: true, ct);
            foldedButtonEndpoints = folded.FoldedButtonEndpoints;
            if (ep0PowerSourceJson != null)
                batteryTargets.Add(folded.SourceId);
            applicationEndpoints.Add(RootEndpointId);
        }
        else if (!_buttonEndpointOrdinals.ContainsKey(node.NodeId))
        {
            _buttonEndpointOrdinals.TryRemove(node.NodeId, out _);
        }
        else
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Degraded interview for folded scene controller {NodeId}: no button "
                + "endpoints readable this pass — KEEPING the existing button-ordinal map so presses keep routing "
                + "to {SourceId}. A later successful re-interview replaces it.",
                _instanceId, node.NodeId, DeviceSourceId(node.NodeId, RootEndpointId));
        }

        var previousStructure = new Dictionary<ushort, StoredEndpointStructure>();
        foreach (var previous in node.EndpointStructure ?? []) previousStructure.TryAdd(previous.EndpointId, previous);
        for (var i = 0; i < endpointStructures.Count; i++)
        {
            var row = endpointStructures[i];
            if (row.Outcome is not (MatterEndpointOutcomes.Device or MatterEndpointOutcomes.Folded
                    or MatterEndpointOutcomes.Channel or MatterEndpointOutcomes.Component)
                && noVerdict.Contains(row.EndpointId)
                && previousStructure.TryGetValue(row.EndpointId, out var lastVerdict))
                endpointStructures[i] = lastVerdict;
        }

        if (applicationEndpoints.Count > 0)
        {
            AddEp0BatteryInterviewIfPresent(endpointInterviews, ep0PowerSourceJson);
            var keptEndpoints = node.Endpoints?.Where(ep =>
                noVerdict.Contains(ep) || (keepExistingAggregate && ep == RootEndpointId)) ?? [];
            var keptInterviews = node.EndpointInterviews?.Where(iv =>
                noVerdict.Contains(iv.EndpointId) && endpointInterviews.All(fresh => fresh.EndpointId != iv.EndpointId)) ?? [];
            StoredNode WalkResult(StoredNode baseNode) => baseNode with
            {
                Endpoints = applicationEndpoints.Union(keptEndpoints).ToArray(),
                EndpointInterviews = endpointInterviews.Count > 0 || keptInterviews.Any()
                    ? endpointInterviews.Concat(keptInterviews).ToArray()
                    : null,
                KnownPartsList = resolvedEndpoints.Count > 0 ? resolvedEndpoints.ToArray() : null,
                FoldedButtonEndpoints = foldedButtonEndpoints ?? baseNode.FoldedButtonEndpoints,
                MeasurementFold = measurementFold,
                EndpointStructure = endpointStructures.Count > 0 ? endpointStructures.ToArray() : baseNode.EndpointStructure,
                EndpointsPastWalkCeiling = pastCeiling > 0 ? pastCeiling : null,
            };
            try
            {
                await _fabricStore.UpdateNodeAsync(node.NodeId, WalkResult, createIfNeverHere: node, ct: ct);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Could not persist Endpoints/Interviews for node {NodeId} — removal fallback will use [1].",
                    _instanceId, node.NodeId);
            }
        }
        else if (endpointStructures.Count > 0)
        {
            try
            {
                await _fabricStore.UpdateNodeAsync(node.NodeId, stored => stored with
                {
                    EndpointStructure = endpointStructures.ToArray(),
                    EndpointsPastWalkCeiling = pastCeiling > 0 ? pastCeiling : null,
                }, createIfNeverHere: node, ct: ct);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Could not persist the endpoint structure for node {NodeId}.",
                    _instanceId, node.NodeId);
            }
        }

        if (endpointStructures.Count > 0 && !DescribingOnly) await ReapplyVendorPacksAsync(node.NodeId, ct);

        if (batteryTargets.Count > 0)
            _nodeBatteryTargets[node.NodeId] = batteryTargets;
        else
            _nodeBatteryTargets.TryRemove(node.NodeId, out _);

        if (((!ep1WasInPartsList && !buttonEndpoints.Any(b => b.EndpointId == DefaultApplicationEndpointId))
            || ep1CarriesNoDevice) && !DescribingOnly)
        {
            var ep1SourceId = DeviceSourceId(node.NodeId, DefaultApplicationEndpointId);
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} exposes no device on endpoint 1 ({Cause}) — emitting removal for {SourceId}.",
                _instanceId, node.NodeId, ep1WasInPartsList ? "utility endpoint" : "not in PartsList", ep1SourceId);
            var stripKeepsEp1 = stripBefore.Length > 0 && stripBefore.Min() == DefaultApplicationEndpointId && switchMembers is not null;
            if (!stripKeepsEp1) await _host.DeviceEvents.DeviceRemovedAsync(ep1SourceId, ct);
            _stateAccumulator.Remove(ep1SourceId);
            _lastEmitted.TryRemove(ep1SourceId, out _);
            _deviceFriendlyNames.TryRemove(ep1SourceId, out _);
            _deviceTypeIds.TryRemove(ep1SourceId, out _);
            _knownClassifiedSources[ep1SourceId] = 0;
            ForgetRoomPublication(ep1SourceId);
        }

        if (pastCeiling > 0 || node.EndpointsPastWalkCeiling > 0)
            await SyncPartsListCeilingIssueAsync(ct);

        await SyncNoUsableEndpointsIssueAsync(
            node, friendlyName, applicationEndpoints.Count + (keepExistingAggregate ? 1 : 0), observedEndpointTypes, ct);

        await SubscribeNodeAsync(node.NodeId, ct);

        foreach (var epId in applicationEndpoints)
        {
            if (IsNonAnchorStripMember(node.NodeId, epId)) continue;
            var epSourceId = DeviceSourceId(node.NodeId, epId);
            var epFriendlyName = _deviceFriendlyNames.TryGetValue(epSourceId, out var fn) ? fn : friendlyName;
            await EmitTypedStateAsync(epSourceId, node.Id, epFriendlyName, rawVendorPayload: null, ct);
        }

        return new PartsListWalkVerdict(applicationEndpoints.Count, walkWasDegraded);
    }

    private readonly record struct PartsListWalkVerdict(int EmittedCount, bool Degraded);

    private IReadOnlyList<ushort>? RehydrateFoldedButtonOrdinals(StoredNode node)
    {
        if (_buttonEndpointOrdinals.TryGetValue(node.NodeId, out var live))
            return live;
        if (node.FoldedButtonEndpoints is not { Length: > 0 } stored)
            return null;

        var ordinals = stored.Order().ToArray();
        var effective = _buttonEndpointOrdinals.GetOrAdd(node.NodeId, ordinals);
        if (ReferenceEquals(effective, ordinals))
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Rehydrated folded-button routing for node {NodeId} from the fabric "
                + "store: [{Endpoints}] → {SourceId}. Button presses route correctly without a re-interview.",
                _instanceId, node.NodeId, string.Join(",", ordinals), DeviceSourceId(node.NodeId, RootEndpointId));
        }
        return effective;
    }

    private async Task<IReadOnlyList<ushort>?> ResolveFoldedButtonOrdinalsAsync(ulong nodeId, CancellationToken ct)
    {
        if (_buttonEndpointOrdinals.TryGetValue(nodeId, out var live))
            return live;

        try
        {
            var node = await _fabricStore.GetNodeAsync(nodeId, ct);
            return node is null ? null : RehydrateFoldedButtonOrdinals(node);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not load node {NodeId} to rehydrate its folded-button routing; "
                + "routing this event per-endpoint.",
                _instanceId, nodeId);
            return null;
        }
    }

    private bool NodeHasFoldedSceneControllerAggregate(StoredNode node) =>
        _buttonEndpointOrdinals.ContainsKey(node.NodeId)
        || node.FoldedButtonEndpoints is { Length: > 0 }
        || (node.Endpoints is { Length: > 0 } endpoints && endpoints.Contains(RootEndpointId));

    private async Task<FoldedAggregate> EmitFoldedSceneControllerAggregateAsync(
        StoredNode node, string friendlyName,
        IReadOnlyList<(ushort EndpointId, string FriendlyName, string? SwitchJson)> buttonEndpoints,
        string? ep0PowerSourceJson, bool ordinalsAreAuthoritative, CancellationToken ct)
    {
        var nodeSourceId = DeviceSourceId(node.NodeId, RootEndpointId);
        var sortedButtons = buttonEndpoints.OrderBy(b => b.EndpointId).ToList();
        var sortedButtonEndpointIds = sortedButtons.Select(b => b.EndpointId).ToArray();

        var channels = new List<DiscoveredSceneControllerChannel>(sortedButtons.Count);
        var unionEventTypes = new List<string>();
        var seenEventTypes = new HashSet<string>();
        for (var ordinal = 0; ordinal < sortedButtons.Count; ordinal++)
        {
            var eventTypes = MatterClusterMapper.DeriveSwitchEventTypes(sortedButtons[ordinal].SwitchJson);
            channels.Add(new DiscoveredSceneControllerChannel(
                Index: ordinal, Name: $"Button {ordinal + 1}", AvailableEventTypes: eventTypes));
            foreach (var et in eventTypes)
                if (seenEventTypes.Add(et)) unionEventTypes.Add(et);
        }

        var aggregate = MatterClusterMapper.BuildAggregateSceneControllerDevice(
            nodeSourceId, friendlyName, unionEventTypes, channels, ep0PowerSourceJson);

        var firstSwitchJson = sortedButtons[0].SwitchJson;
        if (firstSwitchJson != null)
            _stateAccumulator.SeedCluster(nodeSourceId, MatterClusterMapper.ClusterSwitch, firstSwitchJson);
        if (ep0PowerSourceJson != null)
            _stateAccumulator.SeedCluster(nodeSourceId, MatterClusterMapper.ClusterPowerSource, ep0PowerSourceJson);
        _deviceFriendlyNames[nodeSourceId] = friendlyName;
        _deviceTypeIds[nodeSourceId] = MatterClusterMapper.DeviceTypeGenericSwitch;
        _knownClassifiedSources[nodeSourceId] = 0;

        var effectiveOrdinals = ordinalsAreAuthoritative
            ? _buttonEndpointOrdinals[node.NodeId] = sortedButtonEndpointIds
            : _buttonEndpointOrdinals.AddOrUpdate(node.NodeId, sortedButtonEndpointIds,
                (_, existing) => existing.Count >= sortedButtonEndpointIds.Length ? existing : sortedButtonEndpointIds);

        _foldedAggregatesEmitted[node.NodeId] = 0;
        await PublishDiscoveredAsync(aggregate, ct);
        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Scene-controller aggregate: node {NodeId} → {SourceId} with {ButtonCount} button channel(s) [{Endpoints}].",
            _instanceId, node.NodeId, nodeSourceId, sortedButtons.Count, string.Join(",", sortedButtonEndpointIds));

        foreach (var buttonEndpointId in DescribingOnly ? Array.Empty<ushort>() : effectiveOrdinals)
        {
            var buttonSourceId = DeviceSourceId(node.NodeId, buttonEndpointId);
            await _host.DeviceEvents.DeviceRemovedAsync(buttonSourceId, ct);
            _stateAccumulator.Remove(buttonSourceId);
            _lastEmitted.TryRemove(buttonSourceId, out _);
            _deviceFriendlyNames.TryRemove(buttonSourceId, out _);
            _deviceTypeIds.TryRemove(buttonSourceId, out _);
            _knownClassifiedSources.TryRemove(buttonSourceId, out _);
            ForgetRoomPublication(buttonSourceId);
        }

        return new FoldedAggregate(nodeSourceId, effectiveOrdinals.ToArray());
    }

    private readonly record struct FoldedAggregate(string SourceId, ushort[] FoldedButtonEndpoints);

    private async Task EmitFoldedSceneControllerFromSingleEndpointAsync(
        StoredNode node, string friendlyName, ushort buttonEndpointId, string? switchJson,
        string? ep0PowerSourceJson, IReadOnlyList<uint> rootServerList, IReadOnlyList<uint> rootDeviceTypes,
        IReadOnlyList<uint> advertised, CancellationToken ct)
    {
        var folded = await EmitFoldedSceneControllerAggregateAsync(
            node, friendlyName, new[] { (buttonEndpointId, friendlyName, switchJson) },
            ep0PowerSourceJson, ordinalsAreAuthoritative: false, ct);

        if (ep0PowerSourceJson != null)
            _nodeBatteryTargets[node.NodeId] = new[] { folded.SourceId };

        if (!node.IsIcd && advertised.Contains(MatterClusterMapper.ClusterIcdManagement))
            node = node with { IsIcd = true };

        await PersistFoldedSceneControllerNodeAsync(
            node, folded.FoldedButtonEndpoints, ep0PowerSourceJson, rootServerList, rootDeviceTypes, ct);

        await RetractNoUsableEndpointsIssueAsync(node.NodeId, ct);

        await SubscribeNodeAsync(node.NodeId, ct);
        MarkNodeReinterviewReady(node.NodeId);
        await EmitTypedStateAsync(folded.SourceId, node.Id, friendlyName, rawVendorPayload: null, ct);
    }

    private async Task PersistFoldedSceneControllerNodeAsync(
        StoredNode node, IReadOnlyList<ushort> foldedButtonEndpointIds, string? ep0PowerSourceJson,
        IReadOnlyList<uint> rootServerList, IReadOnlyList<uint> rootDeviceTypes, CancellationToken ct)
    {
        try
        {
            var folded = new HashSet<ushort>(foldedButtonEndpointIds);

            StoredNode Fold(StoredNode baseNode)
            {
                var endpoints = new SortedSet<ushort>(baseNode.Endpoints ?? Array.Empty<ushort>());
                endpoints.ExceptWith(folded);
                endpoints.Add(RootEndpointId);

                var interviews = (baseNode.EndpointInterviews ?? Array.Empty<StoredEndpointInterview>())
                    .Where(iv => !folded.Contains(iv.EndpointId))
                    .ToList();
                AddEp0BatteryInterviewIfPresent(interviews, ep0PowerSourceJson, rootServerList, rootDeviceTypes);

                return baseNode with
                {
                    Endpoints = endpoints.ToArray(),
                    EndpointInterviews = interviews.Count > 0 ? interviews.ToArray() : null,
                    IsIcd = node.IsIcd,
                    FoldedButtonEndpoints = folded.Order().ToArray(),
                };
            }

            await _fabricStore.UpdateNodeAsync(node.NodeId, Fold, createIfNeverHere: node, ct: ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not persist the folded scene-controller record for node {NodeId}.",
                _instanceId, node.NodeId);
        }
    }

    private Task PersistEndpointInterviewsAsync(
        StoredNode node, StoredEndpointInterview[] interviews, CancellationToken ct)
        => PersistEndpointInterviewsAsync(node, interviews, structure: null, ct);

    private async Task PersistEndpointInterviewsAsync(
        StoredNode node, StoredEndpointInterview[] interviews, StoredEndpointStructure[]? structure,
        CancellationToken ct)
    {
        try
        {
            var preservedBattery = false;
            StoredNode Merge(StoredNode baseNode)
            {
                var mergedInterviews = interviews;
                preservedBattery = false;
                if (!interviews.Any(iv => iv.EndpointId == RootEndpointId)
                    && baseNode.EndpointInterviews is { Length: > 0 } priorInterviews)
                {
                    var priorEp0Battery = priorInterviews.FirstOrDefault(iv =>
                        iv.EndpointId == RootEndpointId
                        && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource));
                    if (priorEp0Battery is not null)
                    {
                        mergedInterviews = [.. interviews, priorEp0Battery];
                        preservedBattery = true;
                    }
                }

                return baseNode with
                {
                    EndpointInterviews = mergedInterviews,
                    IsIcd = node.IsIcd,
                    EndpointStructure = structure ?? baseNode.EndpointStructure,
                };
            }

            await _fabricStore.UpdateNodeAsync(node.NodeId, Merge, createIfNeverHere: node, ct: ct);
            if (preservedBattery)
                _logger.LogDebug(
                    "[MatterPlugin:{InstanceId}] Preserving stored EP0 battery interview for node {NodeId} — "
                    + "this pass did not re-read EP0 (sleepy source), so the durable battery signal is kept.",
                    _instanceId, node.NodeId);
            if (structure is not null) await ReapplyVendorPacksAsync(node.NodeId, ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not persist EndpointInterviews for node {NodeId}.",
                _instanceId, node.NodeId);
        }
    }

    internal async Task ApplyNodeLabelAsync(ulong nodeId, string label, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(label)) return;

        var truncated = TruncateToUtf8Bytes(label, 32);

        var labelJson = JsonSerializer.Serialize(truncated, MatterPluginJson.Default.String);
        var writePayload = labelJson;

        var fabricLabelPayload = JsonSerializer.Serialize(new Dictionary<string, string> { ["0"] = MatterFabricLabels.Reeve },
            MatterPluginJson.Default.DictionaryStringString);

        try
        {
            await WriteClusterAttributeAsync(nodeId, 0, 0x0028u, 0x0005u, writePayload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] ApplyNodeLabelAsync: NodeLabel write failed for node {NodeId} — " +
                "commission is NOT affected (best-effort operation).",
                _instanceId, nodeId);
        }

        try
        {
            await InvokeCommandAsync(nodeId, 0, 0x003Eu, 0x09u, fabricLabelPayload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] ApplyNodeLabelAsync: UpdateFabricLabel invoke failed for node {NodeId} — " +
                "commission is NOT affected (best-effort operation).",
                _instanceId, nodeId);
        }
    }

    internal async Task<IReadOnlyList<MatterFabricEntry>> EnumerateFabricsAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var json = await ReadClusterAsync(nodeId, 0, MatterClusterMapper.ClusterOperationalCredentials, ct)
                .ConfigureAwait(false);
            return MatterAclHelpers.ParseFabrics(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] EnumerateFabricsAsync: failed to read OperationalCredentials " +
                "Fabrics attribute for node {NodeId}.",
                _instanceId, nodeId);
            return Array.Empty<MatterFabricEntry>();
        }
    }

    internal async Task<uint> ReadCurrentFabricIndexAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var json = await ReadClusterAsync(nodeId, 0, MatterClusterMapper.ClusterOperationalCredentials, ct)
                .ConfigureAwait(false);
            return MatterAclHelpers.ParseCurrentFabricIndex(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] ReadCurrentFabricIndexAsync: failed for node {NodeId}.",
                _instanceId, nodeId);
            return 0;
        }
    }

    internal async Task<MatterCommissioningWindowState?> ReadCommissioningWindowStateAsync(
        ulong nodeId, CancellationToken ct)
    {
        try
        {
            var json = await ReadClusterAsync(
                    nodeId, 0, MatterClusterMapper.ClusterAdministratorCommissioning, ct)
                .ConfigureAwait(false);
            return MatterCommissioningWindowStateParser.Parse(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "[MatterPlugin:{InstanceId}] ReadCommissioningWindowStateAsync: failed for node {NodeId}.",
                _instanceId, nodeId);
            return null;
        }
    }

    internal async Task<AclAdminSummary?> TryReadAclAdminSummaryAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var json = await ReadClusterAsync(nodeId, 0, MatterClusterMapper.ClusterAccessControl, ct)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;

            var entries = MatterAclHelpers.ParseAcl(json);
            if (entries.Count == 0) return null;

            return new AclAdminSummary(entries.Count, MatterAclHelpers.HasControllerAdminEntry(entries));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] TryReadAclAdminSummaryAsync: best-effort ACL read failed for node {NodeId}.",
                _instanceId, nodeId);
            return null;
        }
    }

    internal readonly record struct AclAdminSummary(int EntryCount, bool HasControllerAdminEntry);

    internal async Task<bool> ReinterviewNodeAsync(ulong nodeId, CancellationToken ct)
    {
        var node = await _fabricStore.GetCurrentNodeAsync(nodeId, ct);
        if (node is null)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Re-interview requested for unknown node {NodeId} — nothing to do.",
                _instanceId, nodeId);
            return false;
        }

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Re-interviewing node {NodeId} (full Descriptor re-read + cluster probe).",
            _instanceId, nodeId);
        await EmitDiscoveryForNodeAsync(node, FriendlyNameFor(node), ct);
        return true;
    }

    internal static string TruncateToUtf8Bytes(string value, int maxBytes)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(value) <= maxBytes)
            return value;

        var used = 0;
        var end = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (used + runeBytes > maxBytes)
                break;
            used += runeBytes;
            end += rune.Utf16SequenceLength;
        }
        return value[..end];
    }

    internal async Task EmitDiscoveryAfterCommissionAsync(StoredNode node, string? friendlyName, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(friendlyName) ? FriendlyNameFor(node) : friendlyName;
        try
        {
            await EmitDiscoveryForNodeAsync(node, name, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Discovery emission after commission failed for node {NodeId}; " +
                "it will be retried on the next reconnect/resync.",
                _instanceId, node.NodeId);
        }
    }

    internal Task<int> ReEmitDiscoveryForStoredNodesAsync(CancellationToken ct) =>
        ReEmitDiscoveryForStoredNodesAsync(Volatile.Read(ref _sessionEpoch), ct);

    internal async Task<int> ReEmitDiscoveryForStoredNodesAsync(
        int epoch, CancellationToken ct, ReEmitScope scope = ReEmitScope.All)
    {
        CancellationTokenSource? superseded = null;
        CancellationTokenSource linked;
        lock (_sweepInFlightGate)
        {
            if (_observationIncomplete)
                scope = ReEmitScope.All;

            var running = _sweepInFlight;
            var coversFleet = ScopeCoversEveryNodeOnRecord(scope);
            if (running is not null
                && (epoch < running.Epoch
                    || (epoch == running.Epoch && (running.CoversFleet || !coversFleet))))
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] A {RunningScope} discovery re-emit for session epoch {RunningEpoch} "
                    + "is already walking — the {Scope} pass offered for epoch {Epoch} is dropped, so a node is not "
                    + "subscribed twice.",
                    _instanceId, running.Scope, running.Epoch, scope, epoch);
                return 0;
            }

            superseded = running?.Cts;
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _sweepInFlight = new SweepInFlight(epoch, scope, coversFleet, linked);
        }

        if (superseded is not null)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Session epoch {Epoch} supersedes a discovery re-emit still walking the "
                + "node list — cancelling it, so the nodes it has not reached are subscribed once by this pass "
                + "rather than twice by both.",
                _instanceId, epoch);
            try { superseded.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        try
        {
            return await ReEmitDiscoveryForStoredNodesGuardedAsync(epoch, scope, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] The discovery re-emit for session epoch {Epoch} stopped where it stood: "
                + "a newer epoch superseded it.", _instanceId, epoch);
            return 0;
        }
        finally
        {
            lock (_sweepInFlightGate)
            {
                if (ReferenceEquals(_sweepInFlight?.Cts, linked))
                    _sweepInFlight = null;
            }
            linked.Dispose();
        }
    }

    private sealed record SweepInFlight(int Epoch, ReEmitScope Scope, bool CoversFleet, CancellationTokenSource Cts);

    private SweepInFlight? _sweepInFlight;
    private readonly object _sweepInFlightGate = new();

    private bool NarrowSweepInFlight()
    {
        lock (_sweepInFlightGate)
            return _sweepInFlight is { CoversFleet: false };
    }

    private bool ScopeCoversEveryNodeOnRecord(ReEmitScope scope)
    {
        if (scope == ReEmitScope.All) return true;
        var now = _timeProvider.GetUtcNow();
        return _reEmitOutcomes.Keys.Concat(_nodeUnreachableBackoff.Keys)
            .All(nodeId => ReEmitScopeCovers(scope, nodeId, now));
    }

    private sealed class ReEmitWalkProbe
    {
        private volatile bool _adapterFailed;
        public bool AdapterFailed => _adapterFailed;
        public void MarkAdapterFailed() => _adapterFailed = true;
    }

    private readonly AsyncLocal<ReEmitWalkProbe?> _walkProbe = new();

    private void NoteAdapterFailureForWalk() => _walkProbe.Value?.MarkAdapterFailed();

    private async Task<int> ReEmitDiscoveryForStoredNodesGuardedAsync(int epoch, ReEmitScope scope, CancellationToken ct)
    {
        Interlocked.Increment(ref _reEmitInFlight);
        var wasInReEmitPass = _inReEmitPass.Value;
        _inReEmitPass.Value = true;
        try
        {
            return await ReEmitDiscoveryForStoredNodesCoreAsync(epoch, scope, ct).ConfigureAwait(false);
        }
        finally
        {
            _walkProbe.Value = null;
            _inReEmitPass.Value = wasInReEmitPass;
            Interlocked.Decrement(ref _reEmitInFlight);
        }
    }

    private async Task<int> ReEmitDiscoveryForStoredNodesCoreAsync(int epoch, ReEmitScope scope, CancellationToken ct)
    {
        var observationEpoch = ObservationIncompletenessEpoch;
        var observationRevision = ObservationStateRevision;

        IReadOnlyList<StoredNode> nodes;
        try
        {
            nodes = await _fabricStore.GetNodesAsync(ct, revalidate: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Failed to load stored nodes for discovery re-emission.", _instanceId);
            return 0;
        }

        foreach (var node in nodes)
        {
            RehydrateFoldedButtonOrdinals(node);

            if (node.FirstUnresolvedAtUtc is { } unresolvedSince)
                _unresolvedSince[node.NodeId] = unresolvedSince;

            if (node.EndpointInterviews is not { Length: > 0 } interviews)
                continue;
            foreach (var interview in interviews)
            {
                if (InterviewClassifiesAsKnownDevice(interview))
                    _knownClassifiedSources[DeviceSourceId(node.NodeId, interview.EndpointId)] = 0;
            }
        }

        var walked = 0;
        var passStartedAt = _timeProvider.GetUtcNow();

        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();

            if (Volatile.Read(ref _sessionEpoch) != epoch)
                return walked;

            if (!ReEmitScopeCovers(scope, node.NodeId, passStartedAt))
                continue;

            if (!await ShouldDriveFleetSweepAsync(ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] The adapter session moved to a peer replica while this discovery "
                    + "re-emit was walking the node list — standing down here rather than subscribing the rest "
                    + "through the new owner on top of its own sweep.",
                    _instanceId);
                return walked;
            }
            walked++;
            var probe = new ReEmitWalkProbe();
            _walkProbe.Value = probe;

            var isBatteryNode = node.EndpointInterviews is { Length: > 0 } storedInterviews
                && storedInterviews.Any(iv =>
                    iv.EndpointId == RootEndpointId
                    && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource));

            try
            {
                if (NodeOwesFreshRead(node.NodeId) || !NodeAnsweredThisGeneration(node.NodeId))
                {
                    RememberDeviceTypes(node);
                    await RefreshNodeStateAsync(
                        node, ct, skipIfFresh: true, resubscribeIfUnproven: false, ignoreBackoff: true);
                }

                var withhold = !NodeAnsweredThisGeneration(node.NodeId);

                if (node.EndpointInterviews is { Length: > 0 } interviews)
                {
                    await ReEmitDiscoveryFromInterviewAsync(node, FriendlyNameFor(node), interviews, ct, withhold);
                }
                else if (withhold)
                {
                    await SubscribeNodeAsync(node.NodeId, ct);
                }
                else
                {
                    await EmitDiscoveryForNodeAsync(node, FriendlyNameFor(node), ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (MatterAdapterNotConnectedException ex)
            {
                RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Adapter not reachable while re-emitting node {NodeId}; retrying once reachable.",
                    _instanceId, node.NodeId);
                continue;
            }
            catch (Exception ex)
            {
                RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Failed to re-emit discovery for node {NodeId}; will retry.",
                    _instanceId, node.NodeId);
                continue;
            }

            if (probe.AdapterFailed)
            {
                RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] The adapter could not take node {NodeId}'s commands during the re-emit; "
                    + "retrying once it can.",
                    _instanceId, node.NodeId);
                continue;
            }

            if (isBatteryNode && !_nodeBatteryTargets.ContainsKey(node.NodeId))
            {
                RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Unreachable);
                _logger.LogDebug(
                    "[MatterPlugin:{InstanceId}] Battery node {NodeId} re-emitted but its EP0 battery target is not yet "
                    + "established (EP0 likely asleep); leaving the retry gate open.",
                    _instanceId, node.NodeId);
                continue;
            }

            RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Settled);
        }

        if (Volatile.Read(ref _sessionEpoch) == epoch)
        {
            var allNodesDurablySettled = true;
            var anyNodeAwaitingFastRetry = false;
            foreach (var node in nodes)
            {
                var outcome = EffectiveReEmitOutcome(node.NodeId);
                if (outcome == ReEmitOutcome.Settled) continue;
                allNodesDurablySettled = false;
                anyNodeAwaitingFastRetry |= outcome == ReEmitOutcome.Retry;
            }

            _storedNodesInterviewed = allNodesDurablySettled;
            _nodesAwaitingFastRetry = anyNodeAwaitingFastRetry;
            if (allNodesDurablySettled)
                await SafeClearReconnectReEmitUnsettledIssueAsync().ConfigureAwait(false);

            if (allNodesDurablySettled && nodes.Count > 0 && scope == ReEmitScope.All)
                CloseObservationGapAfterFullReInterview(observationEpoch, observationRevision);
        }

        return walked;
    }

    private void RecordReEmitOutcome(int epoch, ulong nodeId, ReEmitOutcome outcome)
    {
        if (Volatile.Read(ref _sessionEpoch) == epoch)
            _reEmitOutcomes[nodeId] = outcome;
    }

    private ReEmitOutcome EffectiveReEmitOutcome(ulong nodeId)
    {
        if (!_reEmitOutcomes.TryGetValue(nodeId, out var outcome)) return ReEmitOutcome.Retry;
        return outcome == ReEmitOutcome.Unreachable && _nodeBatteryTargets.ContainsKey(nodeId)
            ? ReEmitOutcome.Settled
            : outcome;
    }

    private bool ReEmitScopeCovers(ReEmitScope scope, ulong nodeId, DateTimeOffset now) => scope switch
    {
        ReEmitScope.All => true,
        ReEmitScope.Retryable => EffectiveReEmitOutcome(nodeId) == ReEmitOutcome.Retry,
        _ => EffectiveReEmitOutcome(nodeId) != ReEmitOutcome.Settled && !InUnreachableBackoffWindow(nodeId, now),
    };

    private bool InUnreachableBackoffWindow(ulong nodeId, DateTimeOffset now) =>
        _nodeUnreachableBackoff.TryGetValue(nodeId, out var backoff) && now < backoff.NextAttemptAtUtc;

    private bool CarriesNoMappedState(ulong nodeId, StoredEndpointInterview interview) =>
        !_stateAccumulator.Snapshot(DeviceSourceId(nodeId, interview.EndpointId)).Keys.Any(
            cluster => cluster != MatterClusterMapper.ClusterDescriptor && MatterClusterMapper.IsMappedCluster(cluster));

    private void RememberDeviceTypes(StoredNode node)
    {
        if (node.EndpointInterviews is not { Length: > 0 } interviews) return;
        var friendlyName = FriendlyNameFor(node);
        foreach (var interview in interviews.Where(iv => iv.EndpointId != RootEndpointId))
        {
            var sourceId = DeviceSourceId(node.NodeId, interview.EndpointId);
            var deviceTypes = (IReadOnlyList<uint>)interview.DeviceTypes;
            if (!_deviceFriendlyNames.ContainsKey(sourceId))
                _deviceFriendlyNames[sourceId] = EndpointFriendlyName(friendlyName, interview.BridgedName);
            _deviceTypeIds[sourceId] = ClassifiedDeviceTypeId(
                deviceTypes, deviceTypes.Count > 0 ? deviceTypes[0] : node.DeviceTypeId);
        }
    }

    private async Task ReEmitDiscoveryFromInterviewAsync(
        StoredNode node, string friendlyName, StoredEndpointInterview[] interviews, CancellationToken ct,
        bool withhold = false)
    {
        var appInterviews = interviews.Where(iv => iv.EndpointId != RootEndpointId).ToArray();

        var accumulatorIsCold = appInterviews.Any(iv => CarriesNoMappedState(node.NodeId, iv));

        accumulatorIsCold |= _observationIncomplete;
        if (accumulatorIsCold && !withhold)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Reconnect: accumulator empty for node {NodeId} (cold adapter restart) — "
                + "running a full re-interview so typed devices keep their type.",
                _instanceId, node.NodeId);
            await EmitDiscoveryForNodeAsync(node, friendlyName, ct);
            return;
        }

        if (appInterviews.Length == 0 && !_foldedAggregatesEmitted.ContainsKey(node.NodeId) && !withhold)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Reconnect: node {NodeId} has only a root interview and no in-memory "
                + "folded-button ordinal map (a restarted scene-controller remote) — running a full "
                + "re-interview to rebuild the {SourceId} aggregate and its button routing.",
                _instanceId, node.NodeId, DeviceSourceId(node.NodeId, RootEndpointId));
            await EmitDiscoveryForNodeAsync(node, friendlyName, ct);
            return;
        }

        var unreachable = NodeHasNoKnownAddress(node.NodeId) || withhold;
        if (unreachable)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] Reconnect (stored interview): node {NodeId} has no operational "
                + "address or has not answered in this session; re-emitting nothing but still re-subscribing.",
                _instanceId, node.NodeId);
        }

        await EnsureStripLoadedAsync(node.NodeId, ct, current: true);
        await EnsureMeasurementFoldLoadedAsync(node.NodeId, ct, current: true);
        if (!unreachable && (InterviewsFoldSwitches(node, appInterviews) || InterviewsFoldMeasurements(node, appInterviews)))
        {
            await EmitDiscoveryForNodeAsync(node, friendlyName, ct);
            return;
        }

        if (!unreachable && appInterviews.Any(iv => IsBridged(iv) && iv.BridgedName is null))
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Reconnect: node {NodeId} has a bridged device whose name no read "
                + "has recorded yet — running a full re-interview to read it.",
                _instanceId, node.NodeId);
            await EmitDiscoveryForNodeAsync(node, friendlyName, ct);
            return;
        }

        foreach (var interview in unreachable ? Array.Empty<StoredEndpointInterview>() : appInterviews)
        {
            var sourceId = DeviceSourceId(node.NodeId, interview.EndpointId);
            var deviceTypes = (IReadOnlyList<uint>)interview.DeviceTypes;
            var deviceTypeId = deviceTypes.Count > 0 ? deviceTypes[0] : node.DeviceTypeId;

            var snapshot = WithFoldedHumidity(node.NodeId, interview.EndpointId, _stateAccumulator.Snapshot(sourceId));
            var endpointName = EndpointFriendlyName(friendlyName, interview.BridgedName);

            _deviceFriendlyNames[sourceId] = endpointName;
            _deviceTypeIds[sourceId] = ClassifiedDeviceTypeId(deviceTypes, deviceTypeId);

            var discovered = deviceTypes.Count > 0
                ? MatterClusterMapper.Map(sourceId, endpointName, snapshot, deviceTypes)
                : MatterClusterMapper.Map(sourceId, endpointName, snapshot, deviceTypeId);

            await PublishDiscoveredAsync(discovered, ct);
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Reconnect (stored interview): node {NodeId} endpoint {EndpointId} re-emitted as {DeviceType}.",
                _instanceId, node.NodeId, interview.EndpointId, discovered.GetType().Name);
        }

        if (!unreachable && appInterviews.Length > 0)
            await RetractNoUsableEndpointsIssueAsync(node.NodeId, ct);

        var ep0AdvertisedBattery = !unreachable && interviews.Any(iv =>
            iv.EndpointId == RootEndpointId && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource));
        if (ep0AdvertisedBattery && !_nodeBatteryTargets.ContainsKey(node.NodeId))
        {
            try
            {
                await SelfHealBatteryFromEp0OnReconnectAsync(node, friendlyName, interviews, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Reconnect (stored interview): EP0 battery self-heal failed for node "
                    + "{NodeId}; continuing so the node still subscribes (battery recovers on the next reconnect).",
                    _instanceId, node.NodeId);
            }
        }

        await SubscribeNodeAsync(node.NodeId, ct);

        if (!withhold) MarkNodeReinterviewReady(node.NodeId);
    }

    private async Task SelfHealBatteryFromEp0OnReconnectAsync(
        StoredNode node, string friendlyName, StoredEndpointInterview[] interviews, CancellationToken ct)
    {
        var ep0Interview = interviews.First(iv =>
            iv.EndpointId == RootEndpointId && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource));
        var ep0PowerSourceJson = await ReadEp0BatteryPowerSourceAsync(
            node.NodeId, ep0Interview.ServerList, ep0Interview.DeviceTypes, ct);
        if (ep0PowerSourceJson is null)
            return;

        var batteryTargets = new List<string>();
        foreach (var interview in interviews)
        {
            if (interview.EndpointId == RootEndpointId)
                continue;
            var sourceId = DeviceSourceId(node.NodeId, interview.EndpointId);
            var snapshot = _stateAccumulator.Snapshot(sourceId);
            if (snapshot.Count == 0)
                continue;
            if (interview.ServerList.Contains(MatterClusterMapper.ClusterPowerSource))
                continue;

            _stateAccumulator.SeedCluster(sourceId, MatterClusterMapper.ClusterPowerSource, ep0PowerSourceJson);
            batteryTargets.Add(sourceId);

            var deviceTypes = (IReadOnlyList<uint>)interview.DeviceTypes;
            var refreshed = WithFoldedHumidity(node.NodeId, interview.EndpointId, _stateAccumulator.Snapshot(sourceId));
            var endpointName = EndpointFriendlyName(friendlyName, interview.BridgedName);
            var discovered = deviceTypes.Count > 0
                ? MatterClusterMapper.Map(sourceId, endpointName, refreshed, deviceTypes)
                : MatterClusterMapper.Map(sourceId, endpointName, refreshed, node.DeviceTypeId);
            await PublishDiscoveredAsync(discovered, ct);
        }

        if (batteryTargets.Count > 0)
        {
            _nodeBatteryTargets[node.NodeId] = batteryTargets;
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Reconnect (stored interview): self-healed EP0 battery association for node "
                + "{NodeId} onto {TargetCount} app endpoint(s).",
                _instanceId, node.NodeId, batteryTargets.Count);
        }
    }

    private async Task RunStatePollingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(StatePollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await PollOnceAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RefundBootRaceReEmitAttempt()
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _bootRaceReEmitAttempts);
            if (seen <= 0) return;
        }
        while (Interlocked.CompareExchange(ref _bootRaceReEmitAttempts, seen - 1, seen) != seen);
    }

    internal async Task PollOnceAsync(CancellationToken ct)
    {
        var ownership = await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false);
        ObserveSessionAbsence(ownership);

        CheckAdapterWatchdog(peerOwnsSession: ownership == WorkloadSessionOwnership.Remote);

        if (!_sessionReady)
            return;

        if (ownership == WorkloadSessionOwnership.Remote)
            await AdoptSessionOwnerHealthAsync(ct).ConfigureAwait(false);

        if (!ShouldDriveFleetSweep(ownership))
            return;

        if ((!_storedNodesInterviewed || _observationIncomplete)
            && Volatile.Read(ref _bootRaceReEmitAttempts) < MaxBootRaceReEmitRetries)
        {
            Interlocked.Increment(ref _bootRaceReEmitAttempts);
            try
            {
                var walked = await ReEmitDiscoveryForStoredNodesAsync(
                    Volatile.Read(ref _sessionEpoch), ct, ReEmitScope.Unsettled);

                if (walked == 0)
                    RefundBootRaceReEmitAttempt();
                DrainPendingReconnectReEmit(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[MatterPlugin:{InstanceId}] State poll: the retry of the discovery re-emit failed.", _instanceId);
            }
        }

        if (_storedNodesInterviewed && _reconnectReEmitIssueRaised)
            await SafeClearReconnectReEmitUnsettledIssueAsync().ConfigureAwait(false);

        IReadOnlyList<StoredNode> nodes;
        try
        {
            nodes = await _fabricStore.GetNodesAsync(ct, revalidate: true);
            var indexReadable = _fabricStore.LastNodeIndexWasReadable;
            RememberSweptNodes(nodes, allowEmpty: indexReadable);
            await ForgetNodeStateOfAbsentNodesAsync(nodes, ct, allowEmpty: indexReadable).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            nodes = LastSweptNodes();
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] State poll: could not load the stored nodes; sweeping the "
                + "{NodeCount} node(s) the last successful read returned instead.",
                _instanceId, nodes.Count);
            if (nodes.Count == 0) return;
        }

        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RefreshNodeStateAsync(node, ct, skipIfFresh: true,
                    memoryMayVouch: ownership != WorkloadSessionOwnership.Unknown);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[MatterPlugin:{InstanceId}] State poll: refresh failed for node {NodeId}.", _instanceId, node.NodeId);
            }

        }

        var backfillTarget = nodes.FirstOrDefault(IsIdentityBackfillDue);
        if (backfillTarget is not null)
        {
            try
            {
                await BackfillIdentityIfUnresolvedAsync(backfillTarget, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "[MatterPlugin:{InstanceId}] State poll: identity backfill failed for node {NodeId}.",
                    _instanceId, backfillTarget.NodeId);
            }
        }
    }

    internal async Task RefreshNodeStateAsync(
        StoredNode node, CancellationToken ct, bool skipIfFresh = false, bool resubscribeIfUnproven = true,
        bool memoryMayVouch = true, bool ignoreBackoff = false)
    {
        if (_removedNodeIds.ContainsKey(node.NodeId)) return;
        if (!_sessionReady)
        {
            return;
        }

        await EnsureStripLoadedAsync(node.NodeId, ct);
        await EnsureMeasurementFoldLoadedAsync(node.NodeId, ct);

        var now = _timeProvider.GetUtcNow();
        var owedGeneration = Interlocked.Read(ref _freshReadGeneration);
        var owesFreshRead = NodeOwesFreshRead(node.NodeId);
        var nodeIsFresh = skipIfFresh && memoryMayVouch && !owesFreshRead && NodeAnsweredThisGeneration(node.NodeId) &&
            !_removedNodeIds.ContainsKey(node.NodeId) &&
            LastLivenessAt(node.NodeId) is { } lastLive &&
            now - lastLive < FreshnessWindowFor(node.NodeId);

        if (nodeIsFresh && _nodeUnreachableBackoff.TryRemove(node.NodeId, out _))
            MarkSessionHealthDirty();

        var hasRealReadBaseline = _nodeLastRealReadAt.TryGetValue(node.NodeId, out var lastRealRead);
        var periodicReadDue = hasRealReadBaseline && now - lastRealRead >= PeriodicRealReadInterval;

        if (nodeIsFresh && !periodicReadDue)
        {
            _nodeLastRealReadAt.TryAdd(node.NodeId, now);

            var freshEndpoints = node.Endpoints is { Length: > 0 } freshEps
                ? (IReadOnlyList<ushort>)freshEps
                : new[] { DefaultApplicationEndpointId };

            var reEmittedAny = false;
            foreach (var epId in freshEndpoints)
            {
                if (IsNonAnchorStripMember(node.NodeId, epId)) continue;
                var epSourceId = DeviceSourceId(node.NodeId, epId);
                if (!_stateAccumulator.HasClusters(epSourceId)) continue;

                var epFriendlyName = _deviceFriendlyNames.TryGetValue(epSourceId, out var fnEarly)
                    ? fnEarly : FriendlyNameFor(node);

                if (!UnchangedSinceLastEmit(epSourceId, epFriendlyName, online: true))
                    await EmitTypedStateAsync(epSourceId, node.Id, epFriendlyName,
                        rawVendorPayload: null, ct, online: true);
                reEmittedAny = true;
            }

            if (reEmittedAny)
            {
                await ResubscribeIfSubscriptionUnprovenAsync(node.NodeId, "poll (push-fresh fast path)", ct);
                return;
            }
        }

        if (skipIfFresh && !owesFreshRead && !ignoreBackoff && InUnreachableBackoffWindow(node.NodeId, now))
            return;

        _nodeLastRealReadAt[node.NodeId] = now;
        var anyRead = false;
        var anyProbe = false;
        var endpointInterviews = node.EndpointInterviews;
        var persistedEndpoints = node.Endpoints is { Length: > 0 } eps
            ? (IReadOnlyList<ushort>)eps
            : new[] { DefaultApplicationEndpointId };

        if (endpointInterviews is { Length: > 0 })
        {
            var interviewByEp = endpointInterviews.ToDictionary(i => i.EndpointId);
            var stripAnswered = false;
            var stripReports = false;

            foreach (var epId in persistedEndpoints)
            {
                var epSourceId = DeviceSourceId(node.NodeId, epId);
                var epFriendlyName = _deviceFriendlyNames.TryGetValue(epSourceId, out var fn2) ? fn2 : FriendlyNameFor(node);

                IReadOnlyList<uint> clustersToRead;
                if (interviewByEp.TryGetValue(epId, out var interview) && interview.ServerList.Length > 0)
                {
                    var serverSet = new HashSet<uint>(interview.ServerList);
                    clustersToRead = MatterClusterMapper.MappedClusterIds.Where(serverSet.Contains).ToList();
                }
                else
                {
                    clustersToRead = MatterClusterMapper.MappedClusterIds;
                }

                var epAnyRead = false;
                foreach (var clusterId in clustersToRead)
                {
                    string? attrJson;
                    anyProbe = true;
                    try
                    {
                        attrJson = await ReadClusterAsync(node.NodeId, epId, clusterId, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { continue; }

                    if (MatterClusterMapper.HasAnyAttribute(attrJson))
                    {
                        epAnyRead = true;
                        anyRead = true;
                        _stateAccumulator.SeedCluster(epSourceId, clusterId, attrJson!);
                    }
                }

                if (_measurementFolds.TryGetValue(node.NodeId, out var polledFold) && polledFold.Anchor == epId)
                {
                    anyProbe = true;
                    try
                    {
                        var humidityJson = await ReadClusterAsync(
                            node.NodeId, polledFold.HumidityEndpoint, MatterClusterMapper.ClusterRelativeHumidityMeasurement, ct);
                        if (MatterClusterMapper.HasAnyAttribute(humidityJson))
                        {
                            epAnyRead = anyRead = true;
                            _stateAccumulator.SeedCluster(
                                epSourceId, MatterClusterMapper.ClusterRelativeHumidityMeasurement, humidityJson!);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { }
                }

                var reportsOffline = epAnyRead || ((!node.IsIcd || NodeHasNoKnownAddress(node.NodeId)) && clustersToRead.Count > 0);
                if (_stripEndpoints.TryGetValue(node.NodeId, out var polledStrip) && polledStrip.Contains(epId))
                {
                    stripAnswered |= epAnyRead;
                    stripReports |= reportsOffline;
                    continue;
                }

                if (reportsOffline)
                    await EmitTypedStateAsync(epSourceId, node.Id, epFriendlyName, rawVendorPayload: null, ct, online: epAnyRead);
            }

            if (stripReports && _stripEndpoints.TryGetValue(node.NodeId, out var strip))
            {
                var anchorSource = DeviceSourceId(node.NodeId, strip.Min());
                await EmitTypedStateAsync(anchorSource, node.Id, FriendlyNameFor(anchorSource, node.NodeId),
                    rawVendorPayload: null, ct, online: stripAnswered);
            }
        }
        else
        {
            var endpointId = DefaultApplicationEndpointId;
            var deviceSourceId = DeviceSourceId(node.NodeId, endpointId);
            var friendlyName = _deviceFriendlyNames.TryGetValue(deviceSourceId, out var fn) ? fn : FriendlyNameFor(node);

            foreach (var clusterId in MatterClusterMapper.MappedClusterIds)
            {
                string? attrJson;
                anyProbe = true;
                try
                {
                    attrJson = await ReadClusterAsync(node.NodeId, endpointId, clusterId, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { continue; }

                if (MatterClusterMapper.HasAnyAttribute(attrJson))
                {
                    anyRead = true;
                    _stateAccumulator.SeedCluster(deviceSourceId, clusterId, attrJson!);
                }
            }

            if (anyRead || !node.IsIcd || NodeHasNoKnownAddress(node.NodeId))
                await EmitTypedStateAsync(deviceSourceId, node.Id, friendlyName, rawVendorPayload: null, ct, online: anyRead);
        }

        if (owesFreshRead && Volatile.Read(ref _commandPlaneDown) == 0)
            _nodeFreshReadGeneration.AddOrUpdate(node.NodeId, owedGeneration, (_, paid) => Math.Max(paid, owedGeneration));

        if (skipIfFresh && anyProbe && Volatile.Read(ref _commandPlaneDown) == 0)
        {
            if (anyRead)
            {
                if (_nodeUnreachableBackoff.TryRemove(node.NodeId, out _))
                    MarkSessionHealthDirty();
            }
            else
            {
                if (!node.IsIcd) _nodeAnsweredGeneration.TryRemove(node.NodeId, out _);
                var failures = _nodeUnreachableBackoff.TryGetValue(node.NodeId, out var prev) ? prev.Failures + 1 : 1;
                var window = failures >= 32
                    ? UnreachableBackoffCap
                    : TimeSpan.FromTicks(Math.Min(StatePollInterval.Ticks << failures, UnreachableBackoffCap.Ticks));
                var nextBackoff = (failures, now + window);
                if (!_nodeUnreachableBackoff.TryGetValue(node.NodeId, out var oldBackoff)
                    || oldBackoff != nextBackoff)
                {
                    _nodeUnreachableBackoff[node.NodeId] = nextBackoff;
                    MarkSessionHealthDirty();
                }
            }
        }

        if (skipIfFresh && resubscribeIfUnproven)
        {
            await ResubscribeIfSubscriptionUnprovenAsync(node.NodeId, "poll (stale subscription)", ct);
        }

    }

    public async Task<IReadOnlyDictionary<string, object?>> CollectAsync(CancellationToken ct)
    {
        var threadStatus = await ThreadStatusAsSeenAsync(ct).ConfigureAwait(false);

        var nodes = await _fabricStore.GetNodesAsync(ct).ConfigureAwait(false);
        var fabric = await _fabricStore.GetFabricAsync(ct).ConfigureAwait(false);

        IReadOnlyDictionary<string, object?> data = new Dictionary<string, object?>
        {
            ["fabricId"] = fabric is null ? null : MatterFabricLabels.Reeve,
            ["commissionedNodeCount"] = nodes.Count,
            ["threadBorderRouterStatus"] = MatterThreadStatusView.BorderRouterStatus(threadStatus),
            ["threadSource"] = threadStatus is null ? null : MatterThreadStatusView.SourceName(threadStatus),
            ["threadTransport"] = threadStatus?.Transport,
            ["threadError"] = threadStatus?.Error,
            ["lastEventAt"] = _lastEventAt == DateTimeOffset.MinValue ? (object?)null : _lastEventAt,
            ["otBrPosixVersion"] = threadStatus?.OtbrVersion,
            ["networkName"] = threadStatus?.NetworkName,
        };

        return data;
    }

    async Task<DiagnosticsViewDescriptor?> IPluginDiagnosticsView.BuildViewAsync(CancellationToken ct)
    {
        var markdown = await BuildStatusMarkdownAsync(ct).ConfigureAwait(false);
        return new DiagnosticsViewDescriptor("Markdown", markdown);
    }

    public IReadOnlyCollection<IInstanceActionFlow> InstanceActionFlows
    {
        get
        {
            var flows = new List<IInstanceActionFlow>
            {
            new MatterCommissionActionFlow(this),
            new MatterDecommissionActionFlow(this),
            new MatterFabricResetActionFlow(this),
            new MatterShareDeviceActionFlow(this),
            new MatterIdentifyActionFlow(this),
            new MatterManageAdminsActionFlow(this),
            new MatterOtaActionFlow(this),
            new MatterVendorPackRefreshActionFlow(this),
            };
            if (MatterForgetAvailability.IsListed(_hasImportedThreadNetworkRecord, _lastThreadStatus)) flows.Add(new MatterForgetThreadNetworkActionFlow(this));
            if (SharingCodeFlowListed) flows.Add(new MatterSharingCodeActionFlow(this));
            if (PhoneThreadFlowListed) flows.Add(new MatterPhoneThreadNetworkActionFlow(this));
            return flows;
        }
    }

    private const string StatusViewId = "status";

    public IReadOnlyCollection<PluginViewDescriptor> Views =>
    [
        new PluginViewDescriptor(StatusViewId, "Matter"),
        new PluginViewDescriptor(MatterEndpointView.ViewId, MatterEndpointView.Label),
    ];

    public async Task<PluginViewContent?> BuildViewAsync(string viewId, CancellationToken ct)
    {
        if (string.Equals(viewId, MatterEndpointView.ViewId, StringComparison.Ordinal))
        {
            var nodes = await _fabricStore.GetNodesAsync(ct).ConfigureAwait(false);
            var packs = await BuildVendorPackViewAsync(nodes, ct).ConfigureAwait(false);
            var values = await BuildValueViewAsync(ct).ConfigureAwait(false);
            return new PluginViewContent("Markdown", MatterEndpointView.Render(nodes, packs, values));
        }

        if (!string.Equals(viewId, StatusViewId, StringComparison.Ordinal))
            return null;

        var markdown = await BuildStatusMarkdownAsync(ct).ConfigureAwait(false);
        return new PluginViewContent("Markdown", markdown);
    }

    private static string PeerHoldsSessionNote(string subject) =>
        "_This replica does not hold the adapter session, so it receives none of the adapter's frames — "
        + $"{subject} is reported by the replica that holds it._";

    private static IEnumerable<(ulong NodeId, MatterNodeHealth Health)> HealthNodes(MatterSessionHealthSnapshot? health)
    {
        if (health is null) yield break;
        foreach (var (key, node) in health.Nodes)
            if (ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var nodeId))
                yield return (nodeId, node);
    }

    private static string SubscriptionCell(MatterSessionHealthSnapshot health, ulong nodeId, DateTimeOffset nowUtc)
    {
        if (!health.Nodes.TryGetValue(nodeId.ToString(CultureInfo.InvariantCulture), out var node)
            || node.LastPushUtc is not { } lastPush)
        {
            return "**no traffic yet**";
        }

        var age = nowUtc - lastPush;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        return age < FreshnessWindowFromGrant(node.GrantedMaxIntervalSeconds)
            ? $"ok ({(int)age.TotalSeconds}s ago)"
            : $"**STALE ({(int)age.TotalMinutes}m ago)** — events are being lost";
    }

    internal MatterSessionHealthSnapshot SnapshotSessionHealth()
    {
        var nodeIds = new HashSet<ulong>(_nodePushFreshness.Keys);
        nodeIds.UnionWith(_nodeLivenessAt.Keys);
        nodeIds.UnionWith(_nodeGrantedMaxInterval.Keys);
        nodeIds.UnionWith(_nodeUnreachableBackoff.Keys);
        nodeIds.UnionWith(_nodeReachability.Keys);

        var nodes = new Dictionary<string, MatterNodeHealth>(nodeIds.Count, StringComparer.Ordinal);
        foreach (var nodeId in nodeIds)
        {
            var reachability = ReachabilityOf(nodeId);
            var hasBackoff = _nodeUnreachableBackoff.TryGetValue(nodeId, out var backoff);
            nodes[nodeId.ToString(CultureInfo.InvariantCulture)] = new MatterNodeHealth(
                LastPushUtc: _nodePushFreshness.TryGetValue(nodeId, out var push) ? push : null,
                LastLivenessUtc: LastLivenessAt(nodeId),
                GrantedMaxIntervalSeconds: _nodeGrantedMaxInterval.TryGetValue(nodeId, out var granted)
                    ? (int)granted.TotalSeconds
                    : null,
                Failures: hasBackoff ? backoff.Failures : null,
                NextAttemptAtUtc: hasBackoff ? backoff.NextAttemptAtUtc : null,
                HasNoKnownAddress: NodeHasNoKnownAddress(nodeId),
                TimeOfflineMs: reachability?.TimeOfflineMs,
                IsResolving: reachability?.IsResolving)
            {
                NoRoutePrefix = NodeHasNoKnownAddress(nodeId) ? NoRoutePrefixOf(reachability, _lastThreadStatus) : null,
            };
        }

        return new MatterSessionHealthSnapshot(
            MatterSessionHealth.CurrentSchemaVersion,
            Environment.MachineName,
            _timeProvider.GetUtcNow(),
            _healthStatus.ToString(),
            _healthMessage,
            _lastThreadStatus,
            nodes)
        {
            AdapterHeardAtUtc = Interlocked.Read(ref _lastAdapterMessageTicks) is var ticks && ticks > 0
                ? new DateTimeOffset(ticks, TimeSpan.Zero)
                : null,
            AdapterProcessId = Volatile.Read(ref _lastAdapterProcessId),
        };
    }

    internal async Task FlushSessionHealthAsync(CancellationToken ct)
    {
        if (_healthCache is null) return;

        var now = _timeProvider.GetUtcNow();
        var heartbeatDue = now - _lastHealthPublishAt >= SessionHealthHeartbeat;
        ObserveNodeHealthEdges(now);
        if (!_healthDirty && !heartbeatDue) return;
        if (now - _lastNotHolderVerdictAt < SessionHealthHeartbeat) return;

        var ownership = await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false);
        if (ownership != WorkloadSessionOwnership.Local &&
            !(ownership == WorkloadSessionOwnership.Unknown && AdapterSpokeWithinWatchdogWindow()))
        {
            _lastNotHolderVerdictAt = now;
            return;
        }

        try
        {
            _healthDirty = false;
            await _healthCache
                .SetAsync(MatterSessionHealth.CacheKey, MatterSessionHealth.Serialize(SnapshotSessionHealth()),
                    SessionHealthTtl, ct)
                .ConfigureAwait(false);
            _lastHealthPublishAt = now;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _healthDirty = true;
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Could not publish session health for the other replicas; the "
                + "diagnostics view falls back to reporting that it cannot observe this.", _instanceId);
        }
    }

    private void ObserveNodeHealthEdges(DateTimeOffset now)
    {
        foreach (var (nodeId, pushAt) in _nodePushFreshness)
        {
            var fresh = now - pushAt < FreshnessWindowFor(nodeId);
            if (_lastObservedNodeFreshness.TryGetValue(nodeId, out var previous) && previous != fresh)
                MarkSessionHealthDirty();
            _lastObservedNodeFreshness[nodeId] = fresh;
            ObserveNoAddressEdge(nodeId);
        }
        foreach (var (nodeId, _) in _nodeLivenessAt) ObserveNoAddressEdge(nodeId);
        foreach (var (nodeId, _) in _nodeReachability) ObserveNoAddressEdge(nodeId);

        foreach (var (nodeId, _) in _lastObservedNodeFreshness)
        {
            if (_nodePushFreshness.ContainsKey(nodeId)) continue;
            _lastObservedNodeFreshness.TryRemove(nodeId, out _);
            _lastObservedNoKnownAddress.TryRemove(nodeId, out _);
            MarkSessionHealthDirty();
        }
    }

    private void ObserveNoAddressEdge(ulong nodeId)
    {
        var noAddress = NodeHasNoKnownAddress(nodeId);
        if (_lastObservedNoKnownAddress.TryGetValue(nodeId, out var previous) && previous != noAddress)
            MarkSessionHealthDirty();
        _lastObservedNoKnownAddress[nodeId] = noAddress;
    }

    private async Task RunSessionHealthPublishLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(SessionHealthFlushInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await FlushSessionHealthAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[MatterPlugin:{InstanceId}] A publish tick failed; the loop continues.", _instanceId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private const string PeerOwnedNoVerdictMessage =
        "The Matter adapter session is held by another replica, which has published no health this one can "
        + "read. This replica receives no adapter frames, so it cannot answer for the adapter itself.";

    private async Task AdoptSessionOwnerHealthAsync(CancellationToken ct)
    {
        var published = await ReadPublishedSessionHealthAsync(ct).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();

        var speaksForTheAdapter =
            published is not null && now - published.ObservedAtUtc <= SessionHealthStaleAfter;

        if (speaksForTheAdapter && published!.ThreadStatus is { } ownerThread)
            DropCachedThreadDatasetIfStale(ownerThread);

        if (speaksForTheAdapter && published!.AdapterProcessId is { } ownerProcess
            && !string.Equals(Interlocked.Exchange(ref _ownerAdapterProcessId, ownerProcess), ownerProcess, StringComparison.Ordinal))
            ForgetCachedThreadDataset();

        if (speaksForTheAdapter && Enum.TryParse<PluginHealthStatus>(published!.OwnerHealthStatus, out var owned))
        {
            SetHealth(owned, string.IsNullOrWhiteSpace(published.OwnerHealthMessage)
                ? $"Reported by the replica holding the adapter session ({published.ObservedBy})."
                : $"{published.OwnerHealthMessage} (observed by {published.ObservedBy})");
            _healthCheckedAt = now;
            return;
        }

        SetHealth(PluginHealthStatus.Unknown, PeerOwnedNoVerdictMessage);
        _healthCheckedAt = now;
    }

    private async Task<MatterSessionHealthSnapshot?> ReadFreshPublishedSessionHealthAsync(CancellationToken ct)
    {
        var published = await ReadPublishedSessionHealthAsync(ct).ConfigureAwait(false);
        return published is not null && _timeProvider.GetUtcNow() - published.ObservedAtUtc <= SessionHealthStaleAfter
            ? published
            : null;
    }

    private async Task<MatterSessionHealthSnapshot?> ReadPublishedSessionHealthAsync(CancellationToken ct)
    {
        if (_healthCache is null) return null;

        try
        {
            return MatterSessionHealth.Deserialize(
                await _healthCache.GetAsync(MatterSessionHealth.CacheKey, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Could not read the session owner's published health; the view "
                + "reports that it cannot observe this rather than guessing.", _instanceId);
            return null;
        }
    }

    internal static async Task<T?> WaitAtMostAsync<T>(
        Task<T> work, TimeSpan budget, CancellationToken ct, TimeProvider? time = null)
        where T : class
    {
        var finished = await Task.WhenAny(work, Task.Delay(budget, time ?? TimeProvider.System, ct)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, work))
        {
            _ = work.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            return null;
        }

        return await work.ConfigureAwait(false);
    }

    internal static readonly TimeSpan HostViewBudget = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan HostViewMargin = TimeSpan.FromMilliseconds(500);

    internal static TimeSpan FirmwareWaitBudget(TimeSpan elapsed)
    {
        var left = HostViewBudget - HostViewMargin - elapsed;
        if (left <= TimeSpan.Zero) return TimeSpan.Zero;
        return left < FirmwareWaitCap ? left : FirmwareWaitCap;
    }

    private static readonly TimeSpan FirmwareWaitCap = TimeSpan.FromMilliseconds(1500);

    private async Task AppendFirmwareUpdatesAsync(
        System.Text.StringBuilder sb, TimeSpan elapsedSoFar, CancellationToken ct)
    {
        sb.AppendLine("## Firmware updates");
        sb.AppendLine();

        MatterOtaAvailableResponse? response;
        try
        {
            response = await WaitAtMostAsync(OtaAvailableAsync(null, CancellationToken.None), FirmwareWaitBudget(elapsedSoFar), ct, _timeProvider)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sb.AppendLine("_Firmware information unavailable — the adapter did not answer. This says nothing "
                + "about the devices' firmware._");
            sb.AppendLine();
            return;
        }

        if (response is null)
        {
            sb.AppendLine("_Firmware information unavailable — the adapter did not answer in time. This says "
                + "nothing about the devices' firmware._");
            sb.AppendLine();
            return;
        }

        if (!response.Success)
        {
            sb.AppendLine($"_Firmware information unavailable: {MarkdownCell(response.ErrorMessage ?? response.ErrorCode ?? "no reason given")}._");
            sb.AppendLine();
            return;
        }

        if (response.Updates.Length == 0)
        {
            sb.AppendLine("_No updates known. A device is listed here only once an update has been found for "
                + "it: absence means it is the newest published, that its vendor has published nothing to the "
                + "compliance ledger, that it has not been checked yet, that the version it is running could "
                + "not be read, or that the image held for it is no longer newer than what it runs._");
            sb.AppendLine();
            return;
        }

        sb.AppendLine("| Node | Running | Available | Size | Release notes |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var update in response.Updates.OrderBy(entry => entry.NodeId))
        {
            var size = update.ImageSizeBytes is { } bytes
                ? $"{bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} B"
                : "unknown";
            var notes = string.IsNullOrWhiteSpace(update.ReleaseNotesUrl)
                ? "—"
                : MarkdownCell(update.ReleaseNotesUrl);
            sb.AppendLine(
                $"| {update.NodeId} "
                + $"| {MarkdownCell(OtaVersionText(update.CurrentSoftwareVersion, update.CurrentSoftwareVersionString))} "
                + $"| {MarkdownCell(OtaVersionText(update.AvailableSoftwareVersion, update.AvailableSoftwareVersionString))} "
                + $"| {size} | {notes} |");
        }

        sb.AppendLine();
        sb.AppendLine($"_Install one with the \"{new MatterOtaActionFlow(this).Label}\" action. The device "
            + "downloads and verifies the image itself, then reboots into it._");
        sb.AppendLine();
    }

    private static string OtaVersionText(uint version, string? versionString) =>
        string.IsNullOrWhiteSpace(versionString)
            ? version.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : versionString;

    private async Task<string> BuildStatusMarkdownAsync(CancellationToken ct)
    {
        var startedAt = _timeProvider.GetUtcNow();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# Matter");
        sb.AppendLine();

        var peerHoldsSession =
            await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote;

        var renderedAtUtc = _timeProvider.GetUtcNow();
        var published = peerHoldsSession ? await ReadPublishedSessionHealthAsync(ct).ConfigureAwait(false) : null;

        var publishedSpeaksForTheNodes =
            published is not null && renderedAtUtc - published.ObservedAtUtc <= SessionHealthStaleAfter;

        var health = peerHoldsSession
            ? (publishedSpeaksForTheNodes ? published : null)
            : SnapshotSessionHealth();
        var blind = health is null;

        sb.AppendLine("## Fabric");
        sb.AppendLine();
        var fabric = await _fabricStore.GetFabricAsync(ct).ConfigureAwait(false);
        if (fabric is null)
        {
            sb.AppendLine("_No fabric yet — commission a device to create the Matter fabric._");
        }
        else
        {
            sb.AppendLine($"- **Label:** {MatterFabricLabels.Reeve}");
            sb.AppendLine($"- **Created:** {fabric.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC");
        }
        sb.AppendLine();

        await AppendReplicationSectionAsync(sb, ct).ConfigureAwait(false);

        sb.AppendLine("## Thread");
        sb.AppendLine();
        var thread = health?.ThreadStatus;
        var imported = (await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false)).Network;
        if (blind)
        {
            sb.AppendLine(PeerHoldsSessionNote("Thread status"));
            foreach (var line in MatterThreadStatusView.MarkdownLines(null, imported, false)) sb.AppendLine(line);
        }
        else
        {
            var shadowed = imported is not null && thread is not null
                && thread.Source is not (MatterThreadSources.None or MatterThreadSources.Imported);
            foreach (var line in MatterThreadStatusView.MarkdownLines(thread, imported, shadowed)) sb.AppendLine(line);
        }
        sb.AppendLine();

        if (!blind)
        {
            var routerLines = MatterBorderRouterView.MarkdownLines(thread);
            foreach (var line in routerLines) sb.AppendLine(line);
            if (routerLines.Count > 0) sb.AppendLine();
        }

        await AppendFirmwareUpdatesAsync(sb, _timeProvider.GetUtcNow() - startedAt, ct).ConfigureAwait(false);

        sb.AppendLine("## Reachability");
        sb.AppendLine();
        var backoffs = HealthNodes(health)
            .Where(n => n.Health.Failures is not null)
            .Select(n => (n.NodeId, Failures: n.Health.Failures!.Value, NextAttemptAtUtc: n.Health.NextAttemptAtUtc ?? default))
            .OrderBy(x => x.NodeId)
            .ToList();

        if (blind)
        {
            sb.AppendLine(PeerHoldsSessionNote("reachability"));
        }
        else if (backoffs.Count == 0)
        {
            sb.AppendLine("_All commissioned devices are answering._");
        }
        else
        {
            sb.AppendLine("| Node ID | Failed polls | Next attempt |");
            sb.AppendLine("| --- | --- | --- |");
            foreach (var (nodeId, failures, nextAttempt) in backoffs)
                sb.AppendLine($"| `{nodeId}` (`0x{nodeId:X}`) | {failures} | {nextAttempt:yyyy-MM-dd HH:mm} UTC |");
        }
        sb.AppendLine();

        var addressless = HealthNodes(health)
            .Where(n => n.Health.HasNoKnownAddress)
            .OrderBy(n => n.NodeId)
            .ToList();
        var nodes = await _fabricStore.GetNodesAsync(ct).ConfigureAwait(false);
        if (addressless.Count > 0)
        {
            var unresolvedSince = nodes
                .Where(n => n.FirstUnresolvedAtUtc is not null)
                .ToDictionary(n => n.NodeId, n => n.FirstUnresolvedAtUtc!.Value);

            sb.AppendLine("### No operational address");
            sb.AppendLine();
            sb.AppendLine(
                "_The adapter's cache holds no address for these — they are unreachable, not asleep. The Cause column "
                + "says whether the route to the node's Thread mesh is known to be missing._");
            sb.AppendLine();
            sb.AppendLine(
                "_\"Offline for\" is the adapter's own measure and resets when the adapter does. \"Unresolved for\" "
                + "is measured from the first moment this plugin saw the node lose its address and is persisted, so it "
                + "survives a restart of either — which is the only way to tell a device unplugged for an hour from "
                + "one that has been gone for weeks._");
            sb.AppendLine();
            sb.AppendLine("| Node ID | Offline for | Unresolved for | Resolving | Cause |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var (nodeId, node) in addressless)
            {
                var offline = TimeSpan.FromMilliseconds(node.TimeOfflineMs ?? 0);
                var unresolved = unresolvedSince.TryGetValue(nodeId, out var since)
                    ? DescribeUnresolvedSpan(renderedAtUtc - since)
                    : "—";
                sb.AppendLine(
                    $"| `{nodeId}` (`0x{nodeId:x}`) | {(offline == TimeSpan.Zero ? "—" : $"{offline.TotalMinutes:F0} min")} "
                    + $"| {unresolved} | {(node.IsResolving == true ? "yes" : "no")} "
                    + $"| {(node.NoRoutePrefix is { } noRoute ? $"no route to its Thread mesh (prefix {noRoute})" : "address unknown")} |");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Adapter store");
        sb.AppendLine();
        MatterKvStoreStatus? kvStatus = null;
        string? kvError = null;
        try
        {
            kvStatus = await _kvStore.ReadStatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            kvError = ex.Message;
        }

        if (kvError is not null)
        {
            sb.AppendLine($"⚠ The persisted store could not be read: {kvError}");
        }
        else if (kvStatus is null)
        {
            sb.AppendLine("_Nothing persisted yet — a fresh install, or the 'storage' capability is not granted._");
        }
        else
        {
            sb.AppendLine($"**Generation:** {kvStatus.Generation}");
            sb.AppendLine($"**Last writer:** `{kvStatus.WriterId}`");
            sb.AppendLine($"**Updated:** {kvStatus.UpdatedUtc:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"**Size:** {kvStatus.StoreBytes:N0} bytes");
            sb.AppendLine();
            sb.AppendLine(
                "_Generation counts successful saves. A restore that lands on generation 1 has built a NEW "
                + "fabric rather than recovered the old one._");
        }
        sb.AppendLine();

        sb.AppendLine("## Commissioned devices");
        sb.AppendLine();
        if (nodes.Count == 0)
        {
            sb.AppendLine("_No devices commissioned yet._");
        }
        else
        {
            var nowUtc = _timeProvider.GetUtcNow();
            sb.AppendLine("| Device | Node ID | Vendor | Product | Device type | ICD | Subscription | Commissioned |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (var node in nodes)
            {
                var subscription = blind ? "—" : SubscriptionCell(health!, node.NodeId, nowUtc);

                sb.AppendLine(
                    $"| {MarkdownCell(FriendlyNameFor(node))} " +
                    $"| `{node.NodeId}` (`0x{node.NodeId:X}`) " +
                    $"| `0x{node.VendorId:X4}` " +
                    $"| `0x{node.ProductId:X4}` " +
                    $"| `0x{node.DeviceTypeId:X4}` " +
                    $"| {(node.IsIcd ? IcdKind(node) : "no")} " +
                    $"| {subscription} " +
                    $"| {node.CommissionedAtUtc:yyyy-MM-dd HH:mm} UTC |");
            }

            if (blind)
            {
                sb.AppendLine();
                sb.AppendLine(PeerHoldsSessionNote("subscription health"));

                if (published is not null)
                {
                    var silentFor = renderedAtUtc - published.ObservedAtUtc;
                    sb.AppendLine();
                    sb.AppendLine(
                        $"⚠ The last observation, from `{published.ObservedBy}`, is "
                        + $"{(int)Math.Max(0, silentFor.TotalMinutes)} min old — the replica holding the "
                        + "adapter session has stopped publishing. That is a fault in THIS hub, not in the devices.");
                }
            }
            else if (peerHoldsSession)
            {
                var observedAgo = renderedAtUtc - health!.ObservedAtUtc;
                sb.AppendLine();
                sb.AppendLine(
                    $"_Observed by `{health.ObservedBy}`, the replica holding the adapter session, "
                    + $"{(int)Math.Max(0, observedAgo.TotalSeconds)}s ago._");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## Fabric admin");
        sb.AppendLine();
        if (fabric is null || nodes.Count == 0)
        {
            sb.AppendLine("_No fabric yet — commission a device to create the Matter fabric._");
        }
        else
        {
            sb.AppendLine($"- **Nodes commissioned:** {nodes.Count}");
            sb.AppendLine("- Use **\"Manage admins\"** to enumerate live fabrics and remove foreign admin fabrics.");

            var aclSummary = await TryReadAclAdminSummaryAsync(nodes[0].NodeId, ct).ConfigureAwait(false);
            if (aclSummary is { } acl)
            {
                sb.AppendLine(
                    $"- **AccessControl (node `{nodes[0].NodeId}` / `0x{nodes[0].NodeId:X}`):** " +
                    $"controller admin entry present: {(acl.HasControllerAdminEntry ? "yes" : "**no** ⚠")} " +
                    $"(ACL entries: {acl.EntryCount})");
                if (!acl.HasControllerAdminEntry)
                {
                    sb.AppendLine("  - ⚠ The controller's own Administer entry was NOT found in this node's ACL — " +
                                  "this hub may have lost admin access to the device.");
                }
            }
            else
            {
                sb.AppendLine("- _AccessControl entry not read (node offline or ACL unavailable)._");
            }
        }

        return sb.ToString();
    }

    public IReadOnlyCollection<PluginNavEntryDescriptor> NavigationEntries =>
        [new PluginNavEntryDescriptor("Matter", StatusViewId, null)];

    public Task IngestAdapterDataFrameAsync(string dataKind, string payloadJson, CancellationToken cancellationToken = default)
        => HandleAdapterDataFrameAsync(dataKind, payloadJson);

    internal async Task HandleAdapterDataFrameAsync(string dataKind, string payloadJson)
    {
        var receivedAt = _timeProvider.GetUtcNow();
        _lastEventAt = DateTimeOffset.UtcNow;
        ClearWatchdogDegradedIfActive();
        _lastAdapterMessageAt = receivedAt;
        Interlocked.Exchange(ref _lastAdapterMessageTicks, _lastAdapterMessageAt.UtcTicks);
        _adapterMessageEverReceived = true;

        if (dataKind == MatterAdapterSessionFrames.DataKinds.AdapterHealth)
        {
            HandleAdapterHealthAsync(payloadJson);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterClusterSubscribeEvent) is { } evt)
            {
                MarkSubscriptionAlive(evt.NodeId, receivedAt);
                await HandleClusterEventAsync(evt, receivedAt, CancellationToken.None);
            }
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterSubscriptionKeepAliveEvent) is { } keepAlive)
                MarkSubscriptionAlive(keepAlive.NodeId, receivedAt);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterSubscriptionEstablishedEvent) is { } established)
            {
                RecordGrantedMaxInterval(established.NodeId, established.GrantedMaxIntervalSeconds);
                MarkSubscriptionAlive(established.NodeId, receivedAt);
            }
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.ClusterEvent)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterClusterEventReceived) is { } clusterEvt)
                await HandleMatterClusterEventReceivedAsync(clusterEvt, receivedAt);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.CameraSignal)
        {
            await RouteCameraSignalAsync(payloadJson);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.NodeReachability)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterNodeReachabilityEvent) is { Nodes: { } reported })
                await RecordNodeReachabilityAsync(
                    reported.Where(report => report is not null).ToList(), receivedAt, CancellationToken.None);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.ThreadStatus)
        {
            var status = WithoutNullBorderRouters(DeserializeAdapterPayload(payloadJson, Wire.MatterThreadStatusEvent));
            if (status is not null && string.IsNullOrWhiteSpace(status.Source))
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Dropped a Thread status that names no source.", _instanceId);
            }
            else if (status is not null)
            {
                await RunThreadStatusEffectsAsync(status, ApplyThreadStatus(status, receivedAt), receivedAt);
                NameRoutesMissingForWarnedNodes(status);
            }
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.IcdCheckin)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterIcdCheckinEvent) is { } checkin)
            {
                ApplyIcdCheckin(checkin, receivedAt);

                try
                {
                    await ResubscribeIfSubscriptionUnprovenAsync(
                        checkin.NodeId, "ICD check-in", CancellationToken.None, ResubscribeTrigger.IcdCheckin);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex,
                        "[MatterPlugin:{InstanceId}] Node {NodeId}: check-in-triggered resubscribe failed; "
                        + "the poll loop will retry.", _instanceId, checkin.NodeId);
                }
            }
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus)
        {
            if (DeserializeAdapterPayload(payloadJson, Wire.MatterBleProxyLinkStatusEvent) is { } status)
            {
                _bleCertificateIssue.Want(!status.IsConnected
                    && status.ErrorReason == Reeve.Matter.Protocol.ErrorReasonCodes.CertificateUntrusted);
                await ReconcileIssueAsync(
                    _bleCertificateIssue, "BLE proxy certificate not trusted", CertificateFixHint).ConfigureAwait(false);
                _blePlaintextIssue.Want(!status.IsConnected
                    && status.ErrorReason == Reeve.Matter.Protocol.ErrorReasonCodes.PlainTransportRefused);
                await ReconcileIssueAsync(
                    _blePlaintextIssue, "BLE proxy refused: TLS is required and the address is plain ws://",
                    PlaintextBleProxyFixHint).ConfigureAwait(false);
            }
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.KvRequest)
        {
            await HandleKvRequestAsync(payloadJson).ConfigureAwait(false);
        }
        else if (dataKind == MatterAdapterSessionFrames.DataKinds.AdapterStarted)
        {
            var firstAnnouncement = Interlocked.Exchange(ref _awaitingSessionAnnouncement, 0) == 1;
            var newProcess = DeserializeAdapterPayload(payloadJson, Wire.MatterAdapterStartedEvent) is { } started
                && !string.IsNullOrEmpty(started.ProcessId)
                && OnAdapterStarted(started);
            if (firstAnnouncement || newProcess) RequestFabricVerification();
        }
    }

    private enum ThreadStatusTransition { None, WentOffline, CameOnline }

    private ThreadStatusTransition ApplyThreadStatus(MatterThreadStatusEvent status, DateTimeOffset receivedAt)
    {
        var wasOnline = _lastThreadStatus?.IsOnline;
        var previousName = _lastThreadStatus?.NetworkName;
        var changed = !ThreadStatusStateEquals(_lastThreadStatus, status);
        _lastThreadStatus = status;
        Interlocked.Exchange(ref _lastThreadStatusReceivedUtcTicks, receivedAt.UtcTicks);
        if (changed) MarkObservationCheckpointChanged();
        DropCachedThreadDatasetIfStale(status, previousName);
        if (changed) MarkSessionHealthDirty();

        var transition = ThreadStatusTransition.None;
        if (wasOnline == true && !status.IsOnline)
        {
            _lastOnlineState = false;
            transition = ThreadStatusTransition.WentOffline;
        }
        else if (_lastOnlineState != true && status.IsOnline)
        {
            _lastOnlineState = true;
            transition = ThreadStatusTransition.CameOnline;
        }
        else if (status.IsOnline)
        {
            _lastOnlineState = true;
        }

        return transition;
    }

    private static bool ThreadStatusStateEquals(MatterThreadStatusEvent? left, MatterThreadStatusEvent right) =>
        left is not null && left.IsOnline == right.IsOnline
        && left.NetworkName == right.NetworkName
        && left.OtbrVersion == right.OtbrVersion && left.Role == right.Role
        && left.RouterCount == right.RouterCount && left.ChildCount == right.ChildCount
        && left.Source == right.Source && left.Transport == right.Transport && left.Error == right.Error
        && left.ErrorReason == right.ErrorReason
        && left.ConfiguredExtendedPanId == right.ConfiguredExtendedPanId
        && left.ConfiguredBorderAgentId == right.ConfiguredBorderAgentId
        && RouteDiagnosticStateEquals(left.RouteDiagnostic, right.RouteDiagnostic)
        && (left.BorderRouters ?? (IReadOnlyList<MatterBorderRouter>)Array.Empty<MatterBorderRouter>())
            .Zip(right.BorderRouters ?? Array.Empty<MatterBorderRouter>())
            .All(pair => BorderRouterStateEquals(pair.First, pair.Second))
        && (left.BorderRouters?.Count ?? 0) == (right.BorderRouters?.Count ?? 0);

    /// <summary>
    /// JSON null overrides the declared defaults, so a frame can carry a null router or a router with null addresses even
    /// though the contract says neither happens. Everything downstream reads them as non-null, so they are dropped and
    /// defaulted here, once, instead of throwing out of the frame handler.
    /// </summary>
    internal static MatterThreadStatusEvent? WithoutNullBorderRouters(MatterThreadStatusEvent? status) =>
        status?.BorderRouters is not { } routers
            || routers.All(router => router is not null && router.Addresses is not null)
            ? status
            : status with
            {
                BorderRouters = routers
                    .Where(router => router is not null)
                    .Select(router => router.Addresses is null ? router with { Addresses = [] } : router)
                    .ToList(),
            };

    private static bool BorderRouterStateEquals(MatterBorderRouter left, MatterBorderRouter right) =>
        left.InstanceName == right.InstanceName && left.ExtendedAddress == right.ExtendedAddress
        && left.ExtendedPanId == right.ExtendedPanId && left.BorderAgentId == right.BorderAgentId
        && left.NetworkName == right.NetworkName && left.OmrPrefix == right.OmrPrefix
        && left.OmrPrefixStatus == right.OmrPrefixStatus && left.VendorName == right.VendorName
        && left.ModelName == right.ModelName && left.ThreadVersion == right.ThreadVersion
        && left.Role == right.Role && left.PartitionId == right.PartitionId
        && left.HasActiveTimestamp == right.HasActiveTimestamp && left.ActiveTimestamp == right.ActiveTimestamp
        && left.RestUrl == right.RestUrl
        && left.Addresses.SequenceEqual(right.Addresses);

    private static bool RouteDiagnosticStateEquals(MatterRouteDiagnostic? left, MatterRouteDiagnostic? right)
    {
        if (left is null || right is null) return left is null && right is null;
        var leftInterfaces = left.Interfaces ?? [];
        var rightInterfaces = right.Interfaces ?? [];
        var leftMeshes = left.Meshes ?? [];
        var rightMeshes = right.Meshes ?? [];
        return leftInterfaces.Count == rightInterfaces.Count && leftMeshes.Count == rightMeshes.Count
            && leftInterfaces.Zip(rightInterfaces).All(pair => pair.First is null
                ? pair.Second is null
                : pair.Second is not null && pair.First.Name == pair.Second.Name
                    && pair.First.AcceptRa == pair.Second.AcceptRa && pair.First.Forwarding == pair.Second.Forwarding
                    && pair.First.AcceptRaRtInfoMaxPlen == pair.Second.AcceptRaRtInfoMaxPlen
                    && pair.First.AcceptRaRtrPref == pair.Second.AcceptRaRtrPref)
            && leftMeshes.Zip(rightMeshes).All(pair => pair.First is null
                ? pair.Second is null
                : pair.Second is not null && pair.First.ExtendedPanId == pair.Second.ExtendedPanId
                    && pair.First.NetworkName == pair.Second.NetworkName && pair.First.Prefix == pair.Second.Prefix
                    && pair.First.Routed == pair.Second.Routed && pair.First.Reason == pair.Second.Reason
                    && (pair.First.RouterAddresses ?? []).SequenceEqual(pair.Second.RouterAddresses ?? []));
    }

    private async Task RunThreadStatusEffectsAsync(
        MatterThreadStatusEvent status, ThreadStatusTransition transition, DateTimeOffset receivedAt)
    {
        try { await UpdateImportedThreadNetworkStalenessAsync(status, receivedAt, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update imported Thread network status for instance {InstanceId}.", _instanceId);
        }

        _threadCertificateIssue.Want(status.ErrorReason == Reeve.Matter.Protocol.ErrorReasonCodes.CertificateUntrusted);
        await ReconcileIssueAsync(
            _threadCertificateIssue,
            status.Error ?? "border router certificate not trusted",
            status.Transport == MatterThreadTransports.Ssh ? HostKeyFixHint : CertificateFixHint).ConfigureAwait(false);

        var kind = MatterThreadStatusView.Classify(status);
        ApplyThreadHealth(MatterThreadStatusView.DegradedMessage(status), receivedAt);

        var audits = MatterThreadStatusView.AuditsBorderRouterTransitions(kind);
        if (transition == ThreadStatusTransition.WentOffline && audits)
        {
            _logger.LogWarning("[MatterPlugin:{InstanceId}] Thread Border Router went offline: {Error}",
                _instanceId, status.Error ?? "no reason given");
            await _host.AuditSink.WriteAsync(
                "matter.thread.border_router.offline", "PluginInstance", _instanceId,
                metadata: new { source = status.Source, transport = status.Transport, error = status.Error },
                cancellationToken: CancellationToken.None);
        }
        else if (transition == ThreadStatusTransition.CameOnline && audits)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Thread Border Router came online.{Mesh}", _instanceId, MeshSummary(status));
            await _host.AuditSink.WriteAsync(
                "matter.thread.border_router.online", "PluginInstance", _instanceId,
                metadata: new { source = status.Source, transport = status.Transport, networkName = status.NetworkName },
                cancellationToken: CancellationToken.None);
        }
    }

    private const string CertificateFixHint =
        "If the certificate is not trusted, add its CA to Tls__TrustedCaCertificates, restart the host, then redeploy the Matter adapter (on the Manual workload provider, render the artifacts again and deploy them); if it is expired or has the wrong host name, fix the certificate on the device.";

    private const string PlaintextBleProxyFixHint =
        "bleProxyTransport is tls (the default) and bleProxyEndpoint is plain ws://, so the adapter does not dial it and Bluetooth commissioning is off. Start reeve-ble-proxy with REEVE_BLE_PROXY_TLS_CERT and REEVE_BLE_PROXY_TLS_KEY and change bleProxyEndpoint to wss://, or set bleProxyTransport to plain (and REEVE_BLE_PROXY_TRANSPORT=plain on the proxy) to use plain ws:// on a network you trust.";

    private const string HostKeyFixHint =
        "The router presented an SSH host key other than the pinned one. If you did not replace the router's host keys, treat this as a possible impersonation; otherwise set threadBorderRouterSshHostKey to the new fingerprint.";

    private async Task ReconcileIssueAsync(MatterLatchedIssue issue, string message, string fixHint)
    {
        try
        {
            await issue.ReconcileAsync(
                () => _host.IssueRegistry.RaiseIssueAsync(issue.Code,
                    Reeve.PluginAbstractions.Repairs.IssueSeverity.Error, message,
                    fixHint: fixHint,
                    cancellationToken: CancellationToken.None),
                () => _host.IssueRegistry.ClearIssueAsync(issue.Code, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Failed to update issue {IssueCode}; a later status will retry.", _instanceId, issue.Code);
        }
    }

    private void ApplyThreadHealth(string? degradedMessage, DateTimeOffset at)
    {
        if (degradedMessage is not null)
        {
            SetHealth(PluginHealthStatus.Degraded, degradedMessage);
            _healthCheckedAt = at;
            _threadDegradedMessage = degradedMessage;
            return;
        }

        var ours = _threadDegradedMessage is { } raised && string.Equals(_healthMessage, raised, StringComparison.Ordinal);
        if (_healthStatus == PluginHealthStatus.Degraded
            && (ours || string.Equals(_healthMessage, AwaitingFirstHeartbeatMessage, StringComparison.Ordinal)))
        {
            SetHealth(PluginHealthStatus.Healthy, AdapterReachableMessage);
            _healthCheckedAt = at;
        }

        _threadDegradedMessage = null;
    }

    private void ApplyIcdCheckin(MatterIcdCheckinEvent checkin, DateTimeOffset receivedAt)
    {
        if (_removedNodeIds.ContainsKey(checkin.NodeId)) return;
        MarkNodeAnswered(checkin.NodeId, Interlocked.Read(ref _freshReadGeneration));
        var wasFresh = LastLivenessAt(checkin.NodeId) is { } previous
            && receivedAt - previous < FreshnessWindowFor(checkin.NodeId);
        _nodeLivenessAt[checkin.NodeId] = receivedAt;
        if (!wasFresh) MarkSessionHealthDirty();
    }

    private static string MeshSummary(MatterThreadStatusEvent status)
    {
        var parts = new List<string>(2);
        if (status.ChildCount is { } children)
            parts.Add($"children {children}");
        if (status.RouterCount is { } routers)
            parts.Add($"routers {routers}");

        return parts.Count == 0 ? string.Empty : $" Mesh: {string.Join(", ", parts)}.";
    }

    private async Task RecordNodeReachabilityAsync(
        IReadOnlyList<MatterNodeReachability> reported, DateTimeOffset receivedAt, CancellationToken ct)
    {
        foreach (var edge in ApplyNodeReachability(reported, receivedAt))
            await RunReachabilityEdgeEffectsAsync(edge, receivedAt, ct).ConfigureAwait(false);
    }

    private readonly record struct ReachabilityEdge(
        MatterNodeReachability Report, bool UnresolvedOpened, bool UnresolvedClosed, bool WarnOpened,
        bool WarnClosed, bool ProvenAlive);

    private List<ReachabilityEdge> ApplyNodeReachability(
        IReadOnlyList<MatterNodeReachability> reported, DateTimeOffset receivedAt)
    {
        var edges = new List<ReachabilityEdge>(reported.Count);
        foreach (var report in reported)
        {
            if (_removedNodeIds.ContainsKey(report.NodeId)) continue;
            var changed = !_nodeReachability.TryGetValue(report.NodeId, out var previous)
                || previous.Report.AddressCount != report.AddressCount
                || previous.Report.IsReachable != report.IsReachable
                || previous.Report.IsResolving != report.IsResolving;
            _nodeReachability[report.NodeId] = (report, receivedAt);
            if (changed) MarkSessionHealthDirty();

            var provenAlive = NodeProvenAliveRecently(report.NodeId, receivedAt);
            var orphaned = report.AddressCount is 0 && !provenAlive;

            var unresolvedOpened = orphaned && _unresolvedSince.TryAdd(report.NodeId, receivedAt);
            var unresolvedClosed = !orphaned && _unresolvedSince.TryRemove(report.NodeId, out _);
            var warnOpened = orphaned && _unreachableWarned.TryAdd(report.NodeId, 0);
            var warnClosed = !orphaned && _unreachableWarned.TryRemove(report.NodeId, out _);
            if (warnClosed) _noRouteNamed.TryRemove(report.NodeId, out _);

            edges.Add(new ReachabilityEdge(
                report, unresolvedOpened, unresolvedClosed, warnOpened, warnClosed, provenAlive));
        }

        return edges;
    }

    private async Task RunReachabilityEdgeEffectsAsync(ReachabilityEdge edge, DateTimeOffset receivedAt, CancellationToken ct)
    {
        var report = edge.Report;
        if (edge.UnresolvedOpened)
            await StampNodeUnresolvedAsync(report.NodeId, receivedAt, ct).ConfigureAwait(false);
        else if (edge.UnresolvedClosed)
            await ClearNodeUnresolvedAsync(report.NodeId, ct).ConfigureAwait(false);

        if (edge.WarnOpened)
        {
            if (NoRoutePrefixOf(report, _lastThreadStatus) is { } noRoutePrefix)
            {
                _noRouteNamed[report.NodeId] = 0;
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} has no route to its Thread mesh (prefix {Prefix}): "
                    + "its last known address is inside that prefix and no route covers it. This is NOT a "
                    + "sleeping device. Offline for {OfflineSeconds}s.",
                    _instanceId, report.NodeId, noRoutePrefix, (report.TimeOfflineMs ?? 0) / 1000);
            }
            else
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Node {NodeId} has no operational address — the adapter can "
                    + "reach it nowhere. This is NOT a sleeping device: an ICD between check-ins still keeps "
                    + "its mDNS record and its address. Offline for {OfflineSeconds}s.",
                    _instanceId, report.NodeId, (report.TimeOfflineMs ?? 0) / 1000);
            }
        }
        else if (edge.WarnClosed)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} is reachable again ({AddressCount} address(es), "
                + "traffic {TrafficVerdict}).",
                _instanceId, report.NodeId, report.AddressCount, edge.ProvenAlive ? "fresh" : "none");
        }
    }

    private void NameRoutesMissingForWarnedNodes(MatterThreadStatusEvent status)
    {
        foreach (var nodeId in _unreachableWarned.Keys)
        {
            if (NoRoutePrefixOf(ReachabilityOf(nodeId), status) is not { } prefix
                || !_noRouteNamed.TryAdd(nodeId, 0))
                continue;

            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Node {NodeId} has no route to its Thread mesh (prefix {Prefix}): "
                + "its last known address is inside that prefix and no route covers it.",
                _instanceId, nodeId, prefix);
        }
    }

    private async Task StampNodeUnresolvedAsync(ulong nodeId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            DateTimeOffset? already = null;
            var stamped = await _fabricStore.UpdateNodeAsync(nodeId, stored =>
            {
                already = stored.FirstUnresolvedAtUtc;
                return already is null ? stored with { FirstUnresolvedAtUtc = now } : null;
            }, ct: ct).ConfigureAwait(false);

            if (already is { } stampedBefore)
            {
                _unresolvedSince[nodeId] = stampedBefore;
                return;
            }

            if (stamped is null) return;
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} lost its operational address — recording the first-unresolved "
                + "stamp so 'how long has it been gone' survives a restart of this process or of the adapter.",
                _instanceId, nodeId);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not record the first-unresolved stamp for node {NodeId}; the view "
                + "falls back to reporting only the adapter's own measure.",
                _instanceId, nodeId);
        }
    }

    private async Task ClearNodeUnresolvedAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var cleared = await _fabricStore.UpdateNodeAsync(nodeId,
                stored => stored.FirstUnresolvedAtUtc is null ? null : stored with { FirstUnresolvedAtUtc = null },
                ct: ct).ConfigureAwait(false);
            if (cleared is null) return;
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Node {NodeId} has an operational address again — clearing its "
                + "first-unresolved stamp.",
                _instanceId, nodeId);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not clear the first-unresolved stamp for node {NodeId}; it may "
                + "report a longer outage than it had until the next recovery.",
                _instanceId, nodeId);
        }
    }

    private static string DescribeUnresolvedSpan(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays} d {span.Hours} h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} h {span.Minutes} min";
        return $"{(int)span.TotalMinutes} min";
    }

    private MatterNodeReachability? ReachabilityOf(ulong nodeId)
    {
        if (!_nodeReachability.TryGetValue(nodeId, out var entry))
            return null;
        return _timeProvider.GetUtcNow() - entry.ReceivedAt > NodeReachabilityTtl ? null : entry.Report;
    }

    private bool NodeHasNoKnownAddress(ulong nodeId) =>
        ReachabilityOf(nodeId)?.AddressCount is 0 && !NodeProvenAliveRecently(nodeId);

    private bool NodeProvenAliveRecently(ulong nodeId) => NodeProvenAliveRecently(nodeId, _timeProvider.GetUtcNow());

    private bool NodeProvenAliveRecently(ulong nodeId, DateTimeOffset now) =>
        LastLivenessAt(nodeId) is { } last && now - last < FreshnessWindowFor(nodeId);

    internal static string? NoRoutePrefixOf(MatterNodeReachability? report, MatterThreadStatusEvent? status)
    {
        if (report?.LastKnownAddress is not { Length: > 0 } text
            || !System.Net.IPAddress.TryParse(text, out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            return null;

        foreach (var mesh in status?.RouteDiagnostic?.Meshes ?? [])
        {
            if (mesh is not { Routed: false, Prefix: { } prefix } || !PrefixContains(prefix, address)) continue;
            return MatterThreadStatusView.RoutePrefix(prefix);
        }

        return null;
    }

    private static bool PrefixContains(string prefix, System.Net.IPAddress address)
    {
        var parts = prefix.Split('/', 2);
        if (parts.Length != 2 || !System.Net.IPAddress.TryParse(parts[0], out var network)
            || network.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6
            || !int.TryParse(parts[1], out var length) || length is < 1 or > 128)
            return false;

        var left = network.GetAddressBytes();
        var right = address.GetAddressBytes();
        var whole = length / 8;
        if (!left.AsSpan(0, whole).SequenceEqual(right.AsSpan(0, whole))) return false;
        if (length % 8 == 0) return true;
        var mask = (byte)(0xFF << (8 - length % 8));
        return (left[whole] & mask) == (right[whole] & mask);
    }

    private string UnreadableCauseNote(StoredNode node)
    {
        if (NodeHasNoKnownAddress(node.NodeId))
            return NoRoutePrefixOf(ReachabilityOf(node.NodeId), _lastThreadStatus) is { } prefix
                ? $", no route to its Thread mesh (prefix {prefix}) — unreachable, NOT asleep"
                : ", no address — unreachable, NOT asleep";
        return node.IsIcd ? ", sleeping ICD" : string.Empty;
    }

    private async Task HandleKvRequestAsync(string payloadJson)
    {
        var request = DeserializeAdapterPayload(payloadJson, Wire.MatterKvRequest);
        if (request is null)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Unreadable KV request payload ({Length} chars); the adapter will retry.",
                _instanceId, payloadJson.Length);
            return;
        }

        MatterKvResponse response;
        try
        {
            response = await _kvStore.HandleAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[MatterPlugin:{InstanceId}] KV {Op} faulted.", _instanceId, request.Op);
            response = new MatterKvResponse(request.RequestId, Success: false,
                ErrorCode: MatterKvErrorCodes.Internal, ErrorMessage: ex.Message);
        }

        var sender = _commandSender;
        if (!_sessionReady || sender is null)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] No session to answer KV {Op} on (would have replied {ErrorCode}); "
                + "the adapter will retry and will see a timeout, not this reason.",
                _instanceId, request.Op, response.ErrorCode ?? "success");
            return;
        }

        try
        {
            var dispatch = await sender.SendAdapterCommandAsync(
                WorkloadId, MatterAdapterSessionFrames.ToKvResponseCommand(response), CancellationToken.None)
                .ConfigureAwait(false);

            if (dispatch.Outcome is not (WorkloadCommandDispatchOutcome.Delivered
                or WorkloadCommandDispatchOutcome.PartialDelivered))
            {
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] The KV {Op} reply was NOT DELIVERED ({Outcome}: {Matched} target(s), "
                    + "{Delivered} delivered, {Failed} failed) — the adapter is parked on this answer and will see a "
                    + "timeout, not this reason. A live socket that reports NoSession means shared workload presence "
                    + "holds no entry for this instance.",
                    _instanceId, request.Op, dispatch.Outcome, dispatch.Matched, dispatch.Delivered, dispatch.Failed);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not send the KV {Op} reply; the adapter will retry.",
                _instanceId, request.Op);
        }
    }

    private static bool PayloadHasProperty(string payload, string propertyName)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private async Task HandleClusterEventAsync(
        MatterClusterSubscribeEvent evt, DateTimeOffset receivedAt, CancellationToken ct)
    {
        MarkSubscriptionAlive(evt.NodeId, receivedAt);
        await RunClusterReportEffectsAsync(evt, await ApplyClusterReportAsync(evt, ct), ct);
    }

    private enum ClusterReportRoute { Availability, PartsList, ServerList, Devices }

    private readonly record struct ClusterReportRouting(ClusterReportRoute Route, IReadOnlyList<string> Targets);

    private async Task<ClusterReportRouting> ApplyClusterReportAsync(MatterClusterSubscribeEvent evt, CancellationToken ct)
    {
        var deviceSourceId = DeviceSourceId(evt.NodeId, evt.EndpointId);

        if (evt.ClusterId == MatterClusterMapper.ClusterBridgedDeviceBasicInformation && evt.AttributeId == 17u)
            return new ClusterReportRouting(ClusterReportRoute.Availability, []);

        if (evt.ClusterId == MatterClusterMapper.ClusterDescriptor
            && evt.AttributeId == 3
            && evt.EndpointId == RootEndpointId)
        {
            return new ClusterReportRouting(ClusterReportRoute.PartsList, []);
        }

        if (evt.ClusterId == MatterClusterMapper.ClusterDescriptor && evt.AttributeId == DescriptorAttrServerList)
            return new ClusterReportRouting(ClusterReportRoute.ServerList, []);

        var foldedTargets = await FoldedMeasurementTargetsAsync(evt, ct);
        var targets = foldedTargets is not null
            ? foldedTargets
            : evt.ClusterId == MatterClusterMapper.ClusterPowerSource
            && evt.EndpointId == RootEndpointId
            && _nodeBatteryTargets.TryGetValue(evt.NodeId, out var powerSourceTargets)
            && powerSourceTargets.Count > 0
                ? powerSourceTargets
                : await VendorStateTargetForReportAsync(evt.NodeId, evt.EndpointId, evt.ClusterId, ct) is { } vendorTarget
                    ? [vendorTarget]
                    : (IReadOnlyList<string>)[deviceSourceId];

        foreach (var target in targets)
            _stateAccumulator.Update(target, evt.ClusterId, evt.AttributeId, evt.ValueJson);

        return new ClusterReportRouting(ClusterReportRoute.Devices, targets);
    }

    private async Task RunClusterReportEffectsAsync(
        MatterClusterSubscribeEvent evt, ClusterReportRouting routing, CancellationToken ct)
    {
        var deviceSourceId = DeviceSourceId(evt.NodeId, evt.EndpointId);
        switch (routing.Route)
        {
            case ClusterReportRoute.Availability:
                bool? reachable = null;
                try
                {
                    if (!string.IsNullOrWhiteSpace(evt.ValueJson))
                    {
                        using var doc = JsonDocument.Parse(evt.ValueJson);
                        if (doc.RootElement.ValueKind == JsonValueKind.True) reachable = true;
                        else if (doc.RootElement.ValueKind == JsonValueKind.False) reachable = false;
                    }
                }
                catch (JsonException) { }

                if (reachable.HasValue)
                {
                    _logger.LogInformation(
                        "[MatterPlugin:{InstanceId}] Bridged device {SourceId} Reachable changed to {Online}.",
                        _instanceId, deviceSourceId, reachable.Value);
                    await _host.DeviceEvents.DeviceAvailabilityChangedAsync(deviceSourceId, reachable.Value, ct);
                }
                return;

            case ClusterReportRoute.PartsList:
                SchedulePartsListRewalk(evt.NodeId, evt.ValueJson);
                return;

            case ClusterReportRoute.ServerList:
                await HandleServerListChangeAsync(evt.NodeId, evt.EndpointId, evt.ValueJson, ct);
                return;
        }

        var rawVendorPayload = JsonSerializer.Serialize(evt, MatterPluginJson.Default.MatterClusterSubscribeEvent);
        var deviceId = await ResolveDeviceIdAsync(evt.NodeId, ct);

        foreach (var target in routing.Targets)
        {
            var friendlyName = FriendlyNameFor(target, evt.NodeId);
            if (UnchangedSinceLastEmit(target, friendlyName, online: true)) continue;
            await EmitTypedStateAsync(target, deviceId, friendlyName, rawVendorPayload, ct);
        }
    }

    private void SchedulePartsListRewalk(ulong nodeId, string? partsListValueJson)
    {
        lock (_partsListDebounceGate)
        {
            if (_partsListDebounce.TryRemove(nodeId, out var existing))
                existing.Timer.Dispose();

            var timer = _timeProvider.CreateTimer(
                static state =>
                {
                    var (plugin, node) = ((MatterPlugin Plugin, ulong NodeId))state!;
                    plugin.FirePartsListRewalk(node);
                },
                (this, nodeId),
                PartsListDebounceWindow,
                Timeout.InfiniteTimeSpan);

            _partsListDebounce[nodeId] = (timer, partsListValueJson);
        }
    }

    private void FirePartsListRewalk(ulong nodeId)
    {
        string? latestValueJson;
        lock (_partsListDebounceGate)
        {
            if (!_partsListDebounce.TryRemove(nodeId, out var entry))
                return;
            entry.Timer.Dispose();
            latestValueJson = entry.LatestValueJson;
        }

        _lastPartsListRewalkTask = Task.Run(async () =>
        {
            try
            {
                await HandlePartsListChangeAsync(nodeId, latestValueJson, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Debounced PartsList re-walk failed for node {NodeId}.",
                    _instanceId, nodeId);
            }
        });
    }

    internal Task LastPartsListRewalkTask => _lastPartsListRewalkTask;

    internal Task LastReinterviewTask => _lastReinterviewTask;

    internal async Task HandlePartsListChangeAsync(ulong nodeId, string? partsListValueJson, CancellationToken ct)
    {
        var newParts = MatterClusterMapper.ParsePartsListValue(partsListValueJson);
        if (newParts.Count == 0)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] PartsList change for node {NodeId}: new list empty — ignoring.",
                _instanceId, nodeId);
            return;
        }

        var storedNode = await _fabricStore.GetCurrentNodeAsync(nodeId, ct);
        if (storedNode is null)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] PartsList change for node {NodeId}: node not in store — ignoring.",
                _instanceId, nodeId);
            return;
        }

        var currentEndpoints = storedNode.Endpoints is { Length: > 0 } eps
            ? (IReadOnlySet<ushort>)new HashSet<ushort>(eps)
            : new HashSet<ushort>(new[] { DefaultApplicationEndpointId });

        var newPartsSet = new HashSet<ushort>(newParts);

        var foldedButtons = _buttonEndpointOrdinals.TryGetValue(nodeId, out var folded)
            ? (IReadOnlySet<ushort>)new HashSet<ushort>(folded)
            : new HashSet<ushort>();

        var vanished = currentEndpoints.Except(newPartsSet).Where(ep => ep != RootEndpointId).ToList();
        SyncStoredStrip(storedNode);
        SyncStoredMeasurementFold(storedNode);
        var strip = KnownStrip(storedNode);
        foreach (var epId in vanished)
        {
            var sourceId = DeviceSourceId(nodeId, epId);
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Dynamic PartsList: endpoint {EndpointId} vanished on node {NodeId} — emitting removal.",
                _instanceId, epId, nodeId);
            var stripSurvives = strip.Any(m => !vanished.Contains(m));
            if (!(strip.Contains(epId) && (epId != strip.Min() || stripSurvives)))
                await _host.DeviceEvents.DeviceRemovedAsync(sourceId, ct);
            _stateAccumulator.Remove(sourceId);
            _lastEmitted.TryRemove(sourceId, out _);
            _deviceFriendlyNames.TryRemove(sourceId, out _);
            _deviceTypeIds.TryRemove(sourceId, out _);
            ForgetRoomPublication(sourceId);
            _knownClassifiedSources.TryRemove(sourceId, out _);
        }

        var knownParts = storedNode.KnownPartsList is { Length: > 0 } kp
            ? (IReadOnlySet<ushort>)new HashSet<ushort>(kp)
            : new HashSet<ushort>(currentEndpoints.Concat(foldedButtons));
        var added = WalkableParts(newParts).Except(knownParts).ToList();
        var pastCeiling = CountPastWalkCeiling(newParts);
        var ceilingChanged = pastCeiling != (storedNode.EndpointsPastWalkCeiling ?? 0);
        var lostChannel = vanished.Any(strip.Contains);
        var lostFoldPart = KnownMeasurementFold(storedNode) is { } measurementFold
            && measurementFold.Members.Append(measurementFold.Anchor).Any(ep => !newPartsSet.Contains(ep));
        if (added.Count > 0 || lostChannel || lostFoldPart)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Dynamic PartsList: {Count} new endpoint(s) on node {NodeId} — re-walking.",
                _instanceId, added.Count, nodeId);
            await EmitDiscoveryForNodeAsync(storedNode, FriendlyNameFor(storedNode), ct);
        }
        else if (vanished.Count > 0 || ceilingChanged)
        {
            var trimmedEndpoints = currentEndpoints.Except(vanished).ToArray();
            var trimmedKnown = knownParts.Intersect(newPartsSet).ToArray();
            try
            {
                await _fabricStore.UpdateNodeAsync(nodeId, current => current with
                {
                    Endpoints = trimmedEndpoints,
                    KnownPartsList = trimmedKnown,
                    EndpointsPastWalkCeiling = pastCeiling > 0 ? pastCeiling : null,
                }, ct: ct);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Could not persist trimmed Endpoints for node {NodeId}.",
                    _instanceId, nodeId);
            }

            if (ceilingChanged)
                await SyncPartsListCeilingIssueAsync(ct);
        }
    }

    private const uint DescriptorAttrServerList = MatterClusterMapper.DescriptorServerListAttributeId;

    private async Task HandleServerListChangeAsync(
        ulong nodeId, ushort endpointId, string? serverListValueJson, CancellationToken ct)
    {
        var reported = MatterClusterMapper.ParseServerListValue(serverListValueJson);
        if (reported.Count == 0)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId}: empty/malformed — ignoring.",
                _instanceId, nodeId, endpointId);
            return;
        }

        var storedNode = await _fabricStore.GetNodeAsync(nodeId, ct);
        if (storedNode is null)
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] ServerList report for unknown node {NodeId} — ignoring.",
                _instanceId, nodeId);
            return;
        }

        var storedInterview = storedNode.EndpointInterviews?
            .FirstOrDefault(iv => iv.EndpointId == endpointId);

        var knownApplicationEndpoints = new HashSet<ushort>();
        if (storedNode.Endpoints is { Length: > 0 } appEps)
            foreach (var ep in appEps) knownApplicationEndpoints.Add(ep);
        if (storedNode.EndpointInterviews is { Length: > 0 } ivs)
            foreach (var iv in ivs) knownApplicationEndpoints.Add(iv.EndpointId);

        if (endpointId == RootEndpointId ||
            (knownApplicationEndpoints.Count > 0 && !knownApplicationEndpoints.Contains(endpointId)))
        {
            _logger.LogDebug(
                "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId} is the root "
                + "endpoint or not a known application endpoint (no stored baseline) — ignoring (no re-interview).",
                _instanceId, nodeId, endpointId);
            return;
        }

        var changed = storedInterview is null
            || !new HashSet<uint>(storedInterview.ServerList).SetEquals(reported);

        if (!changed)
        {
            _logger.LogTrace(
                "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId} matches stored interview — no re-interview.",
                _instanceId, nodeId, endpointId);
            return;
        }

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] ServerList changed for node {NodeId} ep {EndpointId} "
            + "({Count} clusters advertised) — scheduling full re-interview.",
            _instanceId, nodeId, endpointId, reported.Count);

        ScheduleReinterview(nodeId);
    }

    private void ScheduleReinterview(ulong nodeId)
    {
        lock (_reinterviewDebounceGate)
        {
            if (_reinterviewDebounce.TryRemove(nodeId, out var existing))
                existing.Dispose();

            var timer = _timeProvider.CreateTimer(
                static state =>
                {
                    var (plugin, node) = ((MatterPlugin Plugin, ulong NodeId))state!;
                    plugin.FireReinterview(node);
                },
                (this, nodeId),
                ReinterviewDebounceWindow,
                Timeout.InfiniteTimeSpan);

            _reinterviewDebounce[nodeId] = timer;
        }
    }

    private void FireReinterview(ulong nodeId)
    {
        lock (_reinterviewDebounceGate)
        {
            if (!_reinterviewDebounce.TryRemove(nodeId, out var timer))
                return;
            timer.Dispose();
        }

        if (!IsNodeReadyForReinterview(nodeId))
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] Automatic ServerList re-interview for node {NodeId} deferred — the node "
                + "is not ready (session down or reconnect snapshot not yet settled). The re-emit pass will re-type it.",
                _instanceId, nodeId);
            return;
        }

        _lastReinterviewTask = Task.Run(async () =>
        {
            try
            {
                await ReinterviewNodeAsync(nodeId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[MatterPlugin:{InstanceId}] Debounced re-interview failed for node {NodeId}.",
                    _instanceId, nodeId);
            }
        });
    }

    private async Task HandleMatterClusterEventReceivedAsync(MatterClusterEventReceived evt, DateTimeOffset receivedAt)
    {
        var applied = ApplyClusterEvent(evt, receivedAt);
        await RunClusterEventEffectsAsync(evt, applied, CancellationToken.None);
    }

    private readonly record struct ClusterEventApplication(bool FirstSighting, bool SwitchEventIsNew);

    private ClusterEventApplication ApplyClusterEvent(MatterClusterEventReceived evt, DateTimeOffset receivedAt)
    {
        MarkSubscriptionAlive(evt.NodeId, receivedAt);

        var logKey = (evt.NodeId, evt.EndpointId, evt.ClusterId, evt.EventId);
        var firstSighting = !_lastLoggedEventNumber.TryGetValue(logKey, out var lastLogged)
                            || evt.EventNumber > lastLogged;
        if (firstSighting)
            _lastLoggedEventNumber[logKey] = evt.EventNumber;

        if (evt.ClusterId != MatterClusterMapper.ClusterSwitch)
            return new ClusterEventApplication(firstSighting, SwitchEventIsNew: false);

        var key = (evt.NodeId, evt.EndpointId);
        if (_lastSwitchEventNumber.TryGetValue(key, out var lastSeen) && evt.EventNumber <= lastSeen)
            return new ClusterEventApplication(firstSighting, SwitchEventIsNew: false);

        _lastSwitchEventNumber[key] = evt.EventNumber;
        return new ClusterEventApplication(firstSighting, SwitchEventIsNew: true);
    }

    private async Task RunClusterEventEffectsAsync(
        MatterClusterEventReceived evt, ClusterEventApplication applied, CancellationToken ct)
    {
        var firstSighting = applied.FirstSighting;

        var level = firstSighting
            && (evt.Priority >= ClusterEventPriorityCritical
                || evt.ClusterId == MatterClusterMapper.ClusterSwitch)
            ? LogLevel.Information
            : LogLevel.Debug;

        _logger.Log(level,
            "[MatterPlugin:{InstanceId}] Cluster event: node {NodeId} endpoint {EndpointId} " +
            "cluster 0x{ClusterId:X4} event 0x{EventId:X2} #EventNumber={EventNumber} priority={Priority}.",
            _instanceId, evt.NodeId, evt.EndpointId, evt.ClusterId, evt.EventId,
            evt.EventNumber, evt.Priority);

        if (applied.SwitchEventIsNew)
            await EmitSwitchClusterEventAsync(evt, ct);
    }

    private const uint SwitchEventInitialPress       = 0x01;
    private const uint SwitchEventLongPress          = 0x02;
    private const uint SwitchEventShortRelease       = 0x03;
    private const uint SwitchEventLongRelease        = 0x04;
    private const uint SwitchEventMultiPressOngoing  = 0x05;
    private const uint SwitchEventMultiPressComplete = 0x06;

    private async Task EmitSwitchClusterEventAsync(MatterClusterEventReceived evt, CancellationToken ct)
    {
        var key = (evt.NodeId, evt.EndpointId);

        string? eventType = null;
        int? clickCount = null;

        switch (evt.EventId)
        {
            case SwitchEventInitialPress:
            case SwitchEventMultiPressOngoing:
                return;

            case SwitchEventLongPress:
                eventType   = DeviceEventTypeTokens.ButtonHold;
                break;

            case SwitchEventShortRelease:
                if (_switchFeatureMap.TryGetValue(key, out var fmap) &&
                    MatterClusterMapper.SwitchFeatureMapHasMsm(fmap))
                {
                    _logger.LogTrace(
                        "[MatterPlugin:{InstanceId}] Suppressing ShortRelease→singleClick on MSM-capable endpoint "
                        + "{NodeId}:{EndpointId} (MultiPressComplete is the single-click source).",
                        _instanceId, evt.NodeId, evt.EndpointId);
                    return;
                }
                eventType   = DeviceEventTypeTokens.ButtonSingleClick;
                clickCount  = 1;
                break;

            case SwitchEventLongRelease:
                eventType   = DeviceEventTypeTokens.ButtonRelease;
                break;

            case SwitchEventMultiPressComplete:
                var count = ParseSwitchInt(evt.PayloadJson, field: "1") ?? 1;
                clickCount  = count;
                eventType = count switch
                {
                    1 => DeviceEventTypeTokens.ButtonSingleClick,
                    2 => DeviceEventTypeTokens.ButtonDoubleClick,
                    3 => DeviceEventTypeTokens.ButtonTripleClick,
                    _ => DeviceEventTypeTokens.ButtonSingleClick,
                };
                break;

            default:
                _logger.LogDebug(
                    "[MatterPlugin:{InstanceId}] Switch cluster: unknown EventId 0x{EventId:X2} on node {NodeId} endpoint {EndpointId} — ignored.",
                    _instanceId, evt.EventId, evt.NodeId, evt.EndpointId);
                return;
        }

        if (eventType is null) return;

        var newPosition = ParseSwitchPosition(evt.PayloadJson, field: "0");

        var ordinals = await ResolveFoldedButtonOrdinalsAsync(evt.NodeId, ct);

        string deviceSourceId;
        int? buttonIndexFinal;
        if (ordinals is not null)
        {
            deviceSourceId = DeviceSourceId(evt.NodeId, RootEndpointId);
            var ordinal = -1;
            for (var i = 0; i < ordinals.Count; i++)
            {
                if (ordinals[i] == evt.EndpointId) { ordinal = i; break; }
            }
            buttonIndexFinal = ordinal >= 0 ? ordinal : null;
        }
        else
        {
            deviceSourceId = DeviceSourceId(evt.NodeId, evt.EndpointId);
            buttonIndexFinal = newPosition;
        }

        var deviceId = await ResolveDeviceIdAsync(evt.NodeId, ct);
        var raw = newPosition is null ? null : $"{{\"newPosition\":{newPosition}}}";
        var payload  = new DeviceEventPayload(ButtonIndex: buttonIndexFinal, ClickCount: clickCount, SceneId: null, Raw: raw);
        var occurred = new DeviceEventOccurredEvent(deviceId, eventType, payload, evt.Timestamp);

        await _host.DeviceEvents.DeviceEventOccurredAsync(
            deviceSourceId, occurred, rawPayload: null, observedAtUtc: evt.Timestamp, ct);
    }

    private void CacheSwitchFeatureMap(
        ulong nodeId, ushort endpointId, IReadOnlyDictionary<uint, string> clusterAttributes)
    {
        if (!clusterAttributes.TryGetValue(MatterClusterMapper.ClusterSwitch, out var switchJson))
            return;
        if (MatterClusterMapper.TryReadSwitchFeatureMap(switchJson, out var featureMap))
            _switchFeatureMap[(nodeId, endpointId)] = featureMap;
    }

    private static int? ParseSwitchInt(string? payloadJson, string field)
    {
        if (string.IsNullOrEmpty(payloadJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.TryGetProperty(field, out var el) && el.TryGetInt32(out var v))
                return v;
        }
        catch (JsonException) { }
        return null;
    }

    private static int? ParseSwitchPosition(string? payloadJson, string field) =>
        ParseSwitchInt(payloadJson, field);

    private readonly ConcurrentDictionary<string, string> _publishedRoomTokens = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _roomRepublishGates = new();

    private async Task EmitTypedStateAsync(
        string deviceSourceId, Guid deviceId, string friendlyName, string? rawVendorPayload, CancellationToken ct,
        bool online = true)
    {
        if (DescribingOnly) return;

        if (await TryEmitAsStripAsync(deviceSourceId, deviceId, rawVendorPayload, online, load: false, ct)) return;

        var version = _stateAccumulator.VersionOf(deviceSourceId);
        var snapshot = _stateAccumulator.Snapshot(deviceSourceId);
        var deviceTypeId = _deviceTypeIds.TryGetValue(deviceSourceId, out var dt) ? dt : 0u;

        var canonical = MatterStateTranslator.Translate(
            deviceId, deviceSourceId, friendlyName, snapshot, online: online, lastUpdateUtc: DateTimeOffset.UtcNow,
            deviceTypeId: deviceTypeId);

        if (canonical?.Type is DeviceType.Switch or DeviceType.Outlet
            && await TryEmitAsStripAsync(deviceSourceId, deviceId, rawVendorPayload, online, load: true, ct))
            return;

        Metrics?.StateEmitted(online);
        var startedAt = _timeProvider.GetUtcNow();
        await RepublishRoomsIfChangedAsync(deviceSourceId, friendlyName, snapshot, ct);

        if (canonical is not null) canonical = ApplyVendorState(deviceSourceId, canonical, snapshot);

        if (canonical is not null)
        {
            await _host.DeviceEvents.DeviceStateChangedAsync(deviceSourceId, canonical, rawVendorPayload, ct);
            RecordEmitted(deviceSourceId, version, online, friendlyName, deviceTypeId, canonical.Type == DeviceType.Sensor, startedAt);
            return;
        }

        var rawState = rawVendorPayload ?? JsonSerializer.Serialize(snapshot, MatterPluginJson.Default.IReadOnlyDictionaryUInt32String);
        await _host.DeviceEvents.DeviceStateChangedAsync(deviceSourceId, rawState, ct);
        RecordEmitted(deviceSourceId, version, online, friendlyName, deviceTypeId, sensor: false, startedAt);
    }

    private readonly record struct EmittedState(
        long Version, bool Online, string FriendlyName, uint DeviceTypeId, bool Sensor, DateTimeOffset At);

    private readonly ConcurrentDictionary<string, EmittedState> _lastEmitted = new(StringComparer.Ordinal);

    private static readonly TimeSpan FreshnessWindow = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan SensorFreshnessWindow = TimeSpan.FromMinutes(30);

    private void RecordEmitted(
        string sourceId, long version, bool online, string friendlyName, uint deviceTypeId, bool sensor,
        DateTimeOffset at)
        => _lastEmitted[sourceId] = new EmittedState(version, online, friendlyName, deviceTypeId, sensor, at);

    private bool UnchangedSinceLastEmit(string sourceId, string friendlyName, bool online)
    {
        if (!_lastEmitted.TryGetValue(sourceId, out var last)) return false;
        var deviceTypeId = _deviceTypeIds.TryGetValue(sourceId, out var dt) ? dt : 0u;
        var window = last.Sensor ? SensorFreshnessWindow : FreshnessWindow;
        var ageAtNextTick = _timeProvider.GetUtcNow() + StatePollInterval - last.At;
        return last.Online == online
            && last.Version == StateVersionOf(sourceId)
            && last.DeviceTypeId == deviceTypeId
            && string.Equals(last.FriendlyName, friendlyName, StringComparison.Ordinal)
            && ageAtNextTick < window - window / 8;
    }

    private async Task HandleNodeDecommissionedAsync(ulong nodeId, CancellationToken ct)
    {
        _logger.LogInformation("[MatterPlugin:{InstanceId}] Node {NodeId} decommissioned — removing from store.", _instanceId, nodeId);

        await RemoveNodeLocallyAsync(nodeId, ct);

        await _host.AuditSink.WriteAsync(
            "matter.node.decommissioned",
            "MatterNode",
            metadata: new { nodeId, instanceId = _instanceId },
            cancellationToken: ct);
    }

    internal async Task<MatterRemoveDeviceOutcome> RemoveDeviceAsync(ulong nodeId, CancellationToken ct)
    {
        var listed = await _fabricStore.GetCurrentNodeAsync(nodeId, ct) is not null;
        var attempt = await TryDecommissionAsync(nodeId, TimeSpan.FromSeconds(20), ct);

        if (!listed && attempt.AdapterUnknownNode)
        {
            return MatterRemoveDeviceOutcome.Refused(
                $"Node {nodeId} is not a device of this hub and the Matter adapter does not hold it either. "
                + "Check the Node ID; nothing was changed.");
        }

        if (!listed && !attempt.AdapterDroppedNode)
        {
            return MatterRemoveDeviceOutcome.Refused(
                $"Node {nodeId} is not a device of this hub, and the Matter adapter did not remove it "
                + $"({attempt.Failure ?? "no answer"}). Nothing was changed; try again.");
        }

        await RemoveNodeLocallyAsync(nodeId, ct);
        await _host.AuditSink.WriteAsync(
            "matter.node.removed",
            "MatterNode",
            metadata: new
            {
                nodeId, removedOnDevice = attempt.RemovedOnDevice, adapterReachable = attempt.AdapterReachable,
                decommConfirmed = attempt.Confirmed, decommInitiated = attempt.Initiated,
                instanceId = _instanceId,
            },
            cancellationToken: ct);
        return new MatterRemoveDeviceOutcome(attempt.RemovedOnDevice, attempt.AdapterReachable, attempt.Confirmed);
    }

    private readonly record struct DecommissionAttempt(
        bool RemovedOnDevice, bool AdapterReachable, bool? Confirmed, bool? Initiated, bool AdapterDroppedNode,
        bool AdapterUnknownNode, string? Failure);

    private async Task<DecommissionAttempt> TryDecommissionAsync(ulong nodeId, TimeSpan bound, CancellationToken ct)
    {
        var removedOnDevice = false;
        var adapterReachable = true;
        var adapterDroppedNode = false;
        var adapterUnknownNode = false;
        bool? decommConfirmed = null;
        bool? decommInitiated = null;
        string? failure = null;
        try
        {
            using var decommCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            decommCts.CancelAfter(bound);
            var response = await DecommissionAsync(nodeId, decommCts.Token);
            removedOnDevice = response.Success;
            decommConfirmed = response.Confirmed;
            decommInitiated = response.Initiated;
            adapterUnknownNode = !response.Success
                && string.Equals(response.ErrorCode, MatterDecommissionErrorCodes.UnknownNode, StringComparison.Ordinal);
            adapterDroppedNode = response.Success || adapterUnknownNode
                || string.Equals(response.ErrorCode, MatterDecommissionErrorCodes.RemovePending, StringComparison.Ordinal);

            if (!response.Success)
            {
                failure = response.ErrorCode ?? response.ErrorMessage ?? "unknown";
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Decommission of node {NodeId} failed ({Error}).",
                    _instanceId, nodeId, failure);
            }

            if (response.Initiated == true && response.Confirmed != true)
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Decommission of node {NodeId}: adapter initiated pending-removal " +
                    "(device offline or did not ACK RemoveFabric). The adapter will retry on next reconnect. " +
                    "Local state is being cleared now.",
                    _instanceId, nodeId);
            }
            else if (response.Confirmed == true)
            {
                _logger.LogInformation(
                    "[MatterPlugin:{InstanceId}] Decommission of node {NodeId}: on-device RemoveFabric confirmed by device.",
                    _instanceId, nodeId);
            }
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            adapterReachable = ex is not MatterAdapterNotConnectedException;
            failure = ex.GetType().Name;
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Decommission of node {NodeId} could not run (adapter reachable: "
                + "{AdapterReachable}).",
                _instanceId, nodeId, adapterReachable);
        }

        return new DecommissionAttempt(
            removedOnDevice, adapterReachable, decommConfirmed, decommInitiated, adapterDroppedNode,
            adapterUnknownNode, failure);
    }

    private async Task RemoveNodeLocallyAsync(ulong nodeId, CancellationToken ct)
    {
        _removedNodeIds[nodeId] = 0;
        try
        {
        await RetractNoUsableEndpointsIssueAsync(nodeId, ct);
        var storedNode = await _fabricStore.GetCurrentNodeAsync(nodeId, ct);
        var endpointIds = storedNode?.Endpoints is { Length: > 0 } eps
            ? (IReadOnlyList<ushort>)eps
            : new[] { DefaultApplicationEndpointId };

        foreach (var epId in endpointIds)
        {
            var sourceId = DeviceSourceId(nodeId, epId);
            await _host.DeviceEvents.DeviceRemovedAsync(sourceId, ct);
            _stateAccumulator.Remove(sourceId);
            _lastEmitted.TryRemove(sourceId, out _);
            _deviceFriendlyNames.TryRemove(sourceId, out _);
            _deviceTypeIds.TryRemove(sourceId, out _);
            ForgetRoomPublication(sourceId);
            _knownClassifiedSources.TryRemove(sourceId, out _);
            _switchFeatureMap.TryRemove((nodeId, epId), out _);
            _lastSwitchEventNumber.TryRemove((nodeId, epId), out _);
        }

        foreach (var logKey in _lastLoggedEventNumber.Keys)
        {
            if (logKey.NodeId == nodeId)
                _lastLoggedEventNumber.TryRemove(logKey, out _);
        }

        ForgetNodeState(nodeId);

        await _fabricStore.RemoveNodeAsync(nodeId, ct);
        _removedNodeIds.TryRemove(nodeId, out _);
        if (storedNode?.EndpointsPastWalkCeiling > 0)
            await SyncPartsListCeilingIssueAsync(ct);
        }
        catch
        {
            _removedNodeIds.TryRemove(nodeId, out _);
            throw;
        }
    }

    private async Task VerifyStoredFabricAsync(CancellationToken ct)
    {
        if (!_sessionReady) return;
        if (await _fabricStore.GetFabricAsync(ct) is null)
        {
            _logger.LogInformation(
                "[MatterPlugin:{InstanceId}] No fabric stored yet — skipping the startup reachability check.", _instanceId);
            return;
        }

        await VerifyFabricRestoredAsync(ct);
    }

    internal async Task<MatterFabricResetResponse> SendFabricResetAsync(CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterFabricResetRequest(correlationId);

        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Sending fabric.reset request — operator-triggered destructive action.",
            _instanceId);

        ForgetCachedThreadDataset();

        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.FabricReset, correlationId, request, Wire.MatterFabricResetRequest, Wire.MatterFabricResetResponse, FabricResetAwaitTimeout, ct);
    }

    private const int EcmWindowSeconds = 300;

    internal async Task<MatterOpenCommissioningWindowResponse> SendOpenCommissioningWindowAsync(
        ulong nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterOpenCommissioningWindowRequest(correlationId, nodeId, EcmWindowSeconds);

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Sending commissioning/open-window request for node {NodeId} " +
            "(correlation {CorrelationId}, window {WindowSeconds}s).",
            _instanceId, nodeId, correlationId, EcmWindowSeconds);

        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.OpenCommissioningWindow, correlationId, request, Wire.MatterOpenCommissioningWindowRequest, Wire.MatterOpenCommissioningWindowResponse, OpenWindowAwaitTimeout, ct);
    }

    internal async Task<MatterRevokeCommissioningWindowResponse> SendRevokeCommissioningWindowAsync(
        ulong nodeId, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterRevokeCommissioningWindowRequest(correlationId, nodeId);

        _logger.LogInformation(
            "[MatterPlugin:{InstanceId}] Sending commissioning/revoke-window request for node {NodeId} " +
            "(correlation {CorrelationId}).",
            _instanceId, nodeId, correlationId);

        return await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.RevokeCommissioningWindow, correlationId, request, Wire.MatterRevokeCommissioningWindowRequest, Wire.MatterRevokeCommissioningWindowResponse, OpenWindowAwaitTimeout, ct);
    }

    internal async Task VerifyFabricRestoredAsync(CancellationToken ct)
    {
        var nodes = await _fabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return;
        }

        var anyReachable = false;
        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromSeconds(8));
                var response = await ReadClusterResponseAsync(node.NodeId, RootEndpointId, MatterClusterMapper.ClusterBasicInformation, probeCts.Token);
                if (response is { ErrorCode: MatterClusterReadErrorCodes.NotReady })
                {
                    _logger.LogDebug(
                        "[MatterPlugin:{InstanceId}] The adapter's controller is not ready yet; the fabric verification waits for the next adapter start.",
                        _instanceId);
                    return;
                }

                if (response is { Success: true, AttributeValuesJson: not null })
                {
                    anyReachable = true;
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }

        if (anyReachable)
        {
            await _host.IssueRegistry.ClearIssueAsync("matter_fabric_unverified", ct);
        }
        else
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] The adapter is up but none of {Count} commissioned node(s) responded — flagging the fabric as unverified.",
                _instanceId, nodes.Count);
            await _host.IssueRegistry.RaiseIssueAsync(
                "matter_fabric_unverified",
                Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
                $"The Matter adapter is running, but none of the {nodes.Count} commissioned device(s) responded. " +
                "The devices may be offline or the fabric may be missing from the adapter.",
                fixHint: "Check that the devices are powered on, and for Thread devices that your Thread border router is online "
                         + "and a Thread source is configured (threadSource). "
                         + "If the problem persists, remove and re-commission the affected devices.",
                cancellationToken: ct);
        }
    }

    private static T? DeserializeAdapterPayload<T>(string payload, JsonTypeInfo<T> type) =>
        MatterAdapterSessionFrames.ReadPayload(payload, type);

    private const int MaxManufacturerClustersPerEndpoint = 16;

    private async Task<StoredManufacturerCluster[]?> ProbeManufacturerClustersAsync(
        ulong nodeId, ushort endpointId, IReadOnlyList<uint> serverList, CancellationToken ct)
    {
        var manufacturerClusters = serverList
            .Where(MatterClusterClassification.IsManufacturerCluster)
            .Distinct()
            .Take(MaxManufacturerClustersPerEndpoint)
            .ToList();
        if (manufacturerClusters.Count == 0) return null;

        var probed = new List<StoredManufacturerCluster>(manufacturerClusters.Count);
        foreach (var clusterId in manufacturerClusters)
        {
            string? attrJson = null;
            try
            {
                attrJson = await ReadClusterAsync(nodeId, endpointId, clusterId, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }

            probed.Add(MatterManufacturerProbe.Parse(clusterId, attrJson)
                ?? new StoredManufacturerCluster(clusterId, [], [], []));
        }

        return probed.ToArray();
    }

    internal static string DeviceSourceId(ulong nodeId, ushort endpointId) => $"{nodeId}:{endpointId}";

    internal static bool InterviewClassifiesAsKnownDevice(StoredEndpointInterview interview)
    {
        var serverList = interview.ServerList;
        if (serverList is null || serverList.Length == 0)
            return false;

        foreach (var clusterId in serverList)
        {
            if (clusterId == MatterClusterMapper.ClusterDescriptor ||
                clusterId == MatterClusterMapper.ClusterPowerSource)
                continue;

            if (MatterClusterMapper.IsMappedCluster(clusterId))
                return true;
        }

        return false;
    }

    internal static bool TryParseRawAttributeSelector(string commandName, out uint clusterId, out uint attributeId)
    {
        clusterId = 0; attributeId = 0;
        if (string.IsNullOrEmpty(commandName)) return false;
        if (!commandName.StartsWith(RawAttributeCommandPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        var parts = commandName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4) return false;
        if (!parts[0].Equals("cluster", StringComparison.OrdinalIgnoreCase)) return false;
        if (!parts[2].Equals("attribute", StringComparison.OrdinalIgnoreCase)) return false;

        return TryParseId(parts[1], out clusterId) && TryParseId(parts[3], out attributeId);
    }

    private static bool TryParseId(string token, out uint value)
    {
        token = token.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(token.AsSpan(2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }
        return uint.TryParse(token, out value);
    }

    private static string FormatClusterError(
        string baseMessage, int? imStatus, int? clusterStatus)
    {
        if (imStatus is null && clusterStatus is null) return baseMessage;
        var sb = new System.Text.StringBuilder(baseMessage);
        if (imStatus is not null) sb.Append($" (IM status 0x{imStatus.Value:X2})");
        if (clusterStatus is not null) sb.Append($" (cluster status 0x{clusterStatus.Value:X2})");
        return sb.ToString();
    }

    private async Task<Guid> ResolveDeviceIdAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var node = await _fabricStore.GetNodeAsync(nodeId, ct);
            if (node?.LogicalDeviceId is { } logicalId) return logicalId;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "[MatterPlugin:{InstanceId}] Could not load node {NodeId} to resolve a device id; using a derived id.",
                _instanceId, nodeId);
        }
        return DeterministicDeviceId(nodeId);
    }

    private static Guid DeterministicDeviceId(ulong nodeId)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, nodeId);
        return new Guid(bytes);
    }

    internal static string MarkdownCell(string value) =>
        value.Replace("\\", "\\\\").Replace("|", "\\|").ReplaceLineEndings(" ").Trim();

    private static string FriendlyNameFor(StoredNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.Label))
            return node.Label;
        return $"Matter Device {node.NodeId}";
    }

    private static string EndpointFriendlyName(string nodeFriendlyName, string? bridgedName) =>
        string.IsNullOrEmpty(bridgedName) ? nodeFriendlyName : bridgedName;

    private static string? RecordedBridgedName(string? freshBridgedAttrJson, StoredNode node, ushort endpointId) =>
        MatterClusterMapper.HasAnyAttribute(freshBridgedAttrJson)
            ? MatterClusterMapper.ParseBridgedDeviceName(freshBridgedAttrJson) ?? string.Empty
            : node.EndpointInterviews?.FirstOrDefault(iv => iv.EndpointId == endpointId)?.BridgedName;

    private static bool IsBridged(StoredEndpointInterview interview) =>
        interview.ServerList.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation);

    private string FriendlyNameFor(string deviceSourceId, ulong nodeId)
        => _deviceFriendlyNames.TryGetValue(deviceSourceId, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : $"Matter Device {nodeId}";

    internal static bool TryParseDeviceAddress(string sourceId, out ulong nodeId, out ushort endpointId)
    {
        nodeId = 0; endpointId = 0;
        if (string.IsNullOrEmpty(sourceId)) return false;
        var parts = sourceId.Split(':');
        if (parts.Length < 2) return false;
        return ulong.TryParse(parts[0], out nodeId)
            && ushort.TryParse(parts[1], out endpointId);
    }
}

public sealed class MatterAdapterNotConnectedException(string message) : Exception(message);
public sealed class MatterCommandFailedException(string message) : Exception(message);

internal readonly record struct MatterRemoveDeviceOutcome(
    bool RemovedOnDevice, bool AdapterReachable, bool? Confirmed, string? Refusal = null)
{
    internal static MatterRemoveDeviceOutcome Refused(string refusal) => new(false, true, null, refusal);
}

public sealed class MatterCommandNotTranslatableException(string message) : Exception(message);
