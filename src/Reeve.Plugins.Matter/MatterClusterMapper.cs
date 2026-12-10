using System.Globalization;
using System.Text.Json;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public static class MatterClusterMapper
{
    private const string FeatureMapAttrDecimalKey = "65532";
    private const string OnOffLabel = "On/Off";
    private const string OnOffFeatureId = "on_off";
    private const string CurrentLevelFeatureId = "current_level";
    private const string MicrogramsPerCubicMetre = "µg/m³";

    public const uint ClusterOnOff = 0x0006;
    public const uint ClusterLevelControl = 0x0008;
    public const uint ClusterColorControl = 0x0300;
    public const uint ClusterThermostat = 0x0201;
    public const uint ClusterThermostatUserInterfaceConfiguration = 0x0204;
    public const uint ClusterTemperatureMeasurement = 0x0402;
    public const uint ClusterRelativeHumidityMeasurement = 0x0405;
    public const uint ClusterOccupancySensing = 0x0406;
    public const uint ClusterIlluminanceMeasurement = 0x0400;
    public const uint ClusterWindowCovering = 0x0102;
    public const uint ClusterDoorLock = 0x0101;
    public const uint ClusterFanControl = 0x0202;
    public const uint ClusterElectricalPowerMeasurement = 0x0090;
    public const uint ClusterElectricalEnergyMeasurement = 0x0091;
    internal const string EemAttrCumulativeEnergyImported = "1";
    internal const string EemStructFieldEnergy            = "0";
    public const uint ClusterAirQuality = 0x005B;
    internal const string AirQualityAttr = "0";
    public const string AirQualityEnumUnmappedKey = "matter_air_quality_enum";
    public const string BatteryPercentUnmappedKey = "matter_battery_percent";
    public const string BatteryLowUnmappedKey     = "matter_battery_low";
    public const string BooleanStateUnmappedKey = "matter_boolean_state";
    internal const string BooleanStateUnmappedDescription =
        "Matter BooleanState cluster (0x0045) StateValue. Not mapped to a contact or leak reading — the "
        + "endpoint's device type does not say which of the two it is.";
    public const uint ClusterCarbonDioxideConcentration = 0x040D;
    public const uint ClusterPm25Concentration          = 0x042A;
    public const uint ClusterFormaldehydeConcentration  = 0x042B;
    public const uint ClusterPm1Concentration           = 0x042C;
    public const uint ClusterPm10Concentration          = 0x042D;
    public const uint ClusterTvocConcentration          = 0x042E;
    public const uint ClusterCarbonMonoxideConcentration   = 0x040C;
    public const uint ClusterNitrogenDioxideConcentration  = 0x0413;
    public const uint ClusterOzoneConcentration            = 0x0415;
    public const uint ClusterRadonConcentration            = 0x042F;
    public const uint ClusterPressureMeasurement = 0x0403;
    public const uint ClusterFlowMeasurement     = 0x0404;
    public const uint ClusterSoilMeasurement = 0x0430;
    public const uint ClusterSmokeCoAlarm = 0x005C;
    public const uint ClusterBooleanState = 0x0045;
    internal const string BooleanStateAttrStateValue = "0";
    public const uint ClusterValveConfigurationAndControl = 0x0081;
    public const uint ClusterPowerSource = 0x002F;
    internal const string PowerSourceAttrBatPercentRemaining = "12";
    internal const string PowerSourceAttrBatChargeLevel      = "14";
    internal const string PowerSourceAttrOrder               = "1";
    internal const string PowerSourceAttrEndpointList        = "31";

    public const uint ClusterSwitch = 0x003B;
    internal const string SwitchFeatureMapAttrDecimalKey = FeatureMapAttrDecimalKey;
    internal const uint SwitchFeatureLatchingSwitch      = 0x01;
    internal const uint SwitchFeatureMomentarySwitch     = 0x02;
    internal const uint SwitchFeatureMomentarySwitchRel  = 0x04;
    internal const uint SwitchFeatureMomentarySwitchLong = 0x08;
    internal const uint SwitchFeatureMomentarySwitchMulti = 0x10;
    public const uint DeviceTypeGenericSwitch = 0x000F;

    public const uint ClusterZoneManagement = 0x0550;
    public const uint ClusterCameraAvStreamManagement = 0x0551;
    public const uint ClusterCameraAvSettingsUserLevelManagement = 0x0552;
    public const uint ClusterChime = 0x0556;

    public const uint ClusterIdentify = 0x0003;

    public const uint ClusterAdministratorCommissioning = 0x003C;

    public const uint ClusterRvcRunMode          = 0x0054;
    public const uint ClusterRvcCleanMode        = 0x0055;
    public const uint ClusterRvcOperationalState = 0x0061;
    public const uint ClusterServiceArea         = 0x0150;

    internal const string CameraAttrTwoWayTalkSupport      = "9";
    internal const string CameraAttrCurrentFrameRate       = "12";
    internal const string CameraAttrHdrModeEnabled         = "13";
    internal const string CameraAttrSoftRecordingPrivacy   = "19";
    internal const string CameraAttrSoftLivestreamPrivacy  = "20";
    internal const string CameraAttrHardPrivacyModeOn      = "21";
    internal const string CameraAttrNightVision            = "22";
    internal const string CameraAttrNightVisionIllum       = "23";
    internal const string CameraAttrSpeakerMuted           = "25";
    internal const string CameraAttrSpeakerVolumeLevel     = "26";
    internal const string CameraAttrSpeakerMaxLevel        = "27";
    internal const string CameraAttrSpeakerMinLevel        = "28";
    internal const string CameraAttrMicrophoneMuted        = "29";
    internal const string CameraAttrMicrophoneVolumeLevel  = "30";
    internal const string CameraAttrMicrophoneMaxLevel     = "31";
    internal const string CameraAttrMicrophoneMinLevel     = "32";
    internal const string CameraAttrMicrophoneAgcEnabled   = "33";
    internal const string CameraAttrImageRotation          = "34";
    internal const string CameraAttrImageFlipHorizontal    = "35";
    internal const string CameraAttrImageFlipVertical      = "36";
    internal const string CameraAttrLocalVideoRecording    = "37";
    internal const string CameraAttrLocalSnapshotRecording = "38";
    internal const string CameraAttrStatusLightEnabled     = "39";

    internal const string CameraAttrOccupancy              = "0";

    internal const string PtzAttrMptzPosition  = "0";
    internal const string PtzAttrZoomMax       = "4";
    internal const string PtzAttrTiltMin       = "5";
    internal const string PtzAttrTiltMax       = "6";
    internal const string PtzAttrPanMin        = "7";
    internal const string PtzAttrPanMax        = "8";
    internal const string PtzAttrMovementState = "9";
    internal const string PtzAttrMptzPresets   = "2";
    internal const string PresetFieldId   = "0";
    internal const string PresetFieldName = "1";

    internal const string ZoneAttrSensitivityMax = "4";
    internal const string ZoneAttrSensitivity    = "5";
    internal const string ChimeAttrEnabled         = "2";
    internal const string ChimeAttrInstalledSounds = "0";
    internal const string ChimeAttrSelectedChime   = "1";

    public const uint ClusterBasicInformation = 0x0028;

    public const uint ClusterBridgedDeviceBasicInformation = 0x0039;
    internal const string BridgedAttrProductName = "3";
    internal const string BridgedAttrNodeLabel = "5";
    internal const string BridgedAttrReachable = "17";

    public const uint DeviceTypeAggregator = 0x000E;

    public const uint ClusterIcdManagement = 0x0046;

    public const uint ClusterAccessControl = 0x001F;

    public const uint ClusterOperationalCredentials = 0x003E;

    public const uint ClusterDescriptor = 0x001D;
    private const string DescriptorAttrDeviceTypeList = "0";
    private const string DescriptorAttrServerList = "1";
    private const string DescriptorAttrPartsList = "3";

    public const uint DeviceTypeContactSensor = 0x0015;
    public const uint DeviceTypeWaterLeakDetector = 0x0043;

    public const byte ColorModeHueSaturation = 0x00;
    public const byte ColorModeXY = 0x01;
    public const byte ColorModeColorTemperature = 0x02;

    public const string ColorModeTokenHueSaturation = "hs";
    public const string ColorModeTokenXY = "xy";
    public const string ColorModeTokenColorTemperature = "color_temp";

    public static string? ColorModeToken(int matterColorMode) => matterColorMode switch
    {
        ColorModeHueSaturation => ColorModeTokenHueSaturation,
        ColorModeXY => ColorModeTokenXY,
        ColorModeColorTemperature => ColorModeTokenColorTemperature,
        _ => null,
    };

    private static readonly Dictionary<int, string> WindowCoveringTypeToDeviceClass = new Dictionary<int, string>
    {
        [0] = CoverDeviceClassTokens.Shade,
        [1] = CoverDeviceClassTokens.Shade,
        [2] = CoverDeviceClassTokens.Shade,
        [3] = CoverDeviceClassTokens.Shade,
        [4] = CoverDeviceClassTokens.Curtain,
        [5] = CoverDeviceClassTokens.Shade,
        [6] = CoverDeviceClassTokens.Shade,
        [7] = CoverDeviceClassTokens.Blind,
        [8] = CoverDeviceClassTokens.Blind,
    };

    private const string FanAttrPercentSetting = "2";
    private const string ThermostatAttrOccupiedCoolingSetpoint = "17";
    private const string ThermostatAttrOccupiedHeatingSetpoint = "18";
    private const string ThermostatUiAttrKeypadLockout = "1";
    private const string FanAttrAirflowDirection = "11";
    private const string WindowCoveringAttrCurrentPositionTiltPercent100ths = "15";
    private const string WindowCoveringAttrType = "0";
    private const string DoorLockAttrDoorState = "3";
    private const string DoorLockAttrFeatureMap = FeatureMapAttrDecimalKey;
    private const uint DoorLockFeatureUnbolting = 0x1000;
    private const string ValveAttrCurrentLevel = "6";
    private const string SmokeCoAttrFeatureMap = FeatureMapAttrDecimalKey;
    private const string SmokeCoAttrSmokeState = "1";
    private const string SmokeCoAttrCoState    = "2";

    internal const uint ColorControlFeatureMapAttrKey = 0xFFFC;
    internal const string ColorControlFeatureMapAttrDecimalKey = FeatureMapAttrDecimalKey;
    internal const uint ColorControlFeatureMapHS = 0x01;
    internal const uint ColorControlFeatureMapXY = 0x08;
    internal const uint ColorControlFeatureMapCT = 0x10;

    public const uint DeviceTypeThermostat = 0x0301;

    public const uint DeviceTypeOnOffLight           = 0x0100;
    public const uint DeviceTypeDimmableLight        = 0x0101;
    public const uint DeviceTypeColorTemperatureLight = 0x010C;
    public const uint DeviceTypeExtendedColorLight   = 0x010D;
    public const uint DeviceTypeOnOffPlugInUnit      = 0x010A;
    public const uint DeviceTypeDimmablePlugInUnit   = 0x010B;
    public const uint DeviceTypeFan                  = 0x002B;
    public const uint DeviceTypeDoorLock             = 0x000A;
    public const uint DeviceTypeWindowCovering       = 0x0202;
    public const uint DeviceTypeCamera               = 0x0142;
    public const uint DeviceTypeFloodlightCamera     = 0x0144;
    public const uint DeviceTypeSnapshotCamera       = 0x0145;
    public const uint DeviceTypeRoboticVacuumCleaner = 0x0074;
    public const uint DeviceTypeSmokeCoAlarm         = 0x0076;
    public const uint DeviceTypeWaterValve           = 0x0042;
    public const uint DeviceTypePump                 = 0x0303;
    public const uint DeviceTypeMountedOnOffControl  = 0x010F;
    public const uint DeviceTypeMountedDimmableLoadControl = 0x0110;

    private static readonly Dictionary<uint, DeviceClass> DeviceTypeTable =
        new Dictionary<uint, DeviceClass>
        {
            [DeviceTypeOnOffLight]            = DeviceClass.Light,
            [DeviceTypeDimmableLight]         = DeviceClass.Light,
            [DeviceTypeColorTemperatureLight] = DeviceClass.Light,
            [DeviceTypeExtendedColorLight]    = DeviceClass.Light,
            [DeviceTypeOnOffPlugInUnit]       = DeviceClass.Switch,
            [DeviceTypeDimmablePlugInUnit]    = DeviceClass.Switch,
            [DeviceTypeGenericSwitch]         = DeviceClass.SceneController,
            [DeviceTypeCamera]                = DeviceClass.Camera,
            [DeviceTypeFloodlightCamera]      = DeviceClass.Camera,
            [DeviceTypeSnapshotCamera]        = DeviceClass.Camera,
            [DeviceTypeRoboticVacuumCleaner]  = DeviceClass.Vacuum,
            [DeviceTypePump]                  = DeviceClass.Switch,
            [DeviceTypeMountedOnOffControl]   = DeviceClass.Switch,
            [DeviceTypeMountedDimmableLoadControl] = DeviceClass.Switch,
            [DeviceTypeThermostat]            = DeviceClass.Climate,
            [DeviceTypeSmokeCoAlarm]          = DeviceClass.SmokeCoAlarm,
            [DeviceTypeWindowCovering]        = DeviceClass.Cover,
            [DeviceTypeDoorLock]              = DeviceClass.Lock,
            [DeviceTypeFan]                   = DeviceClass.Fan,
            [DeviceTypeWaterValve]            = DeviceClass.Valve,
        };

    internal enum DeviceClass { Light, Switch, SceneController, Camera, Vacuum, Climate, SmokeCoAlarm, Cover, Lock, Fan, Valve }

    internal static DeviceClass? DeclaredClass(uint deviceTypeId) =>
        DeviceTypeTable.TryGetValue(deviceTypeId, out var deviceClass) ? deviceClass : null;

    internal static DeviceClass? ClassOf(uint deviceTypeId, IReadOnlySet<uint> clusterIds) =>
        DeclaredClass(deviceTypeId) ?? LadderClass(clusterIds);

    private static DeviceClass? LadderClass(IReadOnlySet<uint> clusterIds)
    {
        if (clusterIds.Contains(ClusterCameraAvStreamManagement)) return DeviceClass.Camera;
        if (clusterIds.Contains(ClusterRvcRunMode)) return DeviceClass.Vacuum;
        var onOff = clusterIds.Contains(ClusterOnOff);
        var level = clusterIds.Contains(ClusterLevelControl);
        if (onOff && level && clusterIds.Contains(ClusterColorControl)) return DeviceClass.Light;
        if (clusterIds.Contains(ClusterThermostat)) return DeviceClass.Climate;
        if (clusterIds.Contains(ClusterSmokeCoAlarm)) return DeviceClass.SmokeCoAlarm;
        if (clusterIds.Contains(ClusterWindowCovering)) return DeviceClass.Cover;
        if (clusterIds.Contains(ClusterDoorLock)) return DeviceClass.Lock;
        if (clusterIds.Contains(ClusterFanControl)) return DeviceClass.Fan;
        if (clusterIds.Contains(ClusterValveConfigurationAndControl)) return DeviceClass.Valve;
        if (onOff && level) return DeviceClass.Light;
        if (onOff) return DeviceClass.Switch;
        if (clusterIds.Contains(ClusterSwitch)) return DeviceClass.SceneController;
        return null;
    }

    private static readonly HashSet<uint> UtilityDeviceTypes = new HashSet<uint>
    {
        DeviceTypeAggregator,
        0x0011,
        0x0012,
        0x0013,
        0x0014,
        0x0016,
        0x0019,
        0x0510,
    };

    public const uint DeviceTypePowerSource = 0x0011;
    public const uint DeviceTypeBridgedNode = 0x0013;

    public static bool IsPowerSourceDeviceTypeList(IReadOnlyList<uint> deviceTypeIds) =>
        deviceTypeIds.Contains(DeviceTypePowerSource)
        && deviceTypeIds.All(id => UtilityDeviceTypes.Contains(id) && id != DeviceTypeBridgedNode);

    public static bool TryResolveClassifyingDeviceType(IReadOnlyList<uint> deviceTypeIds, out uint deviceTypeId)
    {
        foreach (var candidate in deviceTypeIds)
        {
            if (DeviceTypeTable.ContainsKey(candidate))
            {
                deviceTypeId = candidate;
                return true;
            }
        }

        foreach (var candidate in deviceTypeIds)
        {
            if (!UtilityDeviceTypes.Contains(candidate))
            {
                deviceTypeId = candidate;
                return true;
            }
        }

        deviceTypeId = 0;
        return false;
    }

    internal static readonly IReadOnlySet<uint> SensorClusterIds = new HashSet<uint>
    {
        ClusterTemperatureMeasurement,
        ClusterRelativeHumidityMeasurement,
        ClusterOccupancySensing,
        ClusterIlluminanceMeasurement,
        ClusterElectricalPowerMeasurement,
        ClusterCarbonDioxideConcentration,
        ClusterPm25Concentration,
        ClusterFormaldehydeConcentration,
        ClusterPm1Concentration,
        ClusterPm10Concentration,
        ClusterTvocConcentration,
        ClusterElectricalEnergyMeasurement,
        ClusterAirQuality,
        ClusterPressureMeasurement,
        ClusterFlowMeasurement,
        ClusterSoilMeasurement,
        ClusterCarbonMonoxideConcentration,
        ClusterNitrogenDioxideConcentration,
        ClusterOzoneConcentration,
        ClusterRadonConcentration,
    };

    public static readonly IReadOnlyList<uint> MappedClusterIds =
    [
        ClusterDescriptor,
        ClusterZoneManagement,
        ClusterCameraAvStreamManagement,
        ClusterCameraAvSettingsUserLevelManagement,
        ClusterChime,
        ClusterOnOff,
        ClusterLevelControl,
        ClusterColorControl,
        ClusterThermostat,
        ClusterThermostatUserInterfaceConfiguration,
        ClusterTemperatureMeasurement,
        ClusterRelativeHumidityMeasurement,
        ClusterOccupancySensing,
        ClusterIlluminanceMeasurement,
        ClusterWindowCovering,
        ClusterDoorLock,
        ClusterFanControl,
        ClusterElectricalPowerMeasurement,
        ClusterCarbonDioxideConcentration,
        ClusterPm25Concentration,
        ClusterFormaldehydeConcentration,
        ClusterPm1Concentration,
        ClusterPm10Concentration,
        ClusterTvocConcentration,
        ClusterSmokeCoAlarm,
        ClusterBooleanState,
        ClusterValveConfigurationAndControl,
        ClusterPowerSource,
        ClusterElectricalEnergyMeasurement,
        ClusterAirQuality,
        ClusterPressureMeasurement,
        ClusterFlowMeasurement,
        ClusterSoilMeasurement,
        ClusterCarbonMonoxideConcentration,
        ClusterNitrogenDioxideConcentration,
        ClusterOzoneConcentration,
        ClusterRadonConcentration,
        ClusterSwitch,
        ClusterRvcRunMode,
        ClusterRvcCleanMode,
        ClusterRvcOperationalState,
        ClusterServiceArea,
    ];

    public static bool HasAnyAttribute(string? attrJson)
    {
        if (string.IsNullOrWhiteSpace(attrJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(attrJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static uint? ReadUintAttribute(string? attrJson, uint attributeId)
        => ReadUintAttributeByKey(attrJson, attributeId.ToString(CultureInfo.InvariantCulture));

    private static uint? ReadUintAttributeByKey(string? attrJson, string attributeKey)
    {
        if (string.IsNullOrWhiteSpace(attrJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(attrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(attributeKey, out var value)) return null;
            return value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var parsed) ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsCameraDeviceType(uint deviceTypeId) =>
        deviceTypeId is DeviceTypeCamera or DeviceTypeFloodlightCamera or DeviceTypeSnapshotCamera;

    public static bool IsMappedCluster(uint clusterId) => clusterId switch
    {
        ClusterDescriptor                  => true,
        ClusterOnOff => true,
        ClusterLevelControl => true,
        ClusterColorControl => true,
        ClusterThermostat => true,
        ClusterThermostatUserInterfaceConfiguration => true,
        ClusterTemperatureMeasurement => true,
        ClusterRelativeHumidityMeasurement => true,
        ClusterOccupancySensing => true,
        ClusterIlluminanceMeasurement => true,
        ClusterWindowCovering => true,
        ClusterDoorLock => true,
        ClusterFanControl => true,
        ClusterElectricalPowerMeasurement => true,
        ClusterCarbonDioxideConcentration => true,
        ClusterPm25Concentration          => true,
        ClusterFormaldehydeConcentration  => true,
        ClusterPm1Concentration           => true,
        ClusterPm10Concentration          => true,
        ClusterTvocConcentration          => true,
        ClusterSmokeCoAlarm               => true,
        ClusterBooleanState               => true,
        ClusterValveConfigurationAndControl => true,
        ClusterPowerSource                => true,
        ClusterElectricalEnergyMeasurement => true,
        ClusterAirQuality                 => true,
        ClusterPressureMeasurement          => true,
        ClusterFlowMeasurement              => true,
        ClusterSoilMeasurement              => true,
        ClusterCarbonMonoxideConcentration  => true,
        ClusterNitrogenDioxideConcentration => true,
        ClusterOzoneConcentration           => true,
        ClusterRadonConcentration           => true,
        ClusterSwitch                     => true,
        ClusterZoneManagement                       => true,
        ClusterCameraAvStreamManagement             => true,
        ClusterCameraAvSettingsUserLevelManagement  => true,
        ClusterChime                                => true,
        ClusterRvcRunMode                           => true,
        ClusterRvcCleanMode                         => true,
        ClusterRvcOperationalState                  => true,
        ClusterServiceArea                          => true,
        _ => false,
    };

    public static IReadOnlyList<uint> ParseDescriptorDeviceTypes(string? descriptorAttrJson)
    {
        if (string.IsNullOrWhiteSpace(descriptorAttrJson)) return Array.Empty<uint>();
        try
        {
            using var doc = JsonDocument.Parse(descriptorAttrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<uint>();
            if (!doc.RootElement.TryGetProperty(DescriptorAttrDeviceTypeList, out var list) ||
                list.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<uint>();
            }

            var result = new List<uint>();
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("0", out var dt) &&
                    dt.ValueKind == JsonValueKind.Number &&
                    dt.TryGetUInt32(out var v))
                {
                    result.Add(v);
                }
            }
            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<uint>();
        }
    }

    public static bool TryParseDescriptorDeviceType(string? descriptorAttrJson, out uint deviceTypeId)
    {
        deviceTypeId = 0;
        if (string.IsNullOrWhiteSpace(descriptorAttrJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(descriptorAttrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(DescriptorAttrDeviceTypeList, out var list) ||
                list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("0", out var dt) &&
                    dt.ValueKind == JsonValueKind.Number &&
                    dt.TryGetUInt32(out var v))
                {
                    deviceTypeId = v;
                    return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static IReadOnlyList<uint> ParseServerList(string? descriptorAttrJson) =>
        ParseUintArrayAttribute(descriptorAttrJson, DescriptorAttrServerList);

    public static string? ParseBridgedDeviceName(string? bridgedAttrJson)
    {
        if (string.IsNullOrWhiteSpace(bridgedAttrJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(bridgedAttrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return NonBlankString(doc.RootElement, BridgedAttrNodeLabel)
                ?? NonBlankString(doc.RootElement, BridgedAttrProductName);
        }
        catch (JsonException) { return null; }

        static string? NonBlankString(JsonElement cluster, string attributeId) =>
            cluster.TryGetProperty(attributeId, out var el) && el.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(el.GetString())
                ? el.GetString()!.Trim()
                : null;
    }

    public static bool? ParseBridgedReachable(string? bridgedAttrJson)
    {
        if (string.IsNullOrWhiteSpace(bridgedAttrJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(bridgedAttrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(BridgedAttrReachable, out var el)) return null;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            return null;
        }
        catch (JsonException) { return null; }
    }

    public static IReadOnlyList<ushort> ParsePartsListValue(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson)) return Array.Empty<ushort>();
        try
        {
            using var doc = JsonDocument.Parse(valueJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<ushort>();
            var result = new List<ushort>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetUInt32(out var v) && v <= ushort.MaxValue)
                    result.Add((ushort)v);
            }
            return result;
        }
        catch (JsonException) { return Array.Empty<ushort>(); }
    }

    public const uint DescriptorServerListAttributeId = 1;

    public static IReadOnlyList<uint> ParseServerListValue(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson)) return Array.Empty<uint>();
        try
        {
            using var doc = JsonDocument.Parse(valueJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<uint>();
            var result = new List<uint>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetUInt32(out var v)) result.Add(v);
            }
            return result;
        }
        catch (JsonException) { return Array.Empty<uint>(); }
    }

    public static IReadOnlyList<ushort> ParsePartsList(string? descriptorAttrJson)
    {
        var raw = ParseUintArrayAttribute(descriptorAttrJson, DescriptorAttrPartsList);
        if (raw.Count == 0) return Array.Empty<ushort>();

        var result = new List<ushort>(raw.Count);
        foreach (var v in raw)
        {
            if (v <= ushort.MaxValue) result.Add((ushort)v);
        }
        return result;
    }

    internal static bool PowerSourceHasBatPercent(string? powerSourceAttrJson)
        => ClusterExposesAttribute(powerSourceAttrJson, PowerSourceAttrBatPercentRemaining);

    internal static bool PowerSourceHasBatChargeLevel(string? powerSourceAttrJson)
        => ClusterExposesAttribute(powerSourceAttrJson, PowerSourceAttrBatChargeLevel);

    internal static bool PowerSourceHasBattery(string? powerSourceAttrJson)
        => PowerSourceHasBatPercent(powerSourceAttrJson) || PowerSourceHasBatChargeLevel(powerSourceAttrJson);

    internal static uint ParsePowerSourceOrder(string? powerSourceAttrJson)
        => ReadUintAttributeByKey(powerSourceAttrJson, PowerSourceAttrOrder) ?? uint.MaxValue;

    internal static IReadOnlyList<uint> ParsePowerSourceEndpointList(string? powerSourceAttrJson)
        => ParseUintArrayAttribute(powerSourceAttrJson, PowerSourceAttrEndpointList);

    private static IReadOnlyList<uint> ParseUintArrayAttribute(string? attrJson, string attrKey)
    {
        if (string.IsNullOrWhiteSpace(attrJson)) return Array.Empty<uint>();
        try
        {
            using var doc = JsonDocument.Parse(attrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<uint>();
            if (!doc.RootElement.TryGetProperty(attrKey, out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<uint>();
            }

            var result = new List<uint>();
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt32(out var v))
                {
                    result.Add(v);
                }
            }
            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<uint>();
        }
    }

    private static DiscoveredLightDevice MapAsColourLight(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped,
        bool hasPowerSource)
    {
        var colorControlJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterColorControl);
        var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
        var brightness = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Brightness", true, 0, 100, 1, "%");

        bool hasColor;
        bool hasCt;
        bool usedFeatureMap;

        if (TryReadFeatureMap(colorControlJson, ColorControlFeatureMapAttrDecimalKey, out var ccFeatureMap))
        {
            hasColor      = (ccFeatureMap & (ColorControlFeatureMapHS | ColorControlFeatureMapXY)) != 0;
            hasCt         = (ccFeatureMap & ColorControlFeatureMapCT) != 0;
            usedFeatureMap = true;
        }
        else
        {
            var colourMode = ReadColourMode(colorControlJson);
            hasColor      = colourMode != ColorModeColorTemperature;
            hasCt         = colourMode == ColorModeColorTemperature;
            usedFeatureMap = false;
        }

        DiscoveredEnumFeature? colorMode;
        if (usedFeatureMap)
        {
            var colorModeAllowed = new List<string>(3);
            if (hasColor) { colorModeAllowed.Add(ColorModeTokenHueSaturation); colorModeAllowed.Add(ColorModeTokenXY); }
            if (hasCt)    { colorModeAllowed.Add(ColorModeTokenColorTemperature); }
            colorMode = colorModeAllowed.Count > 0
                ? new DiscoveredEnumFeature("color_mode", "Color Mode", false, colorModeAllowed)
                : null;
        }
        else
        {
            var legacyColourMode = ReadColourMode(colorControlJson);
            colorMode = ColorModeToken(legacyColourMode) is not null
                ? new DiscoveredEnumFeature("color_mode", "Color Mode", false,
                    [ColorModeTokenHueSaturation, ColorModeTokenXY, ColorModeTokenColorTemperature])
                : null;
        }

        DiscoveredColorFeature? color = hasColor
            ? new DiscoveredColorFeature("color_x", "color_y", string.Empty, "Color", true)
            : null;
        DiscoveredNumericFeature? colorTemp = hasCt
            ? new DiscoveredNumericFeature("color_temperature_mireds", "Color Temperature", true, 1000, 12000, null, "K")
            : null;

        if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
        return new DiscoveredLightDevice(sourceId, friendlyName, null, state, brightness, colorTemp, color,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl, ClusterColorControl),
            ColorMode: colorMode);
    }

    public static TypedDiscoveredDevice Map(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        IReadOnlyList<uint> deviceTypeIds)
    {
        DeviceClass? resolvedClass = null;
        foreach (var dtId in deviceTypeIds)
        {
            if (DeviceTypeTable.TryGetValue(dtId, out var cls))
            {
                resolvedClass = cls;
                break;
            }
        }
        var primaryDeviceTypeId = TryResolveClassifyingDeviceType(deviceTypeIds, out var classifying)
            ? classifying
            : deviceTypeIds.Count > 0 ? deviceTypeIds[0] : 0u;

        if (resolvedClass is { } declared)
        {
            return MapAsDeviceClass(declared, sourceId, friendlyName, clusterAttributeJsonByClusterId);
        }

        return Map(sourceId, friendlyName, clusterAttributeJsonByClusterId, primaryDeviceTypeId);
    }

    public static TypedDiscoveredDevice Map(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        uint deviceTypeId = 0)
    {
        if (DeviceTypeTable.TryGetValue(deviceTypeId, out var declaredClass))
        {
            return MapAsDeviceClass(declaredClass, sourceId, friendlyName, clusterAttributeJsonByClusterId);
        }

        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);

        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        bool hasPowerSource = clusterIds.Contains(ClusterPowerSource);

        var ladderClass = LadderClass(clusterIds);
        if (ladderClass == DeviceClass.Camera)
            return MapAsCamera(sourceId, friendlyName, clusterAttributeJsonByClusterId);
        if (ladderClass == DeviceClass.Vacuum)
            return MapAsVacuum(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (ladderClass == DeviceClass.Light && clusterIds.Contains(ClusterColorControl))
            return MapAsColourLight(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource);

        if (ladderClass == DeviceClass.Climate)
            return MapAsClimate(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped);

        if (clusterIds.Contains(ClusterBooleanState) &&
            deviceTypeId is not (DeviceTypeContactSensor or DeviceTypeWaterLeakDetector))
            AppendBooleanStateUnmapped(unmapped, clusterAttributeJsonByClusterId);

        switch (ladderClass)
        {
            case DeviceClass.SmokeCoAlarm:
                return MapAsSmokeCoAlarm(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped);
            case DeviceClass.Cover:
                return MapAsCover(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Lock:
                return MapAsLock(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Fan:
                return MapAsFan(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Valve:
                return MapAsValve(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Light:
            {
                var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
                var brightness = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Brightness", true, 0, 100, 1, "%");
                if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
                return new DiscoveredLightDevice(sourceId, friendlyName, null, state, brightness,
                    UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
            }
            case DeviceClass.Switch:
            {
                var channel = new DiscoveredSwitchChannel(1, OnOffLabel, OnOffFeatureId, true);
                if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
                return new DiscoveredSwitchDevice(sourceId, friendlyName, null,
                    [channel],
                    UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff));
            }
            case DeviceClass.SceneController:
                return BuildSceneControllerDevice(sourceId, friendlyName,
                    FilterUnmapped(unmapped, ClusterSwitch),
                    clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterSwitch),
                    powerSourceJson);
        }

        DiscoveredNumericFeature?  temp        = null;
        DiscoveredNumericFeature?  humidity    = null;
        DiscoveredToggleFeature?   occupancy   = null;
        DiscoveredNumericFeature?  illuminance = null;
        DiscoveredNumericFeature?  power       = null;
        DiscoveredNumericFeature?  voltage     = null;
        DiscoveredNumericFeature?  current     = null;
        DiscoveredNumericFeature?  co2         = null;
        DiscoveredNumericFeature?  pm25        = null;
        DiscoveredNumericFeature?  ch2o        = null;
        DiscoveredNumericFeature?  pm1         = null;
        DiscoveredNumericFeature?  pm10        = null;
        DiscoveredNumericFeature?  voc         = null;
        DiscoveredNumericFeature?  energy      = null;
        DiscoveredNumericFeature?  pressure    = null;
        DiscoveredNumericFeature?  flow        = null;
        DiscoveredNumericFeature?  soil        = null;
        DiscoveredNumericFeature?  co          = null;
        DiscoveredNumericFeature?  no2         = null;
        DiscoveredNumericFeature?  ozone       = null;
        DiscoveredNumericFeature?  radon       = null;
        var sensorClusters = new List<uint>();

        if (clusterIds.Contains(ClusterTemperatureMeasurement))
        {
            temp = new DiscoveredNumericFeature("measured_value", "Temperature", false, null, null, 0.01, "°C");
            sensorClusters.Add(ClusterTemperatureMeasurement);
        }

        if (clusterIds.Contains(ClusterRelativeHumidityMeasurement))
        {
            humidity = new DiscoveredNumericFeature("measured_value", "Humidity", false, 0, 100, 0.01, "%");
            sensorClusters.Add(ClusterRelativeHumidityMeasurement);
        }

        if (clusterIds.Contains(ClusterOccupancySensing))
        {
            occupancy = new DiscoveredToggleFeature("occupancy", "Occupancy Detected", false);
            sensorClusters.Add(ClusterOccupancySensing);
        }

        if (clusterIds.Contains(ClusterIlluminanceMeasurement))
        {
            illuminance = new DiscoveredNumericFeature("measured_value", "Illuminance", false, null, null, null, "lx");
            sensorClusters.Add(ClusterIlluminanceMeasurement);
        }

        if (clusterIds.Contains(ClusterElectricalPowerMeasurement))
        {
            power   = new DiscoveredNumericFeature("active_power",   "Power",   false, null, null, null, "W");
            voltage = new DiscoveredNumericFeature("voltage",        "Voltage", false, null, null, null, "V");
            current = new DiscoveredNumericFeature("active_current", "Current", false, null, null, null, "A");
            sensorClusters.Add(ClusterElectricalPowerMeasurement);
        }

        if (clusterIds.Contains(ClusterCarbonDioxideConcentration))
        {
            co2 = new DiscoveredNumericFeature("measured_value_co2",          "CO₂",         false, null, null, null, "ppm");
            sensorClusters.Add(ClusterCarbonDioxideConcentration);
        }
        if (clusterIds.Contains(ClusterPm25Concentration))
        {
            pm25 = new DiscoveredNumericFeature("measured_value_pm25",         "PM2.5",        false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterPm25Concentration);
        }
        if (clusterIds.Contains(ClusterFormaldehydeConcentration))
        {
            ch2o = new DiscoveredNumericFeature("measured_value_formaldehyde", "Formaldehyde", false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterFormaldehydeConcentration);
        }
        if (clusterIds.Contains(ClusterPm1Concentration))
        {
            pm1 = new DiscoveredNumericFeature("measured_value_pm1",           "PM1",          false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterPm1Concentration);
        }
        if (clusterIds.Contains(ClusterPm10Concentration))
        {
            pm10 = new DiscoveredNumericFeature("measured_value_pm10",          "PM10",         false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterPm10Concentration);
        }
        if (clusterIds.Contains(ClusterTvocConcentration))
        {
            voc = new DiscoveredNumericFeature("measured_value_voc",           "VOC",          false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterTvocConcentration);
        }
        if (clusterIds.Contains(ClusterCarbonMonoxideConcentration) && !clusterIds.Contains(ClusterSmokeCoAlarm))
        {
            co = new DiscoveredNumericFeature("measured_value_co",             "CO",           false, null, null, null, "ppm");
            sensorClusters.Add(ClusterCarbonMonoxideConcentration);
        }
        if (clusterIds.Contains(ClusterNitrogenDioxideConcentration))
        {
            no2 = new DiscoveredNumericFeature("measured_value_no2",           "NO₂",          false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterNitrogenDioxideConcentration);
        }
        if (clusterIds.Contains(ClusterOzoneConcentration))
        {
            ozone = new DiscoveredNumericFeature("measured_value_ozone",       "Ozone",        false, null, null, null, MicrogramsPerCubicMetre);
            sensorClusters.Add(ClusterOzoneConcentration);
        }
        if (clusterIds.Contains(ClusterRadonConcentration))
        {
            radon = new DiscoveredNumericFeature("measured_value_radon",       "Radon",        false, null, null, null, "Bq/m³");
            sensorClusters.Add(ClusterRadonConcentration);
        }
        if (clusterIds.Contains(ClusterPressureMeasurement))
        {
            pressure = new DiscoveredNumericFeature("measured_value_pressure", "Pressure",     false, null, null, null, "hPa");
            sensorClusters.Add(ClusterPressureMeasurement);
        }
        if (clusterIds.Contains(ClusterFlowMeasurement))
        {
            flow = new DiscoveredNumericFeature("measured_value_flow",         "Flow",         false, null, null, 0.1, "m³/h");
            sensorClusters.Add(ClusterFlowMeasurement);
        }
        if (clusterIds.Contains(ClusterSoilMeasurement))
        {
            soil = new DiscoveredNumericFeature("soil_moisture",               "Soil Moisture", false, 0, 100, 1, "%");
            sensorClusters.Add(ClusterSoilMeasurement);
        }

        if (clusterIds.Contains(ClusterElectricalEnergyMeasurement))
        {
            var eemJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterElectricalEnergyMeasurement);
            if (ClusterExposesAttribute(eemJson, EemAttrCumulativeEnergyImported))
                energy = new DiscoveredNumericFeature("cumulative_energy_imported", "Energy Imported", false, null, null, null, "kWh");
            sensorClusters.Add(ClusterElectricalEnergyMeasurement);
        }

        if (clusterIds.Contains(ClusterAirQuality))
        {
            unmapped.Add(new DiscoveredUnmappedProperty(
                AirQualityEnumUnmappedKey,
                "Matter Air Quality (enum 1–6)",
                false,
                "matter_air_quality_enum",
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterAirQuality),
                null,
                null,
                "Matter AirQuality cluster (0x005B) AirQualityEnum ordinal: 1=Good … 6=ExtremelyPoor. "
                    + "Not mapped to AirQualityIndex (that slot is a 0–500 US-AQI scale)."));
            sensorClusters.Add(ClusterAirQuality);
        }

        DiscoveredToggleFeature? contactOpen = null;
        DiscoveredToggleFeature? leakDetected = null;
        if (clusterIds.Contains(ClusterBooleanState) && deviceTypeId == DeviceTypeContactSensor)
        {
            contactOpen = new DiscoveredToggleFeature("contact_open", "Contact Open", false);
            sensorClusters.Add(ClusterBooleanState);
        }
        if (clusterIds.Contains(ClusterBooleanState) && deviceTypeId == DeviceTypeWaterLeakDetector)
        {
            leakDetected = new DiscoveredToggleFeature("leak_detected", "Leak Detected", false);
            sensorClusters.Add(ClusterBooleanState);
        }

        if (sensorClusters.Count > 0)
        {
            return new DiscoveredSensorDevice(sourceId, friendlyName, null,
                ContactOpen:       contactOpen,
                LeakDetected:      leakDetected,
                Temperature:       temp,
                Humidity:          humidity,
                OccupancyDetected: occupancy,
                Illuminance:       illuminance,
                Power:             power,
                Voltage:           voltage,
                Current:           current,
                Co2:               co2,
                Pm25:              pm25,
                Formaldehyde:      ch2o,
                Pm1:               pm1,
                Pm10:              pm10,
                Voc:               voc,
                UnmappedProperties: FilterUnmapped(unmapped, [.. sensorClusters]),
                BatteryLevel:      BuildBatteryLevelFeature(powerSourceJson),
                BatteryLow:        BuildBatteryLowFeature(powerSourceJson),
                Energy:            energy,
                Pressure:          pressure,
                SoilMoisture:      soil,
                AirQualityIndex:   null)
            {
                Flow            = flow,
                CarbonMonoxide  = co,
                NitrogenDioxide = no2,
                Ozone           = ozone,
                Radon           = radon,
            };
        }

        return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));
    }

    private static TypedDiscoveredDevice MapAsDeviceClass(
        DeviceClass deviceClass,
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        if (deviceClass == DeviceClass.Light)
            return MapAsLight(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Switch)
            return MapAsSwitch(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Camera)
            return MapAsCamera(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Vacuum)
            return MapAsVacuum(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        return deviceClass switch
        {
            DeviceClass.Climate => MapAsClimate(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped),
            DeviceClass.SmokeCoAlarm => MapAsSmokeCoAlarm(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped),
            DeviceClass.Cover => MapAsCover(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Lock => MapAsLock(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Fan => MapAsFan(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Valve => MapAsValve(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            _ => BuildSceneControllerDevice(sourceId, friendlyName,
                FilterUnmapped(unmapped, ClusterSwitch),
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterSwitch),
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource)),
        };
    }

    private static TypedDiscoveredDevice MapAsSwitch(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        if (clusterIds.Contains(ClusterOnOff))
        {
            var channel = new DiscoveredSwitchChannel(1, OnOffLabel, OnOffFeatureId, true);
            if (clusterIds.Contains(ClusterPowerSource))
                AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
            return new DiscoveredSwitchDevice(sourceId, friendlyName, null,
                [channel],
                UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
        }
        return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));
    }

    private static DiscoveredVacuumDevice MapAsVacuum(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);

        var activity = new DiscoveredEnumFeature(
            "activity", "Activity", IsControllable: false, MatterCanonicalVocabulary.VacuumActivities);

        var verbs = new List<string>();
        if (clusterIds.Contains(ClusterRvcRunMode))
        {
            verbs.Add(VacuumCommandTokens.Start);
            verbs.Add(VacuumCommandTokens.Stop);
        }

        if (clusterIds.Contains(ClusterRvcOperationalState))
        {
            verbs.Add(VacuumCommandTokens.Pause);
            verbs.Add(VacuumCommandTokens.ReturnToBase);
        }

        verbs.Add(VacuumCommandTokens.Locate);

        var command = new DiscoveredEnumFeature("command", "Command", IsControllable: true, verbs);

        var cleanModes = MatterCleanModes.Read(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterRvcCleanMode));
        var fanSpeed = cleanModes.Count > 0
            ? new DiscoveredEnumFeature("clean_mode", "Clean Mode", IsControllable: true, [.. cleanModes.Select(m => m.Token)]) { Options = cleanModes }
            : null;

        var areas = MatterServiceAreas.Read(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterServiceArea));
        CapabilityOption[] areaOptions = [.. areas.Tokens.Select(t =>
            new CapabilityOption(t, SourceId: areas.IdFor(t)!.Value.ToString(CultureInfo.InvariantCulture)))];
        var selectedAreas = areas.Tokens.Count > 0
            ? new DiscoveredTokenSetFeature("selected_areas", "Rooms", IsControllable: true, areas.Tokens) { Options = areaOptions }
            : null;
        var currentArea = areas.Tokens.Count > 0
            ? new DiscoveredEnumFeature("current_area", "Current Room", IsControllable: false, areas.Tokens) { Options = areaOptions }
            : null;

        return new DiscoveredVacuumDevice(
            sourceId, friendlyName, null,
            Activity: activity,
            Command: command,
            FanSpeed: fanSpeed,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            UnmappedProperties: FilterUnmapped(
                unmapped, ClusterRvcRunMode, ClusterRvcCleanMode, ClusterRvcOperationalState, ClusterIdentify,
                ClusterServiceArea))
        {
            SelectedAreas = selectedAreas,
            CurrentArea = currentArea,
        };
    }

    private static TypedDiscoveredDevice MapAsLight(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        bool hasPowerSource = clusterIds.Contains(ClusterPowerSource);

        if (clusterIds.Contains(ClusterOnOff) &&
            clusterIds.Contains(ClusterLevelControl) &&
            clusterIds.Contains(ClusterColorControl))
        {
            return MapAsColourLight(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource);
        }

        if (clusterIds.Contains(ClusterOnOff) && clusterIds.Contains(ClusterLevelControl))
        {
            var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
            var brightness = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Brightness", true, 0, 100, 1, "%");
            if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
            return new DiscoveredLightDevice(sourceId, friendlyName, null, state, brightness,
                UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
        }

        if (clusterIds.Contains(ClusterOnOff))
        {
            var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
            if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
            return new DiscoveredLightDevice(sourceId, friendlyName, null, state, Brightness: null,
                UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff));
        }

        return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));
    }

    private static DiscoveredClimateDevice MapAsClimate(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        HashSet<uint> clusterIds,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var currentTemp = new DiscoveredNumericFeature("local_temperature", "Current Temperature", false, null, null, 0.01, "°C");
        var targetTemp = new DiscoveredNumericFeature("occupied_heating_setpoint", "Target Temperature", true, null, null, 0.1, "°C");

        if (!clusterIds.Contains(ClusterThermostat))
        {
            return new DiscoveredClimateDevice(sourceId, friendlyName, null,
                currentTemp, targetTemp,
                new DiscoveredEnumFeature("system_mode", "System Mode", true, NarrowClimateSystemModes(null, clusterIds)),
                HeatingSetpoint: null,
                CoolingSetpoint: null,
                UnmappedProperties: FilterUnmapped(unmapped, ClusterThermostat, ClusterThermostatUserInterfaceConfiguration, ClusterRelativeHumidityMeasurement),
                CurrentHumidity: null,
                BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
                BatteryLow: BuildBatteryLowFeature(powerSourceJson));
        }

        var thermostatJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterThermostat);
        var mode = new DiscoveredEnumFeature("system_mode", "System Mode", true,
            NarrowClimateSystemModes(thermostatJson, clusterIds));

        DiscoveredNumericFeature? heatingSetpoint = null;
        DiscoveredNumericFeature? coolingSetpoint = null;
        if (ClusterExposesAttribute(thermostatJson, ThermostatAttrOccupiedHeatingSetpoint) &&
            ClusterExposesAttribute(thermostatJson, ThermostatAttrOccupiedCoolingSetpoint))
        {
            heatingSetpoint = new DiscoveredNumericFeature("occupied_heating_setpoint", "Heating Setpoint", true, 7, 30, 0.5, "°C");
            coolingSetpoint = new DiscoveredNumericFeature("occupied_cooling_setpoint", "Cooling Setpoint", true, 16, 32, 0.5, "°C");
        }

        DiscoveredNumericFeature? currentHumidity = null;
        if (clusterIds.Contains(ClusterRelativeHumidityMeasurement))
        {
            currentHumidity = new DiscoveredNumericFeature("current_humidity", "Current Humidity", false, 0, 100, 0.01, "%");
        }

        DiscoveredEnumFeature? childLock = null;
        if (ClusterExposesAttribute(
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterThermostatUserInterfaceConfiguration),
                ThermostatUiAttrKeypadLockout))
        {
            childLock = new DiscoveredEnumFeature("keypad_lockout", "Child Lock", true, ChildLockTokens.All);
        }

        return new DiscoveredClimateDevice(sourceId, friendlyName, null,
            currentTemp, targetTemp, mode,
            ChildLock: childLock,
            HeatingSetpoint: heatingSetpoint,
            CoolingSetpoint: coolingSetpoint,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterThermostat, ClusterThermostatUserInterfaceConfiguration, ClusterRelativeHumidityMeasurement),
            CurrentHumidity: currentHumidity,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow: BuildBatteryLowFeature(powerSourceJson));
    }

    private static DiscoveredSmokeCoDetectorDevice MapAsSmokeCoAlarm(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        HashSet<uint> clusterIds,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var smokeCoJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterSmokeCoAlarm);
        bool smokeCapable;
        bool coCapable;

        if (ClusterExposesAttribute(smokeCoJson, SmokeCoAttrFeatureMap) &&
            TryReadFeatureMap(smokeCoJson, SmokeCoAttrFeatureMap, out var featureMapBits))
        {
            smokeCapable = (featureMapBits & 0x01) != 0;
            coCapable    = (featureMapBits & 0x02) != 0;
        }
        else
        {
            smokeCapable = ClusterExposesAttribute(smokeCoJson, SmokeCoAttrSmokeState);
            coCapable    = ClusterExposesAttribute(smokeCoJson, SmokeCoAttrCoState);
        }

        var smoke         = smokeCapable ? new DiscoveredToggleFeature("smoke_detected",          "Smoke Detected",          false) : null;
        var co            = coCapable    ? new DiscoveredToggleFeature("co_detected",              "CO Detected",             false) : null;

        var muted         = new DiscoveredToggleFeature("muted",         "Muted",          false);
        var endOfLife     = new DiscoveredToggleFeature("end_of_life",   "End of Life",    false);
        var faultDetected = new DiscoveredToggleFeature("fault_detected","Fault Detected", false);
        var testMode      = new DiscoveredToggleFeature("test_mode",     "Test Mode",      false);
        var sensitivity   = new DiscoveredEnumFeature("sensitivity", "Sensitivity", false,
            [DetectorSensitivityTokens.Low, DetectorSensitivityTokens.Standard, DetectorSensitivityTokens.High]);
        var alarmState    = new DiscoveredEnumFeature("alarm_state", "Alarm State", false,
            [AlarmStateTokens.Normal, AlarmStateTokens.Warning, AlarmStateTokens.Critical]);

        return new DiscoveredSmokeCoDetectorDevice(sourceId, friendlyName, null,
            Smoke:         smoke,
            CarbonMonoxide: co,
            CoPpm:         clusterIds.Contains(ClusterCarbonMonoxideConcentration)
                ? new DiscoveredNumericFeature("measured_value_co", "CO", false, null, null, null, "ppm")
                : null,
            TestMode:      testMode,
            BatteryLevel:  BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow:    BuildBatteryLowFeature(powerSourceJson),
            UnmappedProperties: FilterUnmapped(unmapped, ClusterSmokeCoAlarm, ClusterCarbonMonoxideConcentration),
            EndOfLife:     endOfLife,
            FaultDetected: faultDetected,
            Muted:         muted,
            Sensitivity:   sensitivity,
            AlarmState:    alarmState);
    }

    private static DiscoveredCoverDevice MapAsCover(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var coverJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterWindowCovering);
        var position = new DiscoveredNumericFeature("current_position_lift_percentage", "Position", true, 0, 100, 1, "%");
        var stateControl = new DiscoveredEnumFeature("movement_mode", "State", true, MatterCanonicalVocabulary.CoverMotionStates);

        DiscoveredNumericFeature? tiltPercent = null;
        if (ClusterExposesAttribute(coverJson, WindowCoveringAttrCurrentPositionTiltPercent100ths))
        {
            tiltPercent = new DiscoveredNumericFeature("current_position_tilt_percentage", "Tilt", true, 0, 100, 1, "%");
        }

        DiscoveredEnumFeature? deviceClass = null;
        if (ReadCoverDeviceClass(coverJson) is not null)
        {
            deviceClass = new DiscoveredEnumFeature("cover_type", "Cover Type", false, CoverDeviceClassTokens.All);
        }

        return new DiscoveredCoverDevice(sourceId, friendlyName, null, position, stateControl,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterWindowCovering),
            TiltPercent: tiltPercent,
            DeviceClass: deviceClass,
            BatteryLow: BuildBatteryLowFeature(powerSourceJson));
    }

    private static DiscoveredLockDevice MapAsLock(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var lockJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterDoorLock);
        var lockState = new DiscoveredEnumFeature("lock_state", "Lock State", true,
            DoorLockUnbolts(lockJson) == true
                ? MatterCanonicalVocabulary.LockStates
                : MatterCanonicalVocabulary.LockStatesWithoutUnlatching);

        DiscoveredEnumFeature? doorState = null;
        if (ClusterExposesAttribute(lockJson, DoorLockAttrDoorState))
        {
            doorState = new DiscoveredEnumFeature("door_state", "Door State", false, DoorStateTokens.All);
        }

        return new DiscoveredLockDevice(sourceId, friendlyName, null, lockState,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterDoorLock),
            DoorState: doorState,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow:   BuildBatteryLowFeature(powerSourceJson));
    }

    private static DiscoveredFanDevice MapAsFan(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var fanJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterFanControl);
        var state = new DiscoveredToggleFeature("fan_mode_on", "Fan On", true);
        var fanMode = new DiscoveredEnumFeature("fan_mode", "Fan Mode", true, MatterCanonicalVocabulary.FanModes);

        DiscoveredNumericFeature? speedPercent = null;
        if (ClusterExposesAttribute(fanJson, FanAttrPercentSetting))
        {
            speedPercent = new DiscoveredNumericFeature("percent_setting", "Speed", true, 0, 100, 1, "%");
        }

        DiscoveredEnumFeature? direction = null;
        if (ClusterExposesAttribute(fanJson, FanAttrAirflowDirection))
        {
            direction = new DiscoveredEnumFeature("airflow_direction", "Direction", true,
                [FanDirectionTokens.Forward, FanDirectionTokens.Reverse]);
        }

        return new DiscoveredFanDevice(sourceId, friendlyName, null, state, fanMode,
            SpeedPercent: speedPercent,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterFanControl),
            Direction: direction,
            BatteryLow: BuildBatteryLowFeature(powerSourceJson));
    }

    private static DiscoveredValveDevice MapAsValve(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var powerSourceJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource);
        var valveJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterValveConfigurationAndControl);
        var isOpen = new DiscoveredToggleFeature("current_state", "Open", true);
        var valveState = new DiscoveredEnumFeature("valve_state", "State", false, ValveStateTokens.All);

        DiscoveredNumericFeature? position = null;
        if (ClusterExposesAttribute(valveJson, ValveAttrCurrentLevel))
        {
            position = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Position", true, 0, 100, 1, "%");
        }

        return new DiscoveredValveDevice(sourceId, friendlyName, null, isOpen,
            State: valveState,
            Position: position,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterValveConfigurationAndControl),
            BatteryLow: BuildBatteryLowFeature(powerSourceJson));
    }

    private static DiscoveredSceneControllerDevice BuildSceneControllerDevice(
        string sourceId, string friendlyName,
        IReadOnlyCollection<DiscoveredUnmappedProperty>? unmappedProperties,
        string? switchAttributeJson,
        string? powerSourceJson = null)
    {
        var availableEventTypes = DeriveSwitchEventTypes(switchAttributeJson);
        return new DiscoveredSceneControllerDevice(sourceId, friendlyName, null,
            availableEventTypes, unmappedProperties,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow: BuildBatteryLowFeature(powerSourceJson),
            Channels: null);
    }

    internal static DiscoveredSceneControllerDevice BuildAggregateSceneControllerDevice(
        string sourceId, string friendlyName,
        IReadOnlyList<string> availableEventTypes,
        IReadOnlyList<DiscoveredSceneControllerChannel> channels,
        string? powerSourceJson) =>
        new DiscoveredSceneControllerDevice(sourceId, friendlyName, null,
            availableEventTypes, UnmappedProperties: null,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow: BuildBatteryLowFeature(powerSourceJson),
            Channels: channels);

    internal static bool? DoorLockUnbolts(string? doorLockJson) =>
        TryReadFeatureMap(doorLockJson, DoorLockAttrFeatureMap, out var featureMap)
            ? (featureMap & DoorLockFeatureUnbolting) != 0
            : null;

    internal static bool TryReadSwitchFeatureMap(string? switchAttributeJson, out uint featureMap) =>
        TryReadFeatureMap(switchAttributeJson, SwitchFeatureMapAttrDecimalKey, out featureMap);

    internal static bool SwitchFeatureMapHasMsm(uint featureMap) =>
        (featureMap & SwitchFeatureMomentarySwitchMulti) != 0;

    internal static IReadOnlyList<string> DeriveSwitchEventTypes(string? switchAttributeJson)
    {
        var all = new[]
        {
            Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick,
            Reeve.Contracts.DeviceEventTypeTokens.ButtonDoubleClick,
            Reeve.Contracts.DeviceEventTypeTokens.ButtonTripleClick,
            Reeve.Contracts.DeviceEventTypeTokens.ButtonHold,
            Reeve.Contracts.DeviceEventTypeTokens.ButtonRelease,
        };

        if (!TryReadFeatureMap(switchAttributeJson, SwitchFeatureMapAttrDecimalKey, out var featureMap))
            return all;

        var types = new List<string>();
        bool hasMsm = (featureMap & SwitchFeatureMomentarySwitchMulti) != 0;
        bool hasMsl = (featureMap & SwitchFeatureMomentarySwitchLong) != 0;
        bool hasMsr = (featureMap & SwitchFeatureMomentarySwitchRel) != 0;
        bool hasMs  = (featureMap & SwitchFeatureMomentarySwitch) != 0;
        bool hasLs  = (featureMap & SwitchFeatureLatchingSwitch) != 0;

        if (hasMsm)
        {
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick);
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonDoubleClick);
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonTripleClick);
        }
        if (hasMsl)
        {
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonHold);
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonRelease);
        }
        if ((hasMsr || hasMs) && !types.Contains(Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick))
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick);
        if (hasLs && !types.Contains(Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick))
            types.Add(Reeve.Contracts.DeviceEventTypeTokens.ButtonSingleClick);

        return types.Count > 0 ? types : all;
    }

    public static string RejectUnsupportedCluster(uint clusterId) =>
        $"Cluster 0x{clusterId:X4} is not in the Matter plugin's cluster mapping table. " +
        $"The cluster attributes are preserved in device metadata. " +
        $"Operations against this cluster cannot be performed.";

    private const string ThermostatAttrControlSequenceOfOperation = "27";
    private const string ThermostatFeatureMapAttrDecimalKey = FeatureMapAttrDecimalKey;

    internal static IReadOnlyList<string> NarrowClimateSystemModes(string? thermostatJson, HashSet<uint> clusterIds)
    {
        bool hasFan = clusterIds.Contains(ClusterFanControl);
        bool parsedFeatureMap = TryReadFeatureMap(thermostatJson, ThermostatFeatureMapAttrDecimalKey, out var featureMap);

        int controlSeq = -1;
        bool parsedControlSeq = false;
        if (!parsedFeatureMap)
        {
            parsedControlSeq = TryReadControlSequence(thermostatJson, out controlSeq);
        }

        if (!parsedFeatureMap && !parsedControlSeq)
        {
            return MatterCanonicalVocabulary.ClimateSystemModes;
        }

        var modes = new List<string>(5) { ClimateModeTokens.SystemOff };

        if (parsedFeatureMap)
        {
            if ((featureMap & 0x01) != 0) modes.Add(ClimateModeTokens.Heat);
            if ((featureMap & 0x02) != 0) modes.Add(ClimateModeTokens.Cool);
            if ((featureMap & 0x20) != 0) modes.Add(ClimateModeTokens.Auto);
        }
        else
        {
            switch (controlSeq)
            {
                case 0 or 1: modes.Add(ClimateModeTokens.Cool); break;
                case 2 or 3: modes.Add(ClimateModeTokens.Heat); break;
                case 4 or 5:
                    modes.Add(ClimateModeTokens.Heat);
                    modes.Add(ClimateModeTokens.Cool);
                    modes.Add(ClimateModeTokens.Auto);
                    break;
            }
        }

        if (hasFan) modes.Add(ClimateModeTokens.FanOnly);

        if (modes.Count == 1)
        {
            return MatterCanonicalVocabulary.ClimateSystemModes;
        }

        return modes;
    }

    private static bool TryReadControlSequence(string? thermostatJson, out int value)
    {
        value = -1;
        if (string.IsNullOrEmpty(thermostatJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(thermostatJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(ThermostatAttrControlSequenceOfOperation, out var el)) return false;
            if (el.TryGetInt32(out value) && value is >= 0 and <= 5) return true;
            if (el.TryGetDouble(out var d) && d >= 0 && d <= 5) { value = (int)d; return true; }
            value = -1;
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadFeatureMap(string? attributeJson, string decimalAttrKey, out uint value)
    {
        value = 0;
        if (string.IsNullOrEmpty(attributeJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(attributeJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(decimalAttrKey, out var el)) return false;
            if (el.TryGetUInt32(out value)) return true;
            if (el.TryGetDouble(out var d) && d >= 0 && d <= uint.MaxValue)
            {
                value = (uint)d;
                return true;
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static DiscoveredCameraDevice MapAsCamera(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);

        var av = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterCameraAvStreamManagement);
        var ptz = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterCameraAvSettingsUserLevelManagement);
        var zone = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterZoneManagement);
        var chime = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterChime);
        var occupancy = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterOccupancySensing);

        static DiscoveredToggleFeature? Toggle(string? json, string attr, string key, string label, bool controllable)
            => ClusterExposesAttribute(json, attr) ? new DiscoveredToggleFeature(key, label, controllable) : null;

        var privacyShutter = Toggle(av, CameraAttrHardPrivacyModeOn, "hard_privacy_mode_on", "Privacy Shutter", false);

        DiscoveredEnumFeature? nightVision = ClusterExposesAttribute(av, CameraAttrNightVision)
            ? new DiscoveredEnumFeature("night_vision", "Night Vision", true, CameraTriStateTokens)
            : null;
        DiscoveredEnumFeature? nightVisionIllum = ClusterExposesAttribute(av, CameraAttrNightVisionIllum)
            ? new DiscoveredEnumFeature("night_vision_illum", "Night Vision Illumination", true, CameraTriStateTokens)
            : null;
        DiscoveredEnumFeature? twoWayTalk = ClusterExposesAttribute(av, CameraAttrTwoWayTalkSupport)
            ? new DiscoveredEnumFeature("two_way_talk", "Two-Way Talk", false, CameraTwoWayTalkTokens)
            : null;

        var presetNames = ReadStructListNames(ptz, PtzAttrMptzPresets);
        DiscoveredEnumFeature? ptzPreset = presetNames.Count > 0
            ? new DiscoveredEnumFeature("ptz_preset", "PTZ Preset", true, presetNames)
            : null;

        var chimeNames = ReadStructListNames(chime, ChimeAttrInstalledSounds);
        DiscoveredEnumFeature? chimeSound = chimeNames.Count > 0
            ? new DiscoveredEnumFeature("chime_sound", "Chime Sound", true, chimeNames)
            : null;

        DiscoveredNumericFeature? frameRate = ClusterExposesAttribute(av, CameraAttrCurrentFrameRate)
            ? new DiscoveredNumericFeature("current_frame_rate", "Frame Rate", false, 0, null, 1, "fps")
            : null;
        DiscoveredNumericFeature? imageRotation = ClusterExposesAttribute(av, CameraAttrImageRotation)
            ? new DiscoveredNumericFeature("image_rotation", "Image Rotation", true, 0, 359, 1, "degree")
            : null;

        DiscoveredNumericFeature? micVolume = ClusterExposesAttribute(av, CameraAttrMicrophoneVolumeLevel) &&
                                              ClusterExposesAttribute(av, CameraAttrMicrophoneMaxLevel)
            ? new DiscoveredNumericFeature("microphone_volume", "Microphone Volume", true, 0, 100, 1, "%")
            : null;
        DiscoveredNumericFeature? speakerVolume = ClusterExposesAttribute(av, CameraAttrSpeakerVolumeLevel) &&
                                                 ClusterExposesAttribute(av, CameraAttrSpeakerMaxLevel)
            ? new DiscoveredNumericFeature("speaker_volume", "Speaker Volume", true, 0, 100, 1, "%")
            : null;

        DiscoveredNumericFeature? pan = ClusterExposesAttribute(ptz, PtzAttrPanMin) && ClusterExposesAttribute(ptz, PtzAttrPanMax)
            ? new DiscoveredNumericFeature("pan", "Pan", true,
                ReadNumericAttribute(ptz, PtzAttrPanMin), ReadNumericAttribute(ptz, PtzAttrPanMax), 1, "degree")
            : null;
        DiscoveredNumericFeature? tilt = ClusterExposesAttribute(ptz, PtzAttrTiltMin) && ClusterExposesAttribute(ptz, PtzAttrTiltMax)
            ? new DiscoveredNumericFeature("tilt", "Tilt", true,
                ReadNumericAttribute(ptz, PtzAttrTiltMin), ReadNumericAttribute(ptz, PtzAttrTiltMax), 1, "degree")
            : null;
        DiscoveredNumericFeature? zoom = ReadNumericAttribute(ptz, PtzAttrZoomMax) > 1
            ? new DiscoveredNumericFeature("zoom", "Zoom", true, 0, 100, 1, "%")
            : null;
        DiscoveredToggleFeature? ptzMoving = Toggle(ptz, PtzAttrMovementState, "ptz_moving", "PTZ Moving", false);

        DiscoveredNumericFeature? motionSensitivity = ClusterExposesAttribute(zone, ZoneAttrSensitivity)
            ? new DiscoveredNumericFeature("motion_sensitivity", "Motion Sensitivity", true,
                1, ReadNumericAttribute(zone, ZoneAttrSensitivityMax), 1, null)
            : null;

        return new DiscoveredCameraDevice(
            sourceId, friendlyName, null,
            StreamState: null,
            Motion: Toggle(occupancy, CameraAttrOccupancy, "motion", "Motion", false),
            MotionDetection: null,
            MotionSensitivity: motionSensitivity,
            PrivacyShutter: privacyShutter,
            LivestreamPrivacy: Toggle(av, CameraAttrSoftLivestreamPrivacy, "soft_livestream_privacy", "Livestream Privacy", true),
            RecordingPrivacy: Toggle(av, CameraAttrSoftRecordingPrivacy, "soft_recording_privacy", "Recording Privacy", true),
            Recording: Toggle(av, CameraAttrLocalVideoRecording, "local_video_recording", "Recording", true),
            SnapshotRecording: Toggle(av, CameraAttrLocalSnapshotRecording, "local_snapshot_recording", "Snapshot Recording", true),
            NightVision: nightVision,
            NightVisionIllumination: nightVisionIllum,
            HdrMode: Toggle(av, CameraAttrHdrModeEnabled, "hdr_mode_enabled", "HDR", true),
            ImageFlipHorizontal: Toggle(av, CameraAttrImageFlipHorizontal, "image_flip_horizontal", "Flip Horizontally", true),
            ImageFlipVertical: Toggle(av, CameraAttrImageFlipVertical, "image_flip_vertical", "Flip Vertically", true),
            ImageRotation: imageRotation,
            FrameRate: frameRate,
            Pan: pan,
            Tilt: tilt,
            Zoom: zoom,
            PtzMoving: ptzMoving,
            PtzPreset: ptzPreset,
            MicrophoneMuted: Toggle(av, CameraAttrMicrophoneMuted, "microphone_muted", "Microphone Muted", true),
            MicrophoneVolume: micVolume,
            MicrophoneAgc: Toggle(av, CameraAttrMicrophoneAgcEnabled, "microphone_agc", "Microphone AGC", true),
            SpeakerMuted: Toggle(av, CameraAttrSpeakerMuted, "speaker_muted", "Speaker Muted", true),
            SpeakerVolume: speakerVolume,
            TwoWayTalk: twoWayTalk,
            StatusLight: Toggle(av, CameraAttrStatusLightEnabled, "status_light", "Status Light", true),
            ChimeEnabled: Toggle(chime, ChimeAttrEnabled, "chime_enabled", "Chime", true),
            ChimeSound: chimeSound,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterCameraAvStreamManagement,
                ClusterCameraAvSettingsUserLevelManagement, ClusterZoneManagement, ClusterChime));
    }

    private static readonly IReadOnlyCollection<string> CameraTriStateTokens = ["off", "on", "auto"];
    private static readonly IReadOnlyCollection<string> CameraTwoWayTalkTokens = ["none", "half_duplex", "full_duplex"];

    private static List<string> ReadStructListNames(
        string? clusterJson, string decimalAttrKey, string nameFieldKey = PresetFieldName)
    {
        if (string.IsNullOrEmpty(clusterJson)) return [];
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            if (!doc.RootElement.TryGetProperty(decimalAttrKey, out var list)) return [];
            if (list.ValueKind != JsonValueKind.Array) return [];

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty(nameFieldKey, out var name)) continue;
                if (name.ValueKind != JsonValueKind.String) continue;
                var token = name.GetString();
                if (string.IsNullOrWhiteSpace(token) || !seen.Add(token)) continue;
                names.Add(token);
            }
            return names;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static double? ReadNumericAttribute(string? attributeJson, string decimalAttrKey)
    {
        if (string.IsNullOrEmpty(attributeJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(attributeJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(decimalAttrKey, out var value)) return null;
            return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) ? d : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ClusterExposesAttribute(string? attributeJson, string decimalAttrKey)
    {
        if (string.IsNullOrEmpty(attributeJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(attributeJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(decimalAttrKey, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string? ReadCoverDeviceClass(string? attributeJson)
    {
        if (string.IsNullOrEmpty(attributeJson)) return null;
        try
        {
            using var doc = MatterStateTranslator.ParseCounted(attributeJson);
            return ReadCoverDeviceClass(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? ReadCoverDeviceClass(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty(WindowCoveringAttrType, out var typeEl)) return null;
        if (!typeEl.TryGetInt32(out var typeOrdinal))
        {
            if (!(typeEl.TryGetDouble(out var d) && d >= int.MinValue && d <= int.MaxValue)) return null;
            typeOrdinal = (int)d;
        }
        return WindowCoveringTypeToDeviceClass.TryGetValue(typeOrdinal, out var token) ? token : null;
    }

    private static byte ReadColourMode(string? attributeJson)
    {
        if (string.IsNullOrEmpty(attributeJson)) return ColorModeXY;
        try
        {
            using var doc = JsonDocument.Parse(attributeJson);
            if (doc.RootElement.TryGetProperty("8", out var modeEl) && modeEl.TryGetByte(out var mode))
                return mode;
        }
        catch (JsonException)
        {
        }
        return ColorModeXY;
    }

    private static DiscoveredNumericFeature? BuildBatteryLevelFeature(string? powerSourceAttrJson)
    {
        if (!PowerSourceHasBatPercent(powerSourceAttrJson)) return null;
        return new DiscoveredNumericFeature("battery_percent_remaining", "Battery Level", false, 0.0, 100.0, 0.5, "%");
    }

    private static DiscoveredToggleFeature? BuildBatteryLowFeature(string? powerSourceAttrJson)
    {
        if (!PowerSourceHasBatChargeLevel(powerSourceAttrJson)) return null;
        return new DiscoveredToggleFeature("battery_low", "Battery Low", false);
    }

    private static void AppendBatteryUnmapped(
        List<DiscoveredUnmappedProperty> unmapped,
        IReadOnlyDictionary<uint, string> attributesByCluster)
    {
        var attrJson = attributesByCluster.GetValueOrDefault(ClusterPowerSource);

        if (ReadUintAttributeByKey(attrJson, PowerSourceAttrBatPercentRemaining) is { } halfPercent)
        {
            unmapped.Add(new DiscoveredUnmappedProperty(
                BatteryPercentUnmappedKey,
                "Battery",
                false,
                "Number",
                (halfPercent / 2.0).ToString(CultureInfo.InvariantCulture),
                null,
                "%",
                "Matter PowerSource cluster (0x002F) BatPercentRemaining, converted from half-percents."));
        }

        if (ReadUintAttributeByKey(attrJson, PowerSourceAttrBatChargeLevel) is { } chargeLevel)
        {
            unmapped.Add(new DiscoveredUnmappedProperty(
                BatteryLowUnmappedKey,
                "Battery Low",
                false,
                "Boolean",
                chargeLevel >= 1 ? "true" : "false",
                null,
                null,
                "Matter PowerSource cluster (0x002F) BatChargeLevel reports Warning or Critical."));
        }
    }

    private static void AppendBooleanStateUnmapped(
        List<DiscoveredUnmappedProperty> unmapped,
        IReadOnlyDictionary<uint, string> attributesByCluster)
    {
        var attrJson = attributesByCluster.GetValueOrDefault(ClusterBooleanState);
        if (ReadBoolAttribute(attrJson, BooleanStateAttrStateValue) is not { } stateValue) return;

        unmapped.Add(new DiscoveredUnmappedProperty(
            BooleanStateUnmappedKey,
            "Matter Boolean State",
            false,
            "Boolean",
            stateValue ? "true" : "false",
            null,
            null,
            BooleanStateUnmappedDescription));
    }

    private static bool? ReadBoolAttribute(string? attrJson, string attributeKey)
    {
        if (string.IsNullOrWhiteSpace(attrJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(attrJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(attributeKey, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => value.TryGetDouble(out var n) && n != 0,
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<DiscoveredUnmappedProperty> BuildUnmappedProperties(
        HashSet<uint> clusterIds,
        IReadOnlyDictionary<uint, string> attributesByCluster)
    {
        var result = new List<DiscoveredUnmappedProperty>();
        foreach (var clusterId in clusterIds)
        {
            if (!IsMappedCluster(clusterId))
            {
                var attrJson = attributesByCluster.GetValueOrDefault(clusterId);
                result.Add(new DiscoveredUnmappedProperty(
                    $"matter_cluster_0x{clusterId:X4}",
                    $"Matter Cluster 0x{clusterId:X4}",
                    false,
                    "matter_cluster",
                    attrJson,
                    null,
                    null,
                    null));
            }
        }
        return result;
    }

    private static List<DiscoveredUnmappedProperty>? FilterUnmapped(
        List<DiscoveredUnmappedProperty> unmapped,
        params uint[] mappedClusters)
    {
        _ = mappedClusters;

        var meaningful = unmapped
            .Where(p => p.ValueType != "matter_cluster")
            .ToList();
        return meaningful.Count > 0 ? meaningful : null;
    }
}
