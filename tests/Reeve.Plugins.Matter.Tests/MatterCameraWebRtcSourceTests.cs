using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cameras;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraWebRtcSourceTests
{
    private static readonly CameraWebRtcSessionOptions Options = new();

    private static MatterCameraWebRtcSource SourceFor(
        MatterCameraTarget? target,
        bool owns = true,
        Exception? resolverFails = null,
        MatterCameraSessionRegistry? registry = null,
        Action? onResolve = null,
        bool? isCamera = null) =>
        new(
            (_, _) => Task.FromResult(isCamera ?? target is not null),
            (_, _) =>
            {
                onResolve?.Invoke();
                return resolverFails is null
                    ? Task.FromResult(target)
                    : Task.FromException<MatterCameraTarget?>(resolverFails);
            },
            _ => ValueTask.FromResult(owns),
            new SilentSignalling(),
            registry ?? new MatterCameraSessionRegistry());

    [Fact]
    public async Task A_camera_with_a_stream_opens()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1, VideoStreamId: 3));

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().NotBeNull();
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task A_device_that_is_not_a_camera_is_not_supported()
    {
        var source = SourceFor(target: null);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.Unsupported);
    }

    [Fact]
    public async Task A_camera_with_nothing_allocated_is_refused_rather_than_offered()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1));

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
        opening.Detail.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_camera_with_sound_but_no_picture_is_refused_rather_than_offered()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1, AudioStreamId: 3));

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
    }

    [Fact]
    public async Task A_replica_that_does_not_own_the_workload_will_not_negotiate()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1, VideoStreamId: 3), owns: false);

        var negotiates = await source.CanNegotiateAsync("7:1");
        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        negotiates.Should().BeFalse();
        opening.Session.Should().BeNull();
    }

    [Fact]
    public async Task A_device_that_is_no_camera_will_not_negotiate()
    {
        var source = SourceFor(target: null);

        (await source.CanNegotiateAsync("7:1")).Should().BeFalse();
    }

    [Fact]
    public async Task Asking_whether_a_camera_negotiates_touches_no_device()
    {
        var resolved = 0;
        var source = SourceFor(new MatterCameraTarget(7, 1, VideoStreamId: 3), onResolve: () => resolved++);

        var negotiates = await source.CanNegotiateAsync("7:1");

        negotiates.Should().BeTrue();
        resolved.Should().Be(0);
    }

    [Fact]
    public async Task Overlapping_calls_each_decide_on_the_ownership_they_themselves_probed()
    {
        const int Callers = 8;
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var probing = 0;
            var source = new MatterCameraWebRtcSource(
                (_, _) => Task.FromResult(true),
                (_, _) => Task.FromResult<MatterCameraTarget?>(new MatterCameraTarget(7, 1, VideoStreamId: 3)),
                async _ =>
                {
                    var owner = Interlocked.Increment(ref probing) == 1;
                    if (Volatile.Read(ref probing) == Callers) released.SetResult();
                    await released.Task.ConfigureAwait(false);
                    return owner;
                },
                new SilentSignalling(),
                new MatterCameraSessionRegistry());

            var openings = await Task.WhenAll(Enumerable.Range(0, Callers).Select(_ =>
                source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink()).AsTask()));

            openings.Count(opening => opening.Session is not null)
                .Should().Be(1, "exactly one probe answered that this replica owns the session");
            foreach (var opening in openings)
            {
                if (opening.Session is not null) await opening.Session.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_fabric_that_cannot_answer_refuses_rather_than_throws()
    {
        var source = SourceFor(
            null, resolverFails: new InvalidOperationException("the controller is not ready"), isCamera: true);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.Unknown);
    }
    private static MatterCameraWebRtcSource Probing(
        Func<CancellationToken, ValueTask<bool>> owns,
        Func<string, CancellationToken, Task<bool>>? negotiates = null,
        Func<string, CancellationToken, Task<MatterCameraTarget?>>? resolve = null,
        Func<CancellationToken, ValueTask<bool>>? holds = null) =>
        new(
            negotiates ?? ((_, _) => Task.FromResult(true)),
            resolve ?? ((_, _) => Task.FromResult<MatterCameraTarget?>(new MatterCameraTarget(7, 1, VideoStreamId: 3))),
            owns,
            new SilentSignalling(),
            new MatterCameraSessionRegistry(),
            holds);

    [Theory]
    [InlineData(WorkloadSessionOwnership.Local, true)]
    [InlineData(WorkloadSessionOwnership.Unknown, false)]
    [InlineData(WorkloadSessionOwnership.NoSession, false)]
    [InlineData(WorkloadSessionOwnership.NoTarget, false)]
    [InlineData(WorkloadSessionOwnership.Remote, false)]
    public void Only_the_replica_that_holds_the_session_may_publish_its_own_address(
        WorkloadSessionOwnership ownership, bool holds)
    {
        MatterPlugin.HoldsSession(sessionReady: true, ownership).Should().Be(holds);
    }

    [Fact]
    public void A_replica_with_no_adapter_session_holds_nothing_whatever_the_fleet_says()
    {
        MatterPlugin.HoldsSession(sessionReady: false, WorkloadSessionOwnership.Local).Should().BeFalse();
    }

    [Fact]
    public async Task A_replica_that_may_command_but_does_not_hold_the_session_declares_nothing()
    {
        var source = Probing(_ => ValueTask.FromResult(true), holds: _ => ValueTask.FromResult(false));

        (await source.GetPlaneIngestAsync("7:1")).Should().BeNull();
        (await source.CanNegotiateAsync("7:1")).Should().BeTrue();
    }

    [Fact]
    public async Task A_replica_that_holds_the_session_declares_for_the_plane()
    {
        var source = Probing(_ => ValueTask.FromResult(true), holds: _ => ValueTask.FromResult(true));

        (await source.GetPlaneIngestAsync("7:1")).Should().NotBeNull();
    }

    [Fact]
    public async Task Ownership_is_probed_for_every_declaration_rather_than_remembered()
    {
        var holds = true;
        var source = Probing(_ => ValueTask.FromResult(true), holds: _ => ValueTask.FromResult(holds));

        var held = await source.GetPlaneIngestAsync("7:1");
        holds = false;
        var lost = await source.GetPlaneIngestAsync("7:1");

        held.Should().NotBeNull();
        lost.Should().BeNull();
    }

    [Fact]
    public async Task A_replica_that_does_not_hold_the_fabric_asks_the_fabric_nothing()
    {
        var asked = 0;
        var source = Probing(
            _ => ValueTask.FromResult(false),
            negotiates: (_, _) =>
            {
                asked += 1;
                return Task.FromResult(true);
            },
            holds: _ => ValueTask.FromResult(false));

        await source.GetPlaneIngestAsync("7:1");

        asked.Should().Be(0);
    }

    [Fact]
    public async Task The_declaration_is_about_the_device_it_was_asked_about()
    {
        string? asked = null;
        var source = Probing(
            _ => ValueTask.FromResult(true),
            negotiates: (deviceSourceId, _) =>
            {
                asked = deviceSourceId;
                return Task.FromResult(true);
            });

        await source.GetPlaneIngestAsync("9:2");

        asked.Should().Be("9:2");
    }

    [Fact]
    public async Task A_cancelled_declaration_is_cancelled_rather_than_answered()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var source = Probing(
            _ => ValueTask.FromResult(true),
            negotiates: (_, token) => Task.FromCanceled<bool>(token));

        await FluentActions.Awaiting(() => source.GetPlaneIngestAsync("7:1", cancelled.Token).AsTask())
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_camera_with_nothing_allocated_is_still_offered_to_the_plane()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1));

        (await source.GetPlaneIngestAsync("7:1")).Should().NotBeNull();
    }

    [Fact]
    public async Task A_camera_this_replica_can_reach_is_offered_to_the_plane_through_the_host()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1, VideoStreamId: 3));

        var declared = await source.GetPlaneIngestAsync("7:1");

        declared.Should().NotBeNull();
        declared!.Kind.Should().Be(CameraPlaneIngestKind.HostNegotiated);
        declared.Address.Should().BeNull();
        declared.Username.Should().BeNull();
        declared.Password.Should().BeNull();
    }

    [Fact]
    public async Task A_camera_whose_fabric_another_replica_holds_is_offered_to_nobody()
    {
        var source = SourceFor(new MatterCameraTarget(7, 1, VideoStreamId: 3), owns: false);

        (await source.GetPlaneIngestAsync("7:1")).Should().BeNull();
    }

    [Fact]
    public async Task A_device_that_is_not_a_camera_is_offered_to_nobody()
    {
        var source = SourceFor(target: null, isCamera: false);

        (await source.GetPlaneIngestAsync("7:1")).Should().BeNull();
    }

    [Fact]
    public async Task Declaring_reads_nothing_off_the_device()
    {
        var resolved = 0;
        var source = SourceFor(
            new MatterCameraTarget(7, 1, VideoStreamId: 3), onResolve: () => resolved += 1);

        await source.GetPlaneIngestAsync("7:1");

        resolved.Should().Be(0);
    }

    [Fact]
    public async Task A_lookup_that_throws_offers_nothing_rather_than_failing_the_viewer()
    {
        var source = new MatterCameraWebRtcSource(
            (_, _) => Task.FromException<bool>(new InvalidOperationException("the controller is not up")),
            (_, _) => Task.FromResult<MatterCameraTarget?>(null),
            _ => ValueTask.FromResult(true),
            new SilentSignalling(),
            new MatterCameraSessionRegistry());

        (await source.GetPlaneIngestAsync("7:1")).Should().BeNull();
    }

    [Fact]
    public async Task A_camera_holding_nothing_is_given_a_stream_and_opens()
    {
        var source = Allocating(new MatterCameraTarget(7, 1), allocated: 5);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().NotBeNull();
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task The_offer_names_the_stream_that_was_just_allocated()
    {
        var signalling = new RecordingSignalling();
        var source = Allocating(new MatterCameraTarget(7, 1), allocated: 5, signalling: signalling);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());
        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0"));

        signalling.LastOffer!.VideoStreamId.Should().Be(5);
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task The_offer_names_the_sound_allocated_beside_the_picture()
    {
        var signalling = new RecordingSignalling();
        var source = Allocating(new MatterCameraTarget(7, 1), allocated: 5, signalling: signalling, sound: 2);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());
        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0"));

        signalling.LastOffer!.AudioStreamId.Should().Be(2);
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task Sound_the_camera_already_holds_is_the_sound_the_offer_names()
    {
        var signalling = new RecordingSignalling();
        var source = Allocating(
            new MatterCameraTarget(7, 1, AudioStreamId: 9), allocated: 5, signalling: signalling, sound: 2);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());
        await opening.Session!.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0"));

        signalling.LastOffer!.AudioStreamId.Should().Be(9);
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task A_camera_whose_allocation_cannot_be_made_is_still_refused()
    {
        var source = Allocating(new MatterCameraTarget(7, 1), allocated: null);

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
        opening.Detail.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Viewers_arriving_together_allocate_one_stream_between_them()
    {
        const int Callers = 8;
        var allocations = 0;
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = Allocating(async () =>
        {
            Interlocked.Increment(ref allocations);
            inside.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return 5;
        });

        var first = source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink()).AsTask();
        await inside.Task.WaitAsync(Patience);
        var rest = Enumerable.Range(1, Callers - 1)
            .Select(_ => source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink()).AsTask())
            .ToArray();

        allocations.Should().Be(1, "one camera holds one encoder");
        release.SetResult();
        var opened = await Task.WhenAll(rest.Prepend(first)).WaitAsync(Patience);

        allocations.Should().Be(1, "one camera holds one encoder");
        opened.Should().NotBeEmpty().And.OnlyContain(opening => opening.Session != null);
        foreach (var opening in opened)
        {
            if (opening.Session is not null) await opening.Session.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_viewer_who_leaves_does_not_release_the_camera_to_a_second_allocation()
    {
        var allocations = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = Allocating(async () =>
        {
            Interlocked.Increment(ref allocations);
            await release.Task.ConfigureAwait(false);
            return 5;
        });

        using var leaving = new CancellationTokenSource();
        var abandoned = source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink(), leaving.Token).AsTask();
        await WaitFor(() => Volatile.Read(ref allocations) > 0);
        await leaving.CancelAsync();
        var left = async () => await abandoned;
        await left.Should().ThrowAsync<OperationCanceledException>();

        var second = source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink()).AsTask();
        release.SetResult();
        var opening = await second.WaitAsync(Patience);

        allocations.Should().Be(1, "the camera was already making one");
        opening.Session.Should().NotBeNull();
        await opening.Session!.DisposeAsync();
    }

    [Fact]
    public async Task An_allocation_that_throws_is_refused_rather_than_thrown()
    {
        var source = new MatterCameraWebRtcSource(
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult<MatterCameraTarget?>(new MatterCameraTarget(7, 1)),
            _ => ValueTask.FromResult(true),
            new SilentSignalling(),
            new MatterCameraSessionRegistry(),
            null,
            (_, _) => Task.FromException<MatterCameraStreams?>(new InvalidOperationException("the adapter is gone")));

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
        opening.Detail.Should().Contain("adapter is gone");
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_in_time_is_refused_without_waiting_for_it()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = Allocating(async () => { await release.Task.ConfigureAwait(false); return 5; },
            wait: TimeSpan.FromMilliseconds(50));

        var opening = await source.OpenWebRtcSessionAsync("7:1", Options, new SilentSink()).AsTask()
            .WaitAsync(Patience);

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.OutOfResources);
        release.SetResult();
    }

    [Fact]
    public async Task Asking_whether_a_camera_negotiates_allocates_nothing()
    {
        var allocations = 0;
        var source = Allocating(
            new MatterCameraTarget(7, 1), allocated: 5,
            onAllocate: () => Interlocked.Increment(ref allocations));

        await source.CanNegotiateAsync("7:1");

        allocations.Should().Be(0);
    }

    private static MatterCameraWebRtcSource Allocating(
        MatterCameraTarget target,
        int? allocated,
        Action? onAllocate = null,
        IMatterCameraSignalling? signalling = null,
        bool owns = true,
        int? sound = null) =>
        new(
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult<MatterCameraTarget?>(target),
            _ => ValueTask.FromResult(owns),
            signalling ?? new SilentSignalling(),
            new MatterCameraSessionRegistry(),
            null,
            (_, _) =>
            {
                onAllocate?.Invoke();
                return Task.FromResult(allocated is { } video ? new MatterCameraStreams(video, sound) : null);
            });

    private static MatterCameraWebRtcSource Allocating(Func<Task<int?>> allocate, TimeSpan? wait = null) =>
        new(
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult<MatterCameraTarget?>(new MatterCameraTarget(7, 1)),
            _ => ValueTask.FromResult(true),
            new SilentSignalling(),
            new MatterCameraSessionRegistry(),
            null,
            async (_, _) => await allocate().ConfigureAwait(false) is { } video ? new MatterCameraStreams(video) : null,
            wait ?? TimeSpan.FromSeconds(30));

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static async Task WaitFor(Func<bool> reached)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!reached())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the condition under test never became true");
            await Task.Delay(10);
        }
    }

    private sealed class RecordingSignalling : IMatterCameraSignalling
    {
        public MatterCameraProvideOfferRequest? LastOffer { get; private set; }

        public Task<MatterCameraProvideOfferResponse> ProvideOfferAsync(
            MatterCameraProvideOfferRequest request, CancellationToken cancellationToken)
        {
            LastOffer = request;
            return Task.FromResult(new MatterCameraProvideOfferResponse(request.CorrelationId, true, 42));
        }

        public Task ProvideIceCandidatesAsync(
            MatterCameraProvideIceCandidatesRequest request, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task EndSessionAsync(
            MatterCameraEndSessionRequest request, CancellationToken cancellationToken) => Task.CompletedTask;
    }

}

