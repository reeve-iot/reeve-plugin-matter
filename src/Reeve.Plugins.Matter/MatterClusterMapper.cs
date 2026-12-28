using System.Globalization;
using System.Text.Json;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal enum MatterColourModels
{
    Unknown,
    None,
    HueSaturation,
    Xy,
    HueSaturationAndXy,
}

public static class MatterClusterMapper
{
    private const string FeatureMapAttrDecimalKey = "65532";
    internal const string OnOffLabel = "On/Off";
    internal const string OnOffFeatureId = "on_off";
    internal const string CurrentLevelFeatureId = "current_level";
    private const string MicrogramsPerCubicMetre = "µg/m³";

    public const uint ClusterOnOff = 0x0006;
    public const uint ClusterLevelControl = 0x0008;
    public const uint ClusterColorControl = 0x0300;
    public const uint ClusterThermostat = 0x0201;
    public const uint ClusterThermostatUserInterfaceConfiguration = 0x0204;
    public const uint ClusterTemperatureMeasurement = 0x0402;
    public const uint ClusterTemperatureControl = 0x0056;
    public const uint ClusterRelativeHumidityMeasurement = 0x0405;
    public const uint ClusterOccupancySensing = 0x0406;
    public const uint ClusterIlluminanceMeasurement = 0x0400;
    public const uint ClusterWindowCovering = 0x0102;
    public const uint ClusterClosureControl = 0x0104;
    public const uint ClusterClosureDimension = 0x0105;
    internal const uint ClosureFeaturePositioning = 0x01;
    internal const uint ClosureDimensionFeatureModulation = 0x80;
    internal const uint ClosureControlFeatureInstantaneous = 0x04;
    internal const string ClosureControlAttrOverallCurrentState = "3";
    internal const string ClosureControlAttrMainState = "1";
    internal const string ClosureDimensionAttrCurrentState = "0";
    internal const string ClosureStateFieldPosition = "0";
    internal const string ClosureStateFieldLatch = "1";
    public const uint ClusterDoorLock = 0x0101;
    public const uint ClusterFanControl = 0x0202;
    public const uint ClusterElectricalPowerMeasurement = 0x0090;
    public const uint ClusterElectricalEnergyMeasurement = 0x0091;
    internal const string EemAttrCumulativeEnergyImported = "1";
    internal const string EpmAttrVoltage = "4";
    internal const string EpmAttrActiveCurrent = "5";
    internal const string EemStructFieldEnergy            = "0";
    public const uint ClusterAirQuality = 0x005B;
    public const uint ClusterHepaFilterMonitoring = 0x0071;
    public const uint ClusterActivatedCarbonFilterMonitoring = 0x0072;
    internal const string FilterMonitoringAttrCondition = "0";
    internal const string FilterMonitoringAttrChangeIndication = "2";
    internal const uint FilterMonitoringCommandResetCondition = 0x00;
    internal const string AirQualityAttr = "0";
    public const string AirQualityEnumUnmappedKey = "matter_air_quality_enum";
    public const string BatteryPercentUnmappedKey = "matter_battery_percent";
    public const string BatteryLowUnmappedKey     = "matter_battery_low";
    public const string BooleanStateUnmappedKey = "matter_boolean_state";
    internal const string BooleanStateUnmappedDescription =
        "Matter BooleanState cluster (0x0045) StateValue. Not mapped to a contact, leak, freeze or rain reading — "
        + "the endpoint's device type does not say which of them it is.";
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
    public const uint ClusterOperationalState    = 0x0060;
    public const uint ClusterLaundryWasherMode   = 0x0051;
    public const uint ClusterDishwasherMode      = 0x0059;
    public const uint ClusterMicrowaveOvenMode   = 0x005E;
    public const uint ClusterWaterHeaterMode     = 0x009E;
    public const uint ClusterEnergyEvse          = 0x0099;
    public const uint ClusterEnergyEvseMode      = 0x009D;
    public const uint ClusterMediaPlayback       = 0x0506;
    public const uint ClusterWaterHeaterManagement = 0x0094;
    internal const string OperationalStateAttrPhaseList = "0";
    internal const string OperationalStateAttrCurrentPhase = "1";
    internal const string OperationalStateAttrCountdownTime = "2";
    internal const string OperationalStateAttrOperationalState = "4";
    internal const string OperationalStateAttrOperationalError = "5";
    internal const uint OperationalStateCommandPause = 0x00;
    internal const uint OperationalStateCommandStop = 0x01;
    internal const uint OperationalStateCommandStart = 0x02;
    internal const uint OperationalStateCommandResume = 0x03;
    internal const uint ModeCommandChangeToMode = 0x00;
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
    public const uint DeviceTypeWaterFreezeDetector = 0x0041;
    public const uint DeviceTypeRainSensor = 0x0044;
    public const uint DeviceTypeChime = 0x0146;

    internal static bool NamesBooleanState(uint deviceTypeId) =>
        deviceTypeId is DeviceTypeContactSensor or DeviceTypeWaterLeakDetector
            or DeviceTypeWaterFreezeDetector or DeviceTypeRainSensor;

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
    public const uint DeviceTypeRoomAirConditioner = 0x0072;

    public const uint DeviceTypeOnOffLight           = 0x0100;
    public const uint DeviceTypeDimmableLight        = 0x0101;
    public const uint DeviceTypeColorTemperatureLight = 0x010C;
    public const uint DeviceTypeExtendedColorLight   = 0x010D;
    public const uint DeviceTypeOnOffPlugInUnit      = 0x010A;
    public const uint DeviceTypeDimmablePlugInUnit   = 0x010B;
    public const uint DeviceTypeFan                  = 0x002B;
    public const uint DeviceTypeAirPurifier          = 0x002D;
    public const uint DeviceTypeRefrigerator         = 0x0070;
    public const uint DeviceTypeCooktop              = 0x0078;
    public const uint DeviceTypeOven                 = 0x007B;
    public const uint DeviceTypeLaundryWasher        = 0x0073;
    public const uint DeviceTypeLaundryDryer         = 0x007C;
    public const uint DeviceTypeDishwasher           = 0x0075;
    public const uint DeviceTypeMicrowaveOven        = 0x0079;
    public const uint DeviceTypeWaterHeater          = 0x050F;
    public const uint DeviceTypeEvse                 = 0x050C;
    public const uint DeviceTypeDoorLock             = 0x000A;
    public const uint DeviceTypeWindowCovering       = 0x0202;
    public const uint DeviceTypeClosure              = 0x0230;
    public const uint DeviceTypeClosurePanel         = 0x0231;
    public const uint DeviceTypeCamera               = 0x0142;
    public const uint DeviceTypeFloodlightCamera     = 0x0144;
    public const uint DeviceTypeAudioDoorbell        = 0x0141;
    public const uint DeviceTypeVideoDoorbell        = 0x0143;
    public const uint DeviceTypeSnapshotCamera       = 0x0145;
    public const uint DeviceTypeRoboticVacuumCleaner = 0x0074;
    public const uint DeviceTypeSmokeCoAlarm         = 0x0076;
    public const uint DeviceTypeWaterValve           = 0x0042;
    public const uint DeviceTypePump                 = 0x0303;
    public const uint DeviceTypeSpeaker              = 0x0022;
    public const uint DeviceTypeCastingVideoPlayer   = 0x0023;
    public const uint DeviceTypeBasicVideoPlayer     = 0x0028;
    public const uint DeviceTypeMountedOnOffControl  = 0x010F;
    public const uint DeviceTypeMountedDimmableLoadControl = 0x0110;

