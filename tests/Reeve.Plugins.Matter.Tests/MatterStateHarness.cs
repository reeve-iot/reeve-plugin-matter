using Reeve.Contracts;
using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;

namespace Reeve.Plugins.Matter.Tests;

internal sealed class MatterStateHarness
{
    private const string LinkInstance = "test";
    private const string AdapterType = "matter";

    public MatterPlugin Plugin { get; }

    public IPluginHostServices Host { get; }

    public CapturingDeviceEventSink Sink { get; }
    public FakeMatterAdapter Adapter { get; }
    public Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry IssueRegistry { get; }
    public ManualTimeProvider? Time { get; }

    public Reeve.PluginAbstractions.ObjectStorage.IObjectStorage Storage { get; private set; } = null!;

    public Guid InstanceId { get; }

    private MatterStateHarness(MatterPlugin plugin, CapturingDeviceEventSink sink, FakeMatterAdapter adapter,
        Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry issueRegistry, Guid instanceId,
        IPluginHostServices host, ManualTimeProvider? time = null)
    {
        InstanceId = instanceId;
        Host = host;
        Plugin = plugin;
        Sink = sink;
        Adapter = adapter;
        IssueRegistry = issueRegistry;
        Time = time;
    }

    public MatterFabricStore FabricStore()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.WithObjectStorage(Storage);
        return new MatterFabricStore(InstanceId, host, NullLogger.Instance);
    }

    public static MatterStateHarness RestartOver(MatterStateHarness previous, IDeviceEventSink sink)
        => CreateWithSink(sink, previous.Storage, previous.Adapter, previous.InstanceId);

    public static MatterStateHarness RestartOverWithoutSession(MatterStateHarness previous, IDeviceEventSink sink)
        => CreateWithSink(sink, previous.Storage, previous.Adapter, previous.InstanceId, injectCommandSender: false);

    public static MatterStateHarness CreateWithoutSession()
        => CreateWithSink(new CapturingDeviceEventSink(), storage: null, adapter: null, injectCommandSender: false);

    private static IPluginHostServices BuildHost(IDeviceEventSink sink,
        out Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry issueRegistry,
        Reeve.PluginAbstractions.ObjectStorage.IObjectStorage? storage = null,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        issueRegistry = Substitute.For<Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry>();
        issueRegistry.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueRegistry.RaiseIssueAsync(Arg.Any<Reeve.PluginAbstractions.Repairs.IssueReport>(),
            Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(logger ?? NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        var protector = Substitute.For<IPluginDataProtector>();
        protector.Protect(Arg.Any<byte[]>()).Returns(call => call.Arg<byte[]>());
        protector.Unprotect(Arg.Any<byte[]>()).Returns(call => call.Arg<byte[]>());
        host.DataProtector.Returns(protector);
        host.WithObjectStorage(storage ?? new FakeObjectStorage());
        host.DeviceEvents.Returns(sink);
        host.IssueRegistry.Returns(issueRegistry);
        host.WithoutDistributedCache().WithoutHttpEgress().WithoutConnectionOwnership().WithoutObservationView();
        return host;
    }

    private static Dictionary<string, string> Config() => new();

    public static MatterStateHarness CreateWithSink(IDeviceEventSink sink)
        => CreateWithSink(sink, storage: null, adapter: null);

    private static MatterStateHarness CreateWithSink(IDeviceEventSink sink,
        Reeve.PluginAbstractions.ObjectStorage.IObjectStorage? storage, FakeMatterAdapter? adapter,
        Guid? instanceId = null, bool injectCommandSender = true)
    {
        var effectiveStorage = storage ?? new FakeObjectStorage();
        var host = BuildHost(sink, out var issueRegistry, effectiveStorage);
        var effectiveInstanceId = instanceId ?? Guid.NewGuid();
        var plugin = new MatterPlugin(effectiveInstanceId, Config(), host);
        var harness = new MatterStateHarness(plugin, new CapturingDeviceEventSink(),
            adapter ?? new FakeMatterAdapter(), issueRegistry, effectiveInstanceId, host)
        {
            Storage = effectiveStorage,
        };
        if (injectCommandSender) harness.InjectCommandSender();
        return harness;
    }

    public static MatterStateHarness CreateWithManualTime(
        IPluginDistributedCache? distributedCache = null,
        Reeve.PluginAbstractions.ObjectStorage.IObjectStorage? storage = null,
        Guid? instanceId = null,
        Microsoft.Extensions.Logging.ILogger? logger = null,
        IDeviceEventSink? deviceEvents = null,
        FakeMatterAdapter? adapter = null)
    {
        var time = new ManualTimeProvider();
        var sink = deviceEvents as CapturingDeviceEventSink ?? new CapturingDeviceEventSink();
        var effectiveStorage = storage ?? new FakeObjectStorage();
        var host = BuildHost(deviceEvents ?? sink, out var issueRegistry, effectiveStorage, logger);
        if (distributedCache is not null) host.WithDistributedCache(distributedCache);
        var effectiveInstanceId = instanceId ?? Guid.NewGuid();
        var plugin = new MatterPlugin(effectiveInstanceId, Config(), host, time);
        var harness = new MatterStateHarness(plugin, sink, adapter ?? new FakeMatterAdapter(), issueRegistry, effectiveInstanceId, host, time)
        {
            Storage = effectiveStorage,
        };
        harness.InjectCommandSender();
        return harness;
    }

    public static MatterStateHarness CreateWithVendorPacks(
        string sources, HttpMessageHandler? http,
        Reeve.PluginAbstractions.Cluster.IPluginConnectionOwnership? ownership,
        Reeve.PluginAbstractions.ObjectStorage.IObjectStorage? storage = null, IPluginDistributedCache? cache = null,
        Microsoft.Extensions.Logging.ILogger? logger = null, Guid? instanceId = null,
        FakeMatterAdapter? adapter = null)
    {
        var time = new ManualTimeProvider();
        var sink = new CapturingDeviceEventSink();
        var effectiveStorage = storage ?? new FakeObjectStorage();
        var host = BuildHost(sink, out var issueRegistry, effectiveStorage, logger);
        if (http is not null) host.WithHttpEgress(http); else host.WithoutHttpEgress();
        if (ownership is not null) host.WithConnectionOwnership(ownership); else host.WithoutConnectionOwnership();
        if (cache is not null) host.WithDistributedCache(cache);
        var effectiveInstanceId = instanceId ?? Guid.NewGuid();
        var config = Config();
        config["VendorPackSources"] = sources;
        var plugin = new MatterPlugin(effectiveInstanceId, config, host, time);
        var harness = new MatterStateHarness(
            plugin, sink, adapter ?? new FakeMatterAdapter(), issueRegistry, effectiveInstanceId, host, time)
        {
            Storage = effectiveStorage,
        };
        harness.InjectCommandSender();
        return harness;
    }

    public static MatterStateHarness CreateWithTime(
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var time = new ManualTimeProvider();
        var sink = new CapturingDeviceEventSink();
        var storage = new FakeObjectStorage();
        var host = BuildHost(sink, out var issueRegistry, storage, logger);
        var instanceId = Guid.NewGuid();
        var config = Config();
        var plugin = new MatterPlugin(instanceId, config, host, time);
        var harness = new MatterStateHarness(plugin, sink, new FakeMatterAdapter(), issueRegistry, instanceId, host, time)
        {
            Storage = storage,
        };
        harness.InjectCommandSender();
        return harness;
    }

    public static MatterStateHarness CreateWithLogger(Microsoft.Extensions.Logging.ILogger logger)
    {
        var sink = new CapturingDeviceEventSink();
        var storage = new FakeObjectStorage();
        var host = BuildHost(sink, out var issueRegistry, storage, logger);
        var instanceId = Guid.NewGuid();
        var plugin = new MatterPlugin(instanceId, Config(), host);
        var harness = new MatterStateHarness(plugin, sink, new FakeMatterAdapter(), issueRegistry, instanceId, host)
        {
            Storage = storage,
        };
        harness.InjectCommandSender();
        return harness;
    }

    public static MatterStateHarness Create()
    {
        var sink = new CapturingDeviceEventSink();
        var storage = new FakeObjectStorage();
        var host = BuildHost(sink, out var issueRegistry, storage);
        var instanceId = Guid.NewGuid();
        var plugin = new MatterPlugin(instanceId, Config(), host);
        var harness = new MatterStateHarness(plugin, sink, new FakeMatterAdapter(), issueRegistry, instanceId, host)
        {
            Storage = storage,
        };
        harness.InjectCommandSender();
        return harness;
    }

    public StoredNode MakeNode(ulong nodeId, Guid? logicalDeviceId = null, string? label = null) =>
        new(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u,
            logicalDeviceId, DateTimeOffset.UtcNow, UniqueId: null, Label: label);

    public Task DeliverReachabilityAsync(int addressCount, params ulong[] nodeIds) =>
        Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            System.Text.Json.JsonSerializer.Serialize(
                new MatterNodeReachabilityEvent(
                    nodeIds.Select(id => new MatterNodeReachability(id, addressCount, addressCount > 0, addressCount == 0, 0))
                        .ToArray(),
                    Time?.GetUtcNow() ?? DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));

    public async Task SaveSettledNodeAsync(ulong nodeId)
    {
        Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await Plugin.FabricStore.SaveNodeAsync(MakeNode(nodeId) with { UniqueId = "resolved" }, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(Plugin, true);
    }

    public Task DeliverSubscribeEventAsync(ulong nodeId, ushort endpointId, uint clusterId, uint attribute, string valueJson,
        uint subscriptionId = 1)
    {
        var evt = new MatterClusterSubscribeEvent(
            CorrelationId: Guid.NewGuid(), SubscriptionId: subscriptionId, NodeId: nodeId, EndpointId: endpointId,
            ClusterId: clusterId, AttributeId: attribute, ValueJson: valueJson, Timestamp: DateTimeOffset.UtcNow);
        return MatterPluginTestSeam.DispatchAsync(Plugin,
            $"{AdapterLinkAddresses.Root}/{AdapterType}/{LinkInstance}/matter/cluster/subscribe", TestWire.Serialize(evt));
    }

    public async Task DeliverDecommissionResponseAsync(ulong nodeId, bool success)
    {
        if (!success) return;
        var method = typeof(MatterPlugin).GetMethod("HandleNodeDecommissionedAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await (Task)method.Invoke(Plugin, [nodeId, CancellationToken.None])!;
    }

    private void InjectCommandSender()
    {
        MatterPluginTestSeam.InjectCommandSender(Plugin, new FakeAdapterCommandSender(Adapter));
    }
}

internal sealed class FakeAdapterCommandSender : IWorkloadCommandSender
{
    private readonly FakeMatterAdapter _adapter;
    public FakeAdapterCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

    public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
    {
        _adapter.Handle(command);
        return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
    }

    public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
        => ValueTask.FromResult(_adapter.Ownership);

    public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
        string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
    {
        if (command.CommandKind is MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset
            or MatterAdapterSessionFrames.CommandKinds.ListSharingCodeOffers)
        {
            if (_adapter.SharingCodeCommandsFail)
                return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed,
                    new AdapterCommandResponse(command.CorrelationId, false, ErrorCode: "command_failed"));
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset)
                Interlocked.Increment(ref _adapter.SharedDatasetArrivals);
            if (_adapter.SharedDatasetHold is { } hold) await hold.ConfigureAwait(false);
        }
        return AwaitCore(command, ct);
    }

    private WorkloadCommandAwaitResult AwaitCore(AdapterCommand command, CancellationToken ct)
    {
        if (_adapter.TripNoSession(command))
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!);

        var responseJson = _adapter.Handle(command);
        if (ct.IsCancellationRequested && command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork)
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!);
        if (responseJson is null)
        {
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
        }
        var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
        return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response);
    }
}

