using System.Buffers;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter.Tests;

internal sealed class HostResolvedActionFlow(MatterPlugin plugin, string actionId)
    : Reeve.PluginAbstractions.Actions.IInstanceActionFlow
{
    private Reeve.PluginAbstractions.Actions.IInstanceActionFlow Resolve()
        => plugin.InstanceActionFlows.Single(f => f.ActionId == actionId);

    public string ActionId => actionId;

    public string Label => Resolve().Label;

    public Reeve.PluginAbstractions.Configuration.ConfigFlowStep StartStep => Resolve().StartStep;

    public Task<Reeve.PluginAbstractions.Configuration.ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        Reeve.PluginAbstractions.Actions.InstanceActionContext context,
        CancellationToken cancellationToken)
        => Resolve().SubmitAsync(stepId, answers, context, cancellationToken);
}

internal static class TestWire
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string payload) => JsonSerializer.Deserialize<T>(payload, Options);
}

internal sealed record AdapterLinkMessage(string Address, string Payload);

internal interface IAdapterLink : IAsyncDisposable
{
    bool IsConnected { get; }
    Task PublishAsync(AdapterLinkMessage message, CancellationToken cancellationToken);
}

internal sealed class FakeAdapterLink : IAdapterLink
{
    public bool IsConnected { get; set; } = true;
    public List<AdapterLinkMessage> Published { get; } = new();
    public Task PublishAsync(AdapterLinkMessage message, CancellationToken cancellationToken)
    {
        Published.Add(message);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class CapturingFakeAdapterLink : IAdapterLink
{
    private readonly List<(string address, byte[] payload)> _captured;
    private readonly Action<string, byte[]>? _onPublish;

    public CapturingFakeAdapterLink(List<(string address, byte[] payload)> captured, Action<string, byte[]>? onPublish = null)
    {
        _captured = captured;
        _onPublish = onPublish;
    }

    public bool IsConnected { get; set; } = true;
    public Task PublishAsync(AdapterLinkMessage message, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(message.Payload);
        _captured.Add((message.Address, bytes));
        _onPublish?.Invoke(message.Address, bytes);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class ConnectionBackedCommandSender : IWorkloadCommandSender
{
    private const string AdapterType = "matter";
    private readonly string _instanceId;
    private readonly IAdapterLink _connection;
    private readonly ResponseRouter _router;

    public ConnectionBackedCommandSender(string instanceId, IAdapterLink connection, ResponseRouter router)
    {
        _instanceId = instanceId;
        _connection = connection;
        _router = router;
    }

    public async ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
    {
        await PublishRequestAsync(command, ct);
        return new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0);
    }

    public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
        string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
    {
        var waiter = _router.Register(command.CorrelationId);
        await PublishRequestAsync(command, ct);

        var completed = await Task.WhenAny(waiter, Task.Delay(timeout, ct));
        if (completed != waiter)
        {
            _router.Cancel(command.CorrelationId);
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
        }

        var responseJson = await waiter;
        var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
        return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response);
    }

    private Task PublishRequestAsync(AdapterCommand command, CancellationToken ct)
    {
        var requestAddress = $"{AdapterLinkAddresses.Root}/{AdapterType}/{_instanceId}/commands/{SubPath(command.CommandKind)}";
        return _connection.PublishAsync(new AdapterLinkMessage(requestAddress, command.PayloadJson ?? string.Empty), ct);
    }

    internal static string SubPath(string commandKind) => commandKind switch
    {
        MatterAdapterSessionFrames.CommandKinds.Discover => "discover",
        MatterAdapterSessionFrames.CommandKinds.Commission => "commission",
        MatterAdapterSessionFrames.CommandKinds.Decommission => "decommission",
        MatterAdapterSessionFrames.CommandKinds.ClusterRead => "cluster/read",
        MatterAdapterSessionFrames.CommandKinds.ClusterWrite => "cluster/write",
        MatterAdapterSessionFrames.CommandKinds.ClusterInvoke => "cluster/invoke",
        MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe => "cluster/subscribe",
        MatterAdapterSessionFrames.CommandKinds.FabricReset => "fabric/reset",
        MatterAdapterSessionFrames.CommandKinds.OpenCommissioningWindow => "commissioning/open-window",
        _ => commandKind,
    };
}

internal sealed class ResponseRouter
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<string>> _waiters = new();

    public Task<string> Register(Guid correlationId)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters[correlationId] = tcs;
        return tcs.Task;
    }