    private static readonly Dictionary<uint, DeviceClass> DeviceTypeTable =
        new Dictionary<uint, DeviceClass>
        {
            [DeviceTypeOnOffLight]            = DeviceClass.Light,
            [DeviceTypeDimmableLight]         = DeviceClass.Light,
            [DeviceTypeColorTemperatureLight] = DeviceClass.Light,
            [DeviceTypeExtendedColorLight]    = DeviceClass.Light,
            [DeviceTypeOnOffPlugInUnit]       = DeviceClass.Outlet,
            [DeviceTypeDimmablePlugInUnit]    = DeviceClass.Outlet,
            [DeviceTypeGenericSwitch]         = DeviceClass.SceneController,
            [DeviceTypeCamera]                = DeviceClass.Camera,
            [DeviceTypeFloodlightCamera]      = DeviceClass.Camera,
            [DeviceTypeAudioDoorbell]         = DeviceClass.Camera,
            [DeviceTypeVideoDoorbell]         = DeviceClass.Camera,
            [DeviceTypeSnapshotCamera]        = DeviceClass.Camera,
            [DeviceTypeRoboticVacuumCleaner]  = DeviceClass.Vacuum,
            [DeviceTypeSpeaker]               = DeviceClass.Speaker,
            [DeviceTypeCastingVideoPlayer]    = DeviceClass.VideoPlayer,
            [DeviceTypeBasicVideoPlayer]      = DeviceClass.VideoPlayer,
            [DeviceTypePump]                  = DeviceClass.Switch,
            [DeviceTypeMountedOnOffControl]   = DeviceClass.Switch,
            [DeviceTypeMountedDimmableLoadControl] = DeviceClass.Switch,
            [DeviceTypeThermostat]            = DeviceClass.Climate,
            [DeviceTypeRoomAirConditioner]    = DeviceClass.Climate,
            [DeviceTypeSmokeCoAlarm]          = DeviceClass.SmokeCoAlarm,
            [DeviceTypeWindowCovering]        = DeviceClass.Cover,
            [DeviceTypeClosure]               = DeviceClass.Cover,
            [DeviceTypeClosurePanel]          = DeviceClass.Cover,
            [DeviceTypeDoorLock]              = DeviceClass.Lock,
            [DeviceTypeFan]                   = DeviceClass.Fan,
            [DeviceTypeAirPurifier]           = DeviceClass.AirPurifier,
            [DeviceTypeLaundryWasher]         = DeviceClass.Appliance,
            [DeviceTypeLaundryDryer]          = DeviceClass.Appliance,
            [DeviceTypeDishwasher]            = DeviceClass.Appliance,
            [DeviceTypeMicrowaveOven]         = DeviceClass.Appliance,
            [DeviceTypeRefrigerator]          = DeviceClass.Appliance,
            [DeviceTypeCooktop]               = DeviceClass.Appliance,
            [DeviceTypeOven]                  = DeviceClass.Appliance,
            [DeviceTypeWaterHeater]           = DeviceClass.WaterHeater,
            [DeviceTypeEvse]                  = DeviceClass.EvCharger,
            [DeviceTypeWaterValve]            = DeviceClass.Valve,
            [DeviceTypeChime]                 = DeviceClass.Chime,
        };

    internal enum DeviceClass { Light, Switch, SceneController, Camera, Vacuum, Climate, SmokeCoAlarm, Cover, Lock, Fan, Valve, Speaker, Chime, AirPurifier, Outlet, Appliance, WaterHeater, VideoPlayer, EvCharger }

    internal static DeviceClass? DeclaredClass(uint deviceTypeId) =>
        DeviceTypeTable.TryGetValue(deviceTypeId, out var deviceClass) ? deviceClass : null;

    internal static DeviceClass? ClassOf(uint deviceTypeId, IReadOnlySet<uint> clusterIds) =>
        DeclaredClass(deviceTypeId) ?? LadderClass(clusterIds);