internal sealed class CapturingDeviceEventSink : IDeviceEventSink
{
    public ConcurrentBag<TypedDiscoveredDevice> Discovered { get; } = new();
    public List<(string SourceId, CanonicalDevice State, string? Raw)> TypedStates { get; } = new();
    public List<(string SourceId, string Json)> RawStates { get; } = new();
    public ConcurrentBag<string> Removed { get; } = new();
    private readonly object _gate = new();

    public Func<TypedDiscoveredDevice, Exception?>? RefuseDiscovery { get; set; }

    public Task DeviceDiscoveredAsync(TypedDiscoveredDevice device, CancellationToken cancellationToken)
    {
        if (RefuseDiscovery?.Invoke(device) is { } refusal) throw refusal;
        Discovered.Add(device);
        return Task.CompletedTask;
    }

    public Task DeviceRemovedAsync(string deviceSourceId, CancellationToken cancellationToken)
    {
        Removed.Add(deviceSourceId);
        return Task.CompletedTask;
    }

    public Task DeviceStateChangedAsync(string deviceSourceId, string stateJson, CancellationToken cancellationToken)
    {
        lock (_gate) RawStates.Add((deviceSourceId, stateJson));
        return Task.CompletedTask;
    }

    public Task DeviceStateChangedAsync(string deviceSourceId, CanonicalDevice state, string? rawVendorPayload, CancellationToken cancellationToken)
    {
        lock (_gate) TypedStates.Add((deviceSourceId, state, rawVendorPayload));
        return Task.CompletedTask;
    }