public sealed class MatterCameraSessionRegistryTests
{
    private static readonly CameraWebRtcSessionOptions Options = new();

    [Fact]
    public async Task A_signal_reaches_the_viewer_whose_session_the_camera_named()
    {
        var registry = new MatterCameraSessionRegistry();
        var watched = new RecordingSink();
        var other = new RecordingSink();
        await using var mine = Session(watched, 42, registry);
        await using var theirs = Session(other, 43, registry);

        var mineRouted = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 42, PeerNodeId: "7", Sdp: "mine"));
        var theirsRouted = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 43, PeerNodeId: "7", Sdp: "theirs"));

        mineRouted.Should().Be(MatterCameraSignalRouting.Delivered);
        theirsRouted.Should().Be(MatterCameraSignalRouting.Delivered);
        watched.Raised.Should().ContainSingle().Which.Sdp.Should().Be("mine");
        other.Raised.Should().ContainSingle().Which.Sdp.Should().Be("theirs");
    }

    [Fact]
    public async Task Two_cameras_holding_the_same_id_keep_their_own_viewers()
    {
        var registry = new MatterCameraSessionRegistry();
        var atSeven = new RecordingSink();
        var atNine = new RecordingSink();
        await using var mine = Session(atSeven, 42, registry, nodeId: 7);
        await using var theirs = Session(atNine, 42, registry, nodeId: 9);

        var routed = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 42, PeerNodeId: "7", Sdp: "from the first camera"));

        routed.Should().Be(MatterCameraSignalRouting.Delivered);
        atSeven.Raised.Should().ContainSingle().Which.Sdp.Should().Be("from the first camera");
        atNine.Raised.Should().BeEmpty("a signal from one camera is not evidence about the other");
    }

    [Fact]
    public async Task An_unreadable_caller_for_an_id_two_cameras_hold_is_refused_rather_than_guessed()
    {
        var registry = new MatterCameraSessionRegistry();
        var atSeven = new RecordingSink();
        var atNine = new RecordingSink();
        await using var mine = Session(atSeven, 42, registry, nodeId: 7);
        await using var theirs = Session(atNine, 42, registry, nodeId: 9);

        var routed = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 42, Sdp: "from one of them"));

        routed.Should().Be(MatterCameraSignalRouting.AmbiguousCaller);
        atSeven.Raised.Should().BeEmpty();
        atNine.Raised.Should().BeEmpty();
    }

    [Fact]
    public async Task A_signal_whose_caller_could_not_be_read_still_reaches_the_only_viewer_holding_that_id()
    {
        var registry = new MatterCameraSessionRegistry();
        var watched = new RecordingSink();
        await using var mine = Session(watched, 42, registry);

        var routed = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 42, Sdp: "from the camera"));

        routed.Should().Be(MatterCameraSignalRouting.Delivered);
        watched.Raised.Should().ContainSingle().Which.Sdp.Should().Be("from the camera");
    }

    [Fact]
    public async Task A_signal_for_a_session_nobody_is_watching_is_dropped()
    {
        var registry = new MatterCameraSessionRegistry();

        var routed = await registry.RouteAsync(new MatterCameraSignalEvent("answer", SessionId: 42));

        routed.Should().Be(MatterCameraSignalRouting.NoViewer);
    }

    [Fact]
    public async Task A_session_that_went_away_stops_receiving()
    {
        var registry = new MatterCameraSessionRegistry();
        var watched = new RecordingSink();
        var session = Session(watched, 42, registry);

        await session.DisposeAsync();
        var routed = await registry.RouteAsync(new MatterCameraSignalEvent("answer", SessionId: 42));

        routed.Should().Be(MatterCameraSignalRouting.NoViewer);
        watched.Raised.Should().BeEmpty();
    }

    [Fact]
    public async Task Disposing_a_stale_session_leaves_the_one_that_reused_its_id_registered()
    {
        var registry = new MatterCameraSessionRegistry();
        var live = new RecordingSink();
        var stale = Session(new RecordingSink(), 42, registry);
        await using var current = Session(live, 42, registry);

        await stale.DisposeAsync();
        var routed = await registry.RouteAsync(
            new MatterCameraSignalEvent("answer", SessionId: 42, PeerNodeId: "7", Sdp: "for the live viewer"));

        routed.Should().Be(MatterCameraSignalRouting.Delivered);
        live.Raised.Should().ContainSingle().Which.Sdp.Should().Be("for the live viewer");
    }

    private static MatterCameraWebRtcSession Session(
        ICameraSignalSink sink, int id, MatterCameraSessionRegistry registry, ulong nodeId = 7)
    {
        var session = new MatterCameraWebRtcSession(
            new MatterCameraTarget(nodeId, 1, VideoStreamId: 3), sink, new SilentSignalling(id), registry);
        session.SendAsync(new CameraSignal(CameraSignalKind.Offer, Sdp: "v=0")).AsTask().GetAwaiter().GetResult();
        return session;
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
}

internal sealed class SilentSink : ICameraSignalSink
{
    public ValueTask RaiseAsync(CameraSignal signal, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}

internal sealed class SilentSignalling(int allocated = 42) : IMatterCameraSignalling
{
    public Task<MatterCameraProvideOfferResponse> ProvideOfferAsync(
        MatterCameraProvideOfferRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new MatterCameraProvideOfferResponse(request.CorrelationId, true, allocated));

    public Task ProvideIceCandidatesAsync(
        MatterCameraProvideIceCandidatesRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EndSessionAsync(MatterCameraEndSessionRequest request, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
