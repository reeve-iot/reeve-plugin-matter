using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class CameraSignallingFrameTests
{
    private const string OfferSdp = "v=0\r\no=- 1 1 IN IP4 0.0.0.0\r\n";
    private const string Candidate = "candidate:1 1 UDP 1 192.0.2.1 1 typ host";

    [Fact]
    public void Provide_offer_carries_the_sdp_and_the_hosts_relays_under_the_names_the_adapter_reads()
    {
        var request = new MatterCameraProvideOfferRequest(
            Guid.NewGuid(), NodeId: 7, EndpointId: 1, Sdp: OfferSdp, VideoStreamId: 3,
            IceServers: [new MatterCameraIceServer(["turn:relay.invalid:3478"], "who", "secret")],
            IceTransportPolicy: "relay");

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CameraProvideOffer, request, MatterProtocolJson.Default.MatterCameraProvideOfferRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.camera.provide-offer");
        using var payload = JsonDocument.Parse(command.PayloadJson!);
        payload.RootElement.GetProperty("sdp").GetString().Should().Be(OfferSdp);
        payload.RootElement.GetProperty("videoStreamId").GetInt32().Should().Be(3);
        payload.RootElement.GetProperty("iceTransportPolicy").GetString().Should().Be("relay");
        var server = payload.RootElement.GetProperty("iceServers")[0];
        server.GetProperty("urls")[0].GetString().Should().Be("turn:relay.invalid:3478");
        server.GetProperty("username").GetString().Should().Be("who");
        server.GetProperty("credential").GetString().Should().Be("secret");
    }

    [Fact]
    public void An_ice_server_never_prints_its_credential()
    {
        var server = new MatterCameraIceServer(["turn:relay.invalid:3478"], "who", "secret");

        server.ToString().Should().NotContain("secret").And.NotContain("who");
    }

    [Fact]
    public void Provide_ice_candidates_carries_every_candidate_under_the_names_the_adapter_reads()
    {
        var request = new MatterCameraProvideIceCandidatesRequest(
            Guid.NewGuid(), NodeId: 7, EndpointId: 1, WebRtcSessionId: 42,
            Candidates: [new MatterCameraIceCandidate(Candidate, "0", 0)]);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CameraProvideIceCandidates, request, MatterProtocolJson.Default.MatterCameraProvideIceCandidatesRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.camera.provide-ice-candidates");
        using var payload = JsonDocument.Parse(command.PayloadJson!);
        payload.RootElement.GetProperty("webRtcSessionId").GetInt32().Should().Be(42);
        var first = payload.RootElement.GetProperty("candidates")[0];
        first.GetProperty("candidate").GetString().Should().Be(Candidate);
        first.GetProperty("sdpMid").GetString().Should().Be("0");
        first.GetProperty("sdpMLineIndex").GetInt32().Should().Be(0);
    }

    [Fact]
    public void End_session_names_the_reason_rather_than_numbering_it()
    {
        var request = new MatterCameraEndSessionRequest(
            Guid.NewGuid(), NodeId: 7, EndpointId: 1, WebRtcSessionId: 42, Reason: "userHangup");

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CameraEndSession, request, MatterProtocolJson.Default.MatterCameraEndSessionRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.camera.end-session");
        using var payload = JsonDocument.Parse(command.PayloadJson!);
        payload.RootElement.GetProperty("reason").GetString().Should().Be("userHangup");
    }

    [Fact]
    public void A_camera_signal_reads_back_the_answer_the_camera_sent()
    {
        const string json = """
            {"command":"answer","sessionId":42,"peerNodeId":"7","sdp":"v=0 from the camera","atUtc":"2026-09-04T00:00:00Z"}
            """;

        var signal = MatterAdapterSessionFrames.ReadPayload(json, MatterProtocolJson.Default.MatterCameraSignalEvent);

        signal.Should().NotBeNull();
        signal!.Command.Should().Be("answer");
        signal.SessionId.Should().Be(42);
        signal.PeerNodeId.Should().Be("7");
        signal.Sdp.Should().Be("v=0 from the camera");
    }

    [Fact]
    public void A_camera_signal_reads_back_the_candidates_and_the_reason()
    {
        const string json = """
            {"command":"iceCandidates","sessionId":42,"candidates":[{"candidate":"c","sdpMid":null,"sdpMLineIndex":null}],"atUtc":"2026-09-04T00:00:00Z"}
            """;
        const string ended = """
            {"command":"end","sessionId":42,"reason":"userBusy","atUtc":"2026-09-04T00:00:00Z"}
            """;

        var candidates = MatterAdapterSessionFrames.ReadPayload(json, MatterProtocolJson.Default.MatterCameraSignalEvent);
        var end = MatterAdapterSessionFrames.ReadPayload(ended, MatterProtocolJson.Default.MatterCameraSignalEvent);

        candidates!.Candidates.Should().ContainSingle();
        candidates.Candidates![0].Candidate.Should().Be("c");
        candidates.Candidates[0].SdpMid.Should().BeNull();
        candidates.Candidates[0].SdpMLineIndex.Should().BeNull();
        end!.Reason.Should().Be("userBusy");
    }
}