    public Task DeviceCapabilitiesChangedAsync(string deviceSourceId, CapabilityAvailabilityDescriptor descriptor, CancellationToken cancellationToken)
        => Task.CompletedTask;

    public List<(string SourceId, DeviceEventOccurredEvent Event)> Events { get; } = new();

    public Task DeviceEventOccurredAsync(
        string deviceSourceId, DeviceEventOccurredEvent @event, string? rawPayload, DateTimeOffset? observedAtUtc,
        CancellationToken cancellationToken)
    {
        lock (_gate) Events.Add((deviceSourceId, @event));
        return Task.CompletedTask;
    }

    public List<(string SourceId, bool Online)> AvailabilityChanges { get; } = new();
    private readonly object _availGate = new();

    public Task DeviceAvailabilityChangedAsync(string deviceSourceId, bool online, CancellationToken cancellationToken)
    {
        lock (_availGate) AvailabilityChanges.Add((deviceSourceId, online));
        return Task.CompletedTask;
    }
}

internal sealed class FakeMatterAdapter
{
    private readonly ConcurrentDictionary<uint, string> _clusterAttributes = new();
    private readonly ConcurrentDictionary<(ushort EndpointId, uint ClusterId), string> _endpointClusterAttributes = new();
    private readonly ConcurrentDictionary<uint, int> _clusterFailFirstN = new();
    private readonly ConcurrentDictionary<(ushort EndpointId, uint ClusterId), int> _endpointClusterFailFirstN = new();

