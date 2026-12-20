using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.Cameras;

namespace Reeve.Plugins.Matter;

public sealed record MatterCameraTarget(ulong NodeId, ushort EndpointId, int? VideoStreamId = null, int? AudioStreamId = null);

public sealed record MatterCameraStreams(int VideoStreamId, int? AudioStreamId = null);

public interface IMatterCameraSignalling
{
    Task<MatterCameraProvideOfferResponse> ProvideOfferAsync(
        MatterCameraProvideOfferRequest request, CancellationToken cancellationToken);

    Task ProvideIceCandidatesAsync(
        MatterCameraProvideIceCandidatesRequest request, CancellationToken cancellationToken);

    Task EndSessionAsync(MatterCameraEndSessionRequest request, CancellationToken cancellationToken);
}

public sealed class MatterCameraWebRtcSession(
    MatterCameraTarget target,
    ICameraSignalSink sink,
    IMatterCameraSignalling signalling,
    MatterCameraSessionRegistry? registry = null) : ICameraWebRtcSession
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    private readonly SemaphoreSlim _inbound = new(1, 1);

    private const long NoSession = -1;

    private const string UserHangupReason = "userHangup";

    private long _session = NoSession;

    private long _ended = NoSession;

    private volatile bool _disposed;

    public int? SessionId => Volatile.Read(ref _session) switch
    {
        NoSession => null,
        var allocated => (int)allocated,
    };

    public async ValueTask SendAsync(CameraSignal signal, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            switch (signal.Kind)
            {
                case CameraSignalKind.Offer:
                    await OfferAsync(signal, cancellationToken).ConfigureAwait(false);
                    return;
                case CameraSignalKind.Candidate:
                    await TrickleAsync(signal, cancellationToken).ConfigureAwait(false);
                    return;
                case CameraSignalKind.End:
                    await CloseAsync(MatterReasonFor(signal.EndReason), cancellationToken).ConfigureAwait(false);
                    return;
                default:
                    return;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task ReceiveAsync(MatterCameraSignalEvent inbound, CancellationToken cancellationToken = default)
    {
        await _inbound.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DeliverAsync(inbound, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _inbound.Release();
        }
    }

    private async Task DeliverAsync(MatterCameraSignalEvent inbound, CancellationToken cancellationToken)
    {
        if (_disposed || inbound.SessionId is not { } addressed || Volatile.Read(ref _session) != addressed)
        {
            return;
        }

        switch (inbound.Command)
        {
            case "answer":
                await sink.RaiseAsync(
                    new CameraSignal(CameraSignalKind.Answer, Sdp: inbound.Sdp), cancellationToken).ConfigureAwait(false);
                return;
            case "iceCandidates":
                foreach (var candidate in inbound.Candidates ?? [])
                {
                    await sink.RaiseAsync(
                        new CameraSignal(
                            CameraSignalKind.Candidate,
                            Candidate: candidate.Candidate,
                            SdpMid: candidate.SdpMid,
                            SdpMLineIndex: candidate.SdpMLineIndex),
                        cancellationToken).ConfigureAwait(false);
                }
                return;
            case "end":
                Interlocked.Exchange(ref _ended, addressed);
                await sink.RaiseAsync(
                    new CameraSignal(CameraSignalKind.End, EndReason: HostReasonFor(inbound.Reason)),
                    cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;

        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await CloseAsync(UserHangupReason, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (Volatile.Read(ref _session) is var held && held != NoSession)
            {
                registry?.Forget(target.NodeId, (int)held, this);
            }
            _disposed = true;
            _turn.Release();
        }
    }

    private async Task OfferAsync(CameraSignal signal, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _session) is var previous && previous != NoSession)
        {
            await CloseAsync(UserHangupReason, cancellationToken).ConfigureAwait(false);
            registry?.Forget(target.NodeId, (int)previous, this);
            Volatile.Write(ref _session, NoSession);
        }

        var request = new MatterCameraProvideOfferRequest(
            Guid.NewGuid(),
            target.NodeId,
            target.EndpointId,
            signal.Sdp ?? string.Empty,
            VideoStreamId: target.VideoStreamId,
            AudioStreamId: target.AudioStreamId,
            IceServers: [],
            IceTransportPolicy: "all");

        registry?.Expect(target.NodeId);
        var expecting = true;
        MatterCameraProvideOfferResponse answer;
        try
        {
            var invoke = signalling.ProvideOfferAsync(request, CancellationToken.None);

            try
            {
                answer = await invoke.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ReleaseWhenAnswered(invoke);
                throw;
            }

            if (answer.Success && answer.WebRtcSessionId is { } allocated)
            {
                expecting = false;
                await AdoptAsync(allocated).ConfigureAwait(false);
                return;
            }
        }
        finally
        {
            if (expecting)
            {
                registry?.Withdraw(target.NodeId);
            }
        }

        await RefuseAsync(answer, cancellationToken).ConfigureAwait(false);
    }

    private async Task AdoptAsync(int allocated)
    {
        await _inbound.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref _ended, NoSession);
            Volatile.Write(ref _session, allocated);
            if (registry is null)
            {
                return;
            }

            foreach (var early in registry.Adopt(target.NodeId, allocated, this))
            {
                await DeliverAsync(early, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _inbound.Release();
        }
    }

    private async Task RefuseAsync(MatterCameraProvideOfferResponse answer, CancellationToken cancellationToken)
    {
        await sink.RaiseAsync(
            new CameraSignal(
                CameraSignalKind.End,
                Reason: answer.ErrorMessage,
                EndReason: RefusalReasonFor(answer.ErrorMessage)),
            cancellationToken).ConfigureAwait(false);

        if (answer.WebRtcSessionId is { } stranded)
        {
            await ReleaseAsync(stranded, UserHangupReason, cancellationToken).ConfigureAwait(false);
        }
    }

    private void ReleaseWhenAnswered(Task<MatterCameraProvideOfferResponse> invoke) => _ = Detached(invoke);

    private async Task Detached(Task<MatterCameraProvideOfferResponse> invoke)
    {
        try
        {
            var answered = await invoke.ConfigureAwait(false);
            if (answered.WebRtcSessionId is { } stranded)
            {
                await ReleaseAsync(stranded, UserHangupReason, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task TrickleAsync(CameraSignal signal, CancellationToken cancellationToken)
    {
        var session = Volatile.Read(ref _session);
        if (session == NoSession || signal.Candidate is null || Volatile.Read(ref _ended) == session)
        {
            return;
        }

        await signalling.ProvideIceCandidatesAsync(
            new MatterCameraProvideIceCandidatesRequest(
                Guid.NewGuid(),
                target.NodeId,
                target.EndpointId,
                (int)session,
                [new MatterCameraIceCandidate(signal.Candidate, signal.SdpMid, signal.SdpMLineIndex)]),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task CloseAsync(string reason, CancellationToken cancellationToken)
    {
        var session = Volatile.Read(ref _session);
        if (session == NoSession || Interlocked.Exchange(ref _ended, session) == session)
        {
            return;
        }

        await ReleaseAsync((int)session, reason, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReleaseAsync(int session, string reason, CancellationToken cancellationToken)
    {
        Interlocked.CompareExchange(ref _session, NoSession, session);
        registry?.Forget(target.NodeId, session, this);

        await signalling.EndSessionAsync(
            new MatterCameraEndSessionRequest(
                Guid.NewGuid(), target.NodeId, target.EndpointId, session, reason),
            cancellationToken).ConfigureAwait(false);
    }

    private static string MatterReasonFor(CameraEndReason reason) => reason switch
    {
        CameraEndReason.HungUp => UserHangupReason,
        CameraEndReason.Busy => "userBusy",
        CameraEndReason.OutOfResources => "outOfResources",
        CameraEndReason.IceFailed => "iceFailed",
        CameraEndReason.Timeout => "iceTimeout",
        _ => "unknownReason",
    };

    private static CameraEndReason HostReasonFor(string? reason) => reason switch
    {
        UserHangupReason => CameraEndReason.HungUp,
        "userBusy" => CameraEndReason.Busy,
        "outOfResources" => CameraEndReason.OutOfResources,
        "iceFailed" => CameraEndReason.IceFailed,
        "iceTimeout" or "mediaTimeout" or "inviteTimeout" => CameraEndReason.Timeout,
        _ => CameraEndReason.Unknown,
    };

    private static CameraEndReason RefusalReasonFor(string? errorMessage) =>
        errorMessage is not null && errorMessage.Contains("RESOURCE_EXHAUSTED", StringComparison.Ordinal)
            ? CameraEndReason.Busy
            : CameraEndReason.Unknown;
}
