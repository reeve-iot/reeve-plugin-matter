using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVideoPlayerTests
{
    private const uint Playback = MatterClusterMapper.ClusterMediaPlayback;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const string SourceId = "1:1";

    private const string PlaybackJson =
        """{"0":0,"2":120000,"3":{"0":1,"1":30500},"65529":[0,1,2,4,5],"65531":[0,2,3]}""";

    private static Dictionary<uint, string> Player(params (uint Cluster, string Json)[] clusters) =>
        clusters.ToDictionary(c => c.Cluster, c => c.Json);

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeCastingVideoPlayer)]
    [InlineData(MatterClusterMapper.DeviceTypeBasicVideoPlayer)]
    public void A_video_player_is_a_media_player_with_power_and_the_playback_the_device_serves(uint deviceType)
    {
        var device = MatterClusterMapper.Map(SourceId, "TV", Player((OnOff, """{"0":true}"""), (Playback, PlaybackJson)), [deviceType])
            .Should().BeOfType<DiscoveredMediaPlayerDevice>().Subject;

        device.IsOn!.IsControllable.Should().BeTrue();
        device.IsMuted.Should().BeNull("On/Off is the power of a video player, not a mute");
        device.State!.AllowedValues.Should().BeEquivalentTo(["playing", "paused", "idle", "buffering"]);
        device.Command!.AllowedValues.Should().BeEquivalentTo(["play", "pause", "stop", "next", "previous"]);
        (device.Position, device.Duration).Should().NotBeNull();
    }

    [Fact]
    public void Only_the_playback_commands_the_device_lists_are_offered()
    {
        var device = MatterClusterMapper.Map(SourceId, "TV",
                Player((Playback, """{"0":0,"65529":[0,1],"65531":[0]}""")), [MatterClusterMapper.DeviceTypeBasicVideoPlayer])
            .Should().BeOfType<DiscoveredMediaPlayerDevice>().Subject;

        device.Command!.AllowedValues.Should().BeEquivalentTo(["play", "pause"]);
        (device.IsOn, device.Position, device.Duration).Should().Be((null, null, null));
    }

    [Fact]
    public void A_video_player_with_neither_power_nor_playback_is_not_published_as_a_media_player()
    {
        MatterClusterMapper.Map(SourceId, "TV", Player(), [MatterClusterMapper.DeviceTypeBasicVideoPlayer])
            .Should().BeOfType<DiscoveredUnknownDevice>();
    }

    [Fact]
    public void The_state_reads_power_playback_position_and_duration()
    {
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "TV",
                Player((OnOff, """{"0":true}"""), (Playback, PlaybackJson)), true, null, MatterClusterMapper.DeviceTypeCastingVideoPlayer)
            .Should().BeOfType<MediaPlayerDevice>().Subject;

        (state.IsOn, state.State, state.Position, state.Duration, state.IsMuted).Should().Be((true, "playing", 30.5, 120d, null));
    }

    [Fact]
    public void Power_is_written_to_OnOff_and_a_verb_invokes_the_playback_command()
    {
        var snapshot = Player((OnOff, """{"0":true}"""), (Playback, PlaybackJson));
        var command = new DeviceCommand(DeviceType.MediaPlayer, [
            new DeviceCommandValue(MatterVideoPlayer.IsOnKey, CapabilityKind.Toggle, BoolValue: false),
            new DeviceCommandValue(MatterVideoPlayer.CommandKey, CapabilityKind.Enum, TokenValue: "pause")]);
        var type = MatterClusterMapper.DeviceTypeCastingVideoPlayer;

        MatterCommandTranslator.Translate(command, snapshot, deviceTypeId: type).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterWrite(OnOff, 0, "false"));
        MatterCommandTranslator.TranslateInvokes(command, snapshot, type).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(Playback, 0x01, MatterWriteCommandMapping.EmptyCommandPayload));
    }

    [Fact]
    public void A_verb_the_device_does_not_list_is_refused_before_the_wire_and_a_speaker_keeps_its_mute()
    {
        var snapshot = Player((Playback, """{"0":0,"65529":[0,1],"65531":[0]}"""));
        var stop = new DeviceCommand(DeviceType.MediaPlayer, [new DeviceCommandValue(MatterVideoPlayer.CommandKey, CapabilityKind.Enum, TokenValue: "stop")]);
        var invokes = MatterCommandTranslator.TranslateInvokes(stop, snapshot, MatterClusterMapper.DeviceTypeBasicVideoPlayer);

        MatterWireConformance.Refusals([], invokes, false, snapshot).Should().ContainSingle().Which.Should().Contain("0x02");

        var mute = new DeviceCommand(DeviceType.MediaPlayer, [new DeviceCommandValue("mediaplayer.isMuted", CapabilityKind.Toggle, BoolValue: true)]);
        MatterCommandTranslator.Translate(mute, Player((OnOff, """{"0":true}""")), deviceTypeId: MatterClusterMapper.DeviceTypeSpeaker)
            .Should().ContainSingle().Which.ValueJson.Should().Be("false");
    }
}
