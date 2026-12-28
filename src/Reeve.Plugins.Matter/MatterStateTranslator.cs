using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

public static class MatterStateTranslator
{
    private sealed class TranslationParseScope : IDisposable
    {
        private readonly Dictionary<uint, JsonDocument> _documents = new();
        public int ParseCount => _documents.Count;
        public JsonDocument? Get(IReadOnlyDictionary<uint, string> snapshot, uint clusterId)
        {
            if (_documents.TryGetValue(clusterId, out var cached)) return cached;
            if (!snapshot.TryGetValue(clusterId, out var json) || string.IsNullOrEmpty(json)) return null;
            try { cached = ParseCounted(json); _documents.Add(clusterId, cached); return cached; }
            catch (JsonException) { return null; }
        }
        public void Dispose() { foreach (var document in _documents.Values) document.Dispose(); }
    }
    [ThreadStatic]
    private static TranslationParseScope? ActiveParseScope;
    [ThreadStatic]
    private static int LastParseCount;
    internal static int LastTranslateParseCount => LastParseCount;

    [ThreadStatic]
    private static int LastScopeParses;
    internal static int LastTranslateScopeParseCount => LastScopeParses;

    internal static JsonDocument ParseCounted(string json) { LastParseCount++; return JsonDocument.Parse(json); }

    private static JsonElement ScopedCluster(IReadOnlyDictionary<uint, string> snapshot, uint clusterId) =>
        ActiveParseScope?.Get(snapshot, clusterId)?.RootElement ?? default;

    private const string AttrOnOff = "0";
    private const string AttrCurrentLevel = "0";
    private const string AttrColorMode = "8";
    private const string AttrCurrentHue        = "0";
    private const string AttrCurrentSaturation = "1";
    private const string AttrColorTemperatureMireds = "7";
    private const string AttrCurrentX = "3";
    private const string AttrCurrentY = "4";
    private const string AttrLocalTemperature = "0";
    private const string AttrThermostatCoolingSetpoint = "17";
    private const string AttrThermostatHeatingSetpoint = "18";
    private const string AttrSystemMode = "28";
    private const string AttrKeypadLockout = "1";
    private const string AttrMeasuredValue = "0";
    private const string AttrSoilMoistureMeasuredValue = "1";
    private const string AttrOccupancy = "0";
    private const string AttrEpmVoltage      = "4";
    private const string AttrEpmActiveCurrent = "5";
    private const string AttrEpmActivePower  = "8";
    private const string AttrConcentrationMeasuredValue  = "0";
    private const string AttrConcentrationMeasurementUnit = "8";
    private const string AttrCurrentPositionLiftPercentage = "8";
    private const string AttrCurrentPositionLiftPercent100ths = "14";
    private const string AttrCurrentPositionTiltPercent100ths = "15";
    private const string AttrLockState = "0";
    private const string AttrDoorState = "3";
    private const string AttrFanMode = "0";
    private const string AttrFanPercentSetting = "2";
    private const string AttrFanPercentCurrent = "3";
    private const string AttrFanAirflowDirection = "11";
    private const string AttrValveCurrentState = "4";
    private const string AttrValveCurrentLevel = "6";
    private const string AttrSmokeCoSmokeState          = "1";
    private const string AttrSmokeCoCoState             = "2";
    private const string AttrSmokeCoBatteryAlert        = "3";
    private const string AttrSmokeCoDeviceMuted         = "4";
    private const string AttrSmokeCoTestInProgress      = "5";
    private const string AttrSmokeCoHardwareFaultAlert  = "6";
    private const string AttrSmokeCoEndOfServiceAlert   = "7";
    private const string AttrSmokeCoSensitivityLevel    = "11";
    private const string AttrBooleanStateValue          = "0";
    private const string AttrEemCumulativeEnergyImported = "1";
    private const string EemStructFieldEnergy            = "0";
    private const string AttrAirQuality                  = "0";

    private const string AttrBatPercentRemaining        = "12";
    private const string AttrBatChargeLevel             = "14";

    private const int ZclLevelMax = 254;
    private const double CentiDegreePerDegree = 100.0;

    private const byte ColorModeHueSaturation  = 0x00;
    private const byte ColorModeColorTemperature = 0x02;

    private static readonly IReadOnlyDictionary<int, string> SystemModeToken = new Dictionary<int, string>
    {
        [0] = ClimateModeTokens.SystemOff,
        [1] = ClimateModeTokens.Auto,
        [3] = ClimateModeTokens.Cool,
        [4] = ClimateModeTokens.Heat,
        [7] = ClimateModeTokens.FanOnly,
        [8] = ClimateModeTokens.Dry,
    };

    private static readonly Dictionary<int, string> FanModeToken = new Dictionary<int, string>
    {
        [0] = FanModeTokens.Stopped,
        [1] = FanModeTokens.Low,
        [2] = FanModeTokens.Medium,
        [3] = FanModeTokens.High,
        [4] = FanModeTokens.High,
        [5] = FanModeTokens.Auto,
    };

    private static readonly IReadOnlyDictionary<int, string> LockStateToken = new Dictionary<int, string>
    {
        [0] = LockStateTokens.Jammed,
        [1] = LockStateTokens.Locked,
        [2] = LockStateTokens.Unlocked,
        [3] = LockStateTokens.Unlatched,
    };

    private static readonly Dictionary<int, string> AlarmStateToken = new Dictionary<int, string>
    {
        [0] = AlarmStateTokens.Normal,
        [1] = AlarmStateTokens.Warning,
        [2] = AlarmStateTokens.Critical,
    };

    private static readonly Dictionary<int, string> SensitivityToken = new Dictionary<int, string>
    {
        [0] = DetectorSensitivityTokens.High,
        [1] = DetectorSensitivityTokens.Standard,
        [2] = DetectorSensitivityTokens.Low,
    };

    private static readonly IReadOnlyDictionary<int, string> FanDirectionTokenMap = new Dictionary<int, string>
    {
        [0] = FanDirectionTokens.Forward,
        [1] = FanDirectionTokens.Reverse,
    };

    private static readonly IReadOnlyDictionary<int, string> DoorStateTokenMap = new Dictionary<int, string>
    {
        [0] = DoorStateTokens.Open,
        [1] = DoorStateTokens.Closed,
        [5] = DoorStateTokens.Ajar,
    };

    public static CanonicalDevice? Translate(
        Guid id,
        string sourceId,
        string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot,
        bool online,
        DateTimeOffset? lastUpdateUtc,
        uint deviceTypeId = 0)
    {
        LastParseCount = 0;
        ActiveParseScope = new TranslationParseScope();
        try { return TranslateCore(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, deviceTypeId); }
        finally { LastScopeParses = ActiveParseScope?.ParseCount ?? 0; ActiveParseScope?.Dispose(); ActiveParseScope = null; }
    }

    private static CanonicalDevice BuildOnOffDevice(
        MatterClusterMapper.DeviceClass? deviceClass, Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped, uint deviceTypeId) => deviceClass switch
    {
        MatterClusterMapper.DeviceClass.Light =>
            BuildLight(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, deviceTypeId),
        MatterClusterMapper.DeviceClass.Switch => BuildSwitch(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped),
        _ => BuildOutlet(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, deviceTypeId),
    };

