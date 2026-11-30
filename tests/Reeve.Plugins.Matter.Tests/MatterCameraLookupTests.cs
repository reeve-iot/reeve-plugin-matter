using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraLookupTests
{
    private const uint WebRtcTransportProvider = 0x0553;
    private const uint OnOff = 0x0006;

    private const string OneStream = """{"15":[{"0":7,"1":0},{"0":9}]}""";
    private const string NoStreams = """{"15":[]}""";
    private const string PictureAndSound = """{"15":[{"0":7}],"16":[{"0":3,"1":0},{"0":5}]}""";
    private const string PictureOnly = """{"15":[{"0":7}],"16":[]}""";
    private const string RecordingBesideLive = """{"15":[{"0":7}],"16":[{"0":9,"1":1},{"0":10,"1":3}]}""";

    [Fact]
    public async Task An_endpoint_carrying_the_provider_cluster_negotiates()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider, OnOff], OneStream));

        (await lookup.NegotiatesAsync("7:1", default)).Should().BeTrue();
    }

    [Fact]
    public async Task An_endpoint_without_it_does_not()
    {
        var lookup = new MatterCameraLookup(new Facts([OnOff], OneStream));

        (await lookup.NegotiatesAsync("7:1", default)).Should().BeFalse();
    }

    [Fact]
    public async Task Asking_whether_an_endpoint_negotiates_reads_nothing_off_the_device()
    {
        var facts = new Facts([WebRtcTransportProvider], OneStream);
        var lookup = new MatterCameraLookup(facts);

        await lookup.NegotiatesAsync("7:1", default);

        facts.StreamReads.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("7:")]
    [InlineData("seven:1")]
    [InlineData("7:1:0x0006:0")]
    public async Task An_id_that_is_not_a_node_and_an_endpoint_is_no_camera(string sourceId)
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], OneStream));

        (await lookup.NegotiatesAsync(sourceId, default)).Should().BeFalse();
        (await lookup.ResolveAsync(sourceId, default)).Should().BeNull();
    }

    [Fact]
    public async Task A_node_id_past_what_an_int_holds_still_resolves()
    {
        var facts = new Facts([WebRtcTransportProvider], OneStream);
        var lookup = new MatterCameraLookup(facts);

        var target = await lookup.ResolveAsync("18446744073709551615:1", default);

        target!.NodeId.Should().Be(ulong.MaxValue);
    }

    [Fact]
    public async Task Resolving_names_the_first_stream_the_camera_has_allocated()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], OneStream));

        var target = await lookup.ResolveAsync("7:1", default);

        target.Should().NotBeNull();
        target!.NodeId.Should().Be(7);
        target.EndpointId.Should().Be(1);
        target.VideoStreamId.Should().Be(7);
    }

    [Fact]
    public async Task A_camera_with_nothing_allocated_still_resolves_to_a_camera()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], NoStreams));

        var target = await lookup.ResolveAsync("7:1", default);

        target.Should().NotBeNull();
        target!.VideoStreamId.Should().BeNull();
    }

    [Fact]
    public async Task Resolving_names_the_first_audio_stream_the_camera_has_allocated()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], PictureAndSound));

        var target = await lookup.ResolveAsync("7:1", default);

        target!.VideoStreamId.Should().Be(7);
        target.AudioStreamId.Should().Be(3);
    }

    [Fact]
    public async Task A_camera_with_a_picture_and_no_allocated_sound_still_resolves()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], PictureOnly));

        var target = await lookup.ResolveAsync("7:1", default);

        target!.VideoStreamId.Should().Be(7);
        target.AudioStreamId.Should().BeNull();
    }

    [Fact]
    public async Task The_sound_named_is_the_one_allocated_for_live_view()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], RecordingBesideLive));

        var target = await lookup.ResolveAsync("7:1", default);

        target!.AudioStreamId.Should().Be(10);
    }

    [Fact]
    public async Task A_device_that_is_not_a_camera_resolves_to_nothing()
    {
        var lookup = new MatterCameraLookup(new Facts([OnOff], OneStream));

        (await lookup.ResolveAsync("7:1", default)).Should().BeNull();
    }

    [Fact]
    public async Task An_unreadable_attribute_leaves_the_camera_with_no_stream_rather_than_no_camera()
    {
        var lookup = new MatterCameraLookup(new Facts([WebRtcTransportProvider], "not json"));

        var target = await lookup.ResolveAsync("7:1", default);

        target.Should().NotBeNull();
        target!.VideoStreamId.Should().BeNull();
    }

    private sealed class Facts(uint[] serverList, string? streamsJson) : IMatterCameraFacts
    {
        public int StreamReads { get; private set; }

        public Task<IReadOnlyList<uint>?> ServerListAsync(ulong nodeId, ushort endpointId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<uint>?>(serverList);

        public Task<string?> AllocatedStreamsJsonAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
        {
            StreamReads++;
            return Task.FromResult(streamsJson);
        }
    }
}
