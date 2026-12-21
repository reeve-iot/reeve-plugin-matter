using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using ClusterWrite = Reeve.Plugins.Matter.MatterCommandTranslator.ClusterWrite;
using ClusterInvoke = Reeve.Plugins.Matter.MatterCommandTranslator.ClusterInvoke;

namespace Reeve.Plugins.Matter;

internal interface IMatterClusterOperations
{
    Task<string?> ReadClusterAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct);

    Task WriteClusterAttributeAsync(
        ulong nodeId, ushort endpointId, uint clusterId, uint attributeId, string valueJson, CancellationToken ct);

    Task InvokeCommandAsync(
        ulong nodeId, ushort endpointId, uint clusterId, uint commandId, string commandJson, CancellationToken ct,
        int? timedInvokeTimeoutMs = null);

    Task<string?> InvokeCommandForResponseAsync(
        ulong nodeId, ushort endpointId, uint clusterId, uint commandId, string commandJson, CancellationToken ct);
}

internal interface IMatterCommandStateView
{
    IReadOnlyDictionary<uint, string> AccumulatedState(string deviceSourceId);

    uint DeclaredDeviceTypeId(string deviceSourceId);

    Task<WorkloadSessionOwnership> ResolveSessionOwnershipAsync(CancellationToken ct);

    Task<bool> ObservationIsCurrentAsync(CancellationToken ct);

    bool ObservationIncomplete { get; }

    Task ReadBackAndEmitAsync(ulong nodeId, CancellationToken ct);

    IReadOnlyDictionary<uint, ushort> MemberRouting(string deviceSourceId) => new Dictionary<uint, ushort>();
}

