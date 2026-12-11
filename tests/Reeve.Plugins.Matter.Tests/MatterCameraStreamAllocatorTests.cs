using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraStreamAllocatorTests
{
    private const ulong Node = 7UL;
    private const ushort Endpoint = 2;

    private const string ReferenceCamera = """
        {"0":1,"1":248832000,"2":{"0":1920,"1":1080,"2":120,"3":120},"4":{"0":640,"1":480},
         "5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],"11":128000000,"15":[],"16":[],
         "24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string NothingAllocated = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "15":[],"16":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string EmptyViewport = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "15":[],"16":[],"24":{"0":0,"1":0,"2":0,"3":0}}
        """;

    private const string AlreadyAllocated = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "15":[{"0":3,"1":3}],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string HoldingNothingWithAMicrophone = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[0,1],"2":[48000,32000],"3":[24,0]},"15":[],"16":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string HoldingAPictureWithAMicrophone = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[0,1],"2":[48000,32000],"3":[24,0]},"15":[{"0":3,"1":3}],"16":[],
         "24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string HoldingNothingWithAnAacMicrophone = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":2,"1":[1],"2":[48000],"3":[16]},"15":[],"16":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string HoldingSoundWithoutAPicture = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[0,1],"2":[48000,32000],"3":[24,0]},"15":[],"16":[{"0":5,"1":3}],
         "24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string HoldingBoth = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[0,1],"2":[48000,32000],"3":[24,0]},"15":[{"0":3,"1":3}],"16":[{"0":5,"1":3}],
         "24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string NotReportingItsSound = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[0,1],"2":[48000,32000],"3":[24,0]},"15":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string ListingAacBeforeOpus = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}],
         "7":{"0":8,"1":[1,0],"2":[48000],"3":[16]},"15":[],"16":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    private const string NoCombinations = """
        {"1":248832000,"2":{"0":1920,"1":1080},"5":[],"15":[],"24":{"0":0,"1":0,"2":1920,"3":1080}}
        """;

    [Fact]
    public async Task A_camera_already_holding_a_stream_is_not_asked_for_another()
    {
        var rig = new Rig(AlreadyAllocated);

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream!.VideoStreamId.Should().Be(3);
        rig.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task The_widest_picture_is_asked_for_first()
    {
        var rig = new Rig(NothingAllocated);

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        var sensor = MatterCameraStreamAllocation.SensorSize(
            MatterCameraStreamAllocation.Root(NothingAllocated)!.Value)!.Value;
        Resolution(rig.Invocations.Should().ContainSingle().Which, "5")
            .Should().Be(((int)sensor.Width, (int)sensor.Height));
    }

    [Fact]
    public async Task A_constraint_refusal_falls_back_to_a_picture_the_camera_published()
    {
        var rig = new Rig(NothingAllocated, refuseFirst: "Node 7 refused the command: DYNAMIC_CONSTRAINT_ERROR");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream!.VideoStreamId.Should().Be(3);
        rig.Invocations.Should().HaveCount(2);
        var published = MatterCameraStreamAllocation.PointsOf(NothingAllocated)
            .Select(point => (point.Width, point.Height));
        var fallback = Resolution(rig.Invocations[1], "5");
        fallback.Should().BeOneOf(published);
        Pixels(fallback).Should().BeLessThan(Pixels(Resolution(rig.Invocations[0], "5")));
    }

    [Fact]
    public async Task A_camera_that_refuses_every_picture_allocates_nothing()
    {
        var rig = new Rig(NothingAllocated, refuseAll: "DYNAMIC_CONSTRAINT_ERROR");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().HaveCount(
            MatterCameraStreamAllocation.AllocatableOptions(NothingAllocated).Count,
            "every combination the camera published is tried before giving up");
    }

    [Fact]
    public async Task An_empty_viewport_is_repaired_and_nothing_is_asked_for_until_it_applies()
    {
        var rig = new Rig(EmptyViewport);

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();

        var sensor = MatterCameraStreamAllocation.SensorSize(
            MatterCameraStreamAllocation.Root(EmptyViewport)!.Value)!.Value;
        Resolution(rig.Writes.Should().ContainSingle().Which, "2", "3")
            .Should().Be(((int)sensor.Width, (int)sensor.Height));
        rig.Invocations.Should().BeEmpty();
        rig.Order.Should().Equal(["write"]);
    }

    [Fact]
    public async Task A_viewport_the_camera_reports_normally_is_left_alone()
    {
        var rig = new Rig(NothingAllocated);

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        rig.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_that_cannot_be_read_is_asked_for_nothing()
    {
        var rig = new Rig(snapshot: null);

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_publishing_no_combination_is_asked_for_nothing()
    {
        var rig = new Rig(NoCombinations);

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task An_accepted_allocation_that_names_no_stream_is_not_retried()
    {
        var rig = new Rig(NothingAllocated, response: "{}");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().ContainSingle();
    }

    [Fact]
    public async Task Every_field_asked_for_falls_inside_what_the_camera_published()
    {
        var rig = new Rig(ReferenceCamera);
        var root = MatterCameraStreamAllocation.Root(ReferenceCamera)!.Value;
        var sensor = MatterCameraStreamAllocation.SensorSize(root)!.Value;
        var points = MatterCameraStreamAllocation.PointsOf(ReferenceCamera);

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        var request = rig.Invocations.Should().ContainSingle().Which;
        Num(request, "0").Should().Be(MatterCameraStreamAllocation.StreamUsageLiveView);
        Num(request, "1").Should().Be(points[0].Codec, "a camera can only encode in a codec it declared");
        Resolution(request, "5").Should().Be(((int)sensor.Width, (int)sensor.Height));
        Resolution(request, "4").Should().BeOneOf(points.Select(p => (p.Width, p.Height)));
        Num(request, "2").Should().BeLessThanOrEqualTo(Num(request, "3"));
        var budget = MatterCameraStreamAllocation.ReadNumber(root, 1)!.Value;
        (Pixels(Resolution(request, "5")) * Num(request, "3")).Should().BeLessThanOrEqualTo((long)budget,
            "pixels times frame rate is the encoder budget the camera published");
        Num(request, "6").Should().BeGreaterThanOrEqualTo((int)points.Min(p => p.MinBitRate));
        Num(request, "7").Should().BeGreaterThanOrEqualTo(Num(request, "6"),
            "MinBitRate <= MaxBitRate is a constraint on the command itself");
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(64, true, false)]
    [InlineData(128, false, true)]
    [InlineData(2047, true, true)]
    public async Task The_watermark_and_on_screen_display_settings_are_sent_exactly_when_the_camera_has_the_feature(
        long featureMap, bool watermark, bool onScreenDisplay)
    {
        var rig = new Rig(ReferenceCamera.Replace("{\"0\":1,", $"{{\"65532\":{featureMap},\"0\":1,", StringComparison.Ordinal));

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        var request = JsonElement.Parse(rig.Invocations.Should().ContainSingle().Which);
        Field(request, "9").Should().Be(watermark ? false : null,
            "WatermarkEnabled is mandatory with the Watermark feature and absent without it");
        Field(request, "10").Should().Be(onScreenDisplay ? false : null,
            "OSDEnabled is mandatory with the On-Screen Display feature and absent without it");
    }

    private static bool? Field(JsonElement request, string field) =>
        request.TryGetProperty(field, out var value) ? value.GetBoolean() : null;

    [Fact]
    public async Task A_refusal_that_narrowing_cannot_help_stops_at_the_first_candidate()
    {
        var rig = new Rig(NothingAllocated, refuseAll: "Node 7 refused the command: UNSUPPORTED_COMMAND");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().ContainSingle();
    }

    [Fact]
    public async Task An_exhausted_encoder_narrows_rather_than_giving_up()
    {
        var rig = new Rig(NothingAllocated, refuseFirst: "Node 7 refused the command: RESOURCE_EXHAUSTED");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream!.VideoStreamId.Should().Be(3);
        rig.Invocations.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_camera_that_does_not_report_its_streams_is_asked_for_nothing()
    {
        var rig = new Rig("""{"2":{"0":1920,"1":1080},"5":[{"0":0,"1":{"0":640,"1":480},"2":10000}]}""");

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_whose_read_throws_is_answered_rather_than_thrown()
    {
        var rig = new Rig(NothingAllocated, readThrows: new MatterAdapterNotConnectedException("no session"));

        var stream = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        stream.Should().BeNull();
        rig.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_given_its_picture_is_given_sound_beside_it()
    {
        var rig = new Rig(HoldingNothingWithAMicrophone);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.AudioStreamId.Should().Be(1);
        rig.Order.Should().Equal(["invoke", "sound"]);
    }

    [Fact]
    public async Task Every_sound_field_asked_for_is_one_the_microphone_published_and_the_command_allows()
    {
        var rig = new Rig(HoldingNothingWithAMicrophone);
        var mic = JsonElement.Parse(HoldingNothingWithAMicrophone).GetProperty("7");
        int[] List(string field) => [.. mic.GetProperty(field).EnumerateArray().Select(e => e.GetInt32())];

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        var request = rig.SoundInvocations.Should().ContainSingle().Which;
        Num(request, "0").Should().Be(MatterCameraStreamAllocation.StreamUsageLiveView);
        Num(request, "1").Should().BeOneOf(List("1"));
        Num(request, "2").Should().BeInRange(1, mic.GetProperty("0").GetInt32());
        Num(request, "3").Should().BeOneOf(List("2"));
        Num(request, "5").Should().BeOneOf(List("3").Intersect([8, 16, 24, 32]),
            "a published depth the command forbids is a refusal that names no field");
        Num(request, "4").Should().BePositive();
    }

    [Fact]
    public async Task A_microphone_without_Opus_is_given_no_sound()
    {
        var rig = new Rig(HoldingNothingWithAnAacMicrophone);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.VideoStreamId.Should().Be(3);
        streams.AudioStreamId.Should().BeNull();
        rig.SoundInvocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_already_holding_a_picture_is_not_given_sound()
    {
        var rig = new Rig(HoldingAPictureWithAMicrophone);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.AudioStreamId.Should().BeNull();
        rig.Order.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_sound_leaves_the_picture()
    {
        var rig = new Rig(HoldingNothingWithAMicrophone,
            refuseSound: new MatterCommandFailedException("Node 7 refused the command: DYNAMIC_CONSTRAINT_ERROR"));

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.VideoStreamId.Should().Be(3);
        streams.AudioStreamId.Should().BeNull();
    }

    [Fact]
    public async Task Sound_that_fails_to_reach_the_camera_leaves_the_picture()
    {
        var rig = new Rig(HoldingNothingWithAMicrophone,
            refuseSound: new MatterAdapterNotConnectedException("no session"));

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.VideoStreamId.Should().Be(3);
        streams.AudioStreamId.Should().BeNull();
    }

    [Fact]
    public async Task A_camera_slow_to_answer_for_sound_still_hands_over_the_picture()
    {
        var rig = new Rig(HoldingNothingWithAMicrophone, soundNeverAnswers: true,
            soundWait: TimeSpan.FromMilliseconds(50));

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        streams!.VideoStreamId.Should().Be(3);
        streams.AudioStreamId.Should().BeNull();
    }

    [Fact]
    public async Task A_camera_holding_sound_without_a_picture_keeps_that_sound()
    {
        var rig = new Rig(HoldingSoundWithoutAPicture);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.AudioStreamId.Should().Be(MatterCameraStreamAllocation.FirstAllocatedStream(
            HoldingSoundWithoutAPicture, MatterCameraStreamAllocation.AttrAllocatedAudioStreams));
        rig.SoundInvocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_holding_both_is_asked_for_nothing_and_both_are_named()
    {
        var rig = new Rig(HoldingBoth);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.VideoStreamId.Should().Be(MatterCameraStreamAllocation.FirstAllocatedStream(
            HoldingBoth, MatterCameraStreamAllocation.AttrAllocatedVideoStreams));
        streams.AudioStreamId.Should().Be(MatterCameraStreamAllocation.FirstAllocatedStream(
            HoldingBoth, MatterCameraStreamAllocation.AttrAllocatedAudioStreams));
        rig.Order.Should().BeEmpty();
    }

    [Fact]
    public async Task A_camera_that_does_not_report_its_sound_is_given_none()
    {
        var rig = new Rig(NotReportingItsSound);

        var streams = await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        streams!.VideoStreamId.Should().Be(3);
        rig.SoundInvocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Opus_is_asked_for_wherever_the_microphone_lists_it()
    {
        var rig = new Rig(ListingAacBeforeOpus);

        await rig.Allocator.EnsureStreamsAsync(Node, Endpoint, CancellationToken.None);

        Num(rig.SoundInvocations.Should().ContainSingle().Which, "1")
            .Should().Be(MatterCameraStreamAllocation.AudioCodecOpus, "a browser's WebRTC cannot play AAC");
    }

    private static int Num(string json, string field) =>
        JsonElement.Parse(json).GetProperty(field).GetInt32();

    private static (int Width, int Height) Resolution(string json, string field)
    {
        var value = JsonElement.Parse(json).GetProperty(field);
        return (value.GetProperty("0").GetInt32(), value.GetProperty("1").GetInt32());
    }

    private static (int Width, int Height) Resolution(string json, string widthField, string heightField)
    {
        var root = JsonElement.Parse(json);
        return (root.GetProperty(widthField).GetInt32(), root.GetProperty(heightField).GetInt32());
    }

    private static long Pixels((int Width, int Height) resolution) =>
        (long)resolution.Width * resolution.Height;

    private sealed class Rig
    {
        public Rig(
            string? snapshot,
            string? refuseFirst = null,
            string? refuseAll = null,
            string response = "{\"0\":3}",
            Exception? readThrows = null,
            Exception? refuseSound = null,
            bool soundNeverAnswers = false,
            TimeSpan? soundWait = null)
        {
            Allocator = new MatterCameraStreamAllocator(
                (_, _, _) => readThrows is null
                    ? Task.FromResult(snapshot)
                    : Task.FromException<string?>(readThrows),
                (_, _, command, payload, _) =>
                {
                    if (command == MatterCameraStreamAllocation.CommandAudioStreamAllocate)
                    {
                        SoundInvocations.Add(payload);
                        Order.Add("sound");
                        if (refuseSound is not null) throw refuseSound;
                        if (soundNeverAnswers) return new TaskCompletionSource<string?>().Task;
                        return Task.FromResult<string?>("{\"0\":1}");
                    }

                    Invocations.Add(payload);
                    Order.Add("invoke");
                    if (refuseAll is not null) throw new MatterCommandFailedException(refuseAll);
                    if (refuseFirst is not null && Invocations.Count == 1)
                    {
                        throw new MatterCommandFailedException(refuseFirst);
                    }
                    return Task.FromResult<string?>(response);
                },
                (_, _, _, value, _) =>
                {
                    Writes.Add(value);
                    Order.Add("write");
                    return Task.CompletedTask;
                },
                NullLogger.Instance,
                soundWait);
        }

        public MatterCameraStreamAllocator Allocator { get; }

        public List<string> Invocations { get; } = [];

        public List<string> SoundInvocations { get; } = [];

        public List<string> Writes { get; } = [];

        public List<string> Order { get; } = [];
    }
}
