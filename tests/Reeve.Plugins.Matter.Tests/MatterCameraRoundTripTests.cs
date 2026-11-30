using System.Text.Json;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraRoundTripTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string SourceId = "5:1";

    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;

    private static CameraDevice RoundTrip(DeviceCommandValue value, params (uint cluster, string json)[] seed)
    {
        var snapshot = seed.ToDictionary(e => e.cluster, e => e.json);
        var writes = MatterCommandTranslator.Translate(new DeviceCommand(DeviceType.Camera, [value]), snapshot);
        writes.Should().NotBeEmpty("a command that reaches no attribute cannot be read back from one");

        foreach (var group in writes.GroupBy(w => w.ClusterId))
        {
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (snapshot.TryGetValue(group.Key, out var existing))
            {
                using var doc = JsonDocument.Parse(existing);
                foreach (var prop in doc.RootElement.EnumerateObject()) attrs[prop.Name] = prop.Value.GetRawText();
            }
            foreach (var w in group) attrs[w.AttributeId.ToString()] = w.ValueJson;
            snapshot[group.Key] = "{" + string.Join(",", attrs.Select(p => $"\"{p.Key}\":{p.Value}")) + "}";
        }

        var device = MatterStateTranslator.Translate(
            Id, SourceId, "Test", snapshot, online: true, lastUpdateUtc: null);
        return device.Should().BeOfType<CameraDevice>().Subject;
    }

    [Theory]
    [InlineData(TriStateAutoTokens.Off)]
    [InlineData(TriStateAutoTokens.On)]
    [InlineData(TriStateAutoTokens.Auto)]
    public void NightVision_ComesBackAsTheTriStateItWasSet(string token)
        => RoundTrip(DeviceCommandValue.Enum("camera.nightVision", token)).NightVision.Should().Be(token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LivestreamPrivacy_ComesBack(bool on)
        => RoundTrip(DeviceCommandValue.Toggle("camera.livestreamPrivacy", on)).LivestreamPrivacy.Should().Be(on);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecordingPrivacy_ComesBack(bool on)
        => RoundTrip(DeviceCommandValue.Toggle("camera.recordingPrivacy", on)).RecordingPrivacy.Should().Be(on);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MicrophoneMuted_ComesBack(bool on)
        => RoundTrip(DeviceCommandValue.Toggle("camera.microphoneMuted", on)).MicrophoneMuted.Should().Be(on);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpeakerMuted_ComesBack(bool on)
        => RoundTrip(DeviceCommandValue.Toggle("camera.speakerMuted", on)).SpeakerMuted.Should().Be(on);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MicrophoneAgc_ComesBack(bool on)
        => RoundTrip(DeviceCommandValue.Toggle("camera.microphoneAgc", on)).MicrophoneAgc.Should().Be(on);

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(100)]
    public void MicrophoneVolume_ComesBackAsThePercentItWasSet(int percent)
        => RoundTrip(
                DeviceCommandValue.Number("camera.microphoneVolume", percent),
                (Av, """{"31": 40, "32": 0}"""))
            .MicrophoneVolume.Should().Be(percent);

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(100)]
    public void SpeakerVolume_ComesBackAsThePercentItWasSet(int percent)
        => RoundTrip(
                DeviceCommandValue.Number("camera.speakerVolume", percent),
                (Av, """{"27": 20, "28": 0}"""))
            .SpeakerVolume.Should().Be(percent);

    [Fact]
    public void PanTiltAndZoom_ComeBackOnTheAxesTheyWereSentOn()
    {
        var command = new DeviceCommand(DeviceType.Camera, [
            DeviceCommandValue.Number("camera.pan", -60),
            DeviceCommandValue.Number("camera.tilt", 30),
            DeviceCommandValue.Number("camera.zoom", 50),
        ]);
        var seed = new Dictionary<uint, string>
        {
            [Av] = """{"21": false}""",
            [Ptz] = """{"4": 81, "5": -90, "6": 90, "7": -180, "8": 180}""",
        };
        var writes = MatterCommandTranslator.Translate(command, seed);

        writes.Should().ContainSingle("pan, tilt and zoom are one movement, not three");
        var write = writes[0];
        write.ClusterId.Should().Be(Ptz);

        using var doc = JsonDocument.Parse(seed[Ptz]);
        var attrs = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
        attrs[write.AttributeId.ToString()] = write.ValueJson;
        seed[Ptz] = "{" + string.Join(",", attrs.Select(p => $"\"{p.Key}\":{p.Value}")) + "}";

        var cam = MatterStateTranslator.Translate(Id, SourceId, "Test", seed, online: true, lastUpdateUtc: null)
            .Should().BeOfType<CameraDevice>().Subject;
        cam.Pan.Should().Be(-60);
        cam.Tilt.Should().Be(30);
        cam.Zoom.Should().Be(50);
    }
}
