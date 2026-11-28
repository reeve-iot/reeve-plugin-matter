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

    private static readonly IReadOnlyDictionary<int, string> FanModeToken = new Dictionary<int, string>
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

    private static readonly IReadOnlyDictionary<int, string> AlarmStateToken = new Dictionary<int, string>
    {
        [0] = AlarmStateTokens.Normal,
        [1] = AlarmStateTokens.Warning,
        [2] = AlarmStateTokens.Critical,
    };

    private static readonly IReadOnlyDictionary<int, string> SensitivityToken = new Dictionary<int, string>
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

    private static readonly IReadOnlyDictionary<int, string> ValveStateTokenMap = new Dictionary<int, string>();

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

    private static CanonicalDevice? TranslateCore(
        Guid id, string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> snapshot,
        bool online, DateTimeOffset? lastUpdateUtc, uint deviceTypeId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var clusters = new HashSet<uint>(snapshot.Keys);
        var unmapped = (IReadOnlyList<CanonicalUnmappedProperty>?)null;

        if (clusters.Contains(MatterClusterMapper.ClusterBooleanState) &&
            deviceTypeId != MatterClusterMapper.DeviceTypeContactSensor &&
            deviceTypeId != MatterClusterMapper.DeviceTypeWaterLeakDetector)
        {
            unmapped = AppendBooleanStateUnmapped(
                unmapped, ReadBool(snapshot, MatterClusterMapper.ClusterBooleanState, AttrBooleanStateValue));
        }

        bool    hasPowerSource = clusters.Contains(MatterClusterMapper.ClusterPowerSource);
        double? batteryLevel   = null;
        bool?   batteryLow     = null;
        if (hasPowerSource)
        {
            var batPctRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterPowerSource, AttrBatPercentRemaining);
            if (batPctRaw is not null) batteryLevel = batPctRaw.Value / 2.0;

            var batLevelRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterPowerSource, AttrBatChargeLevel);
            if (batLevelRaw is not null) batteryLow = (int)batLevelRaw.Value >= 1;
        }
        var unmappedForLightSwitch = hasPowerSource
            ? AppendBatteryUnmapped(unmapped, batteryLevel, batteryLow)
            : unmapped;

        switch (MatterClusterMapper.ClassOf(deviceTypeId, clusters))
        {
            case MatterClusterMapper.DeviceClass.Camera:
                return BuildCamera(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped);
            case MatterClusterMapper.DeviceClass.Vacuum:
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
            case MatterClusterMapper.DeviceClass.Light:
                return clusters.Contains(MatterClusterMapper.ClusterOnOff)
                    ? BuildLight(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmappedForLightSwitch)
                    : null;
            case MatterClusterMapper.DeviceClass.Switch:
                return clusters.Contains(MatterClusterMapper.ClusterOnOff)
                    ? BuildSwitch(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmappedForLightSwitch)
                    : null;
            case MatterClusterMapper.DeviceClass.SceneController:
                return new SceneControllerDevice(id, sourceId, friendlyName, online, lastUpdateUtc,
                    UnmappedProperties: unmapped, BatteryLevel: batteryLevel, BatteryLow: batteryLow);
            case MatterClusterMapper.DeviceClass.Climate:
                return BuildClimate(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow);
            case MatterClusterMapper.DeviceClass.SmokeCoAlarm:
                return BuildSmokeCoAlarm(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow);
            case MatterClusterMapper.DeviceClass.Cover:
                return BuildCover(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow);
            case MatterClusterMapper.DeviceClass.Lock:
                return BuildLock(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLevel, batteryLow);
            case MatterClusterMapper.DeviceClass.Fan:
                return BuildFan(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow);
            case MatterClusterMapper.DeviceClass.Valve:
                return BuildValve(id, sourceId, friendlyName, snapshot, online, lastUpdateUtc, unmapped, batteryLow);
        }

        {
            bool anySensorCluster = false;
            double? temperature  = null;
            double? humidity     = null;
            bool?   occupancy    = null;
            double? illuminance  = null;
            double? power        = null;
            double? voltage      = null;
            double? current      = null;
            double? co2          = null;
            double? pm25         = null;
            double? formaldehyde = null;
            double? pm1          = null;
            double? pm10         = null;
            double? voc          = null;
            double? pressure     = null;
            double? flow         = null;
            double? soilMoisture = null;
            double? carbonMonoxide  = null;
            double? nitrogenDioxide = null;
            double? ozone           = null;
            double? radon           = null;

            if (clusters.Contains(MatterClusterMapper.ClusterTemperatureMeasurement))
            {
                anySensorCluster = true;
                var v = ReadNumber(snapshot, MatterClusterMapper.ClusterTemperatureMeasurement, AttrMeasuredValue);
                temperature = v is { } x ? x / CentiDegreePerDegree : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterRelativeHumidityMeasurement))
            {
                anySensorCluster = true;
                var v = ReadNumber(snapshot, MatterClusterMapper.ClusterRelativeHumidityMeasurement, AttrMeasuredValue);
                humidity = v is { } x ? x / CentiDegreePerDegree : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterOccupancySensing))
            {
                anySensorCluster = true;
                var v = ReadNumber(snapshot, MatterClusterMapper.ClusterOccupancySensing, AttrOccupancy);
                occupancy = v is { } x ? ((int)x & 0x1) != 0 : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterIlluminanceMeasurement))
            {
                anySensorCluster = true;
                var v = ReadNumber(snapshot, MatterClusterMapper.ClusterIlluminanceMeasurement, AttrMeasuredValue);
                illuminance = v is { } raw ? MatterIlluminanceToLux(raw) : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterElectricalPowerMeasurement))
            {
                anySensorCluster = true;
                var rawPower   = ReadNumber(snapshot, MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActivePower);
                var rawVoltage = ReadNumber(snapshot, MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmVoltage);
                var rawCurrent = ReadNumber(snapshot, MatterClusterMapper.ClusterElectricalPowerMeasurement, AttrEpmActiveCurrent);
                power   = rawPower   is { } pw ? pw   / 1000.0 : null;
                voltage = rawVoltage is { } vt ? vt   / 1000.0 : null;
                current = rawCurrent is { } cr ? cr   / 1000.0 : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterCarbonDioxideConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonDioxideConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonDioxideConcentration, AttrConcentrationMeasurementUnit);
                co2 = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: true) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterPm25Concentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterPm25Concentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterPm25Concentration, AttrConcentrationMeasurementUnit);
                pm25 = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterFormaldehydeConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterFormaldehydeConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterFormaldehydeConcentration, AttrConcentrationMeasurementUnit);
                formaldehyde = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterPm1Concentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterPm1Concentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterPm1Concentration, AttrConcentrationMeasurementUnit);
                pm1 = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterPm10Concentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterPm10Concentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterPm10Concentration, AttrConcentrationMeasurementUnit);
                pm10 = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterTvocConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterTvocConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterTvocConcentration, AttrConcentrationMeasurementUnit);
                voc = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterCarbonMonoxideConcentration)
                && !clusters.Contains(MatterClusterMapper.ClusterSmokeCoAlarm))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasurementUnit);
                carbonMonoxide = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: true) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterNitrogenDioxideConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterNitrogenDioxideConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterNitrogenDioxideConcentration, AttrConcentrationMeasurementUnit);
                nitrogenDioxide = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterOzoneConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterOzoneConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterOzoneConcentration, AttrConcentrationMeasurementUnit);
                ozone = rawVal is { } v ? ConcentrationToCanonical(v, rawUnit is { } u ? (int)u : null, targetIsPpm: false) : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterRadonConcentration))
            {
                anySensorCluster = true;
                var rawVal  = ReadNumber(snapshot, MatterClusterMapper.ClusterRadonConcentration, AttrConcentrationMeasuredValue);
                var rawUnit = ReadNumber(snapshot, MatterClusterMapper.ClusterRadonConcentration, AttrConcentrationMeasurementUnit);
                radon = rawVal is { } v ? RadonToCanonical(v, rawUnit is { } u ? (int)u : null) : null;
            }

            if (clusters.Contains(MatterClusterMapper.ClusterPressureMeasurement))
            {
                anySensorCluster = true;
                pressure = ReadNumber(snapshot, MatterClusterMapper.ClusterPressureMeasurement, AttrMeasuredValue);
            }
            if (clusters.Contains(MatterClusterMapper.ClusterFlowMeasurement))
            {
                anySensorCluster = true;
                var v = ReadNumber(snapshot, MatterClusterMapper.ClusterFlowMeasurement, AttrMeasuredValue);
                flow = v is { } x ? x / 10.0 : null;
            }
            if (clusters.Contains(MatterClusterMapper.ClusterSoilMeasurement))
            {
                anySensorCluster = true;
                soilMoisture = ReadNumber(snapshot, MatterClusterMapper.ClusterSoilMeasurement, AttrSoilMoistureMeasuredValue);
            }

            double? energy = null;
            if (clusters.Contains(MatterClusterMapper.ClusterElectricalEnergyMeasurement))
            {
                anySensorCluster = true;
                energy = ReadEemCumulativeEnergyImported(ScopedCluster(snapshot, MatterClusterMapper.ClusterElectricalEnergyMeasurement));
            }

            int? airQualityEnumOrdinal = null;
            if (clusters.Contains(MatterClusterMapper.ClusterAirQuality))
            {
                anySensorCluster = true;
                var rawOrdinal = ReadNumber(snapshot, MatterClusterMapper.ClusterAirQuality, AttrAirQuality);
                if (rawOrdinal is { } ord && (int)ord >= 1 && (int)ord <= 6)
                    airQualityEnumOrdinal = (int)ord;
            }

            bool? contactOpen = null;
            bool? leakDetected = null;
            if (clusters.Contains(MatterClusterMapper.ClusterBooleanState) &&
                deviceTypeId is MatterClusterMapper.DeviceTypeContactSensor or MatterClusterMapper.DeviceTypeWaterLeakDetector)
            {
                anySensorCluster = true;
                var raw = ReadBool(snapshot, MatterClusterMapper.ClusterBooleanState, AttrBooleanStateValue);
                if (deviceTypeId == MatterClusterMapper.DeviceTypeContactSensor) contactOpen = raw is { } b ? !b : null;
                else leakDetected = raw;
            }

            var sensorUnmapped = airQualityEnumOrdinal is { } aqOrd
                ? FilterUnmapped(AppendAirQualityEnumUnmapped(unmapped, aqOrd))
                : unmapped;

            if (anySensorCluster)
            {
                return new SensorDevice(id, sourceId, friendlyName, online, lastUpdateUtc,
                    ContactOpen:      contactOpen,
                    LeakDetected:     leakDetected,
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
                };
            }
        }

        return null;
    }

    private static CanonicalDevice BuildClimate(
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

        return new ClimateDevice(
            id, sourceId, friendlyName, online, lastUpdateUtc,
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

    private static CanonicalDevice BuildSmokeCoAlarm(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        double? batteryLevel, bool? batteryLow)
    {
        var smokeStateRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoSmokeState);
        var coStateRaw    = ReadNumber(snapshot, MatterClusterMapper.ClusterSmokeCoAlarm, AttrSmokeCoCoState);

        bool? smokeDetected = smokeStateRaw is { } sm ? (int)sm != 0 : null;
        bool? coDetected    = coStateRaw    is { } co ? (int)co != 0 : null;

        int? highestAlarm = null;
        if (smokeStateRaw is { } sr) highestAlarm = highestAlarm is null ? (int)sr : Math.Max(highestAlarm.Value, (int)sr);
        if (coStateRaw    is { } cr) highestAlarm = highestAlarm is null ? (int)cr : Math.Max(highestAlarm.Value, (int)cr);
        string? alarmState = highestAlarm is { } ha
            ? (AlarmStateToken.TryGetValue(ha, out var tok) ? tok : null)
            : null;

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
            CoPpm:         ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasuredValue) is { } coRaw
                ? ConcentrationToCanonical(coRaw,
                    ReadNumber(snapshot, MatterClusterMapper.ClusterCarbonMonoxideConcentration, AttrConcentrationMeasurementUnit) is { } coUnit ? (int)coUnit : null,
                    targetIsPpm: true)
                : null,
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

    private static CanonicalDevice BuildCover(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? lastUpdateUtc,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow)
    {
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

    private static CanonicalDevice BuildLock(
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

    private static CanonicalDevice BuildFan(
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

        return new FanDevice(id, sourceId, friendlyName, online, lastUpdateUtc, isOn, fanMode,
            Percent: percent,
            UnmappedProperties: unmapped,
            Direction: direction,
            BatteryLow: batteryLow);
    }

    private static CanonicalDevice BuildSwitch(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var on = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false;
        var channels = new List<SwitchChannel> { new(1, on, "On/Off") };
        return new SwitchDevice(id, sourceId, friendlyName, online, ts, channels,
            UnmappedProperties: unmapped);
    }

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

    private static CanonicalDevice BuildCamera(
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
            UnmappedProperties: unmapped);
    }

    private static CanonicalDevice BuildLight(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        var isOn = ReadBool(snapshot, MatterClusterMapper.ClusterOnOff, AttrOnOff) ?? false;

        int? brightness = null;
        if (ReadNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrCurrentLevel) is { } level)
        {
            brightness = ZclLevelToPercent(level);
        }

        int? colorTemp = null;
        ColorValue? color = null;
        string? colorMode = null;
        if (snapshot.ContainsKey(MatterClusterMapper.ClusterColorControl))
        {
            var mode = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrColorMode);
            colorMode = mode is { } cm ? MatterClusterMapper.ColorModeToken((int)cm) : null;
            if (mode is { } m && (byte)m == ColorModeColorTemperature)
            {
                if (ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrColorTemperatureMireds) is > 0 and { } mireds)
                {
                    colorTemp = MiredsToKelvin(mireds);
                }
            }
            else if (mode is { } m2 && (byte)m2 == ColorModeHueSaturation)
            {
                var hueRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentHue);
                var satRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentSaturation);
                if (hueRaw is { } hv && satRaw is { } sv)
                {
                    var hDeg = hv / 254.0 * 360.0;
                    var sPct = sv / 254.0 * 100.0;
                    var (r, g, b) = HsToRgb(hDeg, sPct);
                    color = new ColorValue(r, g, b, ColorModel.HueSaturation, Hue: hDeg, Saturation: sPct);
                }
            }
            else
            {
                var x = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentX);
                var y = ReadNumber(snapshot, MatterClusterMapper.ClusterColorControl, AttrCurrentY);
                if (x is { } xv && y is { } yv)
                {
                    color = MatterXyToRgb(xv, yv);
                }
            }
        }

        return new LightDevice(id, sourceId, friendlyName, online, ts, isOn, brightness, colorTemp, color,
            UnmappedProperties: unmapped,
            ColorMode: colorMode);
    }

    private static CanonicalDevice BuildValve(
        Guid id, string sourceId, string friendlyName,
        IReadOnlyDictionary<uint, string> snapshot, bool online, DateTimeOffset? ts,
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped,
        bool? batteryLow = null)
    {
        var currentStateRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveCurrentState);
        bool isOpen = currentStateRaw is { } cs && (int)cs == 1;
        string? valveState = currentStateRaw is { } vs && ValveStateTokenMap.TryGetValue((int)vs, out var tok) ? tok : null;

        var levelRaw = ReadNumber(snapshot, MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveCurrentLevel);
        int? position = levelRaw is { } lv ? (int)Math.Clamp(Math.Round(lv, MidpointRounding.AwayFromZero), 0, 100) : null;

        return new ValveDevice(id, sourceId, friendlyName, online, ts, isOpen,
            State: valveState,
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
        if (!TryGetAttribute(snapshot, clusterId, AttrModeSupportedModes, out var modes)) return false;
        if (modes.ValueKind != JsonValueKind.Array) return false;

        foreach (var option in modes.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.Object) continue;
            if (!option.TryGetProperty(ModeOptionModeField, out var modeEl)) continue;
            if (!modeEl.TryGetDouble(out var mode) || (int)mode != (int)current.Value) continue;

            if (option.TryGetProperty(ModeOptionLabelField, out var labelEl) &&
                labelEl.ValueKind == JsonValueKind.String)
            {
                label = labelEl.GetString();
            }

            var found = new List<int>();
            if (option.TryGetProperty(ModeOptionTagsField, out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in tagsEl.EnumerateArray())
                {
                    if (tag.ValueKind == JsonValueKind.Object &&
                        tag.TryGetProperty(ModeTagValueField, out var valueEl) &&
                        valueEl.TryGetDouble(out var value))
                    {
                        found.Add((int)value);
                    }
                }
            }

            tags = found;
            return true;
        }

        return false;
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
        if (!TryGetAttribute(snapshot, clusterId, AttrModeSupportedModes, out var modes)) return null;
        if (modes.ValueKind != JsonValueKind.Array) return null;

        foreach (var option in modes.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.Object) continue;
            if (!option.TryGetProperty(ModeOptionModeField, out var modeEl)) continue;
            if (!modeEl.TryGetDouble(out var mode)) continue;

            var label = option.TryGetProperty(ModeOptionLabelField, out var labelEl) &&
                        labelEl.ValueKind == JsonValueKind.String
                ? labelEl.GetString()
                : null;

            var tags = new List<int>();
            if (option.TryGetProperty(ModeOptionTagsField, out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tagEl in tagsEl.EnumerateArray())
                {
                    if (tagEl.ValueKind == JsonValueKind.Object &&
                        !tagEl.TryGetProperty(ModeTagMfgCodeField, out _) &&
                        tagEl.TryGetProperty(ModeTagValueField, out var valueEl) &&
                        valueEl.TryGetDouble(out var value))
                    {
                        tags.Add((int)value);
                    }
                }
            }

            if (matches(label, tags)) return (int)mode;
        }

        return null;
    }

    private static bool? ReadBool(IReadOnlyDictionary<uint, string> snapshot, uint clusterId, string attrId)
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
        if (!TryGetAttribute(snapshot, clusterId, attrId, out var list)) return null;
        if (list.ValueKind != JsonValueKind.Array) return null;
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
        const uint ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;
        var axes = new[] { MptzFieldPan, MptzFieldTilt, MptzFieldZoom };
        var here = new double[axes.Length];
        for (var i = 0; i < axes.Length; i++)
        {
            if (ReadStructNumber(snapshot, ptz, MatterClusterMapper.PtzAttrMptzPosition, axes[i]) is not { } v)
                return null;
            here[i] = v;
        }

        if (!TryGetAttribute(snapshot, ptz, MatterClusterMapper.PtzAttrMptzPresets, out var list)) return null;
        if (list.ValueKind != JsonValueKind.Array) return null;

        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty(PresetFieldSettings, out var settings)
                || settings.ValueKind != JsonValueKind.Object) continue;

            var matches = true;
            for (var i = 0; i < axes.Length && matches; i++)
            {
                matches = settings.TryGetProperty(axes[i], out var axis)
                    && axis.ValueKind == JsonValueKind.Number
                    && axis.TryGetDouble(out var n)
                    && n == here[i];
            }
            if (!matches) continue;
            if (!entry.TryGetProperty(MatterClusterMapper.PresetFieldName, out var name)) continue;
            if (name.ValueKind == JsonValueKind.String) return name.GetString();
        }
        return null;
    }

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

    internal static double? ReadEemCumulativeEnergyImported(JsonElement root)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty(AttrEemCumulativeEnergyImported, out var attrEl)) return null;
            if (attrEl.ValueKind != JsonValueKind.Object) return null;
            if (!attrEl.TryGetProperty(EemStructFieldEnergy, out var fieldEl)) return null;
            if (!fieldEl.TryGetDouble(out var mwh)) return null;
            return mwh / 1_000_000.0;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? FilterUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? unmapped)
    {
        if (unmapped is null) return null;
        var meaningful = unmapped
            .Where(p => !p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal))
            .ToList();
        return meaningful.Count > 0 ? meaningful : null;
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? BuildUnmapped(
        HashSet<uint> clusters, IReadOnlyDictionary<uint, string> snapshot)
    {
        List<CanonicalUnmappedProperty>? result = null;
        foreach (var clusterId in clusters)
        {
            if (MatterClusterMapper.IsMappedCluster(clusterId)) continue;
            result ??= new List<CanonicalUnmappedProperty>();
            result.Add(new CanonicalUnmappedProperty(
                Key: $"matter_cluster_0x{clusterId:X4}",
                ValueType: UnmappedPropertyValueType.Json,
                CurrentValue: snapshot.GetValueOrDefault(clusterId),
                DisplayName: $"Matter Cluster 0x{clusterId:X4}",
                AllowedValues: null,
                Writable: false,
                Unit: null,
                Description: null));
        }
        return result;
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

    private static IReadOnlyList<CanonicalUnmappedProperty> AppendAirQualityEnumUnmapped(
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
