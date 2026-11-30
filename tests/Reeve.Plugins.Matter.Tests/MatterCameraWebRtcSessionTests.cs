using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.Cameras;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraWebRtcSessionTests
{
    private const string OfferSdp = "v=0 from the browser";
    private const string Candidate = "candidate:1 1 UDP 1 192.0.2.1 1 typ host";

    private static readonly MatterCameraTarget Target = new(NodeId: 7, EndpointId: 1, VideoStreamId: 3);

    [Fact]
    public async Task The_viewers_offer_reaches_the_camera_with_no_relay_to_use()
    {
        var signalling = new RecordingSignalling();
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, signalling);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        signalling.Offers.Should().ContainSingle();
        signalling.Offers[0].Sdp.Should().Be(OfferSdp);
        signalling.Offers[0].VideoStreamId.Should().Be(3);
        signalling.Offers[0].IceTransportPolicy.Should().Be("all");
        signalling.Offers[0].IceServers.Should().BeEmpty();
    }

    [Fact]
    public async Task A_candidate_quotes_the_session_the_camera_allocated()
    {
        var signalling = new RecordingSignalling();
        await using var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));
        await session.SendAsync(new CameraSignal(CameraSignalKind.Candidate, Candidate: Candidate, SdpMid: "0", SdpMLineIndex: 0));

        signalling.Candidates.Should().ContainSingle();
        signalling.Candidates[0].WebRtcSessionId.Should().Be(RecordingSignalling.AllocatedSession);
        signalling.Candidates[0].Candidates.Should().ContainSingle()
            .Which.Candidate.Should().Be(Candidate);
    }

    [Fact]
    public async Task A_candidate_that_overtakes_the_offer_still_reaches_the_camera()
    {
        var signalling = new RecordingSignalling { HoldOffer = true };
        await using var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);

        var offering = session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp)).AsTask();
        var trickling = session.SendAsync(new CameraSignal(CameraSignalKind.Candidate, Candidate: Candidate)).AsTask();
        signalling.ReleaseOffer();
        await Task.WhenAll(offering, trickling);

        signalling.Candidates.Should().ContainSingle();
        signalling.Candidates[0].WebRtcSessionId.Should().Be(RecordingSignalling.AllocatedSession);
    }

    [Fact]
    public async Task Ending_names_the_reason_in_the_spelling_the_camera_understands()
    {
        var signalling = new RecordingSignalling();
        await using var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.SendAsync(new CameraSignal(CameraSignalKind.End, EndReason: CameraEndReason.HungUp));

        signalling.Ended.Should().ContainSingle();
        signalling.Ended[0].Reason.Should().Be("userHangup");
    }

    [Fact]
    public async Task Disposal_ends_the_session_on_the_camera()
    {
        var signalling = new RecordingSignalling();
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.DisposeAsync();

        signalling.Ended.Should().ContainSingle();
        signalling.Ended[0].WebRtcSessionId.Should().Be(RecordingSignalling.AllocatedSession);
    }

    [Fact]
    public async Task Disposal_before_the_camera_allocated_anything_says_nothing_to_it()
    {
        var signalling = new RecordingSignalling();
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);

        await session.DisposeAsync();

        signalling.Ended.Should().BeEmpty();
    }

    [Fact]
    public async Task Ending_twice_ends_the_session_once()
    {
        var signalling = new RecordingSignalling();
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.SendAsync(new CameraSignal(CameraSignalKind.End, EndReason: CameraEndReason.HungUp));
        await session.DisposeAsync();

        signalling.Ended.Should().ContainSingle();
    }

    [Fact]
    public async Task A_camera_that_refuses_the_offer_ends_the_negotiation_rather_than_throwing()
    {
        var signalling = new RecordingSignalling { OfferRefusal = "the camera refused the offer: RESOURCE_EXHAUSTED" };
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, signalling);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        sink.Raised.Should().ContainSingle();
        sink.Raised[0].Kind.Should().Be(CameraSignalKind.End);
        sink.Raised[0].EndReason.Should().Be(CameraEndReason.Busy);
    }

    [Fact]
    public async Task The_cameras_answer_reaches_the_viewer()
    {
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, new RecordingSignalling());
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "answer", SessionId: RecordingSignalling.AllocatedSession, Sdp: "v=0 from the camera"));

        sink.Raised.Should().ContainSingle();
        sink.Raised[0].Kind.Should().Be(CameraSignalKind.Answer);
        sink.Raised[0].Sdp.Should().Be("v=0 from the camera");
    }

    [Fact]
    public async Task Every_candidate_the_camera_trickles_reaches_the_viewer_separately()
    {
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, new RecordingSignalling());
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "iceCandidates",
            SessionId: RecordingSignalling.AllocatedSession,
            Candidates: [new MatterCameraIceCandidate("a", "0", 0), new MatterCameraIceCandidate("b", null, null)]));

        sink.Raised.Should().HaveCount(2);
        sink.Raised.Select(signal => signal.Candidate).Should().Equal("a", "b");
        sink.Raised[1].SdpMid.Should().BeNull();
    }

    [Fact]
    public async Task A_signal_naming_a_session_this_negotiation_never_held_raises_nothing()
    {
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, new RecordingSignalling());
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent("answer", SessionId: 9001, Sdp: "for another viewer"));

        sink.Raised.Should().BeEmpty();
    }

    [Theory]
    [InlineData("userBusy", CameraEndReason.Busy)]
    [InlineData("outOfResources", CameraEndReason.OutOfResources)]
    [InlineData("iceFailed", CameraEndReason.IceFailed)]
    [InlineData("iceTimeout", CameraEndReason.Timeout)]
    [InlineData("mediaTimeout", CameraEndReason.Timeout)]
    [InlineData("userHangup", CameraEndReason.HungUp)]
    [InlineData("privacyMode", CameraEndReason.Unknown)]
    public async Task The_cameras_reason_becomes_the_hosts(string matterReason, CameraEndReason expected)
    {
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, new RecordingSignalling());
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "end", SessionId: RecordingSignalling.AllocatedSession, Reason: matterReason));

        sink.Raised.Should().ContainSingle();
        sink.Raised[0].Kind.Should().Be(CameraSignalKind.End);
        sink.Raised[0].EndReason.Should().Be(expected);
    }

    [Fact]
    public async Task Disposing_twice_ends_the_session_once_and_does_not_throw()
    {
        var signalling = new RecordingSignalling();
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.DisposeAsync();
        await session.DisposeAsync();

        signalling.Ended.Should().ContainSingle();
    }

    [Fact]
    public async Task A_signal_queued_behind_disposal_completes_rather_than_faulting()
    {
        var signalling = new RecordingSignalling { HoldEnd = true };
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        var disposing = session.DisposeAsync().AsTask();
        await signalling.EndReached;
        var queued = session.SendAsync(new CameraSignal(CameraSignalKind.Candidate, Candidate: Candidate)).AsTask();
        signalling.ReleaseEnd();

        await disposing;
        await queued;
        signalling.Candidates.Should().BeEmpty("the session was already torn down when the candidate got the gate");
    }

    [Fact]
    public async Task A_second_offer_ends_the_session_the_first_one_allocated()
    {
        var registry = new MatterCameraSessionRegistry();
        var signalling = new RecordingSignalling { Allocations = [41, 42] };
        await using var session = new MatterCameraWebRtcSession(
            Target, new RecordingSink(), signalling, registry);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        signalling.Ended.Should().ContainSingle().Which.WebRtcSessionId.Should().Be(41);
        session.SessionId.Should().Be(42);
        var stale = await registry.RouteAsync(new MatterCameraSignalEvent("answer", SessionId: 41, PeerNodeId: "7"));
        stale.Should().Be(
            MatterCameraSignalRouting.NoViewer, "the id the camera released must not still name this viewer");
    }

    [Fact]
    public async Task An_offer_that_failed_after_the_camera_allocated_still_hands_the_session_back()
    {
        var signalling = new RecordingSignalling
        {
            OfferRefusal = "the camera allocated, then the session could not be completed",
            RefusedWithSession = 41,
        };
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, signalling);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        signalling.Ended.Should().ContainSingle().Which.WebRtcSessionId.Should().Be(41);
        sink.Raised.Should().ContainSingle().Which.Kind.Should().Be(CameraSignalKind.End);
    }

    [Fact]
    public async Task An_end_for_the_id_this_negotiation_left_does_not_strand_the_one_that_replaced_it()
    {
        var signalling = new RecordingSignalling { Allocations = [41, 42] };
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent("end", SessionId: 41, Reason: "userHangup"));
        await session.DisposeAsync();

        signalling.Ended.Select(end => end.WebRtcSessionId).Should().Equal(41, 42);
    }

    [Fact]
    public async Task Candidates_for_the_negotiation_that_was_replaced_do_not_reach_the_viewer()
    {
        var signalling = new RecordingSignalling { Allocations = [41, 42] };
        var sink = new RecordingSink();
        await using var session = new MatterCameraWebRtcSession(Target, sink, signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "iceCandidates", SessionId: 41, Candidates: [new MatterCameraIceCandidate(Candidate, "0", 0)]));

        sink.Raised.Should().BeEmpty();
    }

    [Fact]
    public async Task A_signal_that_arrives_after_the_viewer_left_raises_nothing()
    {
        var sink = new RecordingSink();
        var session = new MatterCameraWebRtcSession(Target, sink, new RecordingSignalling());
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));
        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "end", SessionId: RecordingSignalling.AllocatedSession, Reason: "userHangup"));
        await session.DisposeAsync();
        sink.Raised.Clear();

        await session.ReceiveAsync(new MatterCameraSignalEvent(
            "iceCandidates",
            SessionId: RecordingSignalling.AllocatedSession,
            Candidates: [new MatterCameraIceCandidate(Candidate, "0", 0)]));

        sink.Raised.Should().BeEmpty();
    }

    [Fact]
    public async Task Disposal_after_the_camera_ended_it_says_nothing_back()
    {
        var signalling = new RecordingSignalling();
        var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        await session.ReceiveAsync(new MatterCameraSignalEvent("end", SessionId: RecordingSignalling.AllocatedSession, Reason: "userHangup"));
        await session.DisposeAsync();

        signalling.Ended.Should().BeEmpty();
    }

    [Fact]
    public async Task An_offer_cut_while_it_was_in_flight_still_hands_the_encoder_back()
    {
        var signalling = new RecordingSignalling { HoldOffer = true };
        await using var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);
        using var cut = new CancellationTokenSource();

        var offering = session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp), cut.Token).AsTask();
        await cut.CancelAsync();

        signalling.ReleaseOffer();

        await offering.Invoking(t => t.WaitAsync(TimeSpan.FromSeconds(10)))
            .Should().ThrowAsync<OperationCanceledException>();
        await signalling.EndReached.WaitAsync(TimeSpan.FromSeconds(10));
        signalling.Ended.Should().ContainSingle()
            .Which.WebRtcSessionId.Should().Be(RecordingSignalling.AllocatedSession);
    }

    [Fact]
    public async Task An_offer_that_completes_normally_keeps_the_encoder_it_allocated()
    {
        var signalling = new RecordingSignalling();
        await using var session = new MatterCameraWebRtcSession(Target, new RecordingSink(), signalling);

        await session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: OfferSdp));

        signalling.Ended.Should().BeEmpty();
        session.SessionId.Should().Be(RecordingSignalling.AllocatedSession);
    }

    private sealed class RecordingSink : ICameraSignalSink
    {
        public List<CameraSignal> Raised { get; } = [];

        public ValueTask RaiseAsync(CameraSignal signal, CancellationToken cancellationToken = default)
        {
            Raised.Add(signal);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingSignalling : IMatterCameraSignalling
    {
        public const int AllocatedSession = 42;

        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _heldEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _endReached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<MatterCameraProvideOfferRequest> Offers { get; } = [];
        public List<MatterCameraProvideIceCandidatesRequest> Candidates { get; } = [];
        public List<MatterCameraEndSessionRequest> Ended { get; } = [];
        public bool HoldOffer { get; init; }
        public bool HoldEnd { get; init; }
        public string? OfferRefusal { get; init; }

        public IReadOnlyList<int> Allocations { get; init; } = [AllocatedSession];

        public int? RefusedWithSession { get; init; }

        public Task EndReached => _endReached.Task;

        public void ReleaseOffer() => _held.TrySetResult();

        public void ReleaseEnd() => _heldEnd.TrySetResult();

        public async Task<MatterCameraProvideOfferResponse> ProvideOfferAsync(
            MatterCameraProvideOfferRequest request, CancellationToken ct)
        {
            Offers.Add(request);
            if (HoldOffer)
            {
                await _held.Task;
            }
            return OfferRefusal is null
                ? new MatterCameraProvideOfferResponse(
                    request.CorrelationId, true, Allocations[Math.Min(Offers.Count, Allocations.Count) - 1])
                : new MatterCameraProvideOfferResponse(
                    request.CorrelationId, false, RefusedWithSession, OfferRefusal);
        }

        public Task ProvideIceCandidatesAsync(MatterCameraProvideIceCandidatesRequest request, CancellationToken ct)
        {
            Candidates.Add(request);
            return Task.CompletedTask;
        }

        public async Task EndSessionAsync(MatterCameraEndSessionRequest request, CancellationToken ct)
        {
            Ended.Add(request);
            _endReached.TrySetResult();
            if (HoldEnd)
            {
                await _heldEnd.Task;
            }
        }
    }
}