    private static DeviceClass? LadderClass(IReadOnlySet<uint> clusterIds)
    {
        if (clusterIds.Contains(ClusterCameraAvStreamManagement)) return DeviceClass.Camera;
        if (clusterIds.Contains(ClusterRvcRunMode)) return DeviceClass.Vacuum;
        if (clusterIds.Contains(ClusterChime)) return DeviceClass.Chime;
        var onOff = clusterIds.Contains(ClusterOnOff);
        var level = clusterIds.Contains(ClusterLevelControl);
        if (onOff && level && clusterIds.Contains(ClusterColorControl)) return DeviceClass.Light;
        if (clusterIds.Contains(ClusterThermostat)) return DeviceClass.Climate;
        if (clusterIds.Contains(ClusterSmokeCoAlarm)) return DeviceClass.SmokeCoAlarm;
        if (clusterIds.Contains(ClusterWindowCovering)) return DeviceClass.Cover;
        if (clusterIds.Contains(ClusterClosureControl) || clusterIds.Contains(ClusterClosureDimension)) return DeviceClass.Cover;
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
            if (DeviceTypeTable.TryGetValue(candidate, out var deviceClass))
            {
                deviceTypeId = deviceClass == DeviceClass.Light ? MostColourCapable(deviceTypeIds, candidate) : candidate;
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

    private static uint MostColourCapable(IReadOnlyList<uint> deviceTypeIds, uint firstListed)
    {
        if (deviceTypeIds.Contains(DeviceTypeExtendedColorLight)) return DeviceTypeExtendedColorLight;
        return deviceTypeIds.Contains(DeviceTypeColorTemperatureLight) ? DeviceTypeColorTemperatureLight : firstListed;
    }

    internal static bool IsWhiteOnlyLight(uint deviceTypeId) => deviceTypeId == DeviceTypeColorTemperatureLight;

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
        ClusterClosureControl,
        ClusterClosureDimension,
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
        ClusterHepaFilterMonitoring,
        ClusterActivatedCarbonFilterMonitoring,
        ClusterSwitch,
        ClusterRvcRunMode,
        ClusterRvcCleanMode,
        ClusterRvcOperationalState,
        ClusterServiceArea,
        ClusterOperationalState,
        ClusterLaundryWasherMode,
        ClusterDishwasherMode,
        ClusterMicrowaveOvenMode,
        ClusterWaterHeaterMode,
        ClusterWaterHeaterManagement,
        ClusterMediaPlayback,
        ClusterEnergyEvse,
        ClusterEnergyEvseMode,
        ClusterTemperatureControl,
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

    public enum CoverFlavour { WindowCovering, Closure, ClosurePanel, ClosureUnverified }

    public static bool IsClosureDeviceType(uint deviceTypeId) =>
        deviceTypeId is DeviceTypeClosure or DeviceTypeClosurePanel;

    public static CoverFlavour CoverFlavourOf(IEnumerable<uint> serverClusters, bool declaresClosureDeviceType = false)
    {
        var declared = serverClusters as ICollection<uint> ?? serverClusters.ToHashSet();
        if (declared.Contains(ClusterClosureControl)) return CoverFlavour.Closure;
        if (declared.Contains(ClusterClosureDimension)) return CoverFlavour.ClosurePanel;
        return declaresClosureDeviceType ? CoverFlavour.ClosureUnverified : CoverFlavour.WindowCovering;
    }

    internal static bool ClosurePanelPositionIsConvertible(string? closureDimensionJson)
    {
        var features = ReadFeatureMap(closureDimensionJson);
        return (features & ClosureFeaturePositioning) != 0 && (features & ClosureDimensionFeatureModulation) == 0;
    }

    internal static bool ClosureStateIsLatched(string? clusterJson, string stateAttributeKey)
    {
        if (string.IsNullOrWhiteSpace(clusterJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(stateAttributeKey, out var state)
                && state.ValueKind == JsonValueKind.Object
                && state.TryGetProperty(ClosureStateFieldLatch, out var latch)
                && latch.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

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
        ClusterClosureControl => true,
        ClusterClosureDimension => true,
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
        ClusterHepaFilterMonitoring         => true,
        ClusterActivatedCarbonFilterMonitoring => true,
        ClusterSwitch                     => true,
        ClusterZoneManagement                       => true,
        ClusterCameraAvStreamManagement             => true,
        ClusterCameraAvSettingsUserLevelManagement  => true,
        ClusterChime                                => true,
        ClusterRvcRunMode                           => true,
        ClusterRvcCleanMode                         => true,
        ClusterRvcOperationalState                  => true,
        ClusterServiceArea                          => true,
        ClusterOperationalState                     => true,
        ClusterLaundryWasherMode                    => true,
        ClusterDishwasherMode                       => true,
        ClusterMicrowaveOvenMode                    => true,
        ClusterWaterHeaterMode                      => true,
        ClusterWaterHeaterManagement                => true,
        ClusterMediaPlayback                        => true,
        ClusterEnergyEvse                           => true,
        ClusterEnergyEvseMode                       => true,
        ClusterTemperatureControl                   => true,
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
        bool hasPowerSource,
        uint deviceTypeId)
    {
        var colorControlJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterColorControl);
        var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
        var brightness = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Brightness", true, 0, 100, 1, "%");

        bool hasColor;
        bool hasCt;
        bool usedFeatureMap;

        if (IsWhiteOnlyLight(deviceTypeId))
        {
            hasColor      = false;
            hasCt         = true;
            usedFeatureMap = true;
        }
        else if (TryReadFeatureMap(colorControlJson, ColorControlFeatureMapAttrDecimalKey, out var ccFeatureMap))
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

    internal static MatterColourModels OfferedColourModels(string? colorControlJson)
    {
        if (!TryReadFeatureMap(colorControlJson, ColorControlFeatureMapAttrDecimalKey, out var featureMap))
            return MatterColourModels.Unknown;

        return (featureMap & (ColorControlFeatureMapHS | ColorControlFeatureMapXY)) switch
        {
            ColorControlFeatureMapHS => MatterColourModels.HueSaturation,
            ColorControlFeatureMapXY => MatterColourModels.Xy,
            0 => MatterColourModels.None,
            _ => MatterColourModels.HueSaturationAndXy,
        };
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
            return MapAsDeviceClass(declared, sourceId, friendlyName, clusterAttributeJsonByClusterId,
                IsClosureDeviceType(primaryDeviceTypeId), primaryDeviceTypeId);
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
            return MapAsDeviceClass(declaredClass, sourceId, friendlyName, clusterAttributeJsonByClusterId,
                IsClosureDeviceType(deviceTypeId), deviceTypeId);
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
        if (ladderClass == DeviceClass.Chime)
            return MapAsChime(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (ladderClass == DeviceClass.Light && clusterIds.Contains(ClusterColorControl))
            return MapAsColourLight(
                sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource, deviceTypeId);

        if (ladderClass == DeviceClass.Climate)
            return MapAsClimate(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped);

        if (clusterIds.Contains(ClusterBooleanState) && !NamesBooleanState(deviceTypeId))
            AppendBooleanStateUnmapped(unmapped, clusterAttributeJsonByClusterId);

        switch (ladderClass)
        {
            case DeviceClass.SmokeCoAlarm:
                return MapAsSmokeCoAlarm(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped);
            case DeviceClass.Cover:
                return MapAsCover(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, false);
            case DeviceClass.Lock:
                return MapAsLock(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Fan:
                return MapAsFan(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Valve:
                return MapAsValve(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped);
            case DeviceClass.Light:
                return MapAsPlainLight(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource);
            case DeviceClass.Switch:
                return MapAsPlainSwitch(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource);
            case DeviceClass.SceneController:
                return BuildSceneControllerDevice(sourceId, friendlyName,
                    FilterUnmapped(unmapped, ClusterSwitch),
                    clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterSwitch),
                    powerSourceJson);
        }

        return MapAsSensorOrUnknown(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped,
            deviceTypeId, powerSourceJson);
    }

    private static TypedDiscoveredDevice MapAsPlainLight(
        string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped, bool hasPowerSource)
    {
        var state = new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true);
        var brightness = new DiscoveredNumericFeature(CurrentLevelFeatureId, "Brightness", true, 0, 100, 1, "%");
        if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
        return new DiscoveredLightDevice(sourceId, friendlyName, null, state, brightness,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
    }

    private static TypedDiscoveredDevice MapAsPlainSwitch(
        string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped, bool hasPowerSource)
    {
        var channel = new DiscoveredSwitchChannel(1, OnOffLabel, OnOffFeatureId, true);
        if (hasPowerSource) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
        return new DiscoveredSwitchDevice(sourceId, friendlyName, null,
            [channel],
            UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff));
    }

    private sealed class SensorFeatureSet(HashSet<uint> clusterIds)
    {
        private readonly HashSet<uint> _clusters = [];

        public bool Any => _clusters.Count > 0;

        public bool Mark(uint clusterId)
        {
            if (!clusterIds.Contains(clusterId)) return false;
            _clusters.Add(clusterId);
            return true;
        }

        public DiscoveredNumericFeature? Numeric(
            uint clusterId, string key, string label, double? min, double? max, double? step, string unit)
            => Mark(clusterId) ? new DiscoveredNumericFeature(key, label, false, min, max, step, unit) : null;

        public DiscoveredToggleFeature? Toggle(uint clusterId, string key, string label)
            => Mark(clusterId) ? new DiscoveredToggleFeature(key, label, false) : null;
    }

    private sealed record AirReadingFeatures(
        DiscoveredNumericFeature? Temperature, DiscoveredNumericFeature? Humidity, DiscoveredNumericFeature? Co2,
        DiscoveredNumericFeature? Pm25, DiscoveredNumericFeature? Formaldehyde, DiscoveredNumericFeature? Pm1,
        DiscoveredNumericFeature? Pm10, DiscoveredNumericFeature? Voc)
    {
        public static AirReadingFeatures Of(SensorFeatureSet set) => new(
            set.Numeric(ClusterTemperatureMeasurement, "measured_value", "Temperature", null, null, 0.01, "°C"),
            set.Numeric(ClusterRelativeHumidityMeasurement, "measured_value", "Humidity", 0, 100, 0.01, "%"),
            set.Numeric(ClusterCarbonDioxideConcentration, "measured_value_co2", "CO₂", null, null, null, "ppm"),
            set.Numeric(ClusterPm25Concentration, "measured_value_pm25", "PM2.5", null, null, null, MicrogramsPerCubicMetre),
            set.Numeric(ClusterFormaldehydeConcentration, "measured_value_formaldehyde", "Formaldehyde", null, null, null, MicrogramsPerCubicMetre),
            set.Numeric(ClusterPm1Concentration, "measured_value_pm1", "PM1", null, null, null, MicrogramsPerCubicMetre),
            set.Numeric(ClusterPm10Concentration, "measured_value_pm10", "PM10", null, null, null, MicrogramsPerCubicMetre),
            set.Numeric(ClusterTvocConcentration, "measured_value_voc", "VOC", null, null, null, MicrogramsPerCubicMetre));
    }

    private static TypedDiscoveredDevice MapAsSensorOrUnknown(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        HashSet<uint> clusterIds,
        List<DiscoveredUnmappedProperty> unmapped,
        uint deviceTypeId,
        string? powerSourceJson)
    {
        var set = new SensorFeatureSet(clusterIds);

        var air = AirReadingFeatures.Of(set);
        var temp = air.Temperature;
        var humidity = air.Humidity;
        var occupancy = set.Toggle(ClusterOccupancySensing, "occupancy", "Occupancy Detected");
        var illuminance = set.Numeric(ClusterIlluminanceMeasurement, "measured_value", "Illuminance", null, null, null, "lx");
        var (power, voltage, current) = ElectricalPowerFeatures(set, clusterAttributeJsonByClusterId);
        var co2 = air.Co2;
        var pm25 = air.Pm25;
        var ch2o = air.Formaldehyde;
        var pm1 = air.Pm1;
        var pm10 = air.Pm10;
        var voc = air.Voc;
        var co = clusterIds.Contains(ClusterSmokeCoAlarm)
            ? null
            : set.Numeric(ClusterCarbonMonoxideConcentration, "measured_value_co", "CO", null, null, null, "ppm");
        var no2 = set.Numeric(ClusterNitrogenDioxideConcentration, "measured_value_no2", "NO₂", null, null, null, MicrogramsPerCubicMetre);
        var ozone = set.Numeric(ClusterOzoneConcentration, "measured_value_ozone", "Ozone", null, null, null, MicrogramsPerCubicMetre);
        var radon = set.Numeric(ClusterRadonConcentration, "measured_value_radon", "Radon", null, null, null, "Bq/m³");
        var pressure = set.Numeric(ClusterPressureMeasurement, "measured_value_pressure", "Pressure", null, null, null, "hPa");
        var flow = set.Numeric(ClusterFlowMeasurement, "measured_value_flow", "Flow", null, null, 0.1, "m³/h");
        var soil = set.Numeric(ClusterSoilMeasurement, "soil_moisture", "Soil Moisture", 0, 100, 1, "%");

        DiscoveredNumericFeature? energy = null;
        if (set.Mark(ClusterElectricalEnergyMeasurement) && ClusterExposesAttribute(
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterElectricalEnergyMeasurement), EemAttrCumulativeEnergyImported))
        {
            energy = new DiscoveredNumericFeature("cumulative_energy_imported", "Energy Imported", false, null, null, null, "Wh");
        }

        if (set.Mark(ClusterAirQuality))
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
        }

        var contactOpen = deviceTypeId == DeviceTypeContactSensor
            ? set.Toggle(ClusterBooleanState, "contact_open", "Contact Open")
            : null;
        var leakDetected = deviceTypeId == DeviceTypeWaterLeakDetector
            ? set.Toggle(ClusterBooleanState, "leak_detected", "Leak Detected")
            : null;
        var freezeDetected = deviceTypeId == DeviceTypeWaterFreezeDetector
            ? set.Toggle(ClusterBooleanState, "freeze_detected", "Freeze Detected")
            : null;
        var rainDetected = deviceTypeId == DeviceTypeRainSensor
            ? set.Toggle(ClusterBooleanState, "rain_detected", "Rain Detected")
            : null;

        if (!set.Any) return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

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
            UnmappedProperties: FilterUnmapped(unmapped),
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
            FreezeDetected  = freezeDetected,
            RainDetected    = rainDetected,
        };
    }

    private static TypedDiscoveredDevice MapAsDeviceClass(
        DeviceClass deviceClass,
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        bool declaresClosureDeviceType = false,
        uint deviceTypeId = 0)
    {
        if (deviceClass == DeviceClass.Light)
            return MapAsLight(sourceId, friendlyName, clusterAttributeJsonByClusterId, deviceTypeId);

        if (deviceClass == DeviceClass.Switch)
            return MapAsSwitch(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Outlet)
            return MapAsOutlet(sourceId, friendlyName, clusterAttributeJsonByClusterId, deviceTypeId);

        if (deviceClass == DeviceClass.Camera)
            return MapAsCamera(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Vacuum)
            return MapAsVacuum(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        if (deviceClass == DeviceClass.Chime)
            return MapAsChime(sourceId, friendlyName, clusterAttributeJsonByClusterId);

        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        return deviceClass switch
        {
            DeviceClass.Climate => MapAsClimate(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped),
            DeviceClass.SmokeCoAlarm => MapAsSmokeCoAlarm(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterIds, unmapped),
            DeviceClass.Cover => MapAsCover(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, declaresClosureDeviceType),
            DeviceClass.Lock => MapAsLock(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Fan => MapAsFan(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.AirPurifier => MapAsAirPurifier(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Appliance => MapAsAppliance(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, deviceTypeId),
            DeviceClass.WaterHeater => MapAsWaterHeater(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Valve => MapAsValve(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.Speaker => MapAsSpeaker(clusterIds, sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.EvCharger => MapAsEvCharger(sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
            DeviceClass.VideoPlayer => MapAsVideoPlayer(clusterIds, sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped),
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

    private static (DiscoveredNumericFeature? Power, DiscoveredNumericFeature? Voltage, DiscoveredNumericFeature? Current)
        ElectricalPowerFeatures(SensorFeatureSet set, IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var json = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterElectricalPowerMeasurement);
        var power = set.Numeric(ClusterElectricalPowerMeasurement, "active_power", "Power", null, null, null, "W");
        var voltage = ClusterExposesAttribute(json, EpmAttrVoltage)
            ? set.Numeric(ClusterElectricalPowerMeasurement, "voltage", "Voltage", null, null, null, "V")
            : null;
        var current = ClusterExposesAttribute(json, EpmAttrActiveCurrent)
            ? set.Numeric(ClusterElectricalPowerMeasurement, "active_current", "Current", null, null, null, "A")
            : null;
        return (power, voltage, current);
    }

    private static TypedDiscoveredDevice MapAsOutlet(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        uint deviceTypeId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        if (!clusterIds.Contains(ClusterOnOff))
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

        var channel = new DiscoveredSwitchChannel(1, OnOffLabel, OnOffFeatureId, true)
        {
            Members = MatterOutletBrightness.Declare(deviceTypeId, clusterAttributeJsonByClusterId) is { } brightness
                ? [brightness]
                : null,
        };
        if (clusterIds.Contains(ClusterPowerSource))
            AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);

        var set = new SensorFeatureSet(clusterIds);
        var (power, voltage, current) = ElectricalPowerFeatures(set, clusterAttributeJsonByClusterId);
        var energy = set.Mark(ClusterElectricalEnergyMeasurement) && ClusterExposesAttribute(
                clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterElectricalEnergyMeasurement), EemAttrCumulativeEnergyImported)
            ? new DiscoveredNumericFeature("cumulative_energy_imported", "Energy", false, null, null, null, "Wh")
            : null;

        return new DiscoveredOutletDevice(sourceId, friendlyName, null, [channel],
            PowerWatts: power, VoltageVolts: voltage, CurrentAmperes: current, EnergyKWh: energy,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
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

        var cleanModes = MatterDeviceModes.Read(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterRvcCleanMode));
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
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        uint deviceTypeId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        bool hasPowerSource = clusterIds.Contains(ClusterPowerSource);

        if (clusterIds.Contains(ClusterOnOff) &&
            clusterIds.Contains(ClusterLevelControl) &&
            clusterIds.Contains(ClusterColorControl))
        {
            return MapAsColourLight(
                sourceId, friendlyName, clusterAttributeJsonByClusterId, unmapped, hasPowerSource, deviceTypeId);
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

        var fanFeature = ClimateFanModeFeature(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterFanControl));

        if (!clusterIds.Contains(ClusterThermostat))
        {
            return new DiscoveredClimateDevice(sourceId, friendlyName, null,
                currentTemp, targetTemp,
                new DiscoveredEnumFeature("system_mode", "System Mode", true, NarrowClimateSystemModes(null, clusterIds)),
                FanMode: fanFeature,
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

        var thermostat = MatterJson.Root(thermostatJson);

        DiscoveredEnumFeature? runningState = MatterThermostatMembers.ServesRunningState(thermostat)
            ? new DiscoveredEnumFeature("thermostat_running_state", "Running State", false, MatterThermostatMembers.RunningStateTokens)
            : null;

        var offeredPresets = MatterThermostatMembers.OfferedPresets(thermostat);
        DiscoveredEnumFeature? preset = offeredPresets.Count > 0
            ? new DiscoveredEnumFeature("active_preset", "Preset",
                ClusterAcceptsCommand(thermostatJson, MatterThermostatMembers.CommandSetActivePreset),
                offeredPresets)
            : null;

        return new DiscoveredClimateDevice(sourceId, friendlyName, null,
            currentTemp, targetTemp, mode,
            RunningState: runningState,
            Preset: preset,
            FanMode: fanFeature,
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

    private static TypedDiscoveredDevice MapAsCover(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped,
        bool declaresClosureDeviceType)
    {
        var flavour = CoverFlavourOf(clusterAttributeJsonByClusterId.Keys, declaresClosureDeviceType);
        if (flavour == CoverFlavour.ClosureUnverified)
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

        if (flavour == CoverFlavour.Closure)
            return MapAsClosure(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterAttributeJsonByClusterId[ClusterClosureControl], unmapped);

        if (flavour == CoverFlavour.ClosurePanel)
            return MapAsClosurePanel(sourceId, friendlyName, clusterAttributeJsonByClusterId, clusterAttributeJsonByClusterId[ClusterClosureDimension], unmapped);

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

    private static DiscoveredCoverDevice MapAsClosure(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        string? closureControlJson,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var features = ReadFeatureMap(closureControlJson);
        var positioning = (features & ClosureFeaturePositioning) != 0;
        var instantaneous = (features & ClosureControlFeatureInstantaneous) != 0;

        var position = new DiscoveredNumericFeature("overall_current_state_position", "Position", false, 0, 100, null, "%");
        DiscoveredEnumFeature? stateControl = positioning
            ? new DiscoveredEnumFeature("overall_target_state_position", "State", true,
                instantaneous ? MatterCanonicalVocabulary.CoverOpenClose : MatterCanonicalVocabulary.CoverMotionStates)
            : null;
        DiscoveredToggleFeature? moving = instantaneous
            ? null
            : new DiscoveredToggleFeature("main_state", "Moving", false);

        return new DiscoveredCoverDevice(sourceId, friendlyName, null, position, stateControl,
            Moving: moving,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterClosureControl),
            BatteryLow: BuildBatteryLowFeature(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource)));
    }

    private static DiscoveredCoverDevice MapAsClosurePanel(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        string? closureDimensionJson,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var positioning = ClosurePanelPositionIsConvertible(closureDimensionJson);

        var position = new DiscoveredNumericFeature("current_state_position", "Position", positioning, 0, 100, 1, "%");
        DiscoveredEnumFeature? stateControl = positioning
            ? new DiscoveredEnumFeature("target_state_position", "State", true, MatterCanonicalVocabulary.CoverOpenClose)
            : null;

        return new DiscoveredCoverDevice(sourceId, friendlyName, null, position, stateControl,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterClosureDimension),
            BatteryLow: BuildBatteryLowFeature(clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterPowerSource)));
    }

    internal static uint ReadFeatureMap(string? clusterAttributeJson)
        => ReadUintAttributeByKey(clusterAttributeJson, FeatureMapAttrDecimalKey) ?? 0;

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

        var fan = MatterJson.Root(fanJson);
        return new DiscoveredFanDevice(sourceId, friendlyName, null, state, fanMode,
            Oscillating: OscillatingFeature(fan),
            PresetMode: WindPresetFeature(fan),
            SpeedPercent: speedPercent,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterFanControl),
            Direction: direction,
            BatteryLow: BuildBatteryLowFeature(powerSourceJson));
    }

    private static TypedDiscoveredDevice MapAsAirPurifier(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        if (!clusterIds.Contains(ClusterOnOff) && !clusterIds.Contains(ClusterFanControl))
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

        var fanJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterFanControl);

        var state = clusterIds.Contains(ClusterOnOff)
            ? new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true)
            : new DiscoveredToggleFeature("fan_mode_on", "Fan On", true);
        var fanMode = clusterIds.Contains(ClusterFanControl)
            ? new DiscoveredEnumFeature("fan_mode", "Fan Mode", true, MatterCanonicalVocabulary.FanModes)
            : null;
        var speedPercent = ClusterExposesAttribute(fanJson, FanAttrPercentSetting)
            ? new DiscoveredNumericFeature("percent_setting", "Speed", true, 0, 100, 1, "%")
            : null;
        var direction = ClusterExposesAttribute(fanJson, FanAttrAirflowDirection)
            ? new DiscoveredEnumFeature("airflow_direction", "Direction", true,
                [FanDirectionTokens.Forward, FanDirectionTokens.Reverse])
            : null;

        var air = AirReadingFeatures.Of(new SensorFeatureSet(clusterIds));
        var airQuality = clusterIds.Contains(ClusterAirQuality)
            ? new DiscoveredEnumFeature("air_quality", "Air Quality", false, AirQualityTokens.All)
            : null;

        var hepaJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterHepaFilterMonitoring);
        var carbonJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterActivatedCarbonFilterMonitoring);
        var verbs = new List<string>();
        if (ClusterAcceptsCommand(hepaJson, FilterMonitoringCommandResetCondition)) verbs.Add(AirPurifierCommandTokens.ResetHepaFilter);
        if (ClusterAcceptsCommand(carbonJson, FilterMonitoringCommandResetCondition)) verbs.Add(AirPurifierCommandTokens.ResetCarbonFilter);

        var fan = MatterJson.Root(fanJson);
        return new DiscoveredAirPurifierDevice(sourceId, friendlyName, null, state,
            FanMode: fanMode,
            Oscillating: OscillatingFeature(fan),
            PresetMode: WindPresetFeature(fan),
            SpeedPercent: speedPercent,
            Direction: direction,
            Temperature: air.Temperature,
            Humidity: air.Humidity,
            Co2: air.Co2,
            Voc: air.Voc,
            Pm1: air.Pm1,
            Pm25: air.Pm25,
            Pm10: air.Pm10,
            Formaldehyde: air.Formaldehyde,
            AirQuality: airQuality,
            HepaFilterLife: FilterLife(hepaJson, "hepa_filter_condition", "HEPA Filter Life"),
            CarbonFilterLife: FilterLife(carbonJson, "carbon_filter_condition", "Carbon Filter Life"),
            HepaFilterChange: FilterChange(hepaJson, "hepa_filter_change_indication", "HEPA Filter Change"),
            CarbonFilterChange: FilterChange(carbonJson, "carbon_filter_change_indication", "Carbon Filter Change"),
            Command: verbs.Count == 0 ? null : new DiscoveredEnumFeature("command", "Command", true, verbs),
            UnmappedProperties: FilterUnmapped(unmapped));
    }

    private static DiscoveredEnumFeature? ClimateFanModeFeature(string? fanClusterJson) =>
        MatterThermostatMembers.FanModeTokens(MatterJson.Root(fanClusterJson)) is { Count: > 0 } tokens
            ? new DiscoveredEnumFeature("climate_fan_mode", "Fan Mode", true, tokens)
            : null;

    private static DiscoveredToggleFeature? OscillatingFeature(JsonElement fan) =>
        MatterFanMembers.ServesRocking(fan) ? new DiscoveredToggleFeature("rock_setting", "Oscillating", true) : null;

    private static DiscoveredEnumFeature? WindPresetFeature(JsonElement fan) =>
        MatterFanMembers.WindTokens(fan) is { Count: > 0 } tokens ? new DiscoveredEnumFeature("wind_setting", "Wind", true, tokens) : null;

    internal static bool ClassifiesAs(IReadOnlyList<uint> deviceTypeIds, DeviceClass deviceClass) =>
        TryResolveClassifyingDeviceType(deviceTypeIds, out var classifying) && DeclaredClass(classifying) == deviceClass;

    internal static bool ProjectsTypedField(uint clusterId) =>
        SensorClusterIds.Contains(clusterId) || ApplianceAndWaterHeaterClusters.Contains(clusterId);

    internal static DeviceClass? ClassOfClusters(IReadOnlyCollection<uint> clusters) => LadderClass(clusters.ToHashSet());

    internal static string? ApplianceClassToken(uint deviceTypeId) => deviceTypeId switch
    {
        DeviceTypeLaundryWasher => ApplianceDeviceClassTokens.LaundryWasher,
        DeviceTypeLaundryDryer => ApplianceDeviceClassTokens.LaundryDryer,
        DeviceTypeDishwasher => ApplianceDeviceClassTokens.Dishwasher,
        DeviceTypeMicrowaveOven => ApplianceDeviceClassTokens.MicrowaveOven,
        DeviceTypeRefrigerator => ApplianceDeviceClassTokens.Refrigerator,
        DeviceTypeCooktop => ApplianceDeviceClassTokens.Cooktop,
        DeviceTypeOven => ApplianceDeviceClassTokens.Oven,
        _ => null,
    };

    internal static uint? ApplianceModeCluster(uint deviceTypeId) => deviceTypeId switch
    {
        DeviceTypeLaundryWasher or DeviceTypeLaundryDryer => ClusterLaundryWasherMode,
        DeviceTypeDishwasher => ClusterDishwasherMode,
        DeviceTypeMicrowaveOven => ClusterMicrowaveOvenMode,
        _ => null,
    };

    private static readonly IReadOnlySet<uint> ApplianceAndWaterHeaterClusters =
        new uint[] { DeviceTypeLaundryWasher, DeviceTypeLaundryDryer, DeviceTypeDishwasher, DeviceTypeMicrowaveOven }
            .Select(ApplianceModeCluster)
            .OfType<uint>()
            .Append(ClusterOperationalState)
            .Append(ClusterWaterHeaterMode)
            .Append(ClusterWaterHeaterManagement)
            .Append(ClusterEnergyEvse)
            .Append(ClusterMediaPlayback)
            .Append(ClusterEnergyEvseMode)
            .ToHashSet();

    internal static IReadOnlyList<uint> ClustersUsedBy(IEnumerable<uint> clusters, IReadOnlyCollection<uint> deviceTypeIds)
    {
        var typed = deviceTypeIds.Where(id => id != 0).ToList();
        var usesThem = typed.Count == 0
            || typed.Any(id => DeclaredClass(id) is DeviceClass.Appliance or DeviceClass.WaterHeater or DeviceClass.EvCharger or DeviceClass.VideoPlayer);
        var keepsTemperatureControl = !typed.Any(id => ApplianceModeCluster(id) is not null);
        return clusters
            .Where(c => usesThem || !ApplianceAndWaterHeaterClusters.Contains(c))
            .Where(c => c != ClusterTemperatureControl || keepsTemperatureControl)
            .ToList();
    }

    internal static readonly IReadOnlyList<(uint CommandId, string Verb)> ApplianceCommandVerbs =
    [
        (OperationalStateCommandStart, ApplianceCommandTokens.Start),
        (OperationalStateCommandPause, ApplianceCommandTokens.Pause),
        (OperationalStateCommandResume, ApplianceCommandTokens.Resume),
        (OperationalStateCommandStop, ApplianceCommandTokens.Stop),
    ];

    internal static List<string> AcceptedApplianceVerbs(string? operationalStateJson) =>
        ApplianceCommandVerbs
            .Where(v => ClusterAcceptsCommand(operationalStateJson, v.CommandId))
            .Select(v => v.Verb)
            .ToList();

    private static bool PhaseListIsServed(string? operationalStateJson)
    {
        var root = MatterJson.Root(operationalStateJson);
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(OperationalStateAttrPhaseList, out var phases)
            && phases.ValueKind == JsonValueKind.Array;
    }

    internal static bool AppliancePublishes(IReadOnlyDictionary<uint, string> clusters, uint deviceTypeId)
    {
        if (ApplianceClassToken(deviceTypeId) is null) return false;
        var operationalJson = clusters.GetValueOrDefault(ClusterOperationalState);
        var modeJson = ApplianceModeCluster(deviceTypeId) is { } modeCluster ? clusters.GetValueOrDefault(modeCluster) : null;
        return clusters.ContainsKey(ClusterOnOff)
            || ClusterExposesAttribute(operationalJson, OperationalStateAttrOperationalState)
            || AcceptedApplianceVerbs(operationalJson).Count > 0
            || MatterDeviceModes.ReadLabels(modeJson).Count > 0;
    }

    internal static bool WaterHeaterPublishes(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(ClusterOnOff)
        || ClusterExposesAttribute(clusters.GetValueOrDefault(ClusterThermostat), ThermostatAttrSystemMode);

    private static TypedDiscoveredDevice MapAsAppliance(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped,
        uint deviceTypeId)
    {
        var classToken = ApplianceClassToken(deviceTypeId);
        var operationalJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterOperationalState);
        var modeCluster = ApplianceModeCluster(deviceTypeId);
        var modeJson = modeCluster is { } mc ? clusterAttributeJsonByClusterId.GetValueOrDefault(mc) : null;
        var hasOnOff = clusterAttributeJsonByClusterId.ContainsKey(ClusterOnOff);

        var modeOptions = MatterDeviceModes.ReadLabels(modeJson);
        DiscoveredEnumFeature? mode = modeOptions.Count > 0
            ? new DiscoveredEnumFeature("mode", "Mode", ClusterAcceptsCommand(modeJson, ModeCommandChangeToMode),
                [.. modeOptions.Select(o => o.Token)]) { Options = modeOptions }
            : null;

        var verbs = AcceptedApplianceVerbs(operationalJson);
        var servesState = ClusterExposesAttribute(operationalJson, OperationalStateAttrOperationalState);
        var servesPhase = PhaseListIsServed(operationalJson)
            && ClusterExposesAttribute(operationalJson, OperationalStateAttrCurrentPhase);

        if (!AppliancePublishes(clusterAttributeJsonByClusterId, deviceTypeId) || classToken is null)
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

        return new DiscoveredApplianceDevice(sourceId, friendlyName, null,
            DeviceClass: new DiscoveredEnumFeature("device_class", "Device Class", false, [classToken]),
            OperationalState: servesState
                ? new DiscoveredEnumFeature("operational_state", "Operational State", false, ApplianceOperationalStateTokens.All)
                : null,
            Command: verbs.Count == 0 ? null : new DiscoveredEnumFeature("command", "Command", true, verbs),
            Mode: mode,
            Phase: servesPhase ? new DiscoveredTextFeature("phase", "Phase", false) : null,
            RemainingTime: ClusterExposesAttribute(operationalJson, OperationalStateAttrCountdownTime)
                ? new DiscoveredNumericFeature("countdown_time", "Remaining Time", false, 0, null, 1, "s")
                : null,
            Error: ClusterExposesAttribute(operationalJson, OperationalStateAttrOperationalError)
                ? new DiscoveredTextFeature("operational_error", "Error", false)
                : null,
            IsOn: hasOnOff ? new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true) : null,
            UnmappedProperties: FilterUnmapped(unmapped));
    }

    private const string ThermostatAttrLocalTemperature = "0";
    private const string ThermostatAttrAbsMinHeatSetpointLimit = "3";
    private const string ThermostatAttrAbsMaxHeatSetpointLimit = "4";
    private const string ThermostatAttrMinHeatSetpointLimit = "21";
    private const string ThermostatAttrMaxHeatSetpointLimit = "22";
    private const string ThermostatAttrSystemMode = "28";

    private static TypedDiscoveredDevice MapAsWaterHeater(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        var thermostatJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterThermostat);
        var hasOnOff = clusterAttributeJsonByClusterId.ContainsKey(ClusterOnOff);
        if (!WaterHeaterPublishes(clusterAttributeJsonByClusterId))
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));

        var isOn = hasOnOff
            ? new DiscoveredToggleFeature(OnOffFeatureId, OnOffLabel, true)
            : new DiscoveredToggleFeature("system_mode_heat", "Heating", true);

        var current = ClusterExposesAttribute(thermostatJson, ThermostatAttrLocalTemperature)
            ? new DiscoveredNumericFeature("local_temperature", "Current Temperature", false, null, null, 0.01, "°C")
            : null;

        DiscoveredNumericFeature? target = null;
        if (ClusterExposesAttribute(thermostatJson, ThermostatAttrOccupiedHeatingSetpoint))
        {
            var (min, max) = HeatSetpointRange(thermostatJson);
            target = new DiscoveredNumericFeature("occupied_heating_setpoint", "Target Temperature", true, min, max, 0.1, "°C");
        }

        var modeJson = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterWaterHeaterMode);
        var modeOptions = MatterDeviceModes.ReadLabels(modeJson);
        DiscoveredEnumFeature? mode = modeOptions.Count > 0
            ? new DiscoveredEnumFeature("water_heater_mode", "Mode", ClusterAcceptsCommand(modeJson, ModeCommandChangeToMode),
                [.. modeOptions.Select(o => o.Token)]) { Options = modeOptions }
            : null;