    private readonly object _handleGate = new();

    public List<MatterClusterWriteRequest> WriteRequests { get; } = new();
    public List<MatterClusterInvokeRequest> InvokeRequests { get; } = new();
    public List<MatterClusterSubscribeRequest> SubscribeRequests { get; } = new();
    public List<MatterClusterReadRequest> ReadRequests { get; } = new();
    public string? ReadFailureCode { get; set; }
    public List<MatterDecommissionRequest> DecommissionRequests { get; } = new();
    public bool DecommissionSucceeds { get; set; } = true;
    public List<MatterForgetNodeRequest> ForgetRequests { get; } = new();
    public bool ForgetSucceeds { get; set; } = true;
    public string ForgetErrorCode { get; set; } = "forget_failed";
    public List<MatterSetThreadNetworkRequest> ThreadNetworkRequests { get; } = new();
    public bool ThreadNetworkSuccess { get; set; } = true;
    public string? ThreadNetworkErrorCode { get; set; }

    public const string SharedDatasetTlv = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";

    public List<MatterReadSharedThreadDatasetRequest> SharedDatasetRequests { get; } = new();
    public int SharingCodeListRequests;
    public List<MatterSharingCodeOffer> SharingCodeOffers { get; } = new();
    public bool SharingCodeCommandsFail { get; set; }
    public int SharedDatasetArrivals;
    public Task? SharedDatasetHold { get; set; }
    public Func<MatterReadSharedThreadDatasetRequest, MatterReadSharedThreadDatasetResponse?>? SharedDatasetAnswer { get; set; }