    public void Cancel(Guid correlationId) => _waiters.TryRemove(correlationId, out _);

    public bool Complete(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (!doc.RootElement.TryGetProperty("correlationId", out var cidEl)) return false;
            if (!Guid.TryParse(cidEl.GetString(), out var cid)) return false;
            if (_waiters.TryRemove(cid, out var tcs))
            {
                tcs.TrySetResult(payloadJson);
                return true;
            }
        }
        catch (JsonException) { }
        return false;
    }
}

internal static class MatterPluginTestSeam
{
    private const string AdapterType = "matter";

    private static readonly MethodInfo UseSenderMethod =
        typeof(MatterPlugin).GetMethod("UseCommandSenderForTests", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo HandleDataFrameMethod =
        typeof(MatterPlugin).GetMethod("HandleAdapterDataFrameAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly FieldInfo ThreadDatasetRefreshingField =
        typeof(MatterPlugin).GetField("_threadDatasetRefreshing", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static bool ThreadDatasetRefreshInFlight(MatterPlugin plugin) =>
        (int)ThreadDatasetRefreshingField.GetValue(plugin)! == 1;

    private static readonly FieldInfo ThreadDatasetRefreshDueAtField =
        typeof(MatterPlugin).GetField("_threadDatasetRefreshDueAt", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void MakeThreadDatasetRefreshDue(MatterPlugin plugin) =>
        ThreadDatasetRefreshDueAtField.SetValue(plugin, 0L);

    public static void AwaitSessionAnnouncement(MatterPlugin plugin) =>
        typeof(MatterPlugin).GetField("_awaitingSessionAnnouncement", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, 1);

    private static readonly ConditionalWeakTable<MatterPlugin, ResponseRouter> Routers = new();

    private static readonly FieldInfo TypedCommandsField =
        typeof(MatterPlugin).GetField("_typedCommands", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static Task<IReadOnlyDictionary<uint, string>> StateForCommandAsync(
        MatterPlugin plugin, string deviceSourceId, ulong nodeId, ushort endpointId,
        Reeve.Contracts.Devices.Canonical.DeviceCommand command) =>
        ((MatterTypedCommandSender)TypedCommandsField.GetValue(plugin)!).StateForCommandAsync(
            deviceSourceId, nodeId, endpointId, command, CancellationToken.None);

    private static readonly MethodInfo PublishDiscoveredMethod =
        typeof(MatterPlugin).GetMethod("PublishDiscoveredAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static Task PublishDiscoveredAsync(MatterPlugin plugin, TypedDiscoveredDevice discovered) =>
        (Task)PublishDiscoveredMethod.Invoke(plugin, [discovered, CancellationToken.None])!;

    public static void InjectConnection(MatterPlugin plugin, IAdapterLink connection)
    {
        const string instanceId = "test";
        var router = Routers.GetValue(plugin, _ => new ResponseRouter());
        var sender = new ConnectionBackedCommandSender(instanceId, connection, router);
        UseSenderMethod.Invoke(plugin, [sender]);
    }

    private static readonly FieldInfo CommandSenderField =
        typeof(MatterPlugin).GetField("_commandSender", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static IWorkloadCommandSender? CommandSender(MatterPlugin plugin) =>
        (IWorkloadCommandSender?)CommandSenderField.GetValue(plugin);

    private static readonly FieldInfo SessionReadyField =
        typeof(MatterPlugin).GetField("_sessionReady", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void EndSession(MatterPlugin plugin) => SessionReadyField.SetValue(plugin, false);

    public static void InjectCommandSender(MatterPlugin plugin, IWorkloadCommandSender sender) =>
        UseSenderMethod.Invoke(plugin, [sender]);

    public static void InjectAutoResponder(
        MatterPlugin plugin, Func<AdapterCommand, string?> responder, Func<WorkloadSessionOwnership>? ownership = null) =>
        UseSenderMethod.Invoke(plugin, [new FuncCommandSender(responder, ownership)]);

    public static void InjectUnansweringAdapter(MatterPlugin plugin) =>
        UseSenderMethod.Invoke(plugin, [new FuncCommandSender(_ => null, hangUntilTimeoutOrCancel: true)]);

    private sealed class FuncCommandSender : IWorkloadCommandSender
    {
        private readonly Func<AdapterCommand, string?> _responder;
        private readonly Func<WorkloadSessionOwnership>? _ownership;
        private readonly bool _hangUntilTimeoutOrCancel;

        public FuncCommandSender(
            Func<AdapterCommand, string?> responder, Func<WorkloadSessionOwnership>? ownership = null, bool hangUntilTimeoutOrCancel = false)
        {
            _responder = responder;
            _ownership = ownership;
            _hangUntilTimeoutOrCancel = hangUntilTimeoutOrCancel;
        }

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => _ownership is null
                ? ValueTask.FromResult(WorkloadSessionOwnership.Unknown)
                : ValueTask.FromResult(_ownership());

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
        {
            _responder(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (_hangUntilTimeoutOrCancel) await Task.Delay(timeout, ct);
            var json = _responder(command);
            if (json is null)
                return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: json);
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response);
        }
    }

    public static ResponseRouter RouterFor(MatterPlugin plugin) => Routers.GetValue(plugin, _ => new ResponseRouter());

    public static Task DispatchAsync(MatterPlugin plugin, AdapterLinkMessage message) =>
        DispatchAsync(plugin, message.Address, message.Payload);

    public static Task DispatchAsync(MatterPlugin plugin, string address, string payload)
    {
        var router = Routers.GetValue(plugin, _ => new ResponseRouter());

        if (IsResponseAddress(address))
        {
            router.Complete(payload);
            return Task.CompletedTask;
        }

        var dataKind = DataKindForAddress(address);
        if (dataKind is null) return Task.CompletedTask;

        return (Task)HandleDataFrameMethod.Invoke(plugin, [dataKind, payload])!;
    }

    private static bool IsResponseAddress(string address) =>
        address.EndsWith("/matter/discover") || address.EndsWith("/matter/commission")
        || address.EndsWith("/matter/decommission") || address.EndsWith("/matter/cluster/read")
        || address.EndsWith("/matter/cluster/write") || address.EndsWith("/matter/cluster/invoke")
        || address.EndsWith("/matter/fabric/reset")
        || address.EndsWith("/matter/commissioning/open-window");

    private static string? DataKindForAddress(string address)
    {
        if (address.EndsWith("/matter/cluster/subscribe")) return MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent;
        if (address.EndsWith("/matter/cluster/event")) return MatterAdapterSessionFrames.DataKinds.ClusterEvent;
        if (address.EndsWith("/matter/thread/status")) return MatterAdapterSessionFrames.DataKinds.ThreadStatus;
        if (address.EndsWith("/matter/icd/checkin")) return MatterAdapterSessionFrames.DataKinds.IcdCheckin;
        return null;
    }

    private static readonly FieldInfo AccumulatorField =
        typeof(MatterPlugin).GetField("_stateAccumulator", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo SnapshotMethod =
        typeof(MatterPlugin).Assembly.GetType("Reeve.Plugins.Matter.MatterDeviceStateAccumulator")!
            .GetMethod("Snapshot", BindingFlags.Public | BindingFlags.Instance)!;

    public static IReadOnlyDictionary<uint, string> AccumulatorSnapshot(MatterPlugin plugin, string deviceSourceId)
    {
        var accumulator = AccumulatorField.GetValue(plugin)!;
        return (IReadOnlyDictionary<uint, string>)SnapshotMethod.Invoke(accumulator, [deviceSourceId])!;
    }

    private static readonly FieldInfo DeviceTypeIdsField =
        typeof(MatterPlugin).GetField("_deviceTypeIds", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void SeedDeviceTypeId(MatterPlugin plugin, string deviceSourceId, uint deviceTypeId)
    {
        var map = DeviceTypeIdsField.GetValue(plugin)!;
        map.GetType().GetProperty("Item")!.SetValue(map, deviceTypeId, [deviceSourceId]);
    }

    private static readonly MethodInfo SeedClusterMethod =
        typeof(MatterPlugin).Assembly.GetType("Reeve.Plugins.Matter.MatterDeviceStateAccumulator")!
            .GetMethod("SeedCluster", BindingFlags.Public | BindingFlags.Instance)!;

    public static void SeedAccumulatorCluster(MatterPlugin plugin, string deviceSourceId, uint clusterId, string attrJson)
    {
        var accumulator = AccumulatorField.GetValue(plugin)!;
        SeedClusterMethod.Invoke(accumulator, [deviceSourceId, clusterId, attrJson]);
    }

    private static readonly FieldInfo ObservationIncompleteField =
        typeof(MatterPlugin).GetField("_observationIncomplete", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void MarkObservationIncomplete(MatterPlugin plugin) => ObservationIncompleteField.SetValue(plugin, true);

    private static readonly FieldInfo KnownClassifiedSourcesField =
        typeof(MatterPlugin).GetField("_knownClassifiedSources", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static bool IsKnownClassifiedSource(MatterPlugin plugin, string deviceSourceId)
    {
        var dict = KnownClassifiedSourcesField.GetValue(plugin)!;
        var containsKey = dict.GetType().GetMethod("ContainsKey")!;
        return (bool)containsKey.Invoke(dict, [deviceSourceId])!;
    }

    private static readonly FieldInfo NodeBatteryTargetsField =
        typeof(MatterPlugin).GetField("_nodeBatteryTargets", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static IReadOnlyList<string>? NodeBatteryTargets(MatterPlugin plugin, ulong nodeId)
    {
        var dict = NodeBatteryTargetsField.GetValue(plugin)!;
        var tryGet = dict.GetType().GetMethod("TryGetValue")!;
        var args = new object?[] { nodeId, null };
        var found = (bool)tryGet.Invoke(dict, args)!;
        return found ? (IReadOnlyList<string>)args[1]! : null;
    }

    public static void ClearNodeBatteryTargets(MatterPlugin plugin)
    {
        var dict = NodeBatteryTargetsField.GetValue(plugin)!;
        dict.GetType().GetMethod("Clear")!.Invoke(dict, null);
    }

    private static readonly FieldInfo ButtonEndpointOrdinalsField =
        typeof(MatterPlugin).GetField("_buttonEndpointOrdinals", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static IReadOnlyList<ushort>? ButtonEndpointOrdinals(MatterPlugin plugin, ulong nodeId)
    {
        var dict = ButtonEndpointOrdinalsField.GetValue(plugin)!;
        var tryGet = dict.GetType().GetMethod("TryGetValue")!;
        var args = new object?[] { nodeId, null };
        var found = (bool)tryGet.Invoke(dict, args)!;
        return found ? (IReadOnlyList<ushort>)args[1]! : null;
    }

    private static readonly FieldInfo FoldedAggregatesEmittedField =
        typeof(MatterPlugin).GetField("_foldedAggregatesEmitted", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void ClearButtonEndpointOrdinals(MatterPlugin plugin)
    {
        var dict = ButtonEndpointOrdinalsField.GetValue(plugin)!;
        dict.GetType().GetMethod("Clear")!.Invoke(dict, null);
        var emitted = FoldedAggregatesEmittedField.GetValue(plugin)!;
        emitted.GetType().GetMethod("Clear")!.Invoke(emitted, null);
    }

    private static readonly MethodInfo PublishLoopMethod =
        typeof(MatterPlugin).GetMethod("RunSessionHealthPublishLoopAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static Task RunSessionHealthPublishLoop(MatterPlugin plugin, CancellationToken ct) =>
        (Task)PublishLoopMethod.Invoke(plugin, [ct])!;

    private static readonly MethodInfo RemoveAccumulatorMethod =
        typeof(MatterPlugin).Assembly.GetType("Reeve.Plugins.Matter.MatterDeviceStateAccumulator")!
            .GetMethod("Remove", BindingFlags.Public | BindingFlags.Instance)!;

    public static void ClearAccumulator(MatterPlugin plugin, string deviceSourceId)
    {
        var accumulator = AccumulatorField.GetValue(plugin)!;
        RemoveAccumulatorMethod.Invoke(accumulator, [deviceSourceId]);
    }

    public static bool StoredNodesInterviewed(MatterPlugin plugin) => plugin.ReEmitSweep.StoredNodesInterviewed;

    public static void SetStoredNodesInterviewed(MatterPlugin plugin, bool value) =>
        plugin.ReEmitSweep.SetStoredNodesInterviewedForTests(value);

    private static readonly FieldInfo SessionEpochField =
        typeof(MatterPlugin).GetField("_sessionEpoch", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static int SessionEpoch(MatterPlugin plugin) => (int)SessionEpochField.GetValue(plugin)!;

    public static int BumpSessionEpoch(MatterPlugin plugin)
    {
        var next = SessionEpoch(plugin) + 1;
        SessionEpochField.SetValue(plugin, next);
        return next;
    }

    private static readonly MethodInfo StartNewGenerationMethod =
        typeof(MatterPlugin).GetMethod("StartNewGeneration", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static int StartNewAdapterSession(MatterPlugin plugin)
    {
        StartNewGenerationMethod.Invoke(plugin, null);
        return BumpSessionEpoch(plugin);
    }

    private static readonly FieldInfo SessionEstablishedReEmitField =
        typeof(MatterPlugin).GetField("_sessionEstablishedReEmit", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly FieldInfo SessionReEmitBackoffField =
        typeof(MatterSessionEstablishedReEmit).GetField("_backoffForTests", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void SetSessionReEmitBackoff(MatterPlugin plugin, Func<int, CancellationToken, Task> backoff) =>
        SessionReEmitBackoffField.SetValue(SessionEstablishedReEmitField.GetValue(plugin), backoff);

    private static readonly MethodInfo RunSessionReEmitMethod =
        typeof(MatterPlugin).GetMethod("RunSessionEstablishedReEmitAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static Task RunSessionEstablishedReEmit(MatterPlugin plugin, int epoch, CancellationToken ct) =>
        (Task)RunSessionReEmitMethod.Invoke(plugin, [epoch, ct])!;

    private static readonly FieldInfo ReinterviewReadyNodesField =
        typeof(MatterPlugin).GetField("_reinterviewReadyNodes", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void SetNodeReinterviewReady(MatterPlugin plugin, ulong nodeId)
    {
        var dict = ReinterviewReadyNodesField.GetValue(plugin)!;
        dict.GetType().GetMethod("set_Item")!.Invoke(dict, [nodeId, (byte)0]);
    }

    private static readonly FieldInfo CommandPlaneDownField =
        typeof(MatterPlugin).GetField("_commandPlaneDown", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static bool CommandPlaneDown(MatterPlugin plugin) => (int)CommandPlaneDownField.GetValue(plugin)! != 0;

    public static bool ReEmitInFlight(MatterPlugin plugin) => plugin.ReEmitSweep.AnySweepInFlight;

    public static void MarkReEmitInFlight(MatterPlugin plugin) => plugin.ReEmitSweep.MarkInFlightForTests();

    private static readonly FieldInfo PendingReconnectReEmitField =
        typeof(MatterPlugin).GetField("_pendingReconnectReEmit", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static bool PendingReconnectReEmit(MatterPlugin plugin) => (int)PendingReconnectReEmitField.GetValue(plugin)! != 0;

    private static readonly MethodInfo MarkCommandPlaneDownMethod =
        typeof(MatterPlugin).GetMethod("MarkCommandPlaneDown", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo MarkAdapterReachableFromOpMethod =
        typeof(MatterPlugin).GetMethod("MarkAdapterReachableFromOp", BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static void SimulatePollCommandPlaneDown(MatterPlugin plugin) => MarkCommandPlaneDownMethod.Invoke(plugin, null);

    public static void SetPendingReconnectReEmit(MatterPlugin plugin, bool pending) =>
        PendingReconnectReEmitField.SetValue(plugin, pending ? 1 : 0);

    public static void SimulatePollCommandPlaneReachable(MatterPlugin plugin) => MarkAdapterReachableFromOpMethod.Invoke(plugin, null);
}