        var boost = MatterWaterHeaterBoost.Declare(clusterAttributeJsonByClusterId);
        return new DiscoveredWaterHeaterDevice(sourceId, friendlyName, null, isOn, current, target, mode,
            AwayMode: null, UnmappedProperties: FilterUnmapped(unmapped))
        {
            Boost = boost?.Boost,
            BoostDuration = boost?.Duration,
        };
    }

    private static (double? Min, double? Max) HeatSetpointRange(string? thermostatJson)
    {
        var min = ReadCentiDegrees(thermostatJson, ThermostatAttrMinHeatSetpointLimit)
            ?? ReadCentiDegrees(thermostatJson, ThermostatAttrAbsMinHeatSetpointLimit);
        var max = ReadCentiDegrees(thermostatJson, ThermostatAttrMaxHeatSetpointLimit)
            ?? ReadCentiDegrees(thermostatJson, ThermostatAttrAbsMaxHeatSetpointLimit);
        return min is { } lo && max is { } hi && lo < hi ? (lo, hi) : (null, null);
    }

    private static double? ReadCentiDegrees(string? clusterJson, string attrKey)
    {
        var root = MatterJson.Root(clusterJson);
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(attrKey, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out var centi)
                ? centi / 100.0
                : null;
    }

    private static DiscoveredNumericFeature? FilterLife(string? clusterJson, string key, string label) =>
        ClusterExposesAttribute(clusterJson, FilterMonitoringAttrCondition)
            ? new DiscoveredNumericFeature(key, label, false, 0, 100, 1, "%")
            : null;

    private static DiscoveredEnumFeature? FilterChange(string? clusterJson, string key, string label) =>
        ClusterExposesAttribute(clusterJson, FilterMonitoringAttrChangeIndication)
            ? new DiscoveredEnumFeature(key, label, false, FilterChangeIndicationTokens.All)
            : null;

    internal static bool ClusterAcceptsCommand(string? clusterJson, uint commandId) =>
        !string.IsNullOrEmpty(clusterJson) && MatterWireConformance.Accepts(clusterJson, commandId);

    private static DiscoveredMediaPlayerDevice MapAsSpeaker(
        IReadOnlySet<uint> clusterIds,
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        if (clusterIds.Contains(ClusterPowerSource)) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
        var volume = clusterIds.Contains(ClusterLevelControl)
            ? new DiscoveredNumericFeature(CurrentLevelFeatureId, "Volume", true, 0, 100, 1, "%")
            : null;
        var isMuted = clusterIds.Contains(ClusterOnOff)
            ? new DiscoveredToggleFeature(OnOffFeatureId, "Muted", true)
            : null;
        return new DiscoveredMediaPlayerDevice(sourceId, friendlyName, null,
            Volume: volume,
            IsMuted: isMuted,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterOnOff, ClusterLevelControl));
    }

    private static TypedDiscoveredDevice MapAsEvCharger(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusters,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        if (!MatterEvCharger.Publishes(clusters))
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));
        var evse = clusters.GetValueOrDefault(ClusterEnergyEvse);
        var modeJson = clusters.GetValueOrDefault(ClusterEnergyEvseMode);
        var modeOptions = MatterDeviceModes.ReadLabels(modeJson);
        var set = new SensorFeatureSet(new HashSet<uint>(clusters.Keys));
        var (power, _, _) = ElectricalPowerFeatures(set, clusters);
        var energy = set.Mark(ClusterElectricalEnergyMeasurement) && ClusterExposesAttribute(
                clusters.GetValueOrDefault(ClusterElectricalEnergyMeasurement), EemAttrCumulativeEnergyImported)
            ? new DiscoveredNumericFeature("cumulative_energy_imported", "Energy", false, null, null, null, "Wh")
            : null;
        return new DiscoveredEvChargerDevice(sourceId, friendlyName, null,
            State: MatterEvCharger.DeclareState(evse),
            ChargingEnabled: MatterEvCharger.DeclareChargingEnabled(evse),
            MaximumChargeCurrent: MatterEvCharger.DeclareMaximumChargeCurrent(evse),
            CircuitCapacity: MatterEvCharger.DeclareCircuitCapacity(evse),
            SessionEnergy: MatterEvCharger.DeclareSessionEnergy(evse),
            SessionDuration: MatterEvCharger.DeclareSessionDuration(evse),
            Power: power,
            Energy: energy,
            Mode: modeOptions.Count > 0
                ? new DiscoveredEnumFeature("evse_mode", "Mode", ClusterAcceptsCommand(modeJson, ModeCommandChangeToMode),
                    [.. modeOptions.Select(o => o.Token)]) { Options = modeOptions }
                : null,
            Fault: MatterEvCharger.DeclareFault(evse),
            StateOfCharge: MatterEvCharger.DeclareStateOfCharge(evse),
            UnmappedProperties: FilterUnmapped(unmapped));
    }

    private static TypedDiscoveredDevice MapAsVideoPlayer(
        IReadOnlySet<uint> clusterIds,
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId,
        List<DiscoveredUnmappedProperty> unmapped)
    {
        if (!MatterVideoPlayer.Publishes(clusterAttributeJsonByClusterId))
            return new DiscoveredUnknownDevice(sourceId, friendlyName, null, FilterUnmapped(unmapped));
        if (clusterIds.Contains(ClusterPowerSource)) AppendBatteryUnmapped(unmapped, clusterAttributeJsonByClusterId);
        var playback = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterMediaPlayback);
        return new DiscoveredMediaPlayerDevice(sourceId, friendlyName, null,
            State: MatterVideoPlayer.DeclareState(playback),
            Volume: clusterIds.Contains(ClusterLevelControl)
                ? new DiscoveredNumericFeature(CurrentLevelFeatureId, "Volume", true, 0, 100, 1, "%")
                : null,
            Command: MatterVideoPlayer.DeclareCommand(playback),
            UnmappedProperties: FilterUnmapped(unmapped),
            Position: MatterVideoPlayer.DeclarePosition(playback),
            Duration: MatterVideoPlayer.DeclareDuration(playback))
        {
            IsOn = clusterIds.Contains(ClusterOnOff) ? new DiscoveredToggleFeature(OnOffFeatureId, "Power", true) : null,
        };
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
        var valveState = new DiscoveredEnumFeature("valve_state", "State", true, [ValveStateTokens.Opening, ValveStateTokens.Closing]);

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
        string? powerSourceJson, int dialCount) =>
        new DiscoveredSceneControllerDevice(sourceId, friendlyName, null,
            availableEventTypes, UnmappedProperties: null,
            BatteryLevel: BuildBatteryLevelFeature(powerSourceJson),
            BatteryLow: BuildBatteryLowFeature(powerSourceJson),
            Channels: channels)
        {
            LastUsedDial = dialCount > 0
                ? new DiscoveredNumericFeature("last_used_dial", "Last used dial", false, 1, dialCount, 1)
                : null,
        };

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
        var supported = ThermostatSupportedModes(thermostatJson);
        if (supported is null) return MatterCanonicalVocabulary.ClimateSystemModes;

        var modes = new List<string>(5) { ClimateModeTokens.SystemOff };
        modes.AddRange(supported);
        if (clusterIds.Contains(ClusterFanControl)) modes.Add(ClimateModeTokens.FanOnly);

        return modes.Count == 1 ? MatterCanonicalVocabulary.ClimateSystemModes : modes;
    }

    private static List<string>? ThermostatSupportedModes(string? thermostatJson)
    {
        if (TryReadFeatureMap(thermostatJson, ThermostatFeatureMapAttrDecimalKey, out var featureMap))
            return FeatureMapModes(featureMap);

        return TryReadControlSequence(thermostatJson, out var controlSeq) ? ControlSequenceModes(controlSeq) : null;
    }

    private static List<string> FeatureMapModes(uint featureMap)
    {
        var modes = new List<string>(3);
        if ((featureMap & 0x01) != 0) modes.Add(ClimateModeTokens.Heat);
        if ((featureMap & 0x02) != 0) modes.Add(ClimateModeTokens.Cool);
        if ((featureMap & 0x20) != 0) modes.Add(ClimateModeTokens.Auto);
        return modes;
    }

    private static List<string> ControlSequenceModes(int controlSeq) => controlSeq switch
    {
        0 or 1 => [ClimateModeTokens.Cool],
        2 or 3 => [ClimateModeTokens.Heat],
        4 or 5 => [ClimateModeTokens.Heat, ClimateModeTokens.Cool, ClimateModeTokens.Auto],
        _ => [],
    };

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

    private static DiscoveredChimeDevice MapAsChime(
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> clusterAttributeJsonByClusterId)
    {
        var clusterIds = new HashSet<uint>(clusterAttributeJsonByClusterId.Keys);
        var unmapped = BuildUnmappedProperties(clusterIds, clusterAttributeJsonByClusterId);
        var chime = clusterAttributeJsonByClusterId.GetValueOrDefault(ClusterChime);
        return new DiscoveredChimeDevice(sourceId, friendlyName, null,
            Command: new DiscoveredEnumFeature("play_chime_sound", "Play", true, [ChimeCommandTokens.Play]),
            Sound: NamedListEnum(ReadStructListNames(chime, ChimeAttrInstalledSounds), "chime_sound", "Sound"),
            Enabled: ClusterExposesAttribute(chime, ChimeAttrEnabled)
                ? new DiscoveredToggleFeature("chime_enabled", "Enabled", true)
                : null,
            UnmappedProperties: FilterUnmapped(unmapped, ClusterChime));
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

        var nightVision = ExposedEnum(av, CameraAttrNightVision, "night_vision", "Night Vision", true, CameraTriStateTokens);
        var nightVisionIllum = ExposedEnum(av, CameraAttrNightVisionIllum, "night_vision_illum", "Night Vision Illumination", true, CameraTriStateTokens);
        var twoWayTalk = ExposedEnum(av, CameraAttrTwoWayTalkSupport, "two_way_talk", "Two-Way Talk", false, CameraTwoWayTalkTokens);

        var ptzPreset = NamedListEnum(ReadStructListNames(ptz, PtzAttrMptzPresets), "ptz_preset", "PTZ Preset");
        var chimeSound = NamedListEnum(ReadStructListNames(chime, ChimeAttrInstalledSounds), "chime_sound", "Chime Sound");

        DiscoveredNumericFeature? frameRate = ClusterExposesAttribute(av, CameraAttrCurrentFrameRate)
            ? new DiscoveredNumericFeature("current_frame_rate", "Frame Rate", false, 0, null, 1, "fps")
            : null;
        DiscoveredNumericFeature? imageRotation = ClusterExposesAttribute(av, CameraAttrImageRotation)
            ? new DiscoveredNumericFeature("image_rotation", "Image Rotation", true, 0, 359, 1, "degree")
            : null;

        var micVolume = VolumeFeature(av, CameraAttrMicrophoneVolumeLevel, CameraAttrMicrophoneMaxLevel,
            "microphone_volume", "Microphone Volume");
        var speakerVolume = VolumeFeature(av, CameraAttrSpeakerVolumeLevel, CameraAttrSpeakerMaxLevel,
            "speaker_volume", "Speaker Volume");

        var pan = PtzAxisFeature(ptz, PtzAttrPanMin, PtzAttrPanMax, "pan", "Pan");
        var tilt = PtzAxisFeature(ptz, PtzAttrTiltMin, PtzAttrTiltMax, "tilt", "Tilt");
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
                ClusterCameraAvSettingsUserLevelManagement, ClusterZoneManagement, ClusterChime))
        {
            Light = MatterCameraMembers.DeclareLight(clusterAttributeJsonByClusterId),
            LightBrightness = MatterCameraMembers.DeclareLightBrightness(clusterAttributeJsonByClusterId),
            AvailableEventTypes = MatterCameraMembers.AvailableEventTypes(clusterAttributeJsonByClusterId),
        };
    }

    private static DiscoveredEnumFeature? ExposedEnum(
        string? json, string attr, string key, string label, bool controllable, IReadOnlyCollection<string> tokens)
        => ClusterExposesAttribute(json, attr) ? new DiscoveredEnumFeature(key, label, controllable, tokens) : null;

    private static DiscoveredEnumFeature? NamedListEnum(List<string> names, string key, string label)
        => names.Count > 0 ? new DiscoveredEnumFeature(key, label, true, names) : null;

    private static DiscoveredNumericFeature? VolumeFeature(
        string? json, string levelAttr, string maxAttr, string key, string label)
        => ClusterExposesAttribute(json, levelAttr) && ClusterExposesAttribute(json, maxAttr)
            ? new DiscoveredNumericFeature(key, label, true, 0, 100, 1, "%")
            : null;

    private static DiscoveredNumericFeature? PtzAxisFeature(
        string? json, string minAttr, string maxAttr, string key, string label)
        => ClusterExposesAttribute(json, minAttr) && ClusterExposesAttribute(json, maxAttr)
            ? new DiscoveredNumericFeature(key, label, true,
                ReadNumericAttribute(json, minAttr), ReadNumericAttribute(json, maxAttr), 1, "degree")
            : null;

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

    internal static bool ClusterExposesAttribute(string? attributeJson, string decimalAttrKey)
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