    public List<MatterCameraProvideOfferRequest> CameraOffers { get; } = new();
    public List<MatterCameraProvideIceCandidatesRequest> CameraCandidates { get; } = new();
    public List<MatterCameraEndSessionRequest> CameraEnds { get; } = new();
    public bool CameraOfferAccepted { get; set; } = true;
    public int CameraSessionId { get; set; } = 42;

    public bool RespondToInvoke { get; set; } = true;
    public bool InvokeSuccess { get; set; } = true;

    public string? InvokeResponseJson { get; set; }
    public int? InvokeImStatus { get; set; }
    public int? InvokeClusterStatus { get; set; }

    public bool RespondToWrite { get; set; } = true;
    public bool WriteSuccess { get; set; } = true;
    public int? WriteImStatus { get; set; }
    public int? WriteClusterStatus { get; set; }

    public List<MatterVendorSchemaLoadRequest> VendorSchemaRequests { get; } = new();

    public HashSet<uint> VendorSchemaRejects { get; } = new();

    public string VendorSchemaRejectMessage { get; set; } = "rejected by the fake adapter";

    public bool RespondToVendorSchema { get; set; } = true;

    public bool VendorSchemaSuccess { get; set; } = true;

    public string? VendorSchemaErrorMessage { get; set; }

    public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Unknown;

    public int? NoSessionAfterReads { get; set; }

    public bool NoSessionForVendorSchema { get; set; }

    public bool NoSessionForForget { get; set; }

    private int _readsSeen;