    private static CanonicalDevice? TranslateCore(
        Guid id, string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> snapshot,
        bool online, DateTimeOffset? lastUpdateUtc, uint deviceTypeId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var clusters = new HashSet<uint>(snapshot.Keys);
        var unmapped = BooleanStateUnmapped(snapshot, clusters, deviceTypeId);
        var (batteryLevel, batteryLow) = ReadBattery(snapshot, clusters);
        var unmappedForLightSwitch = clusters.Contains(MatterClusterMapper.ClusterPowerSource)
            ? AppendBatteryUnmapped(unmapped, batteryLevel, batteryLow)
            : unmapped;

        var deviceClass = MatterClusterMapper.ClassOf(deviceTypeId, clusters);
        return deviceClass switch
        {
            MatterClusterMapper.DeviceClass.Camera =>
                BuildCamera(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped),
            MatterClusterMapper.DeviceClass.Vacuum =>
                BuildVacuum(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel),
            MatterClusterMapper.DeviceClass.Chime =>
                BuildChime(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped),
            MatterClusterMapper.DeviceClass.Light or MatterClusterMapper.DeviceClass.Switch or MatterClusterMapper.DeviceClass.Outlet
                => clusters.Contains(MatterClusterMapper.ClusterOnOff)
                    ? BuildOnOffDevice(
                        deviceClass, id, sourceId, friendlyName, snapshot, online, lastUpdateUtc,
                        unmappedForLightSwitch, deviceTypeId)
                    : null,
            MatterClusterMapper.DeviceClass.SceneController =>
                new SceneControllerDevice(id, sourceId, friendlyName, online, lastUpdateUtc,
                    UnmappedProperties: unmapped, BatteryLevel: batteryLevel, BatteryLow: batteryLow),
            MatterClusterMapper.DeviceClass.Climate =>
                BuildClimate(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow),
            MatterClusterMapper.DeviceClass.SmokeCoAlarm =>
                BuildSmokeCoAlarm(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow),
            MatterClusterMapper.DeviceClass.Cover =>
                BuildCover(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow, deviceTypeId),
            MatterClusterMapper.DeviceClass.Lock =>
                BuildLock(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow),
            MatterClusterMapper.DeviceClass.Fan =>
                BuildFan(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow),
            MatterClusterMapper.DeviceClass.AirPurifier =>
                BuildAirPurifier(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped),
            MatterClusterMapper.DeviceClass.Appliance => MatterClusterMapper.AppliancePublishes(snapshot, deviceTypeId)
                ? BuildAppliance(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, deviceTypeId)
                : null,
            MatterClusterMapper.DeviceClass.WaterHeater => MatterClusterMapper.WaterHeaterPublishes(snapshot)
                ? BuildWaterHeater(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped)
                : null,
            MatterClusterMapper.DeviceClass.Valve =>
                BuildValve(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow),
            MatterClusterMapper.DeviceClass.Speaker =>
                BuildSpeaker(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmappedForLightSwitch),
            MatterClusterMapper.DeviceClass.EvCharger => MatterEvCharger.Publishes(snapshot)
                ? BuildEvCharger(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped)
                : null,
            MatterClusterMapper.DeviceClass.VideoPlayer => MatterVideoPlayer.Publishes(snapshot)
                ? BuildVideoPlayer(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmappedForLightSwitch)
                : null,
            _ => BuildSensor(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, deviceTypeId,
                unmapped, batteryLevel, batteryLow),
        };
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? BooleanStateUnmapped(
        IReadOnlyDictionary<uint, string> snapshot, HashSet<uint> clusters, uint deviceTypeId)
    {
        if (!clusters.Contains(MatterClusterMapper.ClusterBooleanState) ||
            MatterClusterMapper.NamesBooleanState(deviceTypeId))
        {
            return null;
        }

        return AppendBooleanStateUnmapped(
            null, ReadBool(snapshot, MatterClusterMapper.ClusterBooleanState, AttrBooleanStateValue));
    }

    private static (double? Level, bool? Low) ReadBattery(
        IReadOnlyDictionary<uint, string> snapshot, HashSet<uint> clusters)
    {
        if (!clusters.Contains(MatterClusterMapper.ClusterPowerSource)) return (null, null);

        var percentRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterPowerSource, AttrBatPercentRemaining);
        var chargeLevelRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterPowerSource, AttrBatChargeLevel);
        return (
            percentRaw is { } percent ? percent / 2.0 : null,
            chargeLevelRaw is { } chargeLevel ? (int)chargeLevel >= 1 : null);
    }

    private static ChimeDevice BuildChime(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
        => new(id, sourceId, friendlyName, online, lastUpdateUtc,
            Command: null,
            Sound: ReadStructListName(
                snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrInstalledSounds,
                ReadNumber(snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrSelectedChime)),
            Enabled: ReadBool(snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrEnabled),
            UnmappedProperties: unmapped);

    private static VacuumDevice BuildVacuum(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped, double? batteryLevel)
    {
        var serviceArea = ScopedCluster(snapshot, MatterClusterMapper.ClusterServiceArea);
        var areas = MatterServiceAreas.Read(serviceArea);
        var reported = MatterServiceAreas.ReadSelectedAreaIds(serviceArea);
        var currentAreaId = MatterServiceAreas.ReadCurrentAreaId(serviceArea);

        return new VacuumDevice(
            id, sourceId, friendlyName, online, lastUpdateUtc,
            Activity: FoldVacuumActivity(snapshot),
            Command: null,
            FanSpeed: ReadSelectedModeLabel(snapshot, MatterClusterMapper.ClusterRvcCleanMode),
            BatteryLevel: batteryLevel,
            UnmappedProperties: unmapped)
        {
            SelectedAreas = reported is null ? null : areas.TokensFor(reported),
            CurrentArea = currentAreaId is null ? null : areas.TokenFor(currentAreaId.Value),
        };
    }

    private static readonly IReadOnlyDictionary<int, string> ApplianceOperationalStateToken = new Dictionary<int, string>
    {
        [0x00] = ApplianceOperationalStateTokens.Stopped,
        [0x01] = ApplianceOperationalStateTokens.Running,
        [0x02] = ApplianceOperationalStateTokens.Paused,
        [0x03] = ApplianceOperationalStateTokens.Error,
    };

    private static readonly IReadOnlyDictionary<int, string> OperationalErrorName = new Dictionary<int, string>
    {
        [0x01] = "UnableToStartOrResume",
        [0x02] = "UnableToCompleteOperation",
        [0x03] = "CommandInvalidInState",
    };

    private const int ManufacturerErrorFirst = 0x80;
    private const int ManufacturerErrorLast = 0xBF;
    private const int SystemModeHeat = 4;

    private static ApplianceDevice BuildAppliance(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped, uint deviceTypeId)
    {
        var operational = MatterClusterMapper.ClusterOperationalState;
        var modeCluster = MatterClusterMapper.ApplianceModeCluster(deviceTypeId);
        var countdown = ReadNumber(snapshot, operational, MatterClusterMapper.OperationalStateAttrCountdownTime);
        return new ApplianceDevice(id, sourceId, friendlyName, online, lastUpdateUtc,
            DeviceClass: MatterClusterMapper.ApplianceClassToken(deviceTypeId),
            OperationalState: ReadEnum(snapshot, operational,
                MatterClusterMapper.OperationalStateAttrOperationalState, ApplianceOperationalStateToken),
            Command: null,
            Mode: modeCluster is { } cluster ? ReadSelectedModeLabel(snapshot, cluster) : null,
            Phase: ReadCurrentPhase(snapshot),
            RemainingTime: countdown is { } seconds ? (int)Math.Round(seconds) : null,
            Error: ReadOperationalError(snapshot),
            IsOn: snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff)
                ? ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff)
                : null,
            UnmappedProperties: unmapped);
    }

    private static string? ReadCurrentPhase(IReadOnlyDictionary<uint, string> snapshot)
    {
        var operational = MatterClusterMapper.ClusterOperationalState;
        if (ReadNumber(snapshot, operational, MatterClusterMapper.OperationalStateAttrCurrentPhase) is not { } phase) return null;
        if (!TryGetArrayAttribute(snapshot, operational, MatterClusterMapper.OperationalStateAttrPhaseList, out var phases)) return null;
        var index = (int)phase;
        if (index < 0 || index >= phases.GetArrayLength()) return null;
        var entry = phases[index];
        return entry.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.GetString()) ? entry.GetString() : null;
    }

    private static string? ReadOperationalError(IReadOnlyDictionary<uint, string> snapshot)
    {
        var operational = MatterClusterMapper.ClusterOperationalState;
        if (ReadStructNumber(snapshot, operational, MatterClusterMapper.OperationalStateAttrOperationalError, "0") is not { } raw)
            return null;
        var errorId = (int)raw;
        if (OperationalErrorName.TryGetValue(errorId, out var name)) return name;
        if (errorId < ManufacturerErrorFirst || errorId > ManufacturerErrorLast) return null;
        if (!TryGetAttribute(snapshot, operational, MatterClusterMapper.OperationalStateAttrOperationalError, out var error)
            || !error.TryGetProperty("1", out var label)
            || label.ValueKind != JsonValueKind.String) return null;
        return string.IsNullOrWhiteSpace(label.GetString()) ? null : label.GetString();
    }

    private static WaterHeaterDevice BuildWaterHeater(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var systemMode = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrSystemMode);
        var isOn = snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff)
            ? ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false
            : systemMode is { } mode && (int)mode == SystemModeHeat;
        var current = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrLocalTemperature);
        var target = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrThermostatHeatingSetpoint);
        return new WaterHeaterDevice(id, sourceId, friendlyName, online, lastUpdateUtc, isOn,
            CurrentTemperature: current is { } c ? c / CentiDegreePerDegree : null,
            TargetTemperature: target is { } t ? t / CentiDegreePerDegree : null,
            Mode: ReadSelectedModeLabel(snapshot, MatterClusterMapper.ClusterWaterHeaterMode),
            AwayMode: null,
            UnmappedProperties: unmapped)
        {
            Boost = MatterWaterHeaterBoost.ReadBoost(snapshot),
        };
    }

    private readonly record struct BooleanStateReading(
        bool? ContactOpen = null, bool? LeakDetected = null, bool? FreezeDetected = null, bool? RainDetected = null);

    private sealed class SensorReader(IReadOnlyDictionary<uint, string> snapshot)
    {
        public bool AnyCluster { get; private set; }

        public bool Has(uint clusterId)
        {
            if (!snapshot.ContainsKey(clusterId)) return false;
            AnyCluster = true;
            return true;
        }

        public double? Number(uint clusterId, string attrId)
            => Has(clusterId) ? ReadNumber(snapshot, clusterId, attrId) : null;

        public double? Divided(uint clusterId, string attrId, double divisor)
            => Number(clusterId, attrId) is { } value ? value / divisor : null;

        public bool? Occupied()
            => Number(MatterClusterMapper.ClusterOccupancySensing, AttrOccupancy) is { } value
                ? ((int)value & 0x1) != 0
                : null;

        public double? Illuminance()
            => Number(MatterClusterMapper.ClusterIlluminanceMeasurement, AttrMeasuredValue) is { } raw
                ? MatterIlluminanceToLux(raw)
                : null;

        public double? Concentration(uint clusterId, bool targetIsPpm)
        {
            if (!Has(clusterId)) return null;
            var (value, unit) = ReadConcentrationRaw(clusterId);
            return value is { } v ? ConcentrationToCanonical(v, unit, targetIsPpm) : null;
        }

        public double? Radon()
        {
            if (!Has(MatterClusterMapper.ClusterRadonConcentration)) return null;
            var (value, unit) = ReadConcentrationRaw(MatterClusterMapper.ClusterRadonConcentration);
            return value is { } v ? RadonToCanonical(v, unit) : null;
        }

        public double? CumulativeEnergy()
            => Has(MatterClusterMapper.ClusterElectricalEnergyMeasurement)
                ? ReadEemCumulativeEnergyImported(
                    ScopedCluster(snapshot, MatterClusterMapper.ClusterElectricalEnergyMeasurement))
                : null;

        public int? AirQualityOrdinal()
        {
            if (!Has(MatterClusterMapper.ClusterAirQuality)) return null;
            var raw = ReadNumber(snapshot, MatterClusterMapper.ClusterAirQuality, AttrAirQuality);
            return raw is { } ordinal && (int)ordinal is >= 1 and <= 6 ? (int)ordinal : null;
        }

        public BooleanStateReading BooleanState(uint deviceTypeId)
        {
            if (!MatterClusterMapper.NamesBooleanState(deviceTypeId)
                || !Has(MatterClusterMapper.ClusterBooleanState))
            {
                return default;
            }

            var raw = ReadBool(snapshot, MatterClusterMapper.ClusterBooleanState, AttrBooleanStateValue);
            return deviceTypeId switch
            {
                MatterClusterMapper.DeviceTypeContactSensor => new BooleanStateReading(ContactOpen: raw is { } closed ? !closed : null),
                MatterClusterMapper.DeviceTypeWaterLeakDetector => new BooleanStateReading(LeakDetected: raw),
                MatterClusterMapper.DeviceTypeWaterFreezeDetector => new BooleanStateReading(FreezeDetected: raw),
                _ => new BooleanStateReading(RainDetected: raw),
            };
        }

        private (double? Value, int? Unit) ReadConcentrationRaw(uint clusterId)
        {
            var value = ReadNumber(snapshot, clusterId, AttrConcentrationMeasuredValue);
            var unit = ReadNumber(snapshot, clusterId, AttrConcentrationMeasurementUnit);
            return (value, unit is { } u ? (int)u : null);
        }
    }

    private readonly record struct AirReadings(
        double? Temperature, double? Humidity, double? Co2, double? Pm25, double? Formaldehyde, double? Pm1,
        double? Pm10, double? Voc);

    private static AirReadings ReadAir(SensorReader reader) => new(
        reader.Divided(MatterClusterMapper.ClusterTemperatureMeasurement, AttrMeasuredValue, CentiDegreePerDegree),
        reader.Divided(MatterClusterMapper.ClusterRelativeHumidityMeasurement, AttrMeasuredValue, CentiDegreePerDegree),
        reader.Concentration(MatterClusterMapper.ClusterCarbonDioxideConcentration, targetIsPpm: true),
        reader.Concentration(MatterClusterMapper.ClusterPm25Concentration, targetIsPpm: false),
        reader.Concentration(MatterClusterMapper.ClusterFormaldehydeConcentration, targetIsPpm: false),
        reader.Concentration(MatterClusterMapper.ClusterPm1Concentration, targetIsPpm: false),
        reader.Concentration(MatterClusterMapper.ClusterPm10Concentration, targetIsPpm: false),
        reader.Concentration(MatterClusterMapper.ClusterTvocConcentration, targetIsPpm: false));

    private static SensorDevice? BuildSensor(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc, uint deviceTypeId,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        double? batteryLevel, bool? batteryLow)
    {
        var reader = new SensorReader(snapshot);

        var air = ReadAir(reader);
        var temperature = air.Temperature;
        var humidity = air.Humidity;
        var occupancy = reader.Occupied();
        var illuminance = reader.Illuminance();
        var power = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActivePower, 1000.0);
        var voltage = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmVoltage, 1000.0);
        var current = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActiveCurrent, 1000.0);
        var co2 = air.Co2;
        var pm25 = air.Pm25;
        var formaldehyde = air.Formaldehyde;
        var pm1 = air.Pm1;
        var pm10 = air.Pm10;
        var voc = air.Voc;
        var carbonMonoxide = snapshot.ContainsKey(MatterClusterMapper.ClusterSmokeCoAlarm)
            ? null
            : reader.Concentration(MatterClusterMapper.ClusterCarbonMonoxideConcentration, targetIsPpm: true);
        var nitrogenDioxide = reader.Concentration(MatterClusterMapper.ClusterNitrogenDioxideConcentration, targetIsPpm: false);
        var ozone = reader.Concentration(MatterClusterMapper.ClusterOzoneConcentration, targetIsPpm: false);
        var radon = reader.Radon();
        var pressure = reader.Number(MatterClusterMapper.ClusterPressureMeasurement, AttrMeasuredValue);
        var flow = reader.Divided(MatterClusterMapper.ClusterFlowMeasurement, AttrMeasuredValue, 10.0);
        var soilMoisture = reader.Number(MatterClusterMapper.ClusterSoilMeasurement, AttrSoilMoistureMeasuredValue);
        var energy = reader.CumulativeEnergy();
        var airQualityEnumOrdinal = reader.AirQualityOrdinal();
        var booleanState = reader.BooleanState(deviceTypeId);

        if (!reader.AnyCluster) return null;

        var sensorUnmapped = airQualityEnumOrdinal is { } ordinal
            ? FilterUnmapped(AppendAirQualityEnumUnmapped(unmapped, ordinal))
            : unmapped;

        return new SensorDevice(id, sourceId, friendlyName, online, lastUpdateUtc,
            ContactOpen:      booleanState.ContactOpen,
            LeakDetected:     booleanState.LeakDetected,
            Temperature:      temperature,
            Humidity:         humidity,
            OccupancyDetected: occupancy,
            Illuminance:      illuminance,
            Power:            power,
            Voltage:          voltage,
            Current:          current,
            Co2:              co2,
            Pm25:             pm25,
            Formaldehyde:     formaldehyde,
            Pm1:              pm1,
            Pm10:             pm10,
            Voc:              voc,
            UnmappedProperties: sensorUnmapped,
            BatteryLevel:     batteryLevel,
            BatteryLow:       batteryLow,
            Energy:           energy,
            Pressure:         pressure,
            SoilMoisture:     soilMoisture,
            AirQualityIndex:  null)
        {
            Flow            = flow,
            CarbonMonoxide  = carbonMonoxide,
            NitrogenDioxide = nitrogenDioxide,
            Ozone           = ozone,
            Radon           = radon,
            FreezeDetected  = booleanState.FreezeDetected,
            RainDetected    = booleanState.RainDetected,
        };
    }

    private static ClimateDevice BuildClimate(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        double? batteryLevel, bool? batteryLow)
    {
        var cur = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrLocalTemperature);
        var mode = ReadEnum(snapshot, MatterClusterMapper.ClusterThermostat, AttrSystemMode, SystemModeToken);

        var heating = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrThermostatHeatingSetpoint);
        var cooling = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostat, AttrThermostatCoolingSetpoint);

        var target = MatterCommandTranslator.TargetSetpointIsCooling(ScopedCluster(snapshot, MatterClusterMapper.ClusterThermostat))
            ? cooling ?? heating
            : heating ?? cooling;

        var humidity = ReadNumber(snapshot, MatterClusterMapper.ClusterRelativeHumidityMeasurement, AttrMeasuredValue);

        var childLock = ReadNumber(snapshot, MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, AttrKeypadLockout) is { } lockout
            ? (lockout > 0 ? ChildLockTokens.Locked : ChildLockTokens.Unlocked)
            : null;

        var thermostat = ScopedCluster(snapshot, MatterClusterMapper.ClusterThermostat);
        var fan = ScopedCluster(snapshot, MatterClusterMapper.ClusterFanControl);

        return new ClimateDevice(
            id, sourceId, friendlyName, online, lastUpdateUtc,
            RunningState: MatterThermostatMembers.RunningState(thermostat),
            Preset: MatterThermostatMembers.ActivePreset(thermostat),
            FanMode: MatterThermostatMembers.FanMode(fan),
            ChildLock: childLock,
            CurrentTemperature: cur is { } c ? c / CentiDegreePerDegree : null,
            TargetTemperature: target is { } t ? t / CentiDegreePerDegree : null,
            Mode: mode,
            HeatingSetpoint: heating is { } h ? h / CentiDegreePerDegree : null,
            CoolingSetpoint: cooling is { } cl ? cl / CentiDegreePerDegree : null,
            UnmappedProperties: unmapped,
            CurrentHumidity: humidity is { } hm ? hm / CentiDegreePerDegree : null,
            BatteryLevel: batteryLevel,
            BatteryLow: batteryLow);
    }

    private static SmokeCoDetectorDevice BuildSmokeCoAlarm(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        double? batteryLevel, bool? batteryLow)
    {
        var smokeStateRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoSmokeState);
        var coStateRaw    = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoCoState);

        bool? smokeDetected = smokeStateRaw is { } sm ? (int)sm != 0 : null;
        bool? coDetected    = coStateRaw    is { } co ? (int)co != 0 : null;

        var alarmState = FoldAlarmState(smokeStateRaw, coStateRaw);

        var muted         = ReadBool(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoDeviceMuted);

        var endOfServiceRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoEndOfServiceAlert);
        bool? endOfLife   = endOfServiceRaw is { } eos ? (int)eos == 1 : null;

        var faultDetected = ReadBool(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoHardwareFaultAlert);

        var testMode      = ReadBool(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoTestInProgress);

        var sensitivityRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoSensitivityLevel);
        string? sensitivity = sensitivityRaw is { } sv && SensitivityToken.TryGetValue((int)sv, out var sensTok)
            ? sensTok
            : null;

        var batteryAlertRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoBatteryAlert);
        bool? batteryLowFromAlert = batteryAlertRaw is { } ba ? (int)ba != 0 : null;
        bool? smokeBatteryLow = batteryLow ?? batteryLowFromAlert;

        return new SmokeCoDetectorDevice(
            id, sourceId, friendlyName, online, lastUpdateUtc,
            SmokeDetected: smokeDetected,
            CoDetected:    coDetected,
            CoPpm:         ReadCoPpm(snapshot),
            TestMode:      testMode,
            BatteryLevel:  batteryLevel,
            BatteryLow:    smokeBatteryLow,
            UnmappedProperties: unmapped,
            EndOfLife:     endOfLife,
            FaultDetected: faultDetected,
            Muted:         muted,
            Sensitivity:   sensitivity,
            AlarmState:    alarmState);
    }

    private static string? FoldAlarmState(double? smokeState, double? coState)
    {
        var levels = new[] { smokeState, coState }.OfType<double>().Select(state => (int)state).ToList();
        return levels.Count > 0 && AlarmStateToken.TryGetValue(levels.Max(), out var token) ? token : null;
    }

    private static double? ReadCoPpm(IReadOnlyDictionary<uint, string> snapshot)
    {
        var raw = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasuredValue);
        if (raw is not { } value) return null;

        var unit = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasurementUnit);
        return ConcentrationToCanonical(value, unit is { } u ? (int)u : null, targetIsPpm: true);
    }

    private static CoverDevice? BuildCover(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow, uint deviceTypeId)
    {
        var flavour = MatterClusterMapper.CoverFlavourOf(snapshot.Keys, MatterClusterMapper.IsClosureDeviceType(deviceTypeId));
        if (flavour == MatterClusterMapper.CoverFlavour.ClosureUnverified) return null;

        if (flavour == MatterClusterMapper.CoverFlavour.Closure)
            return BuildClosure(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow);

        if (flavour == MatterClusterMapper.CoverFlavour.ClosurePanel)
            return BuildClosurePanel(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow);

        var lift100ths = ReadNumber(snapshot, MatterClusterMapper.ClusterWindowCovering, AttrCurrentPositionLiftPercent100ths);
        var liftLegacy = ReadNumber(snapshot, MatterClusterMapper.ClusterWindowCovering, AttrCurrentPositionLiftPercentage);
        int? position =
            lift100ths is { } l100 ? (int)Math.Clamp(100 - Math.Round(l100 / 100.0, MidpointRounding.AwayFromZero), 0, 100)
            : liftLegacy is { } l8 ? (int)Math.Clamp(100 - l8, 0, 100)
            : null;

        var tiltRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterWindowCovering, AttrCurrentPositionTiltPercent100ths);
        int? tiltPercent = tiltRaw is { } tr ? (int)Math.Clamp(100 - Math.Round(tr / 100.0, MidpointRounding.AwayFromZero), 0, 100) : null;

        var deviceClass = MatterClusterMapper.ReadCoverDeviceClass(
            ScopedCluster(snapshot, MatterClusterMapper.ClusterWindowCovering));

        return new CoverDevice(id, sourceId, friendlyName, online, lastUpdateUtc, position,
            UnmappedProperties: unmapped,
            TiltPercent: tiltPercent,
            DeviceClass: deviceClass,
            BatteryLow: batteryLow);
    }

    private const int ClosureCurrentPositionFullyClosed = 0;
    private const int ClosureCurrentPositionFullyOpened = 1;
    private const int ClosureMainStateMoving = 1;

    private static CoverDevice BuildClosure(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow)
    {
        var features = MatterClusterMapper.ReadFeatureMap(snapshot[MatterClusterMapper.ClusterClosureControl]);

        int? position = null;
        if ((features & MatterClusterMapper.ClosureFeaturePositioning) != 0
            && ReadStructNumber(snapshot, MatterClusterMapper.ClusterClosureControl,
                MatterClusterMapper.ClosureControlAttrOverallCurrentState, MatterClusterMapper.ClosureStateFieldPosition) is { } current)
        {
            position = (int)current switch
            {
                ClosureCurrentPositionFullyClosed => 0,
                ClosureCurrentPositionFullyOpened => 100,
                _ => null,
            };
        }

        bool? moving = null;
        if ((features & MatterClusterMapper.ClosureControlFeatureInstantaneous) == 0
            && ReadNumber(snapshot, MatterClusterMapper.ClusterClosureControl, MatterClusterMapper.ClosureControlAttrMainState) is { } mainState)
        {
            moving = (int)mainState == ClosureMainStateMoving;
        }

        return new CoverDevice(id, sourceId, friendlyName, online, lastUpdateUtc, position,
            Moving: moving,
            UnmappedProperties: unmapped,
            BatteryLow: batteryLow);
    }

    private static CoverDevice BuildClosurePanel(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow)
    {
        int? position = null;
        if (MatterClusterMapper.ClosurePanelPositionIsConvertible(snapshot[MatterClusterMapper.ClusterClosureDimension])
            && ReadStructNumber(snapshot, MatterClusterMapper.ClusterClosureDimension,
                MatterClusterMapper.ClosureDimensionAttrCurrentState, MatterClusterMapper.ClosureStateFieldPosition) is { } current)
        {
            position = (int)Math.Clamp(100 - Math.Round(current / 100.0, MidpointRounding.AwayFromZero), 0, 100);
        }

        return new CoverDevice(id, sourceId, friendlyName, online, lastUpdateUtc, position,
            UnmappedProperties: unmapped,
            BatteryLow: batteryLow);
    }

    private static LockDevice BuildLock(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        double? batteryLevel, bool? batteryLow)
    {
        var state = ReadEnum(snapshot, MatterClusterMapper.ClusterDoorLock, AttrLockState, LockStateToken)
                    ?? LockStateTokens.Unknown;

        var doorState = ReadEnum(snapshot, MatterClusterMapper.ClusterDoorLock, AttrDoorState, DoorStateTokenMap);

        return new LockDevice(id, sourceId, friendlyName, online, lastUpdateUtc, state,
            UnmappedProperties: unmapped,
            DoorState: doorState,
            BatteryLevel: batteryLevel,
            BatteryLow:   batteryLow);
    }

    private static FanDevice BuildFan(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow)
    {
        var modeOrdinal = ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanMode);
        var isOn = modeOrdinal is { } m && (int)m != 0;
        var fanMode = modeOrdinal is { } mm && FanModeToken.TryGetValue((int)mm, out var token) ? token : null;

        var percentRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanPercentCurrent)
                      ?? ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanPercentSetting);
        int? percent = percentRaw is { } p ? (int)Math.Round(Math.Clamp(p, 0, 100), MidpointRounding.AwayFromZero) : null;

        var direction = ReadEnum(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanAirflowDirection, FanDirectionTokenMap);

        var fan = ScopedCluster(snapshot, MatterClusterMapper.ClusterFanControl);
        return new FanDevice(id, sourceId, friendlyName, online, lastUpdateUtc, isOn, fanMode,
            Oscillating: MatterFanMembers.Oscillating(fan),
            PresetMode: MatterFanMembers.WindPreset(fan),
            Percent: percent,
            UnmappedProperties: unmapped,
            Direction: direction,
            BatteryLow: batteryLow);
    }

    private static readonly IReadOnlyDictionary<int, string> AirQualityToken = new Dictionary<int, string>
    {
        [1] = AirQualityTokens.Good,
        [2] = AirQualityTokens.Fair,
        [3] = AirQualityTokens.Moderate,
        [4] = AirQualityTokens.Poor,
        [5] = AirQualityTokens.VeryPoor,
        [6] = AirQualityTokens.ExtremelyPoor,
    };

    private static readonly IReadOnlyDictionary<int, string> FilterChangeToken = new Dictionary<int, string>
    {
        [0] = FilterChangeIndicationTokens.Ok,
        [1] = FilterChangeIndicationTokens.Warning,
        [2] = FilterChangeIndicationTokens.Critical,
    };

    private static AirPurifierDevice? BuildAirPurifier(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var modeOrdinal = ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanMode);
        if (!snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff) && !snapshot.ContainsKey(MatterClusterMapper.ClusterFanControl))
            return null;
        var isOn = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff)
            ?? (modeOrdinal is { } mode && (int)mode != 0);
        var fanMode = modeOrdinal is { } m && FanModeToken.TryGetValue((int)m, out var token) ? token : null;

        var percentRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanPercentCurrent)
                      ?? ReadNumber(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanPercentSetting);
        int? percent = percentRaw is { } p ? (int)Math.Round(Math.Clamp(p, 0, 100), MidpointRounding.AwayFromZero) : null;
        var direction = ReadEnum(snapshot, MatterClusterMapper.ClusterFanControl, AttrFanAirflowDirection, FanDirectionTokenMap);

        var air = ReadAir(new SensorReader(snapshot));
        var airQuality = ReadEnum(snapshot, MatterClusterMapper.ClusterAirQuality, AttrAirQuality, AirQualityToken);

        var fan = ScopedCluster(snapshot, MatterClusterMapper.ClusterFanControl);
        return new AirPurifierDevice(id, sourceId, friendlyName, online, lastUpdateUtc, isOn,
            FanMode: fanMode,
            Oscillating: MatterFanMembers.Oscillating(fan),
            PresetMode: MatterFanMembers.WindPreset(fan),
            Percent: percent,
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
            HepaFilterLife: FilterLifePercent(snapshot, MatterClusterMapper.ClusterHepaFilterMonitoring),
            CarbonFilterLife: FilterLifePercent(snapshot, MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring),
            HepaFilterChange: ReadEnum(snapshot, MatterClusterMapper.ClusterHepaFilterMonitoring,
                MatterClusterMapper.FilterMonitoringAttrChangeIndication, FilterChangeToken),
            CarbonFilterChange: ReadEnum(snapshot, MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring,
                MatterClusterMapper.FilterMonitoringAttrChangeIndication, FilterChangeToken),
            Command: null,
            UnmappedProperties: unmapped);
    }

    private static double? FilterLifePercent(IReadOnlyDictionary<uint, string> snapshot, uint clusterId) =>
        ReadNumber(snapshot, clusterId, MatterClusterMapper.FilterMonitoringAttrCondition) is { } condition
            ? Math.Clamp(condition, 0, 100)
            : null;

    private static SwitchDevice BuildSwitch(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var on = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false;
        var channels = new List<SwitchChannel> { new(1, on, "On/Off") };
        return new SwitchDevice(id, sourceId, friendlyName, online, ts, channels,
            UnmappedProperties: unmapped);
    }

    private static OutletDevice BuildOutlet(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped, uint deviceTypeId)
    {
        var on = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false;
        var channels = new List<OutletChannel>
        {
            new(1, on, null, "On/Off") { Brightness = MatterOutletBrightness.Percent(deviceTypeId, snapshot) },
        };
        return new OutletDevice(id, sourceId, friendlyName, online, ts, channels, ReadPowerSpec(snapshot),
            UnmappedProperties: unmapped);
    }

    internal static PowerSpec? ReadPowerSpec(IReadOnlyDictionary<uint, string> snapshot)
    {
        var reader = new SensorReader(snapshot);
        var power = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActivePower, 1000.0);
        var voltage = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmVoltage, 1000.0);
        var current = reader.Divided(MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActiveCurrent, 1000.0);
        var energy = reader.CumulativeEnergy();
        return power is null && voltage is null && current is null && energy is null
            ? null
            : new PowerSpec(power, energy, voltage, current);
    }

    private const double MilliwattHoursPerWattHour = 1000.0;

    private const string MptzFieldPan = "0";
    private const string MptzFieldTilt = "1";
    private const string MptzFieldZoom = "2";
    private const string PresetFieldSettings = "2";

    private static readonly IReadOnlyDictionary<int, string> NightVisionToken = new Dictionary<int, string>
    {
        [0] = TriStateAutoTokens.Off,
        [1] = TriStateAutoTokens.On,
        [2] = TriStateAutoTokens.Auto,
    };

    private static readonly IReadOnlyDictionary<int, string> TwoWayTalkToken = new Dictionary<int, string>
    {
        [0] = TwoWayTalkTokens.None,
        [1] = TwoWayTalkTokens.HalfDuplex,
        [2] = TwoWayTalkTokens.FullDuplex,
    };

    private static int? VolumePercent(double? level, double? max, double? min)
    {
        if (level is not { } v || max is not { } m) return null;
        var floor = min ?? 0;
        if (m <= floor) return null;
        return (int)Math.Clamp(Math.Round((v - floor) / (m - floor) * 100.0, MidpointRounding.AwayFromZero), 0, 100);
    }

    private static int? ZoomPercent(double? step, double? zoomMax)
    {
        if (step is not { } z || zoomMax is not { } max || max <= 1) return null;
        var percent = (z - 1) / (max - 1) * 100.0;
        return (int)Math.Clamp(Math.Round(percent, MidpointRounding.AwayFromZero), 0, 100);
    }

    private static CameraDevice BuildCamera(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var occupancy = ReadNumber(snapshot, MatterClusterMapper.ClusterOccupancySensing, AttrOccupancy);
        var chimeSound = ReadStructListName(
            snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrInstalledSounds,
            ReadNumber(snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrSelectedChime));

        var ptzPreset = ReadPresetAtPosition(snapshot);

        const uint av = MatterClusterMapper.ClusterCameraAvStreamManagement;
        const uint ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;
        const string position = MatterClusterMapper.PtzAttrMptzPosition;

        return new CameraDevice(
            id, sourceId, friendlyName, online, ts,
            Motion: occupancy is { } o ? ((int)o & 0x1) != 0 : null,
            PrivacyShutter: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrHardPrivacyModeOn),
            LivestreamPrivacy: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrSoftLivestreamPrivacy),
            RecordingPrivacy: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrSoftRecordingPrivacy),
            NightVision: ReadEnum(snapshot, av, MatterClusterMapper.CameraAttrNightVision, NightVisionToken),
            FrameRate: ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrCurrentFrameRate),
            Pan: ReadStructNumber(snapshot, ptz, position, MptzFieldPan),
            Tilt: ReadStructNumber(snapshot, ptz, position, MptzFieldTilt),
            Zoom: ZoomPercent(ReadStructNumber(snapshot, ptz, position, MptzFieldZoom),
                              ReadNumber(snapshot, ptz, MatterClusterMapper.PtzAttrZoomMax)),
            PtzMoving: ReadNumber(snapshot, ptz, MatterClusterMapper.PtzAttrMovementState) switch
            {
                0 => false,
                1 => true,
                _ => null,
            },
            PtzPreset: ptzPreset,
            ChimeSound: chimeSound,
            MicrophoneMuted: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrMicrophoneMuted),
            MicrophoneVolume: VolumePercent(
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrMicrophoneVolumeLevel),
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrMicrophoneMaxLevel),
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrMicrophoneMinLevel)),
            MicrophoneAgc: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrMicrophoneAgcEnabled),
            SpeakerMuted: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrSpeakerMuted),
            SpeakerVolume: VolumePercent(
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrSpeakerVolumeLevel),
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrSpeakerMaxLevel),
                ReadNumber(snapshot, av, MatterClusterMapper.CameraAttrSpeakerMinLevel)),
            TwoWayTalk: ReadEnum(snapshot, av, MatterClusterMapper.CameraAttrTwoWayTalkSupport, TwoWayTalkToken),
            Recording: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrLocalVideoRecording),
            SnapshotRecording: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrLocalSnapshotRecording),
            NightVisionIllumination: ReadEnum(snapshot, av, MatterClusterMapper.CameraAttrNightVisionIllum, NightVisionToken),
            HdrMode: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrHdrModeEnabled),
            ImageFlipHorizontal: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrImageFlipHorizontal),
            ImageFlipVertical: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrImageFlipVertical),
            ImageRotation: ReadInt(snapshot, av, MatterClusterMapper.CameraAttrImageRotation),
            StatusLight: ReadBool(snapshot, av, MatterClusterMapper.CameraAttrStatusLightEnabled),
            ChimeEnabled: ReadBool(snapshot, MatterClusterMapper.ClusterChime, MatterClusterMapper.ChimeAttrEnabled),
            MotionSensitivity: ReadInt(snapshot, MatterClusterMapper.ClusterZoneManagement, MatterClusterMapper.ZoneAttrSensitivity),
            UnmappedProperties: unmapped)
        {
            Light = MatterCameraMembers.ReadLight(snapshot),
            LightBrightness = MatterCameraMembers.ReadBrightness(snapshot),
        };
    }

    private readonly record struct LightColor(int? Temperature, ColorValue? Color, string? Mode);

    private static LightDevice BuildLight(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped, uint deviceTypeId)
    {
        var isOn = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false;

        int? brightness = null;
        if (ReadNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrCurrentLevel) is { } level)
        {
            brightness = ZclLevelToPercent(level);
        }

        var color = ReadLightColor(snapshot, deviceTypeId);

        return new LightDevice(id, sourceId, friendlyName, online, ts, isOn, brightness, color.Temperature, color.Color,
            UnmappedProperties: unmapped,
            ColorMode: color.Mode);
    }

    private static LightColor ReadLightColor(IReadOnlyDictionary<uint, string> snapshot, uint deviceTypeId)
    {
        if (!snapshot.ContainsKey(MatterClusterMapper.ClusterColorControl)) return default;

        if (MatterClusterMapper.IsWhiteOnlyLight(deviceTypeId))
            return new LightColor(ReadColorTemperature(snapshot), null, MatterClusterMapper.ColorModeTokenColorTemperature);

        var mode = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrColorMode);
        var modeToken = mode is { } cm ? MatterClusterMapper.ColorModeToken((int)cm) : null;
        byte? modeByte = mode is { } m ? (byte)m : null;
        return modeByte switch
        {
            ColorModeColorTemperature => new LightColor(ReadColorTemperature(snapshot), null, modeToken),
            ColorModeHueSaturation => new LightColor(null, ReadHueSaturationColor(snapshot), modeToken),
            _ => new LightColor(null, ReadXyColor(snapshot), modeToken),
        };
    }

    private static int? ReadColorTemperature(IReadOnlyDictionary<uint, string> snapshot)
        => ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrColorTemperatureMireds) is > 0 and { } mireds
            ? MiredsToKelvin(mireds)
            : null;

    private static ColorValue? ReadHueSaturationColor(IReadOnlyDictionary<uint, string> snapshot)
    {
        var hueRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentHue);
        var satRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentSaturation);
        if (hueRaw is not { } hue || satRaw is not { } saturation) return null;

        var hDeg = hue / 254.0 * 360.0;
        var sPct = saturation / 254.0 * 100.0;
        var (r, g, b) = HsToRgb(hDeg, sPct);
        return new ColorValue(r, g, b, ColorModel.HueSaturation, Hue: hDeg, Saturation: sPct);
    }

    private static ColorValue? ReadXyColor(IReadOnlyDictionary<uint, string> snapshot)
    {
        var x = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentX);
        var y = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentY);
        return x is { } xv && y is { } yv ? MatterXyToRgb(xv, yv) : null;
    }

    private static MediaPlayerDevice BuildSpeaker(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var isOn = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff);
        int? volume = ReadNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrCurrentLevel) is { } level
            ? ZclLevelToPercent(level)
            : null;

        return new MediaPlayerDevice(id, sourceId, friendlyName, online, ts,
            Volume: volume,
            IsMuted: isOn is { } on ? !on : null,
            UnmappedProperties: unmapped);
    }

    private static EvChargerDevice BuildEvCharger(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var power = ReadPowerSpec(snapshot);
        return new EvChargerDevice(id, sourceId, friendlyName, online, ts,
            State: MatterEvCharger.ReadState(snapshot),
            ChargingEnabled: MatterEvCharger.ReadChargingEnabled(snapshot),
            MaximumChargeCurrent: MatterEvCharger.ReadMaximumChargeCurrent(snapshot),
            CircuitCapacity: MatterEvCharger.ReadCircuitCapacity(snapshot),
            SessionEnergy: MatterEvCharger.ReadSessionEnergy(snapshot),
            SessionDuration: MatterEvCharger.ReadSessionDuration(snapshot),
            Power: power?.Power,
            Energy: power?.Energy,
            Mode: ReadSelectedModeLabel(snapshot, MatterClusterMapper.ClusterEnergyEvseMode),
            Fault: MatterEvCharger.ReadFault(snapshot),
            StateOfCharge: MatterEvCharger.ReadStateOfCharge(snapshot),
            UnmappedProperties: unmapped);
    }

    private static MediaPlayerDevice BuildVideoPlayer(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped) =>
        new(id, sourceId, friendlyName, online, ts,
            State: MatterVideoPlayer.ReadState(snapshot),
            Volume: ReadNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrCurrentLevel) is { } level
                ? ZclLevelToPercent(level)
                : null,
            UnmappedProperties: unmapped,
            Position: MatterVideoPlayer.ReadPosition(snapshot),
            Duration: MatterVideoPlayer.ReadDuration(snapshot))
        {
            IsOn = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff),
        };

    private static ValveDevice BuildValve(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow = null)
    {
        var currentStateRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveCurrentState);
        bool isOpen = currentStateRaw is { } cs && (int)cs == 1;

        var levelRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveCurrentLevel);
        int? position = levelRaw is { } lv ? (int)Math.Clamp(Math.Round(lv, MidpointRounding.AwayFromZero), 0, 100) : null;

        return new ValveDevice(id, sourceId, friendlyName, online, ts, isOpen,
            Position: position,
            UnmappedProperties: unmapped,
            BatteryLow: batteryLow);
    }

    internal static int ZclLevelToPercent(double level)
    {
        var clamped = Math.Clamp(level, 0, ZclLevelMax);
        return (int)Math.Round(clamped / ZclLevelMax * 100.0, MidpointRounding.AwayFromZero);
    }

    internal static int MiredsToKelvin(double mireds)
    {
        if (mireds <= 0) return 0;
        var kelvin = (int)Math.Round(1_000_000.0 / mireds, MidpointRounding.AwayFromZero);
        return Math.Clamp(kelvin, 1000, 12000);
    }

    internal static double MatterIlluminanceToLux(double measuredValue)
    {
        if (measuredValue <= 0) return 0.0;
        return Math.Round(Math.Pow(10, (measuredValue - 1) / 10000.0), 1, MidpointRounding.AwayFromZero);
    }

    internal static double? ConcentrationToCanonical(double measuredValue, int? measurementUnit, bool targetIsPpm)
    {
        const int UnitPpm   = 0;
        const int UnitPpb   = 1;
        const int UnitPpt   = 2;
        const int UnitMgM3  = 3;
        const int UnitUgM3  = 4;
        const int UnitNgM3  = 5;

        int unit = measurementUnit ?? (targetIsPpm ? UnitPpm : UnitUgM3);

        if (targetIsPpm)
        {
            return unit switch
            {
                UnitPpm => measuredValue,
                UnitPpb => measuredValue / 1_000.0,
                UnitPpt => measuredValue / 1_000_000.0,
                _       => null,
            };
        }
        else
        {
            return unit switch
            {
                UnitUgM3 => measuredValue,
                UnitMgM3 => measuredValue * 1_000.0,
                UnitNgM3 => measuredValue / 1_000.0,
                _        => null,
            };
        }
    }

    internal static double? RadonToCanonical(double measuredValue, int? measurementUnit)
    {
        const int UnitBqM3 = 7;
        return (measurementUnit ?? UnitBqM3) == UnitBqM3 ? measuredValue : null;
    }

    internal static ColorValue MatterXyToRgb(double rawX, double rawY)
    {
        double x = Math.Clamp(rawX / 65535.0, 0, 1);
        double y = Math.Clamp(rawY / 65535.0, 0, 1);
        if (y <= 0)
        {
            return new ColorValue(0, 0, 0, ColorModel.Xy, X: x, Y: y);
        }

        double bigY = 1.0;
        double bigX = (x / y) * bigY;
        double bigZ = ((1 - x - y) / y) * bigY;

        double r = bigX * 3.2406 + bigY * -1.5372 + bigZ * -0.4986;
        double g = bigX * -0.9689 + bigY * 1.8758 + bigZ * 0.0415;
        double b = bigX * 0.0557 + bigY * -0.2040 + bigZ * 1.0570;

        double max = Math.Max(r, Math.Max(g, b));
        if (max > 1.0) { r /= max; g /= max; b /= max; }

        return new ColorValue(
            Companding(r), Companding(g), Companding(b),
            ColorModel.Xy, X: x, Y: y);

        static byte Companding(double c)
        {
            c = Math.Clamp(c, 0, 1);
            double v = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
        }
    }

    internal static (byte R, byte G, byte B) HsToRgb(double hDeg, double sPct)
    {
        double h = hDeg % 360.0;
        double s = Math.Clamp(sPct / 100.0, 0, 1);
        double c = s;
        double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
        double m = 1.0 - c;
        double r1, g1, b1;
        if      (h < 60)  { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else              { r1 = c; g1 = 0; b1 = x; }
        return (
            (byte)Math.Round(Math.Clamp(r1 + m, 0, 1) * 255, MidpointRounding.AwayFromZero),
            (byte)Math.Round(Math.Clamp(g1 + m, 0, 1) * 255, MidpointRounding.AwayFromZero),
            (byte)Math.Round(Math.Clamp(b1 + m, 0, 1) * 255, MidpointRounding.AwayFromZero));
    }

    internal static (double Hue, double Saturation) RgbToHs(byte red, byte green, byte blue)
    {
        int max = Math.Max(red, Math.Max(green, blue));
        double delta = max - Math.Min(red, Math.Min(green, blue));
        if (delta == 0) return (0, 0);

        var sector = max switch
        {
            _ when max == red => (green - blue) / delta,
            _ when max == green => (blue - red) / delta + 2,
            _ => (red - green) / delta + 4,
        };

        return ((sector * 60 + 360) % 360, delta / max * 100);
    }

    private static int? ReadInt(IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId)
        => ReadNumber(snapshot, clusterId, attrId) is { } v ? (int)v : null;

    private const string AttrOperationalState = "4";
    private const string AttrModeSupportedModes = "0";
    private const string AttrModeCurrentMode = "1";
    private const string ModeOptionLabelField = "0";
    private const string ModeOptionModeField = "1";
    private const string ModeOptionTagsField = "2";
    private const string ModeTagValueField = "1";
    private const string ModeTagMfgCodeField = "0";

    internal const int RvcRunModeTagIdle     = 0x4000;
    internal const int RvcRunModeTagCleaning = 0x4001;

    private static readonly IReadOnlyDictionary<int, string> RvcOperationalStateToken =
        new Dictionary<int, string>
        {
            [0x00] = VacuumActivityTokens.Idle,
            [0x01] = VacuumActivityTokens.Cleaning,
            [0x02] = VacuumActivityTokens.Paused,
            [0x03] = VacuumActivityTokens.Error,
            [0x40] = VacuumActivityTokens.Returning,
            [0x41] = VacuumActivityTokens.Docked,
            [0x42] = VacuumActivityTokens.Docked,
            [0x43] = VacuumActivityTokens.Docked,
            [0x44] = VacuumActivityTokens.Docked,
            [0x45] = VacuumActivityTokens.Docked,
            [0x46] = VacuumActivityTokens.Idle,
        };

    internal static string? ReadSelectedModeLabel(IReadOnlyDictionary<uint, string> snapshot, uint clusterId)
        => ReadSelectedMode(snapshot, clusterId, out var label, out _) ? label : null;

    private static IReadOnlyList<int> ReadSelectedModeTags(IReadOnlyDictionary<uint, string> snapshot, uint clusterId)
        => ReadSelectedMode(snapshot, clusterId, out _, out var tags) ? tags : [];

    private static bool ReadSelectedMode(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId,
        out string? label, out IReadOnlyList<int> tags)
    {
        label = null;
        tags = [];

        var current = ReadNumber(snapshot, clusterId, AttrModeCurrentMode);
        if (current is null) return false;
        if (!TryGetArrayAttribute(snapshot, clusterId, AttrModeSupportedModes, out var modes)) return false;

        foreach (var option in modes.EnumerateArray())
        {
            if (!TryGetModeValue(option, out var mode) || (int)mode != (int)current.Value) continue;

            label = ReadModeLabel(option);
            tags = ReadModeTags(option, standardTagsOnly: false);
            return true;
        }

        return false;
    }

    private static bool TryGetModeValue(JsonElement option, out double mode)
    {
        mode = 0;
        return option.ValueKind == JsonValueKind.Object
            && option.TryGetProperty(ModeOptionModeField, out var modeEl)
            && modeEl.TryGetDouble(out mode);
    }

    private static string? ReadModeLabel(JsonElement option)
        => option.TryGetProperty(ModeOptionLabelField, out var labelEl) && labelEl.ValueKind == JsonValueKind.String
            ? labelEl.GetString()
            : null;

    private static List<int> ReadModeTags(JsonElement option, bool standardTagsOnly)
    {
        var found = new List<int>();
        if (!option.TryGetProperty(ModeOptionTagsField, out var tagsEl) || tagsEl.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var tag in tagsEl.EnumerateArray())
        {
            if (tag.ValueKind == JsonValueKind.Object &&
                !(standardTagsOnly && tag.TryGetProperty(ModeTagMfgCodeField, out _)) &&
                tag.TryGetProperty(ModeTagValueField, out var valueEl) &&
                valueEl.TryGetDouble(out var value))
            {
                found.Add((int)value);
            }
        }

        return found;
    }

    private static string? FoldVacuumActivity(IReadOnlyDictionary<uint, string> snapshot)
    {
        if (ReadNumber(snapshot, MatterClusterMapper.ClusterRvcOperationalState, AttrOperationalState) is not null)
        {
            return ReadEnum(snapshot, MatterClusterMapper.ClusterRvcOperationalState,
                AttrOperationalState, RvcOperationalStateToken);
        }

        var tags = ReadSelectedModeTags(snapshot, MatterClusterMapper.ClusterRvcRunMode);
        if (tags.Contains(RvcRunModeTagCleaning)) return VacuumActivityTokens.Cleaning;
        if (tags.Contains(RvcRunModeTagIdle)) return VacuumActivityTokens.Idle;
        return null;
    }

    internal static int? FindModeOrdinalByTag(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, int tag)
        => FindModeOrdinal(snapshot, clusterId, (label, tags) => tags.Contains(tag));

    internal static int? FindModeOrdinalByLabel(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string label)
        => FindModeOrdinal(snapshot, clusterId, (candidate, _) => string.Equals(candidate, label, StringComparison.Ordinal));

    internal static bool IsVacuumPaused(IReadOnlyDictionary<uint, string> snapshot)
        => ReadNumber(snapshot, MatterClusterMapper.ClusterRvcOperationalState, AttrOperationalState) is { } state
           && (int)state == 0x02;

    private static int? FindModeOrdinal(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId,
        Func<string?, IReadOnlyList<int>, bool> matches)
    {
        if (!TryGetArrayAttribute(snapshot, clusterId, AttrModeSupportedModes, out var modes)) return null;

        foreach (var option in modes.EnumerateArray())
        {
            if (!TryGetModeValue(option, out var mode)) continue;

            if (matches(ReadModeLabel(option), ReadModeTags(option, standardTagsOnly: true))) return (int)mode;
        }

        return null;
    }

    internal static bool? ReadBool(IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId)
    {
        if (!TryGetAttribute(snapshot, clusterId, attrId, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => el.TryGetDouble(out var n) && n != 0,
            _ => null,
        };
    }

    private static double? ReadNumber(IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId)
    {
        if (!TryGetAttribute(snapshot, clusterId, attrId, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetDouble(out var n) => n,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            JsonValueKind.String when double.TryParse(el.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }

    private static double? ReadStructNumber(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId, string fieldId)
    {
        if (!TryGetAttribute(snapshot, clusterId, attrId, out var el)) return null;
        if (el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty(fieldId, out var field)) return null;
        return field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var n) ? n : null;
    }

    private static string? ReadEnum(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId,
        IReadOnlyDictionary<int, string> tokenMap)
    {
        var n = ReadNumber(snapshot, clusterId, attrId);
        if (n is null) return null;
        return tokenMap.TryGetValue((int)n.Value, out var token) ? token : null;
    }

    private static string? ReadStructListName(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId, double? wantedId)
    {
        if (wantedId is not { } id) return null;
        if (!TryGetArrayAttribute(snapshot, clusterId, attrId, out var list)) return null;
        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty(MatterClusterMapper.PresetFieldId, out var entryId)) continue;
            if (entryId.ValueKind != JsonValueKind.Number || !entryId.TryGetDouble(out var n) || n != id) continue;
            if (!entry.TryGetProperty(MatterClusterMapper.PresetFieldName, out var name)) continue;
            return name.ValueKind == JsonValueKind.String ? name.GetString() : null;
        }
        return null;
    }

    private static string? ReadPresetAtPosition(IReadOnlyDictionary<uint, string> snapshot)
    {
        var here = ReadPtzPosition(snapshot);
        if (here is null) return null;
        if (!TryGetArrayAttribute(snapshot, MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
                MatterClusterMapper.PtzAttrMptzPresets, out var list))
        {
            return null;
        }

        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty(PresetFieldSettings, out var settings)
                || !PresetSettingsMatch(settings, here))
            {
                continue;
            }

            if (entry.TryGetProperty(MatterClusterMapper.PresetFieldName, out var name)
                && name.ValueKind == JsonValueKind.String)
            {
                return name.GetString();
            }
        }

        return null;
    }

    private static readonly string[] PtzAxes = [MptzFieldPan, MptzFieldTilt, MptzFieldZoom];

    private static double[]? ReadPtzPosition(IReadOnlyDictionary<uint, string> snapshot)
    {
        var here = new double[PtzAxes.Length];
        for (var i = 0; i < PtzAxes.Length; i++)
        {
            var axis = ReadStructNumber(snapshot, MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
                MatterClusterMapper.PtzAttrMptzPosition, PtzAxes[i]);
            if (axis is not { } value) return null;
            here[i] = value;
        }

        return here;
    }

    private static bool PresetSettingsMatch(JsonElement settings, double[] here)
    {
        if (settings.ValueKind != JsonValueKind.Object) return false;

        for (var i = 0; i < PtzAxes.Length; i++)
        {
            if (!settings.TryGetProperty(PtzAxes[i], out var axis)
                || axis.ValueKind != JsonValueKind.Number
                || !axis.TryGetDouble(out var n)
                || n.CompareTo(here[i]) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetArrayAttribute(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId, out JsonElement list)
        => TryGetAttribute(snapshot, clusterId, attrId, out list) && list.ValueKind == JsonValueKind.Array;

    private static bool TryGetAttribute(
        IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId, out JsonElement element)
    {
        element = default;
        var scope = ActiveParseScope;
        if (scope is not null)
        {
            var parsed = scope.Get(snapshot, clusterId);
            if (parsed is null || parsed.RootElement.ValueKind != JsonValueKind.Object ||
                !parsed.RootElement.TryGetProperty(attrId, out var found)) return false;
            element = found;
            return true;
        }
        if (!snapshot.TryGetValue(clusterId, out var json) || string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = ParseCounted(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(attrId, out var found)) return false;
            element = found.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static double? ReadEemCumulativeEnergyImported(IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterElectricalEnergyMeasurement, out var clusterJson)
            || string.IsNullOrEmpty(clusterJson))
        {
            return null;
        }
        try { using var document = ParseCounted(clusterJson); return ReadEemCumulativeEnergyImported(document.RootElement); }
        catch (JsonException) { return null; }
    }

    internal static double? ReadEemCumulativeEnergyImported(
        JsonElement root)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty(AttrEemCumulativeEnergyImported, out var attrEl)) return null;
            if (attrEl.ValueKind != JsonValueKind.Object) return null;
            if (!attrEl.TryGetProperty(EemStructFieldEnergy, out var fieldEl)) return null;
            if (!fieldEl.TryGetDouble(out var mwh)) return null;
            return mwh / MilliwattHoursPerWattHour;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<CanonicalUnmappedProperty>? FilterUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        if (unmapped is null) return null;
        var meaningful = unmapped
            .Where(p => !p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal))
            .ToList();
        return meaningful.Count > 0 ? meaningful : null;
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? AppendBatteryUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? existing,
        double? batteryLevel,
        bool? batteryLow)
    {
        if (batteryLevel is null && batteryLow is null) return existing;

        var result = existing is null
            ? new List<CanonicalUnmappedProperty>()
            : new List<CanonicalUnmappedProperty>(existing);

        if (batteryLevel is { } level)
        {
            result.Add(new CanonicalUnmappedProperty(
                Key: MatterClusterMapper.BatteryPercentUnmappedKey,
                ValueType: UnmappedPropertyValueType.Number,
                CurrentValue: level.ToString(System.Globalization.CultureInfo.InvariantCulture),
                DisplayName: "Battery",
                AllowedValues: null,
                Writable: false,
                Unit: "%",
                Description: "Matter PowerSource cluster (0x002F) BatPercentRemaining, converted from half-percents."));
        }

        if (batteryLow is { } low)
        {
            result.Add(new CanonicalUnmappedProperty(
                Key: MatterClusterMapper.BatteryLowUnmappedKey,
                ValueType: UnmappedPropertyValueType.Boolean,
                CurrentValue: low ? "true" : "false",
                DisplayName: "Battery Low",
                AllowedValues: null,
                Writable: false,
                Unit: null,
                Description: "Matter PowerSource cluster (0x002F) BatChargeLevel reports Warning or Critical."));
        }

        return result;
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? AppendBooleanStateUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? existing,
        bool? stateValue)
    {
        if (stateValue is not { } state) return existing;

        var entry = new CanonicalUnmappedProperty(
            Key: MatterClusterMapper.BooleanStateUnmappedKey,
            ValueType: UnmappedPropertyValueType.Boolean,
            CurrentValue: state ? "true" : "false",
            DisplayName: "Matter Boolean State",
            AllowedValues: null,
            Writable: false,
            Unit: null,
            Description: MatterClusterMapper.BooleanStateUnmappedDescription);

        if (existing is null) return [entry];
        return new List<CanonicalUnmappedProperty>(existing) { entry };
    }

    private static List<CanonicalUnmappedProperty> AppendAirQualityEnumUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? existing, int ordinal)
    {
        var entry = new CanonicalUnmappedProperty(
            Key: MatterClusterMapper.AirQualityEnumUnmappedKey,
            ValueType: UnmappedPropertyValueType.Number,
            CurrentValue: ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DisplayName: "Matter Air Quality (enum 1–6)",
            AllowedValues: null,
            Writable: false,
            Unit: null,
            Description: "Matter AirQuality cluster (0x005B) AirQualityEnum ordinal: 1=Good … 6=ExtremelyPoor. "
                       + "Not mapped to AirQualityIndex (that slot is a 0–500 US-AQI scale).");

        if (existing is null) return [entry];
        var result = new List<CanonicalUnmappedProperty>(existing) { entry };
        return result;
    }
}
