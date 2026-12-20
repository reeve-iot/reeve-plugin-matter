using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClassificationAgreementTests
{
    private static readonly uint[] ClassifyingClusters =
    [
        MatterClusterMapper.ClusterOnOff,
        MatterClusterMapper.ClusterLevelControl,
        MatterClusterMapper.ClusterColorControl,
        MatterClusterMapper.ClusterThermostat,
        MatterClusterMapper.ClusterSmokeCoAlarm,
        MatterClusterMapper.ClusterWindowCovering,
        MatterClusterMapper.ClusterClosureControl,
        MatterClusterMapper.ClusterClosureDimension,
        MatterClusterMapper.ClusterDoorLock,
        MatterClusterMapper.ClusterFanControl,
        MatterClusterMapper.ClusterValveConfigurationAndControl,
        MatterClusterMapper.ClusterSwitch,
        MatterClusterMapper.ClusterCameraAvStreamManagement,
        MatterClusterMapper.ClusterRvcRunMode,
        MatterClusterMapper.ClusterChime,
        MatterClusterMapper.ClusterTemperatureMeasurement,
        MatterClusterMapper.ClusterBooleanState,
        MatterClusterMapper.ClusterHepaFilterMonitoring,
        MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring,
        MatterClusterMapper.ClusterAirQuality,
        MatterClusterMapper.ClusterOperationalState,
        MatterClusterMapper.ClusterLaundryWasherMode,
        MatterClusterMapper.ClusterWaterHeaterMode,
    ];

    private static readonly uint[] DeviceTypes =
    [
        0u,
        0xFFFFu,
        MatterClusterMapper.DeviceTypeOnOffLight,
        MatterClusterMapper.DeviceTypeDimmableLight,
        MatterClusterMapper.DeviceTypeColorTemperatureLight,
        MatterClusterMapper.DeviceTypeExtendedColorLight,
        MatterClusterMapper.DeviceTypeOnOffPlugInUnit,
        MatterClusterMapper.DeviceTypeDimmablePlugInUnit,
        MatterClusterMapper.DeviceTypeGenericSwitch,
        MatterClusterMapper.DeviceTypeCamera,
        MatterClusterMapper.DeviceTypeFloodlightCamera,
        MatterClusterMapper.DeviceTypeSnapshotCamera,
        0x0143u,
        MatterClusterMapper.DeviceTypeRoboticVacuumCleaner,
        MatterClusterMapper.DeviceTypePump,
        MatterClusterMapper.DeviceTypeMountedOnOffControl,
        MatterClusterMapper.DeviceTypeMountedDimmableLoadControl,
        MatterClusterMapper.DeviceTypeThermostat,
        MatterClusterMapper.DeviceTypeRoomAirConditioner,
        MatterClusterMapper.DeviceTypeSmokeCoAlarm,
        MatterClusterMapper.DeviceTypeWindowCovering,
        MatterClusterMapper.DeviceTypeClosure,
        MatterClusterMapper.DeviceTypeClosurePanel,
        MatterClusterMapper.DeviceTypeDoorLock,
        MatterClusterMapper.DeviceTypeFan,
        MatterClusterMapper.DeviceTypeAirPurifier,
        MatterClusterMapper.DeviceTypeLaundryWasher,
        MatterClusterMapper.DeviceTypeLaundryDryer,
        MatterClusterMapper.DeviceTypeDishwasher,
        MatterClusterMapper.DeviceTypeMicrowaveOven,
        MatterClusterMapper.DeviceTypeWaterHeater,
        MatterClusterMapper.DeviceTypeWaterValve,
        MatterClusterMapper.DeviceTypeContactSensor,
        MatterClusterMapper.DeviceTypeWaterLeakDetector,
        MatterClusterMapper.DeviceTypeWaterFreezeDetector,
        MatterClusterMapper.DeviceTypeRainSensor,
        MatterClusterMapper.DeviceTypeChime,
    ];

    [Fact]
    public void EveryEndpoint_IsPublishedAsTheKindItWasDiscoveredAs()
    {
        var disagreements = new List<string>();
        foreach (var clusters in SubsetsUpTo(3))
        {
            var snapshot = clusters.ToDictionary(id => id, _ => "{}");
            foreach (var deviceType in DeviceTypes)
            {
                var discovered = Kind(MatterClusterMapper.Map("1:1", "Endpoint", snapshot, [deviceType]));
                var published = Kind(MatterStateTranslator.Translate(
                    Guid.Empty, "1:1", "Endpoint", snapshot, online: true, lastUpdateUtc: null, deviceTypeId: deviceType));
                if (discovered != published)
                {
                    disagreements.Add(
                        $"type 0x{deviceType:X4}, clusters [{string.Join(",", clusters.Select(c => $"0x{c:X4}"))}]: " +
                        $"discovered {discovered}, published {published}");
                }
            }
        }

        disagreements.Should().BeEmpty("the host keys state off the discovered device, so both sides must classify alike");
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeOnOffLight, MatterClusterMapper.ClusterCameraAvStreamManagement)]
    [InlineData(MatterClusterMapper.DeviceTypeDimmableLight, MatterClusterMapper.ClusterCameraAvStreamManagement)]
    [InlineData(MatterClusterMapper.DeviceTypeColorTemperatureLight, MatterClusterMapper.ClusterCameraAvStreamManagement)]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight, MatterClusterMapper.ClusterCameraAvStreamManagement)]
    [InlineData(MatterClusterMapper.DeviceTypeOnOffLight, MatterClusterMapper.ClusterRvcRunMode)]
    [InlineData(MatterClusterMapper.DeviceTypeDimmableLight, MatterClusterMapper.ClusterRvcRunMode)]
    [InlineData(MatterClusterMapper.DeviceTypeColorTemperatureLight, MatterClusterMapper.ClusterRvcRunMode)]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight, MatterClusterMapper.ClusterRvcRunMode)]
    public void A_colour_light_that_also_carries_a_camera_or_vacuum_cluster_stays_a_light_on_both_sides(
        uint deviceType, uint extraCluster)
    {
        uint[] clusters =
        [
            MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterLevelControl,
            MatterClusterMapper.ClusterColorControl, extraCluster,
        ];
        var snapshot = clusters.ToDictionary(id => id, _ => "{}");

        var discovered = Kind(MatterClusterMapper.Map("1:1", "Endpoint", snapshot, [deviceType]));
        var published = Kind(MatterStateTranslator.Translate(
            Guid.Empty, "1:1", "Endpoint", snapshot, online: true, lastUpdateUtc: null, deviceTypeId: deviceType));

        discovered.Should().Be("Light", "the declared light device type decides before any cluster rule");
        published.Should().Be(discovered);
    }

    private static string Kind(TypedDiscoveredDevice device) =>
        device.GetType().Name.Replace("Discovered", string.Empty).Replace("Device", string.Empty);

    private static string Kind(CanonicalDevice? device) =>
        device is null ? "Unknown" : device.GetType().Name.Replace("Device", string.Empty);

    private static IEnumerable<uint[]> SubsetsUpTo(int size)
    {
        IEnumerable<uint[]> From(int start, int left)
        {
            yield return [];
            if (left == 0) yield break;
            for (var i = start; i < ClassifyingClusters.Length; i++)
                foreach (var rest in From(i + 1, left - 1))
                    yield return [ClassifyingClusters[i], .. rest];
        }

        return From(0, size);
    }
}
