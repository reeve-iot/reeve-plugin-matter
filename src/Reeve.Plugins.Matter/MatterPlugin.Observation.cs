using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed class MatterObservationNotApplicableException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed partial class MatterPlugin : IAdapterObservationConsumer, IAdapterObservationCheckpointSource
{
    private static readonly FrozenSet<string> ReplicatedDataKinds = new[]
    {
        MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
        MatterAdapterSessionFrames.DataKinds.ClusterEvent,
        MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
        MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive,
        MatterAdapterSessionFrames.DataKinds.NodeReachability,
        MatterAdapterSessionFrames.DataKinds.ThreadStatus,
        MatterAdapterSessionFrames.DataKinds.IcdCheckin,
        MatterAdapterSessionFrames.DataKinds.AdapterStarted,
    }.ToFrozenSet(StringComparer.Ordinal);

    private const int ObservationCheckpointSchemaVersion = 1;

    private static bool CheckpointCarriesCluster(uint clusterId) =>
        MatterClusterMapper.IsMappedCluster(clusterId)
        || MatterClusterClassification.IsManufacturerCluster(clusterId);

    private static bool CheckpointCarriesAttribute(uint clusterId, uint attributeId) =>
        MatterValueDecoder.IsShown(clusterId, attributeId);

    private const int ObservationCheckpointWarnBytes = 1024 * 1024;

    private static readonly TimeSpan ObservationCurrencyCacheWindow = TimeSpan.FromSeconds(1);

    private volatile WorkloadInstanceRef? _observedInstance;

    private volatile bool _observationIncomplete;

    private int _observationIncompleteEpoch;

    private readonly Lock _observationGate = new();

    private int _observationStateRevision;

    private readonly Lock _checkpointCacheGate = new();
    private AdapterObservationCheckpoint? _lastObservationCheckpoint;
    private long _lastCheckpointAccumulatorVersion = -1;
    private long _observationCheckpointGeneration;
    private long _lastCheckpointGeneration = -1;
    private int _lastCheckpointRevision = -1;

    private long _observationCurrencyAnsweredAtTicks;
    private volatile bool _observationCurrencyAnswer;

    public IReadOnlySet<string> ObservedDataKinds => ReplicatedDataKinds;

    public ObservedTelemetry ObservedTelemetry => ObservedTelemetry.None;

    public async ValueTask ObserveAsync(AdapterObservation observation, CancellationToken ct)
    {
        _observedInstance = observation.Instance;
        var receivedAt = observation.ReceivedAtUtc;
        ResetIssueLatchesOnSessionBind();

        switch (observation.FrameKind)
        {
            case MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent:
            {
                var evt = RequireAdapterPayload(observation, Wire.MatterClusterSubscribeEvent);
                MarkSubscriptionAlive(evt.NodeId, receivedAt);
                await ApplyClusterReportAsync(evt, ct).ConfigureAwait(false);
                return;
            }

            case MatterAdapterSessionFrames.DataKinds.ClusterEvent:
            {
                var evt = RequireAdapterPayload(observation, Wire.MatterClusterEventReceived);
                await RememberDialUseAsync(evt, ApplyClusterEvent(evt, receivedAt), ct).ConfigureAwait(false);
                return;
            }

            case MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished:
            {
                var established = RequireAdapterPayload(observation, Wire.MatterSubscriptionEstablishedEvent);
                RecordGrantedMaxInterval(established.NodeId, established.GrantedMaxIntervalSeconds);
                MarkSubscriptionAlive(established.NodeId, receivedAt);
                return;
            }

            case MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive:
                MarkSubscriptionAlive(
                    RequireAdapterPayload(observation, Wire.MatterSubscriptionKeepAliveEvent).NodeId, receivedAt);
                return;

            case MatterAdapterSessionFrames.DataKinds.NodeReachability:
                if (RequireAdapterPayload(observation, Wire.MatterNodeReachabilityEvent) is { Nodes: { } reported })
                    ApplyNodeReachability(reported, receivedAt);
                return;

            case MatterAdapterSessionFrames.DataKinds.ThreadStatus:
                var status = RequireAdapterPayload(observation, Wire.MatterThreadStatusEvent);
                if (string.IsNullOrWhiteSpace(status.Source))
                    throw new MatterObservationNotApplicableException(
                        $"Observed {observation.FrameKind} frame {observation.MessageId} names no Thread source.");
                ApplyThreadStatus(status, receivedAt);
                await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
                return;

            case MatterAdapterSessionFrames.DataKinds.IcdCheckin:
                ApplyIcdCheckin(RequireAdapterPayload(observation, Wire.MatterIcdCheckinEvent), receivedAt);
                return;

            case MatterAdapterSessionFrames.DataKinds.AdapterStarted:
            {
                var started = RequireAdapterPayload(observation, Wire.MatterAdapterStartedEvent);
                if (!string.IsNullOrEmpty(started.ProcessId)) ApplyAdapterStarted(started);
                return;
            }
        }
    }

    public ValueTask OnObservationGapAsync(AdapterObservationGap gap, CancellationToken ct)
    {
        _observedInstance = gap.Instance;
        lock (_observationGate)
        {
            _observationIncomplete = true;
            _observationIncompleteEpoch++;
        }

        ForgetObservationCurrency();

        _statePoller.ResetBootRaceReEmitAttempts();
        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Observation gap on workload instance {WorkloadInstanceId}: {Reason}. This "
            + "replica's Matter state is incomplete until a checkpoint restores it or a state sweep re-interviews "
            + "every stored node; commands here read the device first until then.",
            _instanceId, gap.Instance.InstanceId, gap.Reason);

        return ValueTask.CompletedTask;
    }

    private int ObservationStateRevision => Volatile.Read(ref _observationStateRevision);

    private int ObservationIncompletenessEpoch
    {
        get { lock (_observationGate) return _observationIncompleteEpoch; }
    }

    private bool TryMarkObservationComplete(int epoch)
    {
        lock (_observationGate)
        {
            if (_observationIncompleteEpoch != epoch) return false;
            _observationIncomplete = false;
            return true;
        }
    }

    private void CloseObservationGapAfterFullReInterview(int epoch, int revision)
    {
        if (!_observationIncomplete || ObservationStateRevision != revision) return;
        if (!TryMarkObservationComplete(epoch)) return;

        ForgetObservationCurrency();
        LogObservationGapClosed(_logger, _instanceId);
    }

    public ValueTask<AdapterObservationCheckpoint?> CreateCheckpointAsync(WorkloadInstanceRef instance, CancellationToken ct)
    {
        _observedInstance = instance;
        var revision = ObservationStateRevision;
        var accumulatorVersion = _stateAccumulator.Version;
        var generation = Volatile.Read(ref _observationCheckpointGeneration);
        var complete = !_observationIncomplete && ObservationStateRevision == revision;
        lock (_checkpointCacheGate)
        {
            if (_lastObservationCheckpoint is { } cached
                && _lastCheckpointAccumulatorVersion == accumulatorVersion
                && _lastCheckpointGeneration == generation && _lastCheckpointRevision == revision
                && cached.Complete == complete)
                return ValueTask.FromResult<AdapterObservationCheckpoint?>(cached);
        }

        var state = CaptureObservationCheckpointState();

        if (state.IsEmpty) return ValueTask.FromResult<AdapterObservationCheckpoint?>(null);

        var json = JsonSerializer.Serialize(state, MatterPluginWireJson.Default.MatterObservationCheckpointState);
        var bytes = Encoding.UTF8.GetByteCount(json);
        if (bytes > ObservationCheckpointWarnBytes)
        {
            _logger.LogWarning(
                "[MatterPlugin:{InstanceId}] This Matter observation checkpoint is {Bytes} bytes over {Devices} "
                + "devices with carried state. A checkpoint the host refuses as oversized leaves a joining "
                + "replica to rebuild from frames alone.", _instanceId, bytes, state.Clusters.Count);
        }
        else
        {
            LogObservationCheckpointSized(_logger, _instanceId, bytes, state.Clusters.Count);
        }

        complete = !_observationIncomplete && ObservationStateRevision == revision;
        lock (_checkpointCacheGate)
        {
            var checkpoint = new AdapterObservationCheckpoint(json, complete);
            _lastObservationCheckpoint = checkpoint;
            _lastCheckpointAccumulatorVersion = accumulatorVersion;
            _lastCheckpointGeneration = generation;
            _lastCheckpointRevision = revision;
            return ValueTask.FromResult<AdapterObservationCheckpoint?>(checkpoint);
        }
    }

    private void MarkObservationCheckpointChanged() => Interlocked.Increment(ref _observationCheckpointGeneration);

    private MatterObservationCheckpointState CaptureObservationCheckpointState() => new()
    {
        SchemaVersion = ObservationCheckpointSchemaVersion,
        BatteryTargets = Sorted(_nodeBatteryTargets, static v => v.ToArray(), NodeKey),
        BatterySourceEndpoints = _nodeBatterySourceEndpoints.IsEmpty
            ? null
            : Sorted(_nodeBatterySourceEndpoints, static v => v, NodeKey),
        VendorTargets = Sorted(_vendorStateTargets, static v => v, ReportKey),
        FriendlyNames = Sorted(_deviceFriendlyNames, static v => v),
        DeviceTypes = Sorted(_deviceTypeIds, static v => v),
        SwitchFeatures = Sorted(_switchFeatureMap, static v => v, EndpointKey),
        ButtonOrdinals = Sorted(_buttonEndpointOrdinals, static v => v.ToArray(), NodeKey),
        GrantedIntervalSeconds = Sorted(_nodeGrantedMaxInterval, static v => (int)v.TotalSeconds, NodeKey),
        SwitchEventNumbers = Sorted(_lastSwitchEventNumber, static v => v, EndpointKey),
        FoldedAggregates = _foldedAggregatesEmitted.IsEmpty
            ? null
            : _foldedAggregatesEmitted.Keys.Select(NodeKey).Order(StringComparer.Ordinal).ToArray(),
        DialSequences = _dialSequences.IsEmpty ? null : Sorted(_dialSequences, static v => v.Reported, EndpointKey),
        DialPhases = PressedDialPhases(),
        LastUsedDials = _lastUsedDials.IsEmpty ? null : Sorted(_lastUsedDials, static v => v, NodeKey),
        AdapterProcessId = AdapterProcessIdSnapshot(),
        ThreadStatus = _lastThreadStatus,
        Clusters = Sorted(
            _stateAccumulator.SnapshotAll(CheckpointCarriesCluster, CheckpointCarriesAttribute), static v => Sorted(v, static a => a)),
    };

    private SortedDictionary<string, DialPhase>? PressedDialPhases()
    {
        var pressed = _dialSequences.Where(e => e.Value.Phase != DialPhase.Open).ToList();
        return pressed.Count == 0 ? null : Sorted(pressed, static v => v.Phase, EndpointKey);
    }

    private static Dictionary<string, DialState> DialStatesOf(MatterObservationCheckpointState state) =>
        (state.DialSequences ?? []).ToDictionary(
            e => e.Key,
            e => new DialState(state.DialPhases?.GetValueOrDefault(e.Key) ?? DialPhase.Open, e.Value));

    public ValueTask RestoreCheckpointAsync(WorkloadInstanceRef instance, string checkpointJson, CancellationToken ct)
    {
        _observedInstance = instance;

        int epoch;
        lock (_observationGate)
        {
            epoch = _observationIncompleteEpoch;
            _observationIncomplete = true;
        }

        Interlocked.Increment(ref _observationStateRevision);

        ForgetObservationCurrency();

        RequireCheckpointSchema(checkpointJson);
        MatterObservationCheckpointState? state;
        try
        {
            state = JsonSerializer.Deserialize(checkpointJson, MatterPluginWireJson.Default.MatterObservationCheckpointState);
        }
        catch (JsonException ex)
        {
            throw new MatterObservationNotApplicableException(
                $"The observation checkpoint did not parse: {ex.Message}", ex);
        }

        if (state is null) throw new MatterObservationNotApplicableException("The observation checkpoint was null.");

        _stateAccumulator.ReplaceAll(state.Clusters);
        Replace(_nodeBatteryTargets, state.BatteryTargets, ParseNodeKey, static v => (IReadOnlyList<string>)v);
        Replace(_nodeBatterySourceEndpoints, state.BatterySourceEndpoints ?? [], ParseNodeKey, static v => v);
        Replace(_vendorStateTargets, state.VendorTargets, ParseReportKey, static v => v);
        Replace(_deviceFriendlyNames, state.FriendlyNames, static k => k, static v => v);
        Replace(_deviceTypeIds, state.DeviceTypes, static k => k, static v => v);
        Replace(_switchFeatureMap, state.SwitchFeatures, ParseEndpointKey, static v => v);
        Replace(_buttonEndpointOrdinals, state.ButtonOrdinals, ParseNodeKey, static v => (IReadOnlyList<ushort>)v);
        Replace(_nodeGrantedMaxInterval, state.GrantedIntervalSeconds, ParseNodeKey, static v => TimeSpan.FromSeconds(v));
        Replace(_lastSwitchEventNumber, state.SwitchEventNumbers, ParseEndpointKey, static v => v);
        Replace(_dialSequences, DialStatesOf(state), ParseEndpointKey, static v => v);
        if (state.LastUsedDials is { } usedDials) Replace(_lastUsedDials, usedDials, ParseNodeKey, static v => v);

        _foldedAggregatesEmitted.Clear();
        foreach (var key in state.FoldedAggregates ?? [])
            _foldedAggregatesEmitted[ParseNodeKey(key)] = 0;

        ForgetReceiveTimeEvidence(NodesNamedBy(state));

        lock (_adapterStartedGate) _lastAdapterProcessId = state.AdapterProcessId;
        _lastThreadStatus = state.ThreadStatus;
        MarkObservationCheckpointChanged();
        MarkSessionHealthDirty();

        if (TryMarkObservationComplete(epoch)) ForgetObservationCurrency();
        return ValueTask.CompletedTask;
    }

    private static void RequireCheckpointSchema(string checkpointJson)
    {
        int version;
        try
        {
            using var document = JsonDocument.Parse(checkpointJson);
            version = document.RootElement.TryGetProperty("schemaVersion", out var element)
                && element.TryGetInt32(out var parsed) ? parsed : 0;
        }
        catch (JsonException ex)
        {
            throw new MatterObservationNotApplicableException($"The observation checkpoint is not JSON: {ex.Message}");
        }

        if (version != ObservationCheckpointSchemaVersion)
        {
            throw new MatterObservationNotApplicableException(
                $"Observation checkpoint schema {version} is not {ObservationCheckpointSchemaVersion}; "
                + "this replica cannot apply it and stays incomplete.");
        }
    }

    private IWorkloadObservationView? ObservationViewForInstance(out Guid instanceId)
    {
        instanceId = _observedInstance?.InstanceId ?? Guid.Empty;
        return instanceId == Guid.Empty ? null : _host.TryGet<IWorkloadObservationView>();
    }

    private static readonly TimeSpan ObservationCatchUpBudget = TimeSpan.FromSeconds(2);

    private async Task<bool> ObservationIsCurrentAsync(CancellationToken ct)
    {
        if (_observationIncomplete) return false;

        var now = _timeProvider.GetUtcNow().UtcTicks;
        if (now - Interlocked.Read(ref _observationCurrencyAnsweredAtTicks) < ObservationCurrencyCacheWindow.Ticks)
            return _observationCurrencyAnswer;

        if (ObservationViewForInstance(out var instanceId) is not { } view) return false;

        var epoch = ObservationIncompletenessEpoch;
        bool current;
        try
        {
            var freshness = await view.CatchUpAsync(instanceId, ObservationCatchUpBudget, ct).ConfigureAwait(false);
            current = freshness is { Availability: ObservationAvailability.Replicated, Complete: true, OwnerPaused: false };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogObservationCurrencyUnavailable(_logger, ex, _instanceId);
            return false;
        }

        if (ObservationIncompletenessEpoch != epoch) return false;

        _observationCurrencyAnswer = current;
        Interlocked.Exchange(ref _observationCurrencyAnsweredAtTicks, _timeProvider.GetUtcNow().UtcTicks);
        return current;
    }

    private async Task<ObservationFreshness?> ReadObservationFreshnessAsync(CancellationToken ct)
    {
        if (ObservationViewForInstance(out var instanceId) is not { } view) return null;

        try
        {
            return await view.GetFreshnessAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogObservationFreshnessUnreadable(_logger, ex, _instanceId);
            return null;
        }
    }

    private async Task<MatterValueView> BuildValueViewAsync(CancellationToken ct)
    {
        var freshness = await ReadObservationFreshnessAsync(ct).ConfigureAwait(false);
        var peerHoldsSession =
            await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote;

        var source = freshness?.Availability == ObservationAvailability.Local ? MatterValueSource.HoldsSession
            : freshness?.Availability == ObservationAvailability.Replicated ? MatterValueSource.CopyOfTheOwner
            : peerHoldsSession ? MatterValueSource.OnTheOwner
            : MatterValueSource.LastReceived;

        var batteryHolders = new Dictionary<ulong, string>();
        var batterySourceEndpoints = new Dictionary<ulong, ushort>();
        foreach (var (nodeId, targets) in _nodeBatteryTargets)
        {
            if (targets.Count == 0) continue;
            batteryHolders[nodeId] = targets[0];
            batterySourceEndpoints[nodeId] = BatterySourceEndpointOf(nodeId);
        }

        return new MatterValueView(
            source,
            freshness?.Complete ?? true,
            freshness?.OwnerPaused ?? false,
            _timeProvider.GetUtcNow(),
            _nodePushFreshness.ToDictionary(e => e.Key, e => e.Value),
            batteryHolders,
            batterySourceEndpoints,
            sourceId => _stateAccumulator.Snapshot(sourceId));
    }

    private async Task AppendReplicationSectionAsync(StringBuilder sb, CancellationToken ct)
    {
        if (await ReadObservationFreshnessAsync(ct).ConfigureAwait(false) is not
            { Availability: ObservationAvailability.Local or ObservationAvailability.Replicated } freshness)
            return;

        sb.AppendLine("## Replication");
        sb.AppendLine();
        sb.AppendLine(freshness.Availability == ObservationAvailability.Local
            ? "- **Source:** this replica holds the adapter session."
            : "- **Source:** replicated from the replica that holds the adapter session.");
        sb.AppendLine($"- **Complete:** {(freshness.Complete ? "yes" : "no — some frames never arrived")}");
        if (freshness.BehindOwner is { } behind)
            sb.AppendLine($"- **Behind owner:** {behind.TotalMilliseconds:F0} ms");
        if (freshness.OwnerPaused)
            sb.AppendLine("- **Owner paused:** the owner stopped publishing; this view will not advance.");
        if (!freshness.Complete)
        {
            sb.AppendLine();
            sb.AppendLine(
                "_An incomplete view translates commands the way a replica without replication does: it reads the "
                + "device before acting. Watch `reeve_workload_observation_gaps_total` for why._");
        }
        sb.AppendLine();
    }

    private void ForgetReceiveTimeEvidence(HashSet<ulong> knownNodes)
    {
        _nodeReachability.Clear();
        _nodePushFreshness.Clear();
        _nodeLivenessAt.Clear();

        foreach (var nodeId in _nodeUnreachableBackoff.Keys)
            if (!knownNodes.Contains(nodeId))
                _nodeUnreachableBackoff.TryRemove(nodeId, out _);
    }

    private static HashSet<ulong> NodesNamedBy(MatterObservationCheckpointState state)
    {
        var nodes = new HashSet<ulong>();
        foreach (var sourceId in state.Clusters.Keys.Concat(state.FriendlyNames.Keys).Concat(state.DeviceTypes.Keys))
            if (TryParseDeviceAddress(sourceId, out var fromSourceId, out _)) nodes.Add(fromSourceId);
        foreach (var key in state.BatteryTargets.Keys.Concat(state.ButtonOrdinals.Keys)
                     .Concat(state.GrantedIntervalSeconds.Keys).Concat(state.FoldedAggregates ?? [])
                     .Concat((IEnumerable<string>?)state.BatterySourceEndpoints?.Keys ?? [])
                     .Concat((IEnumerable<string>?)state.LastUsedDials?.Keys ?? []))
            nodes.Add(ParseNodeKey(key));
        foreach (var key in state.SwitchFeatures.Keys.Concat(state.SwitchEventNumbers.Keys)
                     .Concat((IEnumerable<string>?)state.DialSequences?.Keys ?? []))
            nodes.Add(ParseEndpointKey(key).Item1);
        foreach (var key in state.VendorTargets.Keys) nodes.Add(ParseReportKey(key).Item1);
        return nodes;
    }

    private string? AdapterProcessIdSnapshot()
    {
        lock (_adapterStartedGate) return _lastAdapterProcessId;
    }

    private void ForgetObservationCurrency() =>
        Interlocked.Exchange(ref _observationCurrencyAnsweredAtTicks, 0);

    private static T RequireAdapterPayload<T>(AdapterObservation observation, JsonTypeInfo<T> type) where T : class =>
        DeserializeAdapterPayload(observation.PayloadJson, type)
        ?? throw new MatterObservationNotApplicableException(
            $"Observed {observation.FrameKind} frame {observation.MessageId} did not parse as {typeof(T).Name}.");

    private static string NodeKey(ulong nodeId) => nodeId.ToString(CultureInfo.InvariantCulture);

    private static string EndpointKey((ulong NodeId, ushort EndpointId) key) =>
        string.Create(CultureInfo.InvariantCulture, $"{key.NodeId}:{key.EndpointId}");

    private static string ReportKey((ulong NodeId, ushort EndpointId, uint ClusterId) key) =>
        string.Create(CultureInfo.InvariantCulture, $"{key.NodeId}:{key.EndpointId}:{key.ClusterId}");

    private static ulong ParseNodeKey(string key) =>
        ulong.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var nodeId)
            ? nodeId
            : throw new MatterObservationNotApplicableException($"Checkpoint node key '{key}' is not a node id.");

    private static (ulong, ushort) ParseEndpointKey(string key)
    {
        var parts = key.Split(':');
        if (parts.Length != 2
            || !ulong.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var nodeId)
            || !ushort.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var endpointId))
        {
            throw new MatterObservationNotApplicableException($"Checkpoint endpoint key '{key}' is not node:endpoint.");
        }

        return (nodeId, endpointId);
    }

    private static (ulong, ushort, uint) ParseReportKey(string key)
    {
        var parts = key.Split(':');
        if (parts.Length != 3
            || !ulong.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var nodeId)
            || !ushort.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var endpointId)
            || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var clusterId))
        {
            throw new MatterObservationNotApplicableException(
                $"Checkpoint report key '{key}' is not node:endpoint:cluster.");
        }

        return (nodeId, endpointId, clusterId);
    }

    private static SortedDictionary<string, TOut> Sorted<TIn, TOut>(
        IEnumerable<KeyValuePair<string, TIn>> source, Func<TIn, TOut> value)
    {
        var sorted = new SortedDictionary<string, TOut>(StringComparer.Ordinal);
        foreach (var (key, item) in source) sorted[key] = value(item);
        return sorted;
    }

    private static SortedDictionary<string, TOut> Sorted<TKey, TIn, TOut>(
        IEnumerable<KeyValuePair<TKey, TIn>> source, Func<TIn, TOut> value, Func<TKey, string> key)
    {
        var sorted = new SortedDictionary<string, TOut>(StringComparer.Ordinal);
        foreach (var (k, item) in source) sorted[key(k)] = value(item);
        return sorted;
    }

    private static void Replace<TKey, TIn, TOut>(
        CheckpointMap<TKey, TOut> target,
        IReadOnlyDictionary<string, TIn> source, Func<string, TKey> key, Func<TIn, TOut> value)
        where TKey : notnull
    {
        target.Clear();
        foreach (var (k, item) in source) target[key(k)] = value(item);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Every stored node was re-interviewed and durably settled, so this replica's Matter state stands on the same evidence a freshly started one does; the observation gap is closed.")]
    private static partial void LogObservationGapClosed(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Matter observation checkpoint: {Bytes} bytes over {Devices} devices with carried state.")]
    private static partial void LogObservationCheckpointSized(ILogger logger, Guid instanceId, int bytes, int devices);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not ask how current this replica's observed Matter state is; translating the command the way a replica without replication does.")]
    private static partial void LogObservationCurrencyUnavailable(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not read observation freshness for a page.")]
    private static partial void LogObservationFreshnessUnreadable(ILogger logger, Exception exception, Guid instanceId);

}

internal sealed record MatterObservationCheckpointState
{
    public required int SchemaVersion { get; init; }
    public required SortedDictionary<string, SortedDictionary<string, string>> Clusters { get; init; }
    public required SortedDictionary<string, string[]> BatteryTargets { get; init; }
    public required SortedDictionary<string, string> VendorTargets { get; init; }
    public required SortedDictionary<string, string> FriendlyNames { get; init; }
    public required SortedDictionary<string, uint> DeviceTypes { get; init; }
    public required SortedDictionary<string, uint> SwitchFeatures { get; init; }
    public required SortedDictionary<string, ushort[]> ButtonOrdinals { get; init; }
    public required SortedDictionary<string, int> GrantedIntervalSeconds { get; init; }
    public required SortedDictionary<string, ulong> SwitchEventNumbers { get; init; }

    public string[]? FoldedAggregates { get; init; }

    public SortedDictionary<string, ushort>? BatterySourceEndpoints { get; init; }

    public SortedDictionary<string, int>? DialSequences { get; init; }

    public SortedDictionary<string, DialPhase>? DialPhases { get; init; }

    public SortedDictionary<string, ushort>? LastUsedDials { get; init; }

    public string? AdapterProcessId { get; init; }
    public MatterThreadStatusEvent? ThreadStatus { get; init; }

    public bool IsEmpty =>
        Clusters.Count == 0 && BatteryTargets.Count == 0 && VendorTargets.Count == 0 && FriendlyNames.Count == 0
        && DeviceTypes.Count == 0 && SwitchFeatures.Count == 0 && ButtonOrdinals.Count == 0
        && GrantedIntervalSeconds.Count == 0 && SwitchEventNumbers.Count == 0
        && FoldedAggregates is null && BatterySourceEndpoints is null && DialSequences is null
        && LastUsedDials is null
        && AdapterProcessId is null && ThreadStatus is null;
}
