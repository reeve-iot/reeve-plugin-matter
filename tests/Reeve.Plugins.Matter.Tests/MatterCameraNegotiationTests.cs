using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cameras;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraNegotiationTests
{
    private const ulong Camera = 0x2200UL;
    private const ushort CameraEndpoint = 1;
    private const uint WebRtcTransportProvider = 0x0553;
    private const uint CameraAvStreamManagement = 0x0551;

    private static readonly CameraWebRtcSessionOptions Options = new();

    private static string SourceId => $"{Camera}:{CameraEndpoint}";

    private static async Task<MatterStateHarness> WithACameraAsync(uint[]? serverList = null, string? streams = null)
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(CameraAvStreamManagement, streams ?? """{"15":[{"0":7}]}""");

        var node = harness.MakeNode(Camera) with
        {
            EndpointInterviews =
            [
                new StoredEndpointInterview(
                    CameraEndpoint, [0x0142u], serverList ?? [WebRtcTransportProvider, CameraAvStreamManagement]),
            ],
        };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        return harness;
    }

    [Fact]
    public async Task A_commissioned_camera_is_offered_as_something_to_negotiate_with()
    {
        var harness = await WithACameraAsync();

        (await harness.Plugin.CanNegotiateAsync(SourceId)).Should().BeTrue();
    }

    [Fact]
    public async Task A_commissioned_lamp_is_not()
    {
        var harness = await WithACameraAsync(serverList: [0x0006u]);

        (await harness.Plugin.CanNegotiateAsync(SourceId)).Should().BeFalse();
    }

    [Fact]
    public async Task A_replica_whose_peer_holds_the_session_will_not_negotiate()
    {
        var harness = await WithACameraAsync();
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new PeerOwnedSender(harness.Adapter));

        (await harness.Plugin.CanNegotiateAsync(SourceId)).Should().BeFalse();
        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, new CollectingSink());
        opening.Session.Should().BeNull();
    }

    [Fact]
    public async Task The_viewers_offer_reaches_the_camera_over_the_session_plane()
    {
        var harness = await WithACameraAsync();
        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, new CollectingSink());

        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0 from the browser"));

        harness.Adapter.CameraOffers.Should().ContainSingle();
        harness.Adapter.CameraOffers[0].Sdp.Should().Be("v=0 from the browser");
        harness.Adapter.CameraOffers[0].VideoStreamId.Should().Be(7);
        harness.Adapter.CameraOffers[0].IceTransportPolicy.Should().Be("all");
        harness.Adapter.CameraOffers[0].IceServers.Should().BeEmpty();
        await opening.Session.DisposeAsync();
    }

    [Fact]
    public async Task The_cameras_answer_finds_the_viewer_that_asked()
    {
        var harness = await WithACameraAsync();
        var sink = new CollectingSink();
        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, sink);
        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0 from the browser"));

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.CameraSignal,
            """{"command":"answer","sessionId":42,"peerNodeId":"8704","sdp":"v=0 from the camera"}""");

        sink.Raised.Should().ContainSingle();
        sink.Raised[0].Kind.Should().Be(CameraSignalKind.Answer);
        sink.Raised[0].Sdp.Should().Be("v=0 from the camera");
        await opening.Session.DisposeAsync();
    }

    [Fact]
    public async Task Letting_go_of_the_session_frees_the_cameras_encoder()
    {
        var harness = await WithACameraAsync();
        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, new CollectingSink());
        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0 from the browser"));

        await opening.Session.DisposeAsync();

        harness.Adapter.CameraEnds.Should().ContainSingle();
        harness.Adapter.CameraEnds[0].WebRtcSessionId.Should().Be(42);
    }

    [Fact]
    public async Task A_busy_camera_ends_the_negotiation_with_a_reason_the_viewer_can_read()
    {
        var harness = await WithACameraAsync();
        harness.Adapter.CameraOfferAccepted = false;
        var sink = new CollectingSink();
        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, sink);

        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0 from the browser"));

        sink.Raised.Should().ContainSingle();
        sink.Raised[0].EndReason.Should().Be(CameraEndReason.Busy);
        await opening.Session.DisposeAsync();
    }

    [Fact]
    public async Task A_camera_that_has_allocated_nothing_is_refused_by_name()
    {
        var harness = await WithACameraAsync(streams: """{"15":[]}""");

        var opening = await harness.Plugin.OpenWebRtcSessionAsync(SourceId, Options, new CollectingSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
        opening.Detail.Should().Contain(SourceId);
    }

    private sealed class PeerOwnedSender(FakeMatterAdapter adapter) : IWorkloadCommandSender
    {
        private readonly FakeAdapterCommandSender _inner = new(adapter);

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(
            string workloadId, CancellationToken ct = default) =>
            ValueTask.FromResult(WorkloadSessionOwnership.Remote);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct = default) =>
            _inner.SendAdapterCommandAsync(workloadId, command, ct);

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default) =>
            _inner.SendAdapterCommandAndAwaitAsync(workloadId, command, timeout, ct);
    }

    private sealed class CollectingSink : ICameraSignalSink
    {
        public List<CameraSignal> Raised { get; } = [];

        public ValueTask RaiseAsync(CameraSignal signal, CancellationToken cancellationToken = default)
        {
            Raised.Add(signal);
            return ValueTask.CompletedTask;
        }
    }
}
