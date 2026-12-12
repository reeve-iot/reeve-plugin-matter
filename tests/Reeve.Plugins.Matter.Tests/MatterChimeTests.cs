using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterChimeTests
{
    private const string SourceId = "77:5";
    private const string ChimeJson = """{"0": [{"0": 0, "1": "Ding Dong"}, {"0": 3, "1": "Westminster"}], "1": 3, "2": true}""";

    private static IReadOnlyDictionary<uint, string> Chime(string json = ChimeJson) =>
        new Dictionary<uint, string> { [MatterClusterMapper.ClusterChime] = json };

    [Fact]
    public void A_chime_endpoint_is_discovered_as_a_chime_that_plays_and_offers_its_installed_sounds()
    {
        var chime = MatterClusterMapper.Map(SourceId, "Chime", Chime(), [MatterClusterMapper.DeviceTypeChime])
            .Should().BeOfType<DiscoveredChimeDevice>().Subject;

        chime.Command.IsControllable.Should().BeTrue();
        chime.Command.AllowedValues.Should().Equal(ChimeCommandTokens.Play);
        chime.Sound!.AllowedValues.Should().Equal("Ding Dong", "Westminster");
        chime.Sound.IsControllable.Should().BeTrue();
        chime.Enabled!.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void A_chime_cluster_without_the_chime_device_type_is_still_a_chime()
    {
        MatterClusterMapper.Map(SourceId, "Chime", Chime(), deviceTypeId: 0)
            .Should().BeOfType<DiscoveredChimeDevice>();
    }

    [Fact]
    public void A_camera_that_carries_a_chime_cluster_stays_a_camera()
    {
        var snapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterCameraAvStreamManagement] = "{}",
            [MatterClusterMapper.ClusterChime] = ChimeJson,
        };

        MatterClusterMapper.Map(SourceId, "Doorbell", snapshot, deviceTypeId: 0)
            .Should().BeOfType<DiscoveredCameraDevice>();
    }

    [Fact]
    public void The_chime_state_names_the_selected_sound_and_whether_it_is_enabled()
    {
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "Chime", Chime(),
                online: true, lastUpdateUtc: null, deviceTypeId: MatterClusterMapper.DeviceTypeChime)
            .Should().BeOfType<ChimeDevice>().Subject;

        state.Sound.Should().Be("Westminster");
        state.Enabled.Should().BeTrue();
        state.Command.Should().BeNull();
    }

    [Fact]
    public void Play_invokes_PlayChimeSound_and_writes_nothing()
    {
        var command = new DeviceCommand(DeviceType.Chime,
            [new DeviceCommandValue("chime.command", CapabilityKind.Enum, TokenValue: ChimeCommandTokens.Play)]);

        MatterCommandTranslator.TranslateInvokes(command, Chime()).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(MatterClusterMapper.ClusterChime, 0x00, "{}"));
        MatterCommandTranslator.Translate(command, Chime()).Should().BeEmpty();
    }

    [Fact]
    public void Choosing_an_installed_sound_writes_its_chime_id_to_SelectedChime()
    {
        var command = new DeviceCommand(DeviceType.Chime,
            [new DeviceCommandValue("chime.sound", CapabilityKind.OpenEnum, TokenValue: "Ding Dong")]);

        MatterCommandTranslator.Translate(command, Chime()).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterWrite(MatterClusterMapper.ClusterChime, 0x0001, "0"));
    }

    [Fact]
    public void A_sound_the_chime_has_not_installed_reaches_nothing()
    {
        var command = new DeviceCommand(DeviceType.Chime,
            [new DeviceCommandValue("chime.sound", CapabilityKind.OpenEnum, TokenValue: "Big Ben")]);

        MatterCommandTranslator.Translate(command, Chime()).Should().BeEmpty();
        MatterCommandTranslator.TranslateInvokes(command, Chime()).Should().BeEmpty();
    }

    [Fact]
    public void Disabling_the_chime_writes_Enabled_false()
    {
        var command = new DeviceCommand(DeviceType.Chime,
            [new DeviceCommandValue("chime.enabled", CapabilityKind.Toggle, BoolValue: false)]);

        MatterCommandTranslator.Translate(command, Chime()).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterWrite(MatterClusterMapper.ClusterChime, 0x0002, "false"));
    }
}
