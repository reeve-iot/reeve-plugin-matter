using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId}: publisher granted a {Granted:0}s report interval against our requested 300s; freshness window for this node is now {Window:0}s.")]
    private static partial void LogReportIntervalGranted(ILogger logger, Guid instanceId, ulong nodeId, double granted, double window);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Asked the adapter to stop '{CommandKind}' ({CorrelationId}): {Outcome}.")]
    private static partial void LogAskedAdapterToStopCommand(ILogger logger, Guid instanceId, string commandKind, Guid correlationId, WorkloadCommandDispatchOutcome outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not ask the adapter to stop '{CommandKind}'.")]
    private static partial void LogCouldNotAskAdapterToStop(ILogger logger, Exception exception, Guid instanceId, string commandKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Session-plane command sender bound for the adapter workload.")]
    private static partial void LogCommandSenderBound(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Adapter health watchdog: adapter online.")]
    private static partial void LogWatchdogAdapterOnline(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not resolve adapter session ownership; treating as Unknown (fail-open).")]
    private static partial void LogSessionOwnershipUnresolved(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] The adapter session for workload {WorkloadId} is now held by a PEER replica. This one stands its fleet-wide sweep down and receives no adapter frames at all, so its diagnostics view reports subscription, reachability and Thread status from the owner's published snapshot rather than from its own memory. Commands still route to the owner.")]
    private static partial void LogSessionHeldByPeerReplica(ILogger logger, Guid instanceId, string workloadId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] This replica now drives the fleet-wide sweep for workload {WorkloadId} (ownership: {Ownership}). It publishes session health for the others to render only while it is the replica the adapter's frames arrive at.")]
    private static partial void LogDrivingFleetSweep(ILogger logger, Guid instanceId, string workloadId, WorkloadSessionOwnership ownership);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} hit a not-connected adapter; backing off.")]
    private static partial void LogReEmitAttemptNotConnected(ILogger logger, Exception exception, Guid instanceId, int attempt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} failed; backing off.")]
    private static partial void LogReEmitAttemptFailed(ILogger logger, Exception exception, Guid instanceId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Session-established discovery re-emit settled every reachable node; the rest are unreachable and are retried by the state poll on its unreachable backoff.")]
    private static partial void LogReEmitSettledEveryReachableNode(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Failed to raise the stuck-reconnect issue (best-effort).")]
    private static partial void LogStuckReconnectIssueNotRaised(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Failed to clear the stuck-reconnect issue (best-effort).")]
    private static partial void LogStuckReconnectIssueNotCleared(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Watchdog cleared — adapter messages resumed.")]
    private static partial void LogWatchdogCleared(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] First successful adapter operation — health recovered to Healthy.")]
    private static partial void LogFirstAdapterOperationSucceeded(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] A peer replica holds the adapter session; it owns the startup verification.")]
    private static partial void LogPeerOwnsStartupVerification(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] The adapter connected again (same process) — frames sent while it was away were dropped, so nothing remembered vouches for a device any more.")]
    private static partial void LogAdapterReconnectedSameProcess(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Adapter announced a {Which} process (version {Version}, started {StartedAt:O}) — it holds no subscriptions, so every stored node must be re-subscribed.")]
    private static partial void LogAdapterAnnounced(ILogger logger, Guid instanceId, string which, string version, DateTimeOffset startedAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Adapter reachable again ({Trigger}) — launching a session-established discovery re-emit so subscriptions are re-issued and the destructive-repair gate re-opens per node once each node settles.")]
    private static partial void LogAdapterReachableAgain(ILogger logger, Guid instanceId, string trigger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State-poll loop ended with an error during shutdown.")]
    private static partial void LogStatePollEndedDuringShutdown(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Resync triggered — re-issued cluster subscriptions and re-emitted discovery.")]
    private static partial void LogResyncTriggered(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Command for {SourceId}: reading {Count} cluster(s) it is translated against and this replica cannot vouch for.")]
    private static partial void LogReadingClustersForCommand(ILogger logger, Guid instanceId, string sourceId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) carried out its verb without {Withheld}: the picker held no selection, which beside a verb is the interface echoing reported state rather than a resident choosing, so the device keeps what it already had.")]
    private static partial void LogTypedCommandWithoutSelection(ILogger logger, Guid instanceId, string sourceId, DeviceType deviceType, string withheld);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Post-command state read-back failed for node {NodeId}.")]
    private static partial void LogPostCommandReadBackFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {OldNodeId} shares UniqueID with freshly-commissioned {NewNodeId} — removing stale duplicate.")]
    private static partial void LogStaleDuplicateRemoved(ILogger logger, Guid instanceId, ulong oldNodeId, ulong newNodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] BasicInformation payload for node {NodeId} yielded no identity fields: {Payload}")]
    private static partial void LogBasicInformationYieldedNoIdentity(ILogger logger, Guid instanceId, ulong nodeId, string? payload);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Backfilled identity for node {NodeId}: vendor 0x{VendorId:X4}, product 0x{ProductId:X4}, UniqueID {UniqueIdState}.")]
    private static partial void LogIdentityBackfilled(ILogger logger, Guid instanceId, ulong nodeId, ushort vendorId, ushort productId, string uniqueIdState);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] {SourceId}: service areas changed, descriptor re-published.")]
    private static partial void LogServiceAreasChanged(ILogger logger, Guid instanceId, string sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Starting commissioning for node label: {NodeLabel} (wifi={HasWifi}).")]
    private static partial void LogCommissioningStarting(ILogger logger, Guid instanceId, string nodeLabel, string hasWifi);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Thread dataset refresh did not complete ({Fault}); serving the cached dataset and retrying later.")]
    private static partial void LogThreadDatasetRefreshIncomplete(ILogger logger, Guid instanceId, string fault);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Node {NodeId}: no subscription traffic within the freshness window; re-establishing the wildcard subscription (trigger: {Reason}).")]
    private static partial void LogWildcardSubscriptionReestablished(ILogger logger, Guid instanceId, ulong nodeId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} is a {Kind} intermittently connected device (featureMap 0x{FeatureMap:X}, operatingMode {Mode}). {CheckIn}")]
    private static partial void LogIntermittentlyConnectedDevice(ILogger logger, Guid instanceId, ulong nodeId, string kind, uint featureMap, byte? mode, string checkIn);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Second-chance Descriptor for node {NodeId}: deviceType=0x{DeviceType:X4}, ServerList={ServerListCount} entries, evicted {EvictedCount} phantom cluster(s).")]
    private static partial void LogSecondChanceDescriptor(ILogger logger, Guid instanceId, ulong nodeId, uint deviceType, int serverListCount, int evictedCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} exposed no mapped clusters on endpoint {Endpoint}{Cause}, and a readable pass put its device(s) on [{Settled}] — emitting nothing here.")]
    private static partial void LogNoMappedClustersEndpointSettled(ILogger logger, Guid instanceId, ulong nodeId, ushort endpoint, string cause, string settled);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} exposed no mapped clusters on endpoint {Endpoint}; emitting an unknown device so the source still resolves.")]
    private static partial void LogNoMappedClustersUnknownDevice(ILogger logger, Guid instanceId, ulong nodeId, ushort endpoint);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Emitted discovery for node {NodeId} as {SourceId} ({DeviceType}) with {ClusterCount} mapped cluster(s).")]
    private static partial void LogDiscoveryEmitted(ILogger logger, Guid instanceId, ulong nodeId, string sourceId, string deviceType, int clusterCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Skipping utility-only endpoint {EndpointId} on node {NodeId} (no mapped clusters).")]
    private static partial void LogUtilityEndpointSkipped(ILogger logger, Guid instanceId, ushort endpointId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Scene-controller fold: node {NodeId} button endpoint {EndpointId} collected for aggregate {AggregateNodeId}:0 (not emitted per-endpoint).")]
    private static partial void LogSceneControllerButtonFolded(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, ulong aggregateNodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Multi-endpoint: node {NodeId} endpoint {EndpointId} discovered as {DeviceType} ({SourceId}).")]
    private static partial void LogMultiEndpointDiscovered(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, string deviceType, string sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} exposes no device on endpoint 1 ({Cause}) — emitting removal for {SourceId}.")]
    private static partial void LogEndpointOneRemoval(ILogger logger, Guid instanceId, ulong nodeId, string cause, string sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Rehydrated folded-button routing for node {NodeId} from the fabric store: [{Endpoints}] → {SourceId}. Button presses route correctly without a re-interview.")]
    private static partial void LogFoldedButtonRoutingRehydrated(ILogger logger, Guid instanceId, ulong nodeId, string endpoints, string sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Scene-controller aggregate: node {NodeId} → {SourceId} with {ButtonCount} button channel(s) [{Endpoints}].")]
    private static partial void LogSceneControllerAggregate(ILogger logger, Guid instanceId, ulong nodeId, string sourceId, int buttonCount, string endpoints);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} has {Count} power source endpoints with a battery; the one on endpoint {EndpointId} supplies the battery of its devices and the others are ignored.")]
    private static partial void LogSeveralBatteryPowerSources(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Preserving stored EP0 battery interview for node {NodeId} — this pass did not re-read EP0 (sleepy source), so the durable battery signal is kept.")]
    private static partial void LogEp0BatteryInterviewPreserved(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] TryReadAclAdminSummaryAsync: best-effort ACL read failed for node {NodeId}.")]
    private static partial void LogAclReadFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Re-interviewing node {NodeId} (full Descriptor re-read + cluster probe).")]
    private static partial void LogReInterviewingNode(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] A {RunningScope} discovery re-emit for session epoch {RunningEpoch} is already walking — the {Scope} pass offered for epoch {Epoch} is dropped, so a node is not subscribed twice.")]
    private static partial void LogReEmitAlreadyWalking(ILogger logger, Guid instanceId, ReEmitScope runningScope, int runningEpoch, ReEmitScope scope, int epoch);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Session epoch {Epoch} supersedes a discovery re-emit still walking the node list — cancelling it, so the nodes it has not reached are subscribed once by this pass rather than twice by both.")]
    private static partial void LogReEmitSuperseded(ILogger logger, Guid instanceId, int epoch);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The discovery re-emit for session epoch {Epoch} stopped where it stood: a newer epoch superseded it.")]
    private static partial void LogReEmitStoppedSuperseded(ILogger logger, Guid instanceId, int epoch);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] The adapter session moved to a peer replica while this discovery re-emit was walking the node list — standing down here rather than subscribing the rest through the new owner on top of its own sweep.")]
    private static partial void LogSessionMovedToPeerDuringReEmit(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Battery node {NodeId} re-emitted but its battery target is not yet established (the power source on endpoint {SourceEndpointId} likely asleep); leaving the retry gate open.")]
    private static partial void LogBatteryTargetNotEstablished(ILogger logger, Guid instanceId, ulong nodeId, ushort sourceEndpointId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Reconnect: accumulator empty for node {NodeId} (cold adapter restart) — running a full re-interview so typed devices keep their type.")]
    private static partial void LogReconnectAccumulatorEmpty(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Reconnect: node {NodeId} has only a root interview and no in-memory folded-button ordinal map (a restarted scene-controller remote) — running a full re-interview to rebuild the {SourceId} aggregate and its button routing.")]
    private static partial void LogReconnectFoldedOrdinalsMissing(ILogger logger, Guid instanceId, ulong nodeId, string sourceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Reconnect (stored interview): node {NodeId} has no operational address or has not answered in this session; re-emitting nothing but still re-subscribing.")]
    private static partial void LogReconnectStoredInterviewNoAddress(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Reconnect: node {NodeId} has a bridged device whose name no read has recorded yet — running a full re-interview to read it.")]
    private static partial void LogReconnectBridgedNameMissing(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Reconnect (stored interview): node {NodeId} endpoint {EndpointId} re-emitted as {DeviceType}.")]
    private static partial void LogReconnectEndpointReEmitted(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, string deviceType);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Reconnect (stored interview): self-healed the battery association for node {NodeId} from the power source on endpoint {SourceEndpointId} onto {TargetCount} app endpoint(s).")]
    private static partial void LogBatteryAssociationSelfHealed(ILogger logger, Guid instanceId, ulong nodeId, ushort sourceEndpointId, int targetCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: the retry of the discovery re-emit failed.")]
    private static partial void LogStatePollReEmitRetryFailed(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: refresh failed for node {NodeId}.")]
    private static partial void LogStatePollRefreshFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: identity backfill failed for node {NodeId}.")]
    private static partial void LogStatePollBackfillFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not publish session health for the other replicas; the diagnostics view falls back to reporting that it cannot observe this.")]
    private static partial void LogSessionHealthNotPublished(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not read the session owner's published health; the view reports that it cannot observe this rather than guessing.")]
    private static partial void LogSessionOwnerHealthUnreadable(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Node {NodeId}: check-in-triggered resubscribe failed; the poll loop will retry.")]
    private static partial void LogCheckInResubscribeFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Thread Border Router came online.{Mesh}")]
    private static partial void LogThreadBorderRouterOnline(ILogger logger, Guid instanceId, string mesh);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} is reachable again ({AddressCount} address(es), traffic {TrafficVerdict}).")]
    private static partial void LogNodeReachableAgain(ILogger logger, Guid instanceId, ulong nodeId, int? addressCount, string trafficVerdict);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} lost its operational address — recording the first-unresolved stamp so 'how long has it been gone' survives a restart of this process or of the adapter.")]
    private static partial void LogOperationalAddressLost(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} has an operational address again — clearing its first-unresolved stamp.")]
    private static partial void LogOperationalAddressRegained(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Bridged device {SourceId} Reachable changed to {Online}.")]
    private static partial void LogBridgedReachableChanged(ILogger logger, Guid instanceId, string sourceId, bool online);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] PartsList change for node {NodeId}: new list empty — ignoring.")]
    private static partial void LogPartsListEmpty(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] PartsList change for node {NodeId}: node not in store — ignoring.")]
    private static partial void LogPartsListNodeNotInStore(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Dynamic PartsList: endpoint {EndpointId} vanished on node {NodeId} — emitting removal.")]
    private static partial void LogPartsListEndpointVanished(ILogger logger, Guid instanceId, ushort endpointId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Dynamic PartsList: {Count} new endpoint(s) on node {NodeId} — re-walking.")]
    private static partial void LogPartsListEndpointsAdded(ILogger logger, Guid instanceId, int count, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId}: empty/malformed — ignoring.")]
    private static partial void LogServerListReportMalformed(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] ServerList report for unknown node {NodeId} — ignoring.")]
    private static partial void LogServerListReportUnknownNode(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId} is the root endpoint or not a known application endpoint (no stored baseline) — ignoring (no re-interview).")]
    private static partial void LogServerListReportNoBaseline(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Trace, Message = "[MatterPlugin:{InstanceId}] ServerList report for node {NodeId} ep {EndpointId} matches stored interview — no re-interview.")]
    private static partial void LogServerListReportMatchesStored(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] ServerList changed for node {NodeId} ep {EndpointId} ({Count} clusters advertised) — scheduling full re-interview.")]
    private static partial void LogServerListChanged(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Automatic ServerList re-interview for node {NodeId} deferred — the node is not ready (session down or reconnect snapshot not yet settled). The re-emit pass will re-type it.")]
    private static partial void LogServerListReInterviewDeferred(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Message = "[MatterPlugin:{InstanceId}] Cluster event: node {NodeId} endpoint {EndpointId} cluster 0x{ClusterId:X4} event 0x{EventId:X2} #EventNumber={EventNumber} priority={Priority}.")]
    private static partial void LogClusterEvent(ILogger logger, LogLevel level, Guid instanceId, ulong nodeId, ushort endpointId, uint clusterId, uint eventId, ulong eventNumber, byte priority);

    [LoggerMessage(Level = LogLevel.Trace, Message = "[MatterPlugin:{InstanceId}] Suppressing ShortRelease→singleClick on MSM-capable endpoint {NodeId}:{EndpointId} (MultiPressComplete is the single-click source).")]
    private static partial void LogShortReleaseSuppressed(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Switch cluster: unknown EventId 0x{EventId:X2} on node {NodeId} endpoint {EndpointId} — ignored.")]
    private static partial void LogSwitchUnknownEvent(ILogger logger, Guid instanceId, uint eventId, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} decommissioned — removing from store.")]
    private static partial void LogNodeDecommissioned(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Decommission of node {NodeId}: adapter initiated pending-removal (device offline or did not ACK RemoveFabric). The adapter will retry on next reconnect. Local state is being cleared now.")]
    private static partial void LogDecommissionPendingRemoval(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Decommission of node {NodeId}: on-device RemoveFabric confirmed by device.")]
    private static partial void LogDecommissionConfirmed(ILogger logger, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] No fabric stored yet — skipping the startup reachability check.")]
    private static partial void LogNoFabricStored(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Sending commissioning/open-window request for node {NodeId} (correlation {CorrelationId}, window {WindowSeconds}s).")]
    private static partial void LogOpenWindowRequestSent(ILogger logger, Guid instanceId, ulong nodeId, Guid correlationId, int windowSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Sending commissioning/revoke-window request for node {NodeId} (correlation {CorrelationId}).")]
    private static partial void LogRevokeWindowRequestSent(ILogger logger, Guid instanceId, ulong nodeId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The adapter's controller is not ready yet; the fabric verification waits for the next adapter start.")]
    private static partial void LogControllerNotReady(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not load node {NodeId} to resolve a device id; using a derived id.")]
    private static partial void LogDeviceIdLoadFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The humidity read for node {NodeId} failed; the poll goes on without it.")]
    private static partial void LogHumidityPollReadFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The fabric probe of node {NodeId} failed; the next node is tried.")]
    private static partial void LogFabricProbeFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Sending the Thread network failed; the caller goes on.")]
    private static partial void LogThreadNetworkSendFailed(ILogger logger, Exception exception, Guid instanceId);
}