internal sealed partial class MatterTypedCommandSender(
    IMatterClusterOperations cluster,
    IMatterCommandStateView stateView,
    TimeProvider timeProvider,
    ILogger logger,
    Guid instanceId)
{
    private static readonly TimeSpan OwnershipBudgetForCommand = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan WarningRepeatInterval = TimeSpan.FromMinutes(1);

    private const int ReadRoundsPerCommand = 3;

    private const int TimedInvokeTimeoutMs = 10_000;

    private long _lastOwnershipBudgetWarningTicks;

    private readonly record struct Target(
        string SourceId, ulong NodeId, ushort EndpointId, DeviceType DeviceType, IReadOnlyDictionary<uint, ushort> Routing)
    {
        public ushort EndpointFor(uint clusterId) => Routing.TryGetValue(clusterId, out var endpoint) ? endpoint : EndpointId;
    }

    private readonly record struct ColourWrites(ClusterWrite Hue, ClusterWrite Saturation, ClusterWrite X, ClusterWrite Y)
    {
        public static ColourWrites Of(IReadOnlyList<ClusterWrite> writes) => new(
            Find(writes, MatterPlugin.AttrColorControlCurrentHue),
            Find(writes, MatterPlugin.AttrColorControlCurrentSaturation),
            Find(writes, MatterPlugin.AttrColorControlCurrentX),
            Find(writes, MatterPlugin.AttrColorControlCurrentY));

        private static ClusterWrite Find(IReadOnlyList<ClusterWrite> writes, uint attributeId) =>
            writes.FirstOrDefault(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == attributeId);
    }

    public async Task SendAsync(
        string deviceSourceId, ulong nodeId, ushort endpointId, DeviceCommand command, CancellationToken ct)
    {
        var target = new Target(deviceSourceId, nodeId, endpointId, command.DeviceType, stateView.MemberRouting(deviceSourceId));
        var coverFlavour = CoverFlavourOf(deviceSourceId);
        if (command.DeviceType == DeviceType.Cover && coverFlavour == MatterClusterMapper.CoverFlavour.ClosureUnverified)
            throw new MatterCommandNotTranslatableException(
                $"{deviceSourceId} declares a Closure or Closure Panel device type, but its Closure Control or Closure "
                + "Dimension cluster was not read, so it is not driven as a window covering and nothing was sent.");
        var deviceSnapshot = await StateForCommandAsync(deviceSourceId, nodeId, endpointId, command, ct);
        MatterCommandTranslator.RefuseUnconvertibleClosurePosition(command, deviceSnapshot, coverFlavour);
        MatterCommandTranslator.RefuseWhileLatched(command, deviceSnapshot, coverFlavour);
        var deviceTypeId = stateView.DeclaredDeviceTypeId(deviceSourceId);
        var writes = MatterCommandTranslator.Translate(command, deviceSnapshot, coverFlavour, deviceTypeId);
        var invokes = MatterCommandTranslator.TranslateInvokes(command, deviceSnapshot, deviceTypeId);

        var withheld = MatterCommandTranslator.ValuesWithheldFromTheWire(command, deviceSnapshot, deviceTypeId);
        RefuseUnservedValues(target, command, deviceSnapshot, coverFlavour, deviceTypeId, writes.Count + invokes.Count, withheld);
        LogWithheldValues(target, withheld);

        var colorIsCTOnly = MatterCommandTranslator.ColorIsTemperatureOnly(command, deviceSnapshot);
        RefuseWhatTheDeviceDoesNotAccept(target, writes, invokes, colorIsCTOnly, deviceSnapshot);
        var colour = ColourWrites.Of(writes);
        writes = await SendHueAndSaturationAsync(target, writes, colour, colorIsCTOnly, ct);
        writes = await SendXyAsync(target, writes, colour, colorIsCTOnly, ct);

        if (colorIsCTOnly && command.Values.Any(v => v.Kind == CapabilityKind.Color))
        {
            throw new MatterCommandNotTranslatableException(
                $"Typed command for {deviceSourceId} ({command.DeviceType}) produced no Matter write for its "
                + "colour value: the device's ColorControl FeatureMap reports colour temperature only, so "
                + "hue/saturation and X/Y have nowhere to go.");
        }

        await SendWritesAsync(target, writes, ct);

        try
        {
            await SendInvokesAsync(target, invokes, ct);
        }
        finally
        {
            await stateView.ReadBackAndEmitAsync(nodeId, ct);
        }
    }

    private MatterClusterMapper.CoverFlavour CoverFlavourOf(string deviceSourceId) =>
        MatterClusterMapper.CoverFlavourOf(
            stateView.AccumulatedState(deviceSourceId).Keys,
            MatterClusterMapper.IsClosureDeviceType(stateView.DeclaredDeviceTypeId(deviceSourceId)));

    private void RefuseUnservedValues(
        Target target, DeviceCommand command, IReadOnlyDictionary<uint, string> deviceSnapshot,
        MatterClusterMapper.CoverFlavour coverFlavour, uint deviceTypeId, int wireOperations, IReadOnlyList<WithheldValue> withheld)
    {
        var withheldKeys = withheld.Select(value => value.Key).ToHashSet(StringComparer.Ordinal);

        var unserved = command.Values
            .Where(value => !withheldKeys.Contains(value.Key)
                && !MatterCommandTranslator.ReachesTheWire(command.DeviceType, value, deviceSnapshot, coverFlavour, deviceTypeId, command))
            .Select(value => value.Key)
            .ToArray();

        if (wireOperations != 0 && unserved.Length == 0) return;

        var missing = unserved.Length == 0 ? "(the whole command)" : string.Join(", ", unserved);
        logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) did not reach the wire — " +
            "unserved capabilities: {Unserved}. Accumulated clusters for the device: {ClusterCount}.",
            instanceId, target.SourceId, command.DeviceType, missing, deviceSnapshot.Count);
        throw new MatterCommandNotTranslatableException(
            $"Typed command for {target.SourceId} ({command.DeviceType}) produced no Matter write for {missing}. "
            + (deviceSnapshot.Count == 0
                ? "This plugin instance holds no accumulated state for the device, so a value that converts "
                  + "against the device's own range cannot be translated."
                : $"The device's accumulated state covers {deviceSnapshot.Count} cluster(s)."));
    }

    private void RefuseWhatTheDeviceDoesNotAccept(
        Target target, IReadOnlyList<ClusterWrite> writes, IReadOnlyList<ClusterInvoke> invokes, bool colorIsCTOnly,
        IReadOnlyDictionary<uint, string> deviceSnapshot)
    {
        var refusals = MatterWireConformance.Refusals(writes, invokes, colorIsCTOnly, deviceSnapshot);
        if (refusals.Count == 0) return;

        var described = string.Join("; ", refusals);
        logger.LogWarning(
            "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) was refused before the wire: "
            + "the device does not offer {Refused}.",
            instanceId, target.SourceId, target.DeviceType, described);
        throw new MatterCommandNotTranslatableException(
            $"Typed command for {target.SourceId} ({target.DeviceType}) needs {described}. The device does not offer "
            + "it, so none of the command's standard values was sent.");
    }

    private void LogWithheldValues(Target target, IReadOnlyList<WithheldValue> withheld)
    {
        var refusedMidRun = Withheld(withheld, WithheldReason.RefusedMidRun);
        if (refusedMidRun.Length > 0)
        {
            logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) carried out its verb but "
                + "withheld {Withheld}: the device cannot take that setting in the state the verb leaves it in, so "
                + "it never reached the wire and has to be set again once the run ends.",
                instanceId, target.SourceId, target.DeviceType, string.Join(", ", refusedMidRun));
        }

        var nothingSelected = Withheld(withheld, WithheldReason.NothingSelected);
        if (nothingSelected.Length > 0 && logger.IsEnabled(LogLevel.Information))
        {
            var withheldNames = string.Join(", ", nothingSelected);
            LogTypedCommandWithoutSelection(logger, instanceId, target.SourceId, target.DeviceType, withheldNames);
        }
    }

    private static string[] Withheld(IReadOnlyList<WithheldValue> withheld, WithheldReason reason) =>
        withheld.Where(value => value.Reason == reason).Select(value => value.Key).ToArray();

    private async Task<IReadOnlyList<ClusterWrite>> SendHueAndSaturationAsync(
        Target target, IReadOnlyList<ClusterWrite> writes, ColourWrites colour, bool colorIsCTOnly, CancellationToken ct)
    {
        if (!colorIsCTOnly &&
            colour.Hue.ValueJson is not null && colour.Saturation.ValueJson is not null &&
            MatterWriteCommandMapping.TryParseUintValue(colour.Hue.ValueJson, out var zclHue) &&
            MatterWriteCommandMapping.TryParseUintValue(colour.Saturation.ValueJson, out var zclSat))
        {
            var hsPayload = $"{{\"0\":{zclHue},\"1\":{zclSat},\"2\":0,\"3\":{MatterPlugin.ColorControlOptionExecuteIfOff},\"4\":{MatterPlugin.ColorControlOptionExecuteIfOff}}}";
            await cluster.InvokeCommandAsync(target.NodeId, target.EndpointId, MatterClusterMapper.ClusterColorControl,
                MatterPlugin.ColorControlCommandMoveToHueAndSaturation, hsPayload, ct);
            return Without(writes, MatterPlugin.AttrColorControlCurrentHue, MatterPlugin.AttrColorControlCurrentSaturation);
        }

        if (colorIsCTOnly && (colour.Hue.ValueJson is not null || colour.Saturation.ValueJson is not null))
        {
            logger.LogWarning(
                "[MatterPlugin:{InstanceId}] ColorControl colour command skipped for {SourceId} — " +
                "device FeatureMap indicates CT-only (no HS or XY capability); " +
                "sending MoveToHueAndSaturation/MoveToColor to a CT-only device results in UNSUPPORTED_COMMAND.",
                instanceId, target.SourceId);
            return Without(writes, MatterPlugin.AttrColorControlCurrentHue, MatterPlugin.AttrColorControlCurrentSaturation);
        }

        return writes;
    }

    private async Task<IReadOnlyList<ClusterWrite>> SendXyAsync(
        Target target, IReadOnlyList<ClusterWrite> writes, ColourWrites colour, bool colorIsCTOnly, CancellationToken ct)
    {
        if (!colorIsCTOnly &&
            colour.X.ValueJson is not null && colour.Y.ValueJson is not null &&
            MatterWriteCommandMapping.TryParseUintValue(colour.X.ValueJson, out var colorX) &&
            MatterWriteCommandMapping.TryParseUintValue(colour.Y.ValueJson, out var colorY))
        {
            var payload = $"{{\"0\":{colorX},\"1\":{colorY},\"2\":0,\"3\":{MatterPlugin.ColorControlOptionExecuteIfOff},\"4\":{MatterPlugin.ColorControlOptionExecuteIfOff}}}";
            await cluster.InvokeCommandAsync(target.NodeId, target.EndpointId, MatterClusterMapper.ClusterColorControl,
                MatterPlugin.ColorControlCommandMoveToColor, payload, ct);
            return Without(writes, MatterPlugin.AttrColorControlCurrentX, MatterPlugin.AttrColorControlCurrentY);
        }

        if (colorIsCTOnly && (colour.X.ValueJson is not null || colour.Y.ValueJson is not null))
        {
            if (colour.Hue.ValueJson is null && colour.Saturation.ValueJson is null)
            {
                logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] ColorControl XY colour command skipped for {SourceId} — " +
                    "device FeatureMap indicates CT-only (no XY capability).",
                    instanceId, target.SourceId);
            }
            return Without(writes, MatterPlugin.AttrColorControlCurrentX, MatterPlugin.AttrColorControlCurrentY);
        }

        return writes;
    }

    private static List<ClusterWrite> Without(IReadOnlyList<ClusterWrite> writes, uint first, uint second) =>
        writes.Where(w => !(w.ClusterId == MatterClusterMapper.ClusterColorControl &&
            (w.AttributeId == first || w.AttributeId == second))).ToList();

    private async Task SendWritesAsync(Target target, IReadOnlyList<ClusterWrite> writes, CancellationToken ct)
    {
        foreach (var write in writes)
        {
            if (write.ClusterId != MatterClusterMapper.ClusterOnOff &&
                MatterWriteCommandMapping.TryMap(write.ClusterId, write.AttributeId, write.ValueJson, out var cmdId, out var cmdJson))
            {
                var timedMs = write.ClusterId is MatterClusterMapper.ClusterDoorLock
                    or MatterClusterMapper.ClusterClosureControl or MatterClusterMapper.ClusterClosureDimension
                    ? (int?)TimedInvokeTimeoutMs : null;
                await cluster.InvokeCommandAsync(target.NodeId, target.EndpointFor(write.ClusterId), write.ClusterId, cmdId, cmdJson, ct, timedMs);
                continue;
            }

            await cluster.WriteClusterAttributeAsync(
                target.NodeId, target.EndpointFor(write.ClusterId), write.ClusterId, write.AttributeId, write.ValueJson, ct);
        }
    }

    private async Task SendInvokesAsync(Target target, IReadOnlyList<ClusterInvoke> invokes, CancellationToken ct)
    {
        foreach (var invoke in invokes)
        {
            var responseJson = await cluster.InvokeCommandForResponseAsync(
                target.NodeId, target.EndpointFor(invoke.ClusterId), invoke.ClusterId, invoke.CommandId, invoke.CommandJson, ct);

            if (DescribeRvcRefusal(invoke.ClusterId, invoke.CommandId, responseJson) is { } refusal)
            {
                throw new MatterCommandFailedException($"Node {target.NodeId} refused the command: {refusal}");
            }
        }
    }

    private static string? DescribeRvcRefusal(uint clusterId, uint commandId, string? responseJson) => clusterId switch
    {
        MatterClusterMapper.ClusterServiceArea => MatterServiceAreas.ReadSelectAreasFailure(responseJson),
        MatterClusterMapper.ClusterRvcRunMode or MatterClusterMapper.ClusterRvcCleanMode
            => MatterRvcResponses.ReadModeChangeFailure(responseJson),
        MatterClusterMapper.ClusterRvcOperationalState
            when (commandId is MatterClusterMapper.OperationalStateCommandPause
                    or MatterCommandTranslator.CommandOperationalGoHome)
                && MatterRvcResponses.IsAlreadyInThatState(responseJson) => null,
        MatterClusterMapper.ClusterRvcOperationalState
            => MatterRvcResponses.ReadOperationalFailure(responseJson),
        MatterClusterMapper.ClusterOperationalState
            => MatterRvcResponses.ReadBaseOperationalFailure(responseJson),
        MatterClusterMapper.ClusterLaundryWasherMode or MatterClusterMapper.ClusterDishwasherMode
            or MatterClusterMapper.ClusterMicrowaveOvenMode or MatterClusterMapper.ClusterWaterHeaterMode
            => MatterRvcResponses.ReadBaseModeChangeFailure(responseJson),
        _ => null,
    };

    internal async Task<IReadOnlyDictionary<uint, string>> StateForCommandAsync(
        string deviceSourceId, ulong nodeId, ushort endpointId, DeviceCommand command, CancellationToken ct)
    {
        var state = stateView.AccumulatedState(deviceSourceId);

        if (ClustersConsultedBy(deviceSourceId, command, state).Count == 0) return state;

        var vouchesForItsOwnState = await VouchesForItsOwnStateAsync(ct);

        var asked = new HashSet<uint>();
        var rounds = 0;

        while (true)
        {
            var toRead = ClustersToRead(deviceSourceId, command, state, vouchesForItsOwnState, asked);

            if (toRead.Count == 0) break;

            if (rounds++ == ReadRoundsPerCommand)
            {
                logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] Command for {SourceId}: the read budget ran out with {Count} "
                    + "cluster(s) still unread, so it is translated against less than it asked for.",
                    instanceId, deviceSourceId, toRead.Count);
                break;
            }

            LogReadingClustersForCommand(logger, instanceId, deviceSourceId, toRead.Count);

            state = await OverlayReadsAsync(state, nodeId, endpointId, toRead, ct);
        }

        return state;
    }

    private async Task<bool> VouchesForItsOwnStateAsync(CancellationToken ct)
    {
        var ownership = await ResolveSessionOwnershipForCommandAsync(ct);

        var replicated = ownership == WorkloadSessionOwnership.Remote && await stateView.ObservationIsCurrentAsync(ct);

        var holed = stateView.ObservationIncomplete;

        return !((ownership == WorkloadSessionOwnership.Remote && !replicated) || holed);
    }

    private List<uint> ClustersToRead(
        string deviceSourceId, DeviceCommand command, IReadOnlyDictionary<uint, string> state, bool vouchesForItsOwnState, HashSet<uint> asked)
    {
        var toRead = new List<uint>();
        foreach (var clusterId in ClustersConsultedBy(deviceSourceId, command, state))
        {
            var canVouch = vouchesForItsOwnState && state.ContainsKey(clusterId);
            if (!canVouch && asked.Add(clusterId)) toRead.Add(clusterId);
        }
        return toRead;
    }

    private async Task<IReadOnlyDictionary<uint, string>> OverlayReadsAsync(
        IReadOnlyDictionary<uint, string> state, ulong nodeId, ushort endpointId, List<uint> toRead, CancellationToken ct)
    {
        var overlay = new Dictionary<uint, string>(state);
        foreach (var clusterId in toRead)
        {
            var json = await ReadOneForCommandAsync(nodeId, endpointId, clusterId, ct);

            if (!MatterClusterMapper.HasAnyAttribute(json)) continue;

            overlay[clusterId] = json!;
        }

        return overlay;
    }

    private async Task<WorkloadSessionOwnership> ResolveSessionOwnershipForCommandAsync(CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(OwnershipBudgetForCommand);
        try
        {
            return await stateView.ResolveSessionOwnershipAsync(budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            WarnOccasionally(ref _lastOwnershipBudgetWarningTicks, timeProvider.GetUtcNow(),
                "[MatterPlugin:{InstanceId}] The host is not answering who owns the adapter session within "
                + "{BudgetSeconds}s; commands are translated as if this replica could not be placed.",
                instanceId, (long)OwnershipBudgetForCommand.TotalSeconds);
            return WorkloadSessionOwnership.Unknown;
        }
    }

    private void WarnOccasionally(ref long lastAtTicks, DateTimeOffset now, string template, params object?[] args)
    {
        var previous = Volatile.Read(ref lastAtTicks);
        if (previous != 0 && now.UtcTicks - previous < WarningRepeatInterval.Ticks) return;
        if (Interlocked.CompareExchange(ref lastAtTicks, now.UtcTicks, previous) != previous) return;

#pragma warning disable CA2254
        logger.LogWarning(template, args);
#pragma warning restore CA2254
    }

    private IReadOnlyCollection<uint> ClustersConsultedBy(
        string deviceSourceId, DeviceCommand command, IReadOnlyDictionary<uint, string> state)
    {
        try
        {
            return MatterCommandTranslator.ClustersConsultedBy(
                command, state, CoverFlavourOf(deviceSourceId), stateView.DeclaredDeviceTypeId(deviceSourceId));
        }
        catch (NotSupportedException ex)
        {
            logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] A {DeviceType} translation reaches the device snapshot in a way the "
                + "derivation cannot record, so no cluster was read for it.", instanceId, command.DeviceType);
            return [];
        }
    }

    private async Task<string?> ReadOneForCommandAsync(ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        try
        {
            return await cluster.ReadClusterAsync(nodeId, endpointId, clusterId, ct);
        }
        catch (Exception ex) when (ex is MatterAdapterNotConnectedException or MatterCommandFailedException)
        {
            logger.LogWarning(
                "[MatterPlugin:{InstanceId}] Could not read cluster {ClusterId} for a command on node {NodeId}.",
                instanceId, clusterId, nodeId);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Command for {SourceId}: reading {Count} cluster(s) it is translated against and this replica cannot vouch for.")]
    private static partial void LogReadingClustersForCommand(ILogger logger, Guid instanceId, string sourceId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Typed command for {SourceId} ({DeviceType}) carried out its verb without {Withheld}: the picker held no selection, which beside a verb is the interface echoing reported state rather than a resident choosing, so the device keeps what it already had.")]
    private static partial void LogTypedCommandWithoutSelection(ILogger logger, Guid instanceId, string sourceId, DeviceType deviceType, string withheld);
}
