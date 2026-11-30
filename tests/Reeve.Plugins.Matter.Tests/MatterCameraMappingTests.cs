using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraMappingTests
{
    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;
    private const uint Zone = MatterClusterMapper.ClusterZoneManagement;
    private const uint Chime = MatterClusterMapper.ClusterChime;
    private const uint Occupancy = MatterClusterMapper.ClusterOccupancySensing;

    private static DiscoveredCameraDevice MapCamera(
        params (uint id, string json)[] clusters)
    {
        var result = MatterClusterMapper.Map(
            "node:1", "Camera", clusters.ToDictionary(c => c.id, c => c.json),
            [MatterClusterMapper.DeviceTypeCamera]);
        return result.Should().BeOfType<DiscoveredCameraDevice>().Subject;
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeCamera)]
    [InlineData(MatterClusterMapper.DeviceTypeFloodlightCamera)]
    [InlineData(MatterClusterMapper.DeviceTypeSnapshotCamera)]
    public void EveryCameraDeviceTypeMapsToACamera(uint deviceTypeId)
    {
        var result = MatterClusterMapper.Map(
            "node:1", "Camera", new Dictionary<uint, string> { [Av] = "{}" }, [deviceTypeId]);

        result.Should().BeOfType<DiscoveredCameraDevice>();
    }

    [Fact]
    public void ANodeThatExposesNothingGetsNoSlots()
    {
        var camera = MapCamera((Av, "{}"));

        camera.HdrMode.Should().BeNull();
        camera.NightVision.Should().BeNull();
        camera.Pan.Should().BeNull();
        camera.ChimeEnabled.Should().BeNull();
    }

    [Fact]
    public void OnlyTheAttributesTheNodeExposesBecomeSlots()
    {
        var camera = MapCamera((Av, """{"13": true, "39": false}"""));

        camera.HdrMode.Should().NotBeNull();
        camera.StatusLight.Should().NotBeNull();
        camera.NightVision.Should().BeNull("the node never advertised NightVision");
        camera.Recording.Should().BeNull("the node never advertised LocalVideoRecordingEnabled");
    }

    [Fact]
    public void TheHardPrivacyShutterIsReadOnlyWhileTheSoftPrivacyModesAreNot()
    {
        var camera = MapCamera((Av, """{"21": false, "20": false, "19": false}"""));

        camera.PrivacyShutter!.IsControllable.Should().BeFalse(
            "HardPrivacyModeOn reports a physical shutter and is never writable");
        camera.LivestreamPrivacy!.IsControllable.Should().BeTrue();
        camera.RecordingPrivacy!.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void NightVisionOffersTheCanonicalTriState()
    {
        var camera = MapCamera((Av, """{"22": 0}"""));

        camera.NightVision!.AllowedValues.Should().BeEquivalentTo(["off", "on", "auto"]);
    }

    [Fact]
    public void TwoWayTalkIsReportedButNotCommanded()
    {
        var camera = MapCamera((Av, """{"9": 2}"""));

        camera.TwoWayTalk!.AllowedValues.Should().BeEquivalentTo(["none", "half_duplex", "full_duplex"]);
        camera.TwoWayTalk.IsControllable.Should().BeFalse("TwoWayTalkSupport describes the hardware");
    }

    [Fact]
    public void PanAndTiltCarryTheBoundsTheDevicePublished()
    {
        var camera = MapCamera((Ptz, """{"7": -170, "8": 170, "5": -20, "6": 90}"""));

        camera.Pan!.MinValue.Should().Be(-170);
        camera.Pan.MaxValue.Should().Be(170);
        camera.Tilt!.MinValue.Should().Be(-20);
        camera.Tilt.MaxValue.Should().Be(90);
    }

    [Fact]
    public void ACameraThatCannotPanGetsNoPanSlot()
    {
        var camera = MapCamera((Ptz, """{"4": 8}"""));

        camera.Pan.Should().BeNull();
        camera.Tilt.Should().BeNull();
        camera.Zoom.Should().NotBeNull();
    }

    [Fact]
    public void VolumesAreAdvertisedOnTheCanonicalScaleNotTheDeviceScale()
    {
        var camera = MapCamera((Av, """{"30": 10, "31": 40, "26": 5, "27": 20}"""));

        camera.MicrophoneVolume!.MinValue.Should().Be(0);
        camera.MicrophoneVolume.MaxValue.Should().Be(100);
        camera.MicrophoneVolume.Unit.Should().Be("%", "state and commands both speak canonical percent");
        camera.SpeakerVolume!.MaxValue.Should().Be(100);
        camera.SpeakerVolume.Unit.Should().Be("%");
    }

    [Fact]
    public void AVolumeTheDevicePublishesNoCeilingForIsNotAdvertised()
    {
        var camera = MapCamera((Av, """{"30": 10}"""));

        camera.MicrophoneVolume.Should().BeNull("a slot that can never be read or written is not a capability");
    }

    [Fact]
    public void ZoomIsAdvertisedOnTheCanonicalScaleNotTheDeviceScale()
    {
        var camera = MapCamera((Ptz, """{"4": 81}"""));

        camera.Zoom!.MinValue.Should().Be(0);
        camera.Zoom.MaxValue.Should().Be(100);
        camera.Zoom.Unit.Should().Be("%");
    }

    [Fact]
    public void ACameraWithNoZoomRangeToScaleAcrossIsNotAdvertisedAsZoomable()
    {
        var camera = MapCamera((Ptz, """{"4": 1}"""));

        camera.Zoom.Should().BeNull("a single zoom step spans no range to place a percentage on");
    }

    [Fact]
    public void ImageRotationSpansTheRangeTheClusterAllows()
    {
        var camera = MapCamera((Av, """{"34": 90}"""));

        camera.ImageRotation!.MinValue.Should().Be(0);
        camera.ImageRotation.MaxValue.Should().Be(359, "ImageRotation is constrained to max 359, not to right angles");
    }

    [Fact]
    public void PtzPresetsCarryTheNamesTheDevicePublished()
    {
        var camera = MapCamera((Ptz, """{"2": [{"0": 1, "1": "Door"}, {"0": 4, "1": "Garden"}]}"""));

        camera.PtzPreset!.AllowedValues.Should().BeEquivalentTo(["Door", "Garden"]);
        camera.PtzPreset.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void AnEmptyPresetListAdvertisesNothing()
    {
        MapCamera((Ptz, """{"2": []}""")).PtzPreset.Should().BeNull();
    }

    [Fact]
    public void APresetWithoutAUsableNameIsLeftOutRatherThanNamedByItsId()
    {
        var camera = MapCamera((Ptz, """{"2": [{"0": 1, "1": "Door"}, {"0": 2}, {"0": 3, "1": "  "}]}"""));

        camera.PtzPreset!.AllowedValues.Should().BeEquivalentTo(["Door"]);
    }

    [Fact]
    public void PresetsSharingANameAreAdvertisedOnce()
    {
        var camera = MapCamera((Ptz, """{"2": [{"0": 1, "1": "Door"}, {"0": 2, "1": "Door"}]}"""));

        camera.PtzPreset!.AllowedValues.Should().BeEquivalentTo(["Door"]);
    }

    [Fact]
    public void APresetListThatIsNotAListAdvertisesNothing()
    {
        MapCamera((Ptz, """{"2": 7}""")).PtzPreset.Should().BeNull();
    }

    [Fact]
    public void ChimeSoundsCarryTheNamesTheDevicePublished()
    {
        var camera = MapCamera((Chime, """{"0": [{"0": 0, "1": "Ding"}, {"0": 3, "1": "Westminster"}], "1": 3}"""));

        camera.ChimeSound!.AllowedValues.Should().BeEquivalentTo(["Ding", "Westminster"]);
        camera.ChimeSound.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void AChimeWithNoInstalledSoundsAdvertisesNoPicker()
    {
        MapCamera((Chime, """{"0": [], "1": 0}""")).ChimeSound.Should().BeNull();
    }

    [Fact]
    public void CapabilitiesNothingCanServeAreNotAdvertised()
    {
        var camera = MapCamera((Av, """{"40": 1}"""), (Ptz, """{"2": []}"""), (Chime, """{"1": 0}"""));

        camera.StatusLightBrightness.Should().BeNull();
        camera.PtzPreset.Should().BeNull();
        camera.ChimeSound.Should().BeNull();
    }

    [Fact]
    public void MotionSensitivityCeilingComesFromTheZoneCluster()
    {
        var camera = MapCamera((Zone, """{"5": 3, "4": 10}"""));

        camera.MotionSensitivity!.MaxValue.Should().Be(10);
    }

    [Fact]
    public void ChimeSlotsFollowTheChimeCluster()
    {
        var camera = MapCamera((Chime, """{"2": true, "1": 0}"""));

        camera.ChimeEnabled.Should().NotBeNull();
    }

    [Fact]
    public void NothingIsClaimedAboutStreaming()
    {
        var camera = MapCamera((Av, """{"13": true}"""));

        camera.StreamState.Should().BeNull("streaming is Reeve's own lifecycle, not a Matter attribute");
    }

    [Fact]
    public void MotionComesFromTheOccupancyClusterOnTheCameraEndpoint()
    {
        var camera = MapCamera((Av, """{"21": false}"""), (Occupancy, """{"0": 0}"""));

        camera.Motion.Should().NotBeNull("the camera's own detector is published as OccupancySensing");
        camera.Motion!.IsControllable.Should().BeFalse("a detection is reported, never commanded");
    }

    [Fact]
    public void ACameraWithNoOccupancyClusterGetsNoMotionSlot()
    {
        var camera = MapCamera((Av, """{"21": false}"""));

        camera.Motion.Should().BeNull();
    }

    [Fact]
    public void TheCameraClustersAreProbedAtDiscovery()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain([Av, Ptz, Zone, Chime]);
    }
}
