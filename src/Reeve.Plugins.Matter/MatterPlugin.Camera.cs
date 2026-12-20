using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cameras;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin : IMatterCameraSignalling, IMatterCameraFacts
{
    private static readonly TimeSpan SignalAwaitTimeout = TimeSpan.FromSeconds(10);

    private readonly MatterCameraSessionRegistry _cameraSessions;

    private MatterCameraWebRtcSource? _cameraWebRtc;

    private object? _cameraWebRtcLock;

    private MatterCameraWebRtcSource CameraWebRtc =>
        LazyInitializer.EnsureInitialized(ref _cameraWebRtc, ref _cameraWebRtcLock, Build);

    private MatterCameraWebRtcSource Build()
    {
        var lookup = new MatterCameraLookup(this);
        var allocator = new MatterCameraStreamAllocator(
            (node, endpoint, ct) => ReadClusterAsync(node, endpoint, CameraAvStreamManagement, ct),
            (node, endpoint, command, payload, ct) =>
                InvokeCommandForResponseAsync(node, endpoint, CameraAvStreamManagement, command, payload, ct),
            (node, endpoint, attribute, value, ct) =>
                WriteClusterAttributeAsync(node, endpoint, CameraAvStreamManagement, attribute, value, ct),
            _logger);
        return new MatterCameraWebRtcSource(
            lookup.NegotiatesAsync, lookup.ResolveAsync, OwnsAdapterSessionAsync, this, _cameraSessions,
            HoldsAdapterSessionAsync, (deviceSourceId, ct) => AllocateAsync(allocator, deviceSourceId, ct));
    }

    private static async Task<MatterCameraStreams?> AllocateAsync(
        MatterCameraStreamAllocator allocator, string deviceSourceId, CancellationToken cancellationToken) =>
        MatterCameraLookup.TryRead(deviceSourceId, out var nodeId, out var endpointId)
            ? await allocator.EnsureStreamsAsync(nodeId, endpointId, cancellationToken).ConfigureAwait(false)
            : null;

    private async ValueTask<bool> HoldsAdapterSessionAsync(CancellationToken cancellationToken) =>
        HoldsSession(_sessionReady, await ResolveSessionOwnershipAsync(cancellationToken).ConfigureAwait(false));

    internal static bool HoldsSession(bool sessionReady, WorkloadSessionOwnership ownership) =>
        sessionReady && ownership == WorkloadSessionOwnership.Local;

    private async ValueTask<bool> OwnsAdapterSessionAsync(CancellationToken cancellationToken) =>
        _sessionReady
        && await ResolveSessionOwnershipAsync(cancellationToken).ConfigureAwait(false)
            != WorkloadSessionOwnership.Remote;

    public ValueTask<CameraWebRtcOpening> OpenWebRtcSessionAsync(
        string deviceSourceId,
        CameraWebRtcSessionOptions options,
        ICameraSignalSink sink,
        CancellationToken cancellationToken = default) =>
        CameraWebRtc.OpenWebRtcSessionAsync(deviceSourceId, options, sink, cancellationToken);

    public ValueTask<bool> CanNegotiateAsync(string deviceSourceId, CancellationToken cancellationToken = default) =>
        CameraWebRtc.CanNegotiateAsync(deviceSourceId, cancellationToken);

    public ValueTask<CameraPlaneIngest?> GetPlaneIngestAsync(
        string deviceSourceId, CancellationToken cancellationToken = default) =>
        CameraWebRtc.GetPlaneIngestAsync(deviceSourceId, cancellationToken);

    async Task<IReadOnlyList<uint>?> IMatterCameraFacts.ServerListAsync(
        ulong nodeId, ushort endpointId, CancellationToken cancellationToken)
    {
        var nodes = await _fabricStore.GetNodesAsync(cancellationToken).ConfigureAwait(false);
        var node = nodes.FirstOrDefault(candidate => candidate.NodeId == nodeId);
        return node?.EndpointInterviews?.FirstOrDefault(interview => interview.EndpointId == endpointId)?.ServerList;
    }

    Task<string?> IMatterCameraFacts.AllocatedStreamsJsonAsync(
        ulong nodeId, ushort endpointId, CancellationToken cancellationToken) =>
        ReadClusterAsync(nodeId, endpointId, CameraAvStreamManagement, cancellationToken);

    private const uint CameraAvStreamManagement = 0x0551;

    async Task<MatterCameraProvideOfferResponse> IMatterCameraSignalling.ProvideOfferAsync(
        MatterCameraProvideOfferRequest request, CancellationToken cancellationToken)
    {
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogOfferingViewerSession(
                _logger, _instanceId, request.NodeId, request.EndpointId, request.CorrelationId, request.VideoStreamId,
                request.AudioStreamId, request.IceServers?.Count ?? 0, request.IceTransportPolicy);
        }

        var started = Stopwatch.GetTimestamp();
        var answer = await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.CameraProvideOffer,
            request.CorrelationId, request, Wire.MatterCameraProvideOfferRequest, Wire.MatterCameraProvideOfferResponse, CameraOfferAwaitTimeout, cancellationToken).ConfigureAwait(false);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
            LogOfferAnswered(
                _logger, _instanceId, request.NodeId, elapsed, request.CorrelationId, answer.Success, answer.WebRtcSessionId);
        }

        return answer;
    }

    async Task IMatterCameraSignalling.ProvideIceCandidatesAsync(
        MatterCameraProvideIceCandidatesRequest request, CancellationToken cancellationToken) =>
        await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.CameraProvideIceCandidates,
            request.CorrelationId, request, Wire.MatterCameraProvideIceCandidatesRequest, Wire.MatterCameraSignalAck, SignalAwaitTimeout, cancellationToken).ConfigureAwait(false);

    async Task IMatterCameraSignalling.EndSessionAsync(
        MatterCameraEndSessionRequest request, CancellationToken cancellationToken)
    {
        LogEndingWebRtcSession(_logger, _instanceId, request.WebRtcSessionId, request.NodeId, request.Reason);

        await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.CameraEndSession,
            request.CorrelationId, request, Wire.MatterCameraEndSessionRequest, Wire.MatterCameraSignalAck, SignalAwaitTimeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task RouteCameraSignalAsync(string payloadJson)
    {
        var signal = MatterAdapterSessionFrames.ReadPayload(payloadJson, Wire.MatterCameraSignalEvent);
        if (signal is null)
        {
            return;
        }

        switch (await _cameraSessions.RouteAsync(signal).ConfigureAwait(false))
        {
            case MatterCameraSignalRouting.Delivered:
            case MatterCameraSignalRouting.Held:
                return;
            case MatterCameraSignalRouting.AmbiguousCaller:
                _logger.LogWarning(
                    "[MatterPlugin:{InstanceId}] A camera signalled '{Command}' for session {SessionId} without " +
                    "naming itself, and more than one camera here holds that session; it was not delivered.",
                    _instanceId, signal.Command, signal.SessionId);
                return;
            default:
                LogUnwatchedSignal(_logger, _instanceId, signal.PeerNodeId, signal.Command, signal.SessionId);
                return;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Offering a viewer's session to node {NodeId} endpoint {EndpointId} (correlation {CorrelationId}, videoStream {VideoStreamId}, audioStream {AudioStreamId}, relays {Relays}, policy {Policy}).")]
    private static partial void LogOfferingViewerSession(ILogger logger, Guid instanceId, ulong nodeId, ushort endpointId, Guid correlationId, int? videoStreamId, int? audioStreamId, int relays, string? policy);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} answered the offer after {Elapsed:F1}s (correlation {CorrelationId}, success {Success}, session {SessionId}).")]
    private static partial void LogOfferAnswered(ILogger logger, Guid instanceId, ulong nodeId, double elapsed, Guid correlationId, bool success, int? sessionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Ending WebRTC session {SessionId} on node {NodeId} ({Reason}).")]
    private static partial void LogEndingWebRtcSession(ILogger logger, Guid instanceId, int sessionId, ulong nodeId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Node {PeerNodeId} signalled '{Command}' for session {SessionId}, which nobody here is watching.")]
    private static partial void LogUnwatchedSignal(ILogger logger, Guid instanceId, string? peerNodeId, string command, int? sessionId);

}