    internal bool TripNoSession(AdapterCommand command)
    {
        if (NoSessionForForget && command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ForgetNode) return true;
        if (NoSessionForVendorSchema && command.CommandKind == MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad) return true;
        if (NoSessionAfterReads is not { } limit) return false;
        if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.ClusterRead) return false;
        lock (_handleGate) return ++_readsSeen > limit;
    }

    public void SetCluster(uint clusterId, string attributeValuesJson) => _clusterAttributes[clusterId] = attributeValuesJson;
    public void SetClusterForEndpoint(ushort endpointId, uint clusterId, string attributeValuesJson)
        => _endpointClusterAttributes[(endpointId, clusterId)] = attributeValuesJson;
    public void RemoveClusterForEndpoint(ushort endpointId, uint clusterId)
        => _endpointClusterAttributes.TryRemove((endpointId, clusterId), out _);
    public void SetClusterFailFirstNReads(uint clusterId, int n) => _clusterFailFirstN[clusterId] = n;
    public void SetClusterFailFirstNReadsForEndpoint(ushort endpointId, uint clusterId, int n)
        => _endpointClusterFailFirstN[(endpointId, clusterId)] = n;
    public void RemoveCluster(uint clusterId) => _clusterAttributes.Remove(clusterId, out _);

    public void ClearClusters()
    {
        _clusterAttributes.Clear();
        _endpointClusterAttributes.Clear();
    }

    public Action<AdapterCommand>? OnCommand { get; set; }

    public string? Handle(AdapterCommand command)
    {
        OnCommand?.Invoke(command);
        lock (_handleGate)
        {
        switch (command.CommandKind)
        {
            case MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterSetThreadNetworkRequest)!;
                ThreadNetworkRequests.Add(req);
                return TestWire.Serialize(new MatterSetThreadNetworkResponse(req.CorrelationId,
                    ThreadNetworkSuccess, ThreadNetworkErrorCode));
            }
            case MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterReadSharedThreadDatasetRequest)!;
                SharedDatasetRequests.Add(req);
                var answer = SharedDatasetAnswer is null
                    ? new MatterReadSharedThreadDatasetResponse(req.CorrelationId, true, SharedDatasetTlv)
                    : SharedDatasetAnswer(req);
                return answer is null ? null : TestWire.Serialize(answer);
            }
            case MatterAdapterSessionFrames.CommandKinds.ListSharingCodeOffers:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterListSharingCodeOffersRequest)!;
                Interlocked.Increment(ref SharingCodeListRequests);
                return TestWire.Serialize(new MatterListSharingCodeOffersResponse(req.CorrelationId, true, SharingCodeOffers.ToArray()));
            }
            case MatterAdapterSessionFrames.CommandKinds.ClusterRead:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
                ReadRequests.Add(req);
                var forceFail = false;
                if (_clusterFailFirstN.TryGetValue(req.ClusterId, out var remaining) && remaining > 0)
                {
                    _clusterFailFirstN[req.ClusterId] = remaining - 1;
                    forceFail = true;
                }
                if (_endpointClusterFailFirstN.TryGetValue((req.EndpointId, req.ClusterId), out var endpointRemaining)
                    && endpointRemaining > 0)
                {
                    _endpointClusterFailFirstN[(req.EndpointId, req.ClusterId)] = endpointRemaining - 1;
                    forceFail = true;
                }
                if (!_endpointClusterAttributes.TryGetValue((req.EndpointId, req.ClusterId), out var json))
                    _clusterAttributes.TryGetValue(req.ClusterId, out json);
                var present = !forceFail && json is not null;
                var response = new MatterClusterReadResponse(req.CorrelationId, present, req.NodeId, req.EndpointId, req.ClusterId,
                    AttributeValuesJson: present ? json : null, ErrorCode: present ? null : ReadFailureCode ?? "CLUSTER_NOT_FOUND");
                return TestWire.Serialize(response);
            }
            case MatterAdapterSessionFrames.CommandKinds.ClusterWrite:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterWriteRequest)!;
                WriteRequests.Add(req);
                if (!RespondToWrite) return null;
                var response = new MatterClusterWriteResponse(req.CorrelationId, WriteSuccess, req.NodeId, req.EndpointId, req.ClusterId, req.AttributeId,
                    ErrorCode: WriteSuccess ? null : "WRITE_FAILED", ErrorMessage: WriteSuccess ? null : "attribute write failed",
                    ImStatus: WriteSuccess ? null : WriteImStatus, ClusterStatus: WriteSuccess ? null : WriteClusterStatus);
                return TestWire.Serialize(response);
            }
            case MatterAdapterSessionFrames.CommandKinds.ClusterInvoke:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterInvokeRequest)!;
                InvokeRequests.Add(req);
                if (!RespondToInvoke) return null;
                var response = new MatterClusterInvokeResponse(req.CorrelationId, InvokeSuccess, req.NodeId, req.EndpointId, req.ClusterId, req.CommandId,
                    ResponseJson: InvokeResponseJson,
                    ErrorCode: InvokeSuccess ? null : "INVOKE_FAILED", ErrorMessage: InvokeSuccess ? null : "command invoke failed",
                    ImStatus: InvokeSuccess ? null : InvokeImStatus, ClusterStatus: InvokeSuccess ? null : InvokeClusterStatus);
                return TestWire.Serialize(response);
            }
            case MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterSubscribeRequest)!;
                SubscribeRequests.Add(req);
                return null;
            }
            case MatterAdapterSessionFrames.CommandKinds.Decommission:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterDecommissionRequest)!;
                DecommissionRequests.Add(req);
                return TestWire.Serialize(new MatterDecommissionResponse(
                    req.CorrelationId, DecommissionSucceeds, req.NodeId,
                    ErrorCode: DecommissionSucceeds ? null : "decommission_failed"));
            }
            case MatterAdapterSessionFrames.CommandKinds.ForgetNode:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterForgetNodeRequest)!;
                ForgetRequests.Add(req);
                return TestWire.Serialize(new MatterForgetNodeResponse(
                    req.CorrelationId, ForgetSucceeds, req.NodeId,
                    ErrorCode: ForgetSucceeds ? null : ForgetErrorCode));
            }
            case MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterVendorSchemaLoadRequest)!;
                VendorSchemaRequests.Add(req);
                if (!RespondToVendorSchema) return null;
                var statuses = req.Clusters.Select(c => VendorSchemaRejects.Contains(c.Id)
                    ? new VendorSchemaClusterStatus(c.Id, VendorSchemaStatuses.Error, VendorSchemaRejectMessage)
                    : new VendorSchemaClusterStatus(c.Id, VendorSchemaStatuses.Loaded)).ToArray();
                return TestWire.Serialize(new MatterVendorSchemaLoadResponse(
                    req.CorrelationId, VendorSchemaSuccess, req.SchemaHash,
                    VendorSchemaSuccess ? statuses : [], VendorSchemaErrorMessage));
            }
            case MatterAdapterSessionFrames.CommandKinds.CameraProvideOffer:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCameraProvideOfferRequest)!;
                CameraOffers.Add(req);
                return TestWire.Serialize(new MatterCameraProvideOfferResponse(
                    req.CorrelationId, CameraOfferAccepted, CameraOfferAccepted ? CameraSessionId : null,
                    CameraOfferAccepted ? null : "the camera refused the offer: RESOURCE_EXHAUSTED"));
            }
            case MatterAdapterSessionFrames.CommandKinds.CameraProvideIceCandidates:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCameraProvideIceCandidatesRequest)!;
                CameraCandidates.Add(req);
                return TestWire.Serialize(new MatterCameraSignalAck(req.CorrelationId, true));
            }
            case MatterAdapterSessionFrames.CommandKinds.CameraEndSession:
            {
                var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCameraEndSessionRequest)!;
                CameraEnds.Add(req);
                return TestWire.Serialize(new MatterCameraSignalAck(req.CorrelationId, true));
            }
            default:
                return null;
        }
        }
    }

    public Task HandleOutgoing(AdapterLinkMessage msg, Func<string, AdapterLinkMessage, Task> dispatch)
    {
        var address = msg.Address;
        var payloadJson = msg.Payload;

        (string CommandKind, string ResponseSub)? map = address switch
        {
            _ when address.EndsWith("/commands/cluster/read") => (MatterAdapterSessionFrames.CommandKinds.ClusterRead, "matter/cluster/read"),
            _ when address.EndsWith("/commands/cluster/write") => (MatterAdapterSessionFrames.CommandKinds.ClusterWrite, "matter/cluster/write"),
            _ when address.EndsWith("/commands/cluster/invoke") => (MatterAdapterSessionFrames.CommandKinds.ClusterInvoke, "matter/cluster/invoke"),
            _ when address.EndsWith("/commands/cluster/subscribe") => (MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe, ""),
            _ => null
        };
        if (map is null) return Task.CompletedTask;

        Guid cid = Guid.Empty;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
            if (doc.RootElement.TryGetProperty("correlationId", out var cidEl))
                _ = Guid.TryParse(cidEl.GetString(), out cid);
        }
        catch (System.Text.Json.JsonException) { }

        var command = new AdapterCommand(map.Value.CommandKind, cid, payloadJson, null);
        var responseJson = Handle(command);
        if (responseJson is null || string.IsNullOrEmpty(map.Value.ResponseSub)) return Task.CompletedTask;

        var responseAddress = address.Replace("/commands/" + MatterAdapterLinkTestSupportExtensions.RequestSub(map.Value.CommandKind), "/" + map.Value.ResponseSub);
        var responseMsg = new AdapterLinkMessage(responseAddress, responseJson);
        return dispatch(responseAddress, responseMsg);
    }
}

internal static class MatterAdapterLinkTestSupportExtensions
{
    public static string RequestSub(string commandKind) => ConnectionBackedCommandSender.SubPath(commandKind);
}
