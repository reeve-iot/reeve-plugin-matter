using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSpeakerTests
{
    private const uint SpeakerDeviceType = 0x0022;
    private const string SourceId = "42:1";

    private static CanonicalDevice? Translate(string onOffJson, string levelJson)
        => MatterStateTranslator.Translate(
            Guid.NewGuid(), SourceId, "Speaker",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = onOffJson,
                [MatterClusterMapper.ClusterLevelControl] = levelJson,
            },
            online: true, lastUpdateUtc: null, deviceTypeId: SpeakerDeviceType);

    private static DeviceCommand Command(string key, CapabilityKind kind, bool? flag = null, double? number = null)
        => new(DeviceType.MediaPlayer,
            [new DeviceCommandValue(key, kind, BoolValue: flag, NumberValue: number)]);

    [Fact]
    public void SpeakerEndpoint_WithOnOffAndLevelControl_IsADiscoveredMediaPlayerWithVolumeAndMute()
    {
        var result = MatterClusterMapper.Map("src", "Speaker",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = """{"0": true}""",
                [MatterClusterMapper.ClusterLevelControl] = """{"0": 127, "2": 1, "3": 254}""",
            },
            deviceTypeId: SpeakerDeviceType);

        var player = result.Should().BeOfType<DiscoveredMediaPlayerDevice>().Subject;
        player.Volume.Should().NotBeNull();
        player.Volume!.IsControllable.Should().BeTrue();
        player.Volume.MinValue.Should().Be(0);
        player.Volume.MaxValue.Should().Be(100);
        player.Volume.Step.Should().Be(1);
        player.IsMuted.Should().NotBeNull();
        player.IsMuted!.IsControllable.Should().BeTrue();
        player.State.Should().BeNull("a speaker has no playback state");
        player.Command.Should().BeNull();
        player.Source.Should().BeNull();
        player.UnmappedProperties.Should().BeNullOrEmpty("OnOff and LevelControl are both mapped");
    }

    [Fact]
    public async Task SpeakerEndpoint_OnANode_IsDiscoveredAsMediaPlayer()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 44UL;
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":34,"1":1}],"1":[6,8,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterLevelControl, """{"0": 127}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Speaker", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        var player = discovered.Should().BeOfType<DiscoveredMediaPlayerDevice>().Subject;
        player.Volume.Should().NotBeNull();
        player.IsMuted.Should().NotBeNull();
    }

    [Fact]
    public void SpeakerState_OnOffFalse_IsMuted()
    {
        var player = Translate("""{"0": false}""", """{"0": 127}""")
            .Should().BeOfType<MediaPlayerDevice>().Subject;

        player.IsMuted.Should().BeTrue();
    }

    [Fact]
    public void SpeakerState_OnOffTrue_IsNotMuted()
    {
        var player = Translate("""{"0": true}""", """{"0": 127}""")
            .Should().BeOfType<MediaPlayerDevice>().Subject;

        player.IsMuted.Should().BeFalse();
    }

    [Fact]
    public void SpeakerState_CurrentLevel127_IsFiftyPercentVolume_WithoutPlaybackState()
    {
        var player = Translate("""{"0": true}""", """{"0": 127}""")
            .Should().BeOfType<MediaPlayerDevice>().Subject;

        player.Volume.Should().Be(50);
        player.State.Should().BeNull();
    }

    [Fact]
    public async Task Mute_SendsOffCommand_WithEmptyPayload()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(SourceId,
            Command("mediaplayer.isMuted", CapabilityKind.Toggle, flag: true), CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(0x00);
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task Unmute_SendsOnCommand_WithEmptyPayload()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(SourceId,
            Command("mediaplayer.isMuted", CapabilityKind.Toggle, flag: false), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(0x01);
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task Volume50_SendsMoveToLevel_NotTheOnOffVariant_WithLevel127()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(SourceId,
            Command("mediaplayer.volume", CapabilityKind.Number, number: 50), CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        invoke.CommandId.Should().Be(0x00, "MoveToLevelWithOnOff (0x04) would unmute the speaker");
        invoke.CommandJson.Should().Be("""{"0":127,"1":0,"2":0,"3":0}""");
    }

    [Fact]
    public async Task VolumeOne_SendsAtLeastLevelOne()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(SourceId,
            Command("mediaplayer.volume", CapabilityKind.Number, number: 0.1), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("""{"0":1,"1":0,"2":0,"3":0}""");
    }

    [Fact]
    public async Task VolumeZero_SendsMoveToLevelAtMinLevel_AndNeverMutes()
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId,
            MatterClusterMapper.ClusterLevelControl, """{"0": 127, "2": 2, "3": 254}""");

        await harness.Plugin.SendDeviceCommandAsync(SourceId,
            Command("mediaplayer.volume", CapabilityKind.Number, number: 0), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        invoke.CommandId.Should().Be(0x00);
        invoke.CommandJson.Should().Be("""{"0":2,"1":0,"2":0,"3":0}""");
    }
}
