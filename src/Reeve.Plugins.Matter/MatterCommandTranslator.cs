using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

public readonly record struct WithheldValue(string Key, WithheldReason Reason);

public enum WithheldReason
{
    RefusedMidRun,

    NothingSelected,
}

public static class MatterCommandTranslator
{
    private const uint AttrOnOff = 0x0000;

    private const uint AttrCurrentLevel = 0x0000;

    private const uint AttrColorControlCurrentHue        = 0x0000;
    private const uint AttrColorControlCurrentSaturation = 0x0001;
    private const uint AttrColorTemperatureMireds = 0x0007;
    private const uint AttrCurrentX = 0x0003;
    private const uint AttrCurrentY = 0x0004;

    private const uint AttrOccupiedCoolingSetpoint = 0x0011;
    private const uint AttrOccupiedHeatingSetpoint = 0x0012;
    private const uint AttrSystemMode = 0x001C;

    private const uint AttrKeypadLockout = 0x0001;
    private const int KeypadLockoutNone = 0;
    private const int KeypadLockoutDefaultLevel = 1;

    private const uint AttrTargetPositionLiftPercent100ths = 0x000B;
    private const uint AttrTargetPositionTiltPercent100ths = 0x000C;

    private const uint AttrDoorLockTargetState = 0x0000;

    private const uint AttrFanMode = 0x0000;
    private const uint AttrFanPercentSetting = 0x0002;
    private const uint AttrFanAirflowDirection = 0x000B;

    private const uint AttrValveTargetState = 0x0001;

    private const int ZclLevelMax = 254;

    private const double CentiDegreePerDegree = 100.0;

    internal static readonly IReadOnlyDictionary<string, byte> SystemModeWire =
        new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            [ClimateModeTokens.SystemOff] = 0,
            [ClimateModeTokens.Auto] = 1,
            [ClimateModeTokens.Cool] = 3,
            [ClimateModeTokens.Heat] = 4,
            [ClimateModeTokens.FanOnly] = 7,
            [ClimateModeTokens.Dry] = 8,
        };

    internal static readonly IReadOnlyDictionary<string, byte> FanModeWire =
        new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            [FanModeTokens.Stopped] = 0,
            [FanModeTokens.Low] = 1,
            [FanModeTokens.Medium] = 2,
            [FanModeTokens.High] = 3,
            [FanModeTokens.Auto] = 5,
        };

    internal const int LockTargetLockDoor = 0;
    internal const int LockTargetUnlockDoor = 1;
    internal const int LockTargetUnboltDoor = 2;

    internal static readonly IReadOnlyDictionary<string, byte> CoverMotionWire =
        new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            [CoverStateTokens.Open] = 0,
            [CoverStateTokens.Close] = 1,
            [CoverStateTokens.Stop] = 2,
        };

    private static readonly Dictionary<string, byte> FanDirectionWire =
        new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            [FanDirectionTokens.Forward] = 0,
            [FanDirectionTokens.Reverse] = 1,
        };

    private static bool TryMapToken(IReadOnlyDictionary<string, byte> map, string rawToken, out byte wire)
        => map.TryGetValue(rawToken.Trim(), out wire);

    private const byte ValveTargetStateOpen = 1;
    private const byte ValveTargetStateClosed = 0;

    private const uint AttrWindowCoveringMotion = 0x0001;

    public readonly record struct ClusterWrite(uint ClusterId, uint AttributeId, string ValueJson);

    private const uint ThermostatFeatureMapHeat = 0x01;
    private const uint ThermostatFeatureMapCool = 0x02;

    public static IReadOnlyList<ClusterWrite> Translate(DeviceCommand command)
        => Translate(command, null);

    public static IReadOnlyList<ClusterWrite> Translate(
        DeviceCommand command,
        IReadOnlyDictionary<uint, string>? deviceSnapshot,
        MatterClusterMapper.CoverFlavour coverFlavour = MatterClusterMapper.CoverFlavour.WindowCovering,
        uint deviceTypeId = 0)
    {
        ArgumentNullException.ThrowIfNull(command);

        var writes = new List<ClusterWrite>(command.Values.Count);

        switch (command.DeviceType)
        {
            case DeviceType.Light:
                TranslateLight(command, writes, deviceSnapshot);
                break;
            case DeviceType.Switch:
                TranslateChannels(command, writes);
                break;
            case DeviceType.Outlet:
                TranslateChannels(command, writes);
                TranslateOutletBrightness(command, writes, deviceSnapshot, deviceTypeId);
                break;
            case DeviceType.Lock:
                TranslateLock(command, writes, deviceSnapshot);
                break;
            case DeviceType.Cover:
                TranslateCover(command, writes, deviceSnapshot, coverFlavour);
                break;
            case DeviceType.Climate:
                TranslateClimate(command, writes, deviceSnapshot);
                break;
            case DeviceType.Fan:
                TranslateFan(command, writes, "fan", deviceSnapshot, followsOnOff: false);
                break;
            case DeviceType.AirPurifier:
                TranslateFan(command, writes, "airpurifier", deviceSnapshot, followsOnOff: true);
                break;
            case DeviceType.Valve:
                TranslateValve(command, writes);
                break;
            case DeviceType.MediaPlayer:
                if (MatterClusterMapper.DeclaredClass(deviceTypeId) == MatterClusterMapper.DeviceClass.VideoPlayer)
                    TranslateVideoPlayer(command, writes);
                else
                    TranslateSpeaker(command, writes);
                break;
            case DeviceType.Camera:
                TranslateCamera(command, writes, deviceSnapshot);
                break;
            case DeviceType.Chime:
                TranslateChime(command, writes, deviceSnapshot);
                break;
            case DeviceType.Appliance:
                TranslateAppliance(command, writes);
                break;
            case DeviceType.WaterHeater:
                TranslateWaterHeater(command, writes, deviceSnapshot);
                break;
            case DeviceType.EvCharger:
                writes.AddRange(MatterEvCharger.Writes(command, deviceSnapshot));
                break;

            default:
                break;
        }

        return writes;
    }

    public static IReadOnlyCollection<uint> ClustersConsultedBy(
        DeviceCommand command, IReadOnlyDictionary<uint, string> snapshot,
        MatterClusterMapper.CoverFlavour coverFlavour = MatterClusterMapper.CoverFlavour.WindowCovering,
        uint deviceTypeId = 0)
    {
        ArgumentNullException.ThrowIfNull(command);

        var probe = new MatterSnapshotProbe(snapshot);
        Translate(command, probe, coverFlavour, deviceTypeId);
        TranslateInvokes(command, probe, deviceTypeId);
        ColorIsTemperatureOnly(command, probe, deviceTypeId);
        return probe.GetConsulted();
    }

    public static bool ColorIsTemperatureOnly(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot, uint deviceTypeId)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!TryGetColor(command, "light.color", out _)) return false;

        if (MatterClusterMapper.IsWhiteOnlyLight(deviceTypeId)) return true;

        if (snapshot is null) return false;

        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterColorControl, out var colorControlJson)
            || string.IsNullOrEmpty(colorControlJson))
        {
            return false;
        }

        return MatterClusterMapper.OfferedColourModels(colorControlJson) == MatterColourModels.None
            && (MatterClusterMapper.ReadFeatureMap(colorControlJson) & MatterClusterMapper.ColorControlFeatureMapCT) != 0;
    }

    public static bool ReachesTheWire(
        DeviceType deviceType,
        DeviceCommandValue value,
        IReadOnlyDictionary<uint, string>? deviceSnapshot,
        MatterClusterMapper.CoverFlavour coverFlavour = MatterClusterMapper.CoverFlavour.WindowCovering,
        uint deviceTypeId = 0,
        DeviceCommand? whole = null)
    {
        if (deviceType == DeviceType.WaterHeater && whole is not null && MatterWaterHeaterBoost.IsBoostKey(value.Key))
            return TranslateInvokes(whole, deviceSnapshot, deviceTypeId).Count > 0;
        var single = new DeviceCommand(deviceType, [value]);
        return Translate(single, deviceSnapshot, coverFlavour, deviceTypeId).Count > 0
            || TranslateInvokes(single, deviceSnapshot, deviceTypeId).Count > 0;
    }

    public readonly record struct ClusterInvoke(uint ClusterId, uint CommandId, string CommandJson);

    internal const uint CommandOperationalGoHome = 0x80;
    private const uint CommandIdentify = 0x00;
    private const int IdentifySeconds = 15;

    private const string VacuumCommandKey = "vacuum.command";
    private const string VacuumFanSpeedKey = "vacuum.fanSpeed";
    private const string VacuumSelectedAreasKey = "vacuum.selectedAreas";
    private const uint CommandSelectAreas = 0x00;

    public static IReadOnlyList<ClusterInvoke> TranslateInvokes(
        DeviceCommand command,
        IReadOnlyDictionary<uint, string>? deviceSnapshot,
        uint deviceTypeId = 0)
        => PlanInvokes(command, deviceSnapshot, deviceTypeId).Invokes;

    public static IReadOnlyList<WithheldValue> ValuesWithheldFromTheWire(
        DeviceCommand command,
        IReadOnlyDictionary<uint, string>? deviceSnapshot,
        uint deviceTypeId = 0)
        => PlanInvokes(command, deviceSnapshot, deviceTypeId).Withheld;

    private static List<ClusterInvoke> TranslateMediaPlayerInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? deviceSnapshot, uint deviceTypeId)
    {
        var invokes = TranslateSpeakerInvokes(command, deviceSnapshot).ToList();
        if (MatterClusterMapper.DeclaredClass(deviceTypeId) == MatterClusterMapper.DeviceClass.VideoPlayer
            && MatterVideoPlayer.PlanCommand(command, deviceSnapshot) is { } playback)
            invokes.Add(playback);
        return invokes;
    }

    private static List<ClusterInvoke> TranslateEvChargerInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? deviceSnapshot)
    {
        var invokes = new List<ClusterInvoke>();
        if (MatterEvCharger.PlanSupply(command, deviceSnapshot) is { } supply) invokes.Add(supply);
        if (deviceSnapshot is not null && TryGetOpenEnum(command, MatterEvCharger.ModeKey, out var modeLabel)
            && deviceSnapshot.ContainsKey(MatterClusterMapper.ClusterEnergyEvseMode)
            && ChangeToModeByLabel(deviceSnapshot, MatterClusterMapper.ClusterEnergyEvseMode, modeLabel) is { } modeChange)
            invokes.Add(modeChange);
        return invokes;
    }

    private static (IReadOnlyList<ClusterInvoke> Invokes, IReadOnlyList<WithheldValue> Withheld) PlanInvokes(
        DeviceCommand command,
        IReadOnlyDictionary<uint, string>? deviceSnapshot,
        uint deviceTypeId)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.DeviceType == DeviceType.Valve)
        {
            return (TranslateValveInvokes(command), []);
        }

        if (command.DeviceType == DeviceType.MediaPlayer)
        {
            return (TranslateMediaPlayerInvokes(command, deviceSnapshot, deviceTypeId), []);
        }

        if (command.DeviceType == DeviceType.Chime)
        {
            return (TranslateChimeInvokes(command), []);
        }

        if (command.DeviceType == DeviceType.AirPurifier)
        {
            return (TranslateAirPurifierInvokes(command, deviceSnapshot), []);
        }

        if (command.DeviceType == DeviceType.Climate)
        {
            return (TranslateClimateInvokes(command, deviceSnapshot), []);
        }

        if (command.DeviceType == DeviceType.Appliance)
        {
            return (TranslateApplianceInvokes(command, deviceSnapshot, deviceTypeId), []);
        }

        if (command.DeviceType == DeviceType.WaterHeater)
        {
            return (TranslateWaterHeaterInvokes(command, deviceSnapshot), []);
        }

        if (command.DeviceType == DeviceType.EvCharger)
        {
            return (TranslateEvChargerInvokes(command, deviceSnapshot), []);
        }

        if (command.DeviceType != DeviceType.Vacuum || deviceSnapshot is null)
        {
            return ([], []);
        }

        var verbToken = command.Values
            .Where(value => string.Equals(value.Key, VacuumCommandKey, StringComparison.Ordinal))
            .Select(value => value.TokenValue?.Trim())
            .FirstOrDefault(token => token is not null);
        var haltsToIdle = verbToken == VacuumCommandTokens.Stop;
        var staysMidRun = verbToken is not null && LeavesTheRobotMidRun(verbToken, deviceSnapshot);

        var invokes = new List<ClusterInvoke>(command.Values.Count);
        var withheld = new List<WithheldValue>();

        foreach (var value in command.Values)
        {
            PlanVacuumValue(value, deviceSnapshot, verbToken, staysMidRun, invokes, withheld);
        }

        return (OrderVacuumInvokes(invokes, haltsToIdle), withheld);
    }

    private static void PlanVacuumValue(
        DeviceCommandValue value, IReadOnlyDictionary<uint, string> snapshot, string? verbToken, bool staysMidRun,
        List<ClusterInvoke> invokes, List<WithheldValue> withheld)
    {
        if (string.Equals(value.Key, VacuumCommandKey, StringComparison.Ordinal) && value.TokenValue is { } verb)
        {
            AddIfPlanned(invokes, TranslateVacuumVerb(verb.Trim(), snapshot));
        }
        else if (string.Equals(value.Key, VacuumSelectedAreasKey, StringComparison.Ordinal)
                 && value.TokensValue is { } rooms)
        {
            PlanRoomSelectionValue(value.Key, rooms, snapshot, verbToken, staysMidRun, invokes, withheld);
        }
        else if (string.Equals(value.Key, VacuumFanSpeedKey, StringComparison.Ordinal) && value.TextValue is { } label)
        {
            PlanFanSpeedValue(value.Key, label, snapshot, staysMidRun, invokes, withheld);
        }
    }

    private static void AddIfPlanned(List<ClusterInvoke> invokes, ClusterInvoke? invoke)
    {
        if (invoke is not null) invokes.Add(invoke.Value);
    }

    private static void PlanRoomSelectionValue(
        string key, IReadOnlyList<string> rooms, IReadOnlyDictionary<uint, string> snapshot, string? verbToken,
        bool staysMidRun, List<ClusterInvoke> invokes, List<WithheldValue> withheld)
    {
        if (staysMidRun)
        {
            withheld.Add(new WithheldValue(key, WithheldReason.RefusedMidRun));
        }
        else if (verbToken is not null && rooms.Count == 0)
        {
            withheld.Add(new WithheldValue(key, WithheldReason.NothingSelected));
        }
        else
        {
            AddIfPlanned(invokes, TranslateRoomSelection(rooms, snapshot));
        }
    }

    private static void PlanFanSpeedValue(
        string key, string label, IReadOnlyDictionary<uint, string> snapshot, bool staysMidRun,
        List<ClusterInvoke> invokes, List<WithheldValue> withheld)
    {
        if (staysMidRun)
        {
            withheld.Add(new WithheldValue(key, WithheldReason.RefusedMidRun));
            return;
        }

        var mode = MatterStateTranslator.FindModeOrdinalByLabel(snapshot, MatterClusterMapper.ClusterRvcCleanMode, label);
        if (mode is not null)
        {
            invokes.Add(new ClusterInvoke(
                MatterClusterMapper.ClusterRvcCleanMode, MatterClusterMapper.ModeCommandChangeToMode, $"{{\"0\":{mode.Value}}}"));
        }
    }

    private static IReadOnlyList<ClusterInvoke> OrderVacuumInvokes(List<ClusterInvoke> invokes, bool haltsToIdle)
    {
        static int Rank(ClusterInvoke invoke) => invoke.ClusterId switch
        {
            MatterClusterMapper.ClusterServiceArea => 0,
            MatterClusterMapper.ClusterRvcCleanMode => 1,
            _ => 2,
        };

        static int HaltRank(ClusterInvoke invoke) => invoke.ClusterId is MatterClusterMapper.ClusterServiceArea
            or MatterClusterMapper.ClusterRvcCleanMode ? 1 : 0;

        var ordered = haltsToIdle
            ? invokes.OrderBy(HaltRank).ThenBy(Rank)
            : invokes.OrderBy(Rank);

        return ordered.ToArray();
    }

    private static bool LeavesTheRobotMidRun(string verb, IReadOnlyDictionary<uint, string> snapshot) =>
        verb is VacuumCommandTokens.Pause or VacuumCommandTokens.ReturnToBase ||
        (verb == VacuumCommandTokens.Start && MatterStateTranslator.IsVacuumPaused(snapshot));

    private static ClusterInvoke? TranslateRoomSelection(
        IReadOnlyList<string> rooms, IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterServiceArea, out var serviceAreaJson))
        {
            return null;
        }

        var ids = MatterServiceAreas.Read(serviceAreaJson).IdsFor(rooms);
        return ids is null
            ? null
            : new ClusterInvoke(
                MatterClusterMapper.ClusterServiceArea, CommandSelectAreas,
                $"{{\"0\":[{string.Join(",", ids)}]}}");
    }

    private static ClusterInvoke? TranslateVacuumVerb(string verb, IReadOnlyDictionary<uint, string> snapshot)
    {
        switch (verb)
        {
            case VacuumCommandTokens.Start:
                if (MatterStateTranslator.IsVacuumPaused(snapshot))
                {
                    return new ClusterInvoke(
                        MatterClusterMapper.ClusterRvcOperationalState, MatterClusterMapper.OperationalStateCommandResume, "{}");
                }

                return ChangeToTaggedMode(snapshot, MatterStateTranslator.RvcRunModeTagCleaning);

            case VacuumCommandTokens.Stop:
                return ChangeToTaggedMode(snapshot, MatterStateTranslator.RvcRunModeTagIdle);

            case VacuumCommandTokens.Pause:
                return new ClusterInvoke(
                    MatterClusterMapper.ClusterRvcOperationalState, MatterClusterMapper.OperationalStateCommandPause, "{}");

            case VacuumCommandTokens.ReturnToBase:
                return new ClusterInvoke(
                    MatterClusterMapper.ClusterRvcOperationalState, CommandOperationalGoHome, "{}");

            case VacuumCommandTokens.Locate:
                return new ClusterInvoke(
                    MatterClusterMapper.ClusterIdentify, CommandIdentify, $"{{\"0\":{IdentifySeconds}}}");

            default:
                return null;
        }
    }

    private static ClusterInvoke? ChangeToTaggedMode(IReadOnlyDictionary<uint, string> snapshot, int tag)
    {
        var mode = MatterStateTranslator.FindModeOrdinalByTag(
            snapshot, MatterClusterMapper.ClusterRvcRunMode, tag);
        return mode is null
            ? null
            : new ClusterInvoke(MatterClusterMapper.ClusterRvcRunMode, MatterClusterMapper.ModeCommandChangeToMode, $"{{\"0\":{mode.Value}}}");
    }

    private static void TranslateLight(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (TryGetBool(command, "light.isOn", out var isOn))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(isOn)));
        }

        if (TryGetNumber(command, "light.brightness", out var brightnessPct))
        {
            if (brightnessPct <= 0)
            {
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(false)));
            }
            else
            {
                var level = Math.Max(1, PercentToZclLevel(brightnessPct));
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterLevelControl, AttrCurrentLevel, Int(level)));
            }
        }

        if (TryGetNumber(command, "light.colorTemperature", out var kelvin) && kelvin > 0)
        {
            var mireds = KelvinToMireds(kelvin);
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterColorControl, AttrColorTemperatureMireds, Int(mireds)));
        }

        if (TryGetColor(command, "light.color", out var color))
        {
            TranslateColour(color, writes, snapshot);
        }
    }

    private static void TranslateColour(
        ColorValue color, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var offered = MatterClusterMapper.OfferedColourModels(
            snapshot?.GetValueOrDefault(MatterClusterMapper.ClusterColorControl));
        var asHueSaturation = offered switch
        {
            MatterColourModels.HueSaturation => true,
            MatterColourModels.Xy => false,
            _ => color is { Model: ColorModel.HueSaturation, Hue: not null, Saturation: not null },
        };

        if (asHueSaturation)
        {
            var (hue, saturation) = HueAndSaturationOf(color);
            var zclHue = (int)Math.Round(hue / 360.0 * 254.0);
            var zclSat = (int)Math.Round(saturation / 100.0 * 254.0);
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterColorControl, AttrColorControlCurrentHue, Int(Math.Clamp(zclHue, 0, 254))));
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterColorControl, AttrColorControlCurrentSaturation, Int(Math.Clamp(zclSat, 0, 254))));
        }
        else
        {
            var (x, y) = RgbToMatterXy(InRgbOrXy(color));
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterColorControl, AttrCurrentX, Int(x)));
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterColorControl, AttrCurrentY, Int(y)));
        }
    }

    private static (double Hue, double Saturation) HueAndSaturationOf(ColorValue color)
    {
        if (color is { Model: ColorModel.HueSaturation, Hue: { } hue, Saturation: { } saturation })
        {
            return (hue, saturation);
        }

        var rgb = color is { X: { } x, Y: { } y } && (color.Model == ColorModel.Xy || color is { Red: 0, Green: 0, Blue: 0 })
            ? MatterStateTranslator.MatterXyToRgb(x * 65535, y * 65535)
            : color;
        return MatterStateTranslator.RgbToHs(rgb.Red, rgb.Green, rgb.Blue);
    }

    private static ColorValue InRgbOrXy(ColorValue color)
    {
        if (color is not { Model: ColorModel.HueSaturation, Hue: { } hue, Saturation: { } saturation })
        {
            return color;
        }

        var (r, g, b) = MatterStateTranslator.HsToRgb(hue, saturation);
        return new ColorValue(r, g, b);
    }

    private static void TranslateOutletBrightness(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot, uint deviceTypeId)
    {
        foreach (var value in command.Values)
        {
            if (value.Kind != CapabilityKind.Number || value.NumberValue is not { } percent
                || !CanonicalPropertyKey.TryParseMember(value.Key, out _, out var channel, out var member)
                || !member.Key.EndsWith("." + MatterOutletBrightness.Member, StringComparison.Ordinal))
                continue;

            if (channel is not (0 or 1))
                throw new MatterCommandNotTranslatableException(
                    $"'{value.Key}' addresses channel {channel}, which this single endpoint does not have; nothing was sent.");
            writes.AddRange(MatterOutletBrightness.Write(deviceTypeId, snapshot, percent));
        }
    }

    private static void TranslateChannels(DeviceCommand command, List<ClusterWrite> writes)
    {
        bool? target = null;
        foreach (var value in command.Values)
        {
            if (value.Kind != CapabilityKind.Toggle || value.BoolValue is not { } isOn
                || !CanonicalPropertyKey.TryParse(value.Key, out _, out var channel, out _))
                continue;

            if (channel is not (0 or 1))
                throw new MatterCommandNotTranslatableException(
                    $"'{value.Key}' addresses channel {channel}, which this single on/off endpoint does not have; nothing was sent.");
            target ??= isOn;
        }

        if (target is { } on) writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(on)));
    }

    private static void TranslateLock(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? deviceSnapshot)
    {
        if (!TryGetToken(command, "lock.lockState", out var token)) return;
        var target = token.Trim();

        if (target.Equals(LockStateTokens.Locked, StringComparison.OrdinalIgnoreCase))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterDoorLock, AttrDoorLockTargetState, Int(LockTargetLockDoor)));
            return;
        }

        var unlatch = target.Equals(LockStateTokens.Unlatched, StringComparison.OrdinalIgnoreCase);
        if (!unlatch && !target.Equals(LockStateTokens.Unlocked, StringComparison.OrdinalIgnoreCase)) return;

        string? doorLockJson = null;
        deviceSnapshot?.TryGetValue(MatterClusterMapper.ClusterDoorLock, out doorLockJson);
        if (MatterClusterMapper.DoorLockUnbolts(doorLockJson) is not { } unbolts) return;

        if (unlatch && !unbolts)
            throw new MatterCommandNotTranslatableException(
                "This lock has no Unbolting feature, so it cannot pull the latch apart from unlocking; nothing was sent.");

        var wire = unlatch || !unbolts ? LockTargetUnlockDoor : LockTargetUnboltDoor;
        writes.Add(new ClusterWrite(MatterClusterMapper.ClusterDoorLock, AttrDoorLockTargetState, Int(wire)));
    }

    private static void TranslateCover(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot,
        MatterClusterMapper.CoverFlavour coverFlavour)
    {
        switch (coverFlavour)
        {
            case MatterClusterMapper.CoverFlavour.Closure:
                TranslateClosure(command, writes, snapshot);
                break;
            case MatterClusterMapper.CoverFlavour.ClosurePanel:
                TranslateClosurePanel(command, writes, snapshot);
                break;
            case MatterClusterMapper.CoverFlavour.ClosureUnverified:
                break;
            default:
                TranslateWindowCovering(command, writes);
                break;
        }
    }

    public static void RefuseWhileLatched(
        DeviceCommand command, IReadOnlyDictionary<uint, string> snapshot, MatterClusterMapper.CoverFlavour coverFlavour)
    {
        if (command.DeviceType != DeviceType.Cover || !MovesPosition(command, coverFlavour)) return;

        var (clusterId, stateAttribute) = coverFlavour == MatterClusterMapper.CoverFlavour.Closure
            ? (MatterClusterMapper.ClusterClosureControl, MatterClusterMapper.ClosureControlAttrOverallCurrentState)
            : (MatterClusterMapper.ClusterClosureDimension, MatterClusterMapper.ClosureDimensionAttrCurrentState);
        if (!snapshot.TryGetValue(clusterId, out var clusterJson)
            || !MatterClusterMapper.ClosureStateIsLatched(clusterJson, stateAttribute))
            return;

        throw new MatterCommandNotTranslatableException(
            "The closure is latched, and the device refuses a position change while it is latched. Reeve does not "
            + "unlatch a closure by itself; unlatch it on the device first. Nothing was sent.");
    }

    public static void RefuseUnconvertibleClosurePosition(
        DeviceCommand command, IReadOnlyDictionary<uint, string> snapshot, MatterClusterMapper.CoverFlavour coverFlavour)
    {
        if (command.DeviceType != DeviceType.Cover
            || coverFlavour != MatterClusterMapper.CoverFlavour.ClosurePanel
            || !MovesPosition(command, coverFlavour)
            || !snapshot.TryGetValue(MatterClusterMapper.ClusterClosureDimension, out var dimensionJson)
            || MatterClusterMapper.ClosurePanelPositionIsConvertible(dimensionJson)
            || (MatterClusterMapper.ReadFeatureMap(dimensionJson) & MatterClusterMapper.ClosureFeaturePositioning) == 0)
            return;

        throw new MatterCommandNotTranslatableException(
            "This closure panel has the Modulation feature, so its position does not run from open to closed: "
            + "depending on the modulation type, such as slat orientation or stripe alignment, it is closed at both "
            + "ends and open in between. Reeve does not convert that position, and nothing was sent.");
    }

    private static bool MovesPosition(DeviceCommand command, MatterClusterMapper.CoverFlavour coverFlavour)
    {
        if (coverFlavour is MatterClusterMapper.CoverFlavour.WindowCovering or MatterClusterMapper.CoverFlavour.ClosureUnverified)
            return false;
        if (coverFlavour == MatterClusterMapper.CoverFlavour.ClosurePanel && TryGetNumber(command, "cover.position", out _))
            return true;
        return TryGetToken(command, "cover.state", out var token)
            && (string.Equals(token.Trim(), CoverStateTokens.Open, StringComparison.OrdinalIgnoreCase)
                || string.Equals(token.Trim(), CoverStateTokens.Close, StringComparison.OrdinalIgnoreCase));
    }

    private static bool LacksPositioning(IReadOnlyDictionary<uint, string>? snapshot, uint clusterId) =>
        snapshot is not null
        && snapshot.TryGetValue(clusterId, out var clusterJson)
        && (MatterClusterMapper.ReadFeatureMap(clusterJson) & MatterClusterMapper.ClosureFeaturePositioning) == 0;

    private static void TranslateClosure(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (!TryGetToken(command, "cover.state", out var token)) return;

        var cluster = MatterClusterMapper.ClusterClosureControl;
        var verb = token.Trim();
        if (string.Equals(verb, CoverStateTokens.Stop, StringComparison.OrdinalIgnoreCase))
        {
            writes.Add(new ClusterWrite(cluster, MatterPlugin.AttrClosureControlMainState, Int(0)));
            return;
        }

        if (LacksPositioning(snapshot, cluster)) return;

        var opens = string.Equals(verb, CoverStateTokens.Open, StringComparison.OrdinalIgnoreCase);
        if (!opens && !string.Equals(verb, CoverStateTokens.Close, StringComparison.OrdinalIgnoreCase)) return;

        writes.Add(new ClusterWrite(cluster, MatterPlugin.AttrClosureControlOverallTargetState,
            Int((int)(opens
                ? MatterPlugin.ClosureControlTargetMoveToFullyOpen
                : MatterPlugin.ClosureControlTargetMoveToFullyClosed))));
    }

    private static void TranslateClosurePanel(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var cluster = MatterClusterMapper.ClusterClosureDimension;
        if (snapshot is not null
            && snapshot.TryGetValue(cluster, out var dimensionJson)
            && !MatterClusterMapper.ClosurePanelPositionIsConvertible(dimensionJson))
            return;

        if (TryGetToken(command, "cover.state", out var token))
        {
            var verb = token.Trim();
            if (string.Equals(verb, CoverStateTokens.Open, StringComparison.OrdinalIgnoreCase))
                writes.Add(new ClusterWrite(cluster, MatterPlugin.AttrClosureDimensionTargetState,
                    Int(MatterPlugin.ClosureDimensionFullyOpen100ths)));
            else if (string.Equals(verb, CoverStateTokens.Close, StringComparison.OrdinalIgnoreCase))
                writes.Add(new ClusterWrite(cluster, MatterPlugin.AttrClosureDimensionTargetState,
                    Int(MatterPlugin.ClosureDimensionFullyClosed100ths)));
        }

        if (TryGetNumber(command, "cover.position", out var positionPct))
        {
            var clamped = Math.Clamp(positionPct, 0, 100);
            var position100ths = (int)Math.Round((100 - clamped) * 100, MidpointRounding.AwayFromZero);
            writes.Add(new ClusterWrite(cluster, MatterPlugin.AttrClosureDimensionTargetState, Int(position100ths)));
        }
    }

    private static void TranslateWindowCovering(DeviceCommand command, List<ClusterWrite> writes)
    {
        if (TryGetToken(command, "cover.state", out var token) &&
            TryMapToken(CoverMotionWire, token, out var wire))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterWindowCovering, AttrWindowCoveringMotion, Int(wire)));
        }

        if (TryGetNumber(command, "cover.position", out var positionPct))
        {
            var clamped = Math.Clamp(positionPct, 0, 100);
            var lift100ths = (int)Math.Round((100 - clamped) * 100, MidpointRounding.AwayFromZero);
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterWindowCovering, AttrTargetPositionLiftPercent100ths, Int(lift100ths)));
        }

        if (TryGetNumber(command, "cover.tiltPercent", out var tiltPct))
        {
            var clampedTilt = Math.Clamp(tiltPct, 0, 100);
            var tilt100ths = (int)Math.Round((100 - clampedTilt) * 100, MidpointRounding.AwayFromZero);
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterWindowCovering, AttrTargetPositionTiltPercent100ths, Int(tilt100ths)));
        }
    }

    private static void TranslateClimate(
        DeviceCommand command,
        List<ClusterWrite> writes,
        IReadOnlyDictionary<uint, string>? snapshot = null)
    {
        if (TryGetToken(command, "climate.mode", out var mode) &&
            TryMapToken(SystemModeWire, mode, out var modeWire))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, AttrSystemMode, Int(modeWire)));
        }

        if (TryGetNumber(command, "climate.targetTemperature", out var targetC))
        {
            var targetAttr = ResolveTargetSetpointAttr(snapshot);
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, targetAttr, Int(CelsiusToCentiDegrees(targetC))));
        }

        if (TryGetNumber(command, "climate.heatingSetpoint", out var heatingC))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, AttrOccupiedHeatingSetpoint, Int(CelsiusToCentiDegrees(heatingC))));
        }

        if (TryGetNumber(command, "climate.coolingSetpoint", out var coolingC))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, AttrOccupiedCoolingSetpoint, Int(CelsiusToCentiDegrees(coolingC))));
        }

        if (TryGetToken(command, "climate.fanMode", out var climateFan)
            && MatterThermostatMembers.FanModeFor(ClusterRoot(snapshot, MatterClusterMapper.ClusterFanControl), climateFan) is { } climateFanWire)
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, AttrFanMode, Int(climateFanWire)));
        }

        if (TryGetToken(command, "climate.childLock", out var childLock))
        {
            if (childLock == ChildLockTokens.Unlocked)
            {
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, AttrKeypadLockout, Int(KeypadLockoutNone)));
            }
            else if (childLock == ChildLockTokens.Locked)
            {
                var held = TryReadSnapshotNumber(snapshot, MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, "1");
                var level = held is > 0 ? (int)held.Value : KeypadLockoutDefaultLevel;
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, AttrKeypadLockout, Int(level)));
            }
        }
    }

    internal static bool TargetSetpointIsCooling(IReadOnlyDictionary<uint, string>? snapshot)
        => ResolveTargetSetpointAttr(snapshot) == AttrOccupiedCoolingSetpoint;

    internal static bool TargetSetpointIsCooling(JsonElement thermostat)
        => ResolveTargetSetpointAttr(thermostat) == AttrOccupiedCoolingSetpoint;

    private static uint ResolveTargetSetpointAttr(IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (snapshot is null ||
            !snapshot.TryGetValue(MatterClusterMapper.ClusterThermostat, out var thermostatJson) ||
            string.IsNullOrEmpty(thermostatJson))
        {
            return AttrOccupiedHeatingSetpoint;
        }

        try
        {
            using var doc = MatterStateTranslator.ParseCounted(thermostatJson);
            return ResolveTargetSetpointAttr(doc.RootElement);
        }
        catch (System.Text.Json.JsonException)
        {
            return AttrOccupiedHeatingSetpoint;
        }
    }

    private static uint ResolveTargetSetpointAttr(JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return AttrOccupiedHeatingSetpoint;

        uint featureMap = 0;
        if (root.TryGetProperty("65532", out var fmEl) && !fmEl.TryGetUInt32(out featureMap) && fmEl.TryGetDouble(out var d) && d >= 0 && d <= uint.MaxValue)
            featureMap = (uint)d;

        bool supportsHeat = (featureMap & ThermostatFeatureMapHeat) != 0;
        bool supportsCool = (featureMap & ThermostatFeatureMapCool) != 0;

        if (supportsHeat != supportsCool)
            return supportsHeat ? AttrOccupiedHeatingSetpoint : AttrOccupiedCoolingSetpoint;

        if (supportsHeat &&
            root.TryGetProperty("28", out var modeEl) && modeEl.TryGetInt32(out var modeOrdinal))
        {
            return (modeOrdinal == 3 || modeOrdinal == 6)
                ? AttrOccupiedCoolingSetpoint
                : AttrOccupiedHeatingSetpoint;
        }

        return AttrOccupiedHeatingSetpoint;
    }

    private static JsonElement ClusterRoot(IReadOnlyDictionary<uint, string>? snapshot, uint clusterId) =>
        snapshot is not null && snapshot.TryGetValue(clusterId, out var json) ? MatterJson.Root(json) : default;

    private static void TranslateFan(
        DeviceCommand command, List<ClusterWrite> writes, string root, IReadOnlyDictionary<uint, string>? snapshot,
        bool followsOnOff)
    {
        TranslateFanMembers(command, writes, root, snapshot);

        if (TryGetBool(command, $"{root}.isOn", out var isOn))
        {
            writes.Add(followsOnOff && snapshot is not null && snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff)
                ? new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(isOn))
                : new ClusterWrite(MatterClusterMapper.ClusterFanControl, AttrFanMode, Int(isOn ? (byte)4 : (byte)0)));
        }

        if (TryGetToken(command, $"{root}.fanMode", out var token) &&
            TryMapToken(FanModeWire, token, out var wire))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, AttrFanMode, Int(wire)));
        }

        if (TryGetNumber(command, $"{root}.percent", out var percent))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, AttrFanPercentSetting, Int(PercentToFanPercent(percent))));
        }

        if (TryGetToken(command, $"{root}.direction", out var directionToken) &&
            FanDirectionWire.TryGetValue(directionToken, out var directionWire))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, AttrFanAirflowDirection, Int(directionWire)));
        }
    }

    private static void TranslateFanMembers(
        DeviceCommand command, List<ClusterWrite> writes, string root, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (TryGetBool(command, $"{root}.oscillating", out var oscillating)
            && MatterFanMembers.RockSettingFor(ClusterRoot(snapshot, MatterClusterMapper.ClusterFanControl), oscillating) is { } rock)
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, MatterFanMembers.RockSettingAttributeId, Int(rock)));
        }

        if (TryGetOpenEnum(command, $"{root}.presetMode", out var preset)
            && MatterFanMembers.WindSettingFor(ClusterRoot(snapshot, MatterClusterMapper.ClusterFanControl), preset) is { } wind)
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterFanControl, MatterFanMembers.WindSettingAttributeId, Int(wind)));
        }
    }

    private static void TranslateAppliance(DeviceCommand command, List<ClusterWrite> writes)
    {
        if (TryGetBool(command, "appliance.isOn", out var isOn))
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(isOn)));
    }

    private static void TranslateWaterHeater(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (TryGetBool(command, "waterheater.isOn", out var isOn))
        {
            if (snapshot is null || snapshot.ContainsKey(MatterClusterMapper.ClusterOnOff))
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(isOn)));
            else
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, AttrSystemMode,
                    Int(isOn ? WaterHeaterSystemModeHeat : WaterHeaterSystemModeOff)));
        }

        if (TryGetNumber(command, "waterheater.targetTemperature", out var targetC))
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterThermostat, AttrOccupiedHeatingSetpoint,
                Int(CelsiusToCentiDegrees(targetC))));
    }

    private const int WaterHeaterSystemModeOff = 0;
    private const int WaterHeaterSystemModeHeat = 4;

    private static IReadOnlyList<ClusterInvoke> TranslateApplianceInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot, uint deviceTypeId)
    {
        if (snapshot is null) return [];
        var invokes = new List<ClusterInvoke>();

        if (TryGetToken(command, "appliance.command", out var verb)
            && snapshot.ContainsKey(MatterClusterMapper.ClusterOperationalState)
            && MatterClusterMapper.ApplianceCommandVerbs
                .Where(known => known.Verb == verb.Trim())
                .Select(known => (uint?)known.CommandId)
                .FirstOrDefault() is { } commandId)
        {
            invokes.Add(new ClusterInvoke(
                MatterClusterMapper.ClusterOperationalState, commandId, MatterWriteCommandMapping.EmptyCommandPayload));
        }

        if (TryGetOpenEnum(command, "appliance.mode", out var label)
            && MatterClusterMapper.ApplianceModeCluster(deviceTypeId) is { } modeCluster
            && snapshot.ContainsKey(modeCluster)
            && ChangeToModeByLabel(snapshot, modeCluster, label) is { } change)
        {
            invokes.Add(change);
        }

        return invokes;
    }

    private static IReadOnlyList<ClusterInvoke> TranslateWaterHeaterInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var invokes = new List<ClusterInvoke>();
        if (snapshot is not null && MatterWaterHeaterBoost.Plan(command, snapshot) is { } boost) invokes.Add(boost);
        if (snapshot is not null && TryGetOpenEnum(command, "waterheater.mode", out var label)
            && snapshot.ContainsKey(MatterClusterMapper.ClusterWaterHeaterMode)
            && ChangeToModeByLabel(snapshot, MatterClusterMapper.ClusterWaterHeaterMode, label) is { } change)
            invokes.Add(change);
        return invokes;
    }

    private static ClusterInvoke? ChangeToModeByLabel(
        IReadOnlyDictionary<uint, string> snapshot, uint modeCluster, string label)
    {
        var mode = MatterStateTranslator.FindModeOrdinalByLabel(snapshot, modeCluster, label);
        return mode is null
            ? null
            : new ClusterInvoke(modeCluster, MatterClusterMapper.ModeCommandChangeToMode, $"{{\"0\":{mode.Value}}}");
    }

    private static IReadOnlyList<ClusterInvoke> TranslateClimateInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (!TryGetToken(command, "climate.preset", out var preset)
            || MatterThermostatMembers.PresetHandleFor(ClusterRoot(snapshot, MatterClusterMapper.ClusterThermostat), preset) is not { } handle)
            return [];
        return [new ClusterInvoke(
            MatterClusterMapper.ClusterThermostat, MatterThermostatMembers.CommandSetActivePreset,
            $"{{\"{MatterThermostatMembers.PresetHandleField}\":\"{JsonEncodedText.Encode(handle)}\"}}")];
    }

    private static IReadOnlyList<ClusterInvoke> TranslateAirPurifierInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (snapshot is null || !TryGetToken(command, "airpurifier.command", out var verb)) return [];
        var filterCluster = verb.Trim() switch
        {
            AirPurifierCommandTokens.ResetHepaFilter => MatterClusterMapper.ClusterHepaFilterMonitoring,
            AirPurifierCommandTokens.ResetCarbonFilter => MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring,
            _ => 0u,
        };
        return filterCluster != 0 && snapshot.ContainsKey(filterCluster)
            ? [new ClusterInvoke(filterCluster, MatterClusterMapper.FilterMonitoringCommandResetCondition,
                MatterWriteCommandMapping.EmptyCommandPayload)]
            : [];
    }

    private static void TranslateValve(DeviceCommand command, List<ClusterWrite> writes)
    {
        if (TryGetBool(command, "valve.isOpen", out var isOpen))
        {
            var target = isOpen ? ValveTargetStateOpen : ValveTargetStateClosed;
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveTargetState, Int(target)));
        }

        if (TryGetToken(command, "valve.state", out var motion))
        {
            var direction = motion.Trim().ToLowerInvariant() switch
            {
                ValveStateTokens.Opening => ValveTargetStateOpen,
                ValveStateTokens.Closing => ValveTargetStateClosed,
                _ => (byte?)null,
            };
            if (direction is { } target)
                writes.Add(new ClusterWrite(MatterClusterMapper.ClusterValveConfigurationAndControl, AttrValveTargetState, Int(target)));
        }
    }

    private const string SpeakerIsMutedKey = "mediaplayer.isMuted";
    private const string SpeakerVolumeKey = "mediaplayer.volume";
    private const string AttrLevelControlMinLevel = "2";
    private const string AttrLevelControlMaxLevel = "3";

    private static void TranslateSpeaker(DeviceCommand command, List<ClusterWrite> writes)
    {
        if (TryGetBool(command, SpeakerIsMutedKey, out var isMuted))
        {
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(!isMuted)));
        }
    }

    private static void TranslateVideoPlayer(DeviceCommand command, List<ClusterWrite> writes)
    {
        if (TryGetBool(command, MatterVideoPlayer.IsOnKey, out var isOn))
            writes.Add(new ClusterWrite(MatterClusterMapper.ClusterOnOff, AttrOnOff, Bool(isOn)));
    }

    private static IReadOnlyList<ClusterInvoke> TranslateSpeakerInvokes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        if (!TryGetNumber(command, SpeakerVolumeKey, out var percent)) return [];

        var minLevel = (int)(TryReadSnapshotNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrLevelControlMinLevel) ?? 1);
        var maxLevel = (int)(TryReadSnapshotNumber(snapshot, MatterClusterMapper.ClusterLevelControl, AttrLevelControlMaxLevel) ?? ZclLevelMax);
        var level = percent <= 0
            ? minLevel
            : Math.Clamp(Math.Max(1, PercentToZclLevel(percent)), minLevel, Math.Max(minLevel, maxLevel));
        return [new ClusterInvoke(
            MatterClusterMapper.ClusterLevelControl, MatterPlugin.LevelControlCommandMoveToLevel,
            $"{{\"0\":{level},\"1\":0,\"2\":{MatterPlugin.LevelControlOptionExecuteIfOff},\"3\":{MatterPlugin.LevelControlOptionExecuteIfOff}}}")];
    }

    private const uint CommandValveOpen = 0x00;
    private const uint CommandValveClose = 0x01;
    private const string ValveOpenFieldTargetLevel = "1";

    private static IReadOnlyList<ClusterInvoke> TranslateValveInvokes(DeviceCommand command)
    {
        if (!TryGetNumber(command, "valve.position", out var percent)) return [];

        var level = (int)Math.Clamp(Math.Round(percent, MidpointRounding.AwayFromZero), 0, 100);
        return level == 0
            ? [new ClusterInvoke(MatterClusterMapper.ClusterValveConfigurationAndControl, CommandValveClose, "{}")]
            : [new ClusterInvoke(
                MatterClusterMapper.ClusterValveConfigurationAndControl, CommandValveOpen,
                $"{{\"{ValveOpenFieldTargetLevel}\":{level}}}")];
    }

    private const uint CommandPlayChimeSound = 0x00;

    private static IReadOnlyList<ClusterInvoke> TranslateChimeInvokes(DeviceCommand command)
        => TryGetToken(command, "chime.command", out var verb) && verb.Trim() == ChimeCommandTokens.Play
            ? [new ClusterInvoke(MatterClusterMapper.ClusterChime, CommandPlayChimeSound, "{}")]
            : [];

    private static void TranslateChime(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var chime = MatterClusterMapper.ClusterChime;
        if (TryGetBool(command, "chime.enabled", out var enabled))
            writes.Add(new ClusterWrite(chime, AttrChimeEnabled, Bool(enabled)));
        if (TryGetToken(command, "chime.sound", out var wanted)
            && TryResolveStructListId(snapshot?.GetValueOrDefault(chime),
                                      MatterClusterMapper.ChimeAttrInstalledSounds, wanted, out var chimeId))
            writes.Add(new ClusterWrite(chime, AttrChimeSelected, Int(chimeId)));
    }

    private const uint AttrCameraHdrModeEnabled = 0x000D;
    private const uint AttrCameraSoftRecordingPrivacy = 0x0013;
    private const uint AttrCameraSoftLivestreamPrivacy = 0x0014;
    private const uint AttrCameraNightVision = 0x0016;
    private const uint AttrCameraNightVisionIllum = 0x0017;
    private const uint AttrCameraSpeakerMuted = 0x0019;
    private const uint AttrCameraSpeakerVolumeLevel = 0x001A;
    private const uint AttrCameraMicrophoneMuted = 0x001D;
    private const uint AttrCameraMicrophoneVolumeLevel = 0x001E;
    private const uint AttrCameraMicrophoneAgcEnabled = 0x0021;
    private const uint AttrCameraImageRotation = 0x0022;
    private const uint AttrCameraImageFlipHorizontal = 0x0023;
    private const uint AttrCameraImageFlipVertical = 0x0024;
    private const uint AttrCameraLocalVideoRecording = 0x0025;
    private const uint AttrCameraLocalSnapshotRecording = 0x0026;
    private const uint AttrCameraStatusLightEnabled = 0x0027;
    private const uint AttrZoneSensitivity = 0x0005;
    private const uint AttrChimeEnabled = 0x0002;
    private const uint AttrChimeSelected = 0x0001;

    internal const uint AttrPtzMptzPosition = 0x0000;
    internal const uint AttrPtzMptzPresets = 0x0002;
    private const string PtzWireFieldPan = "0";
    private const string PtzWireFieldTilt = "1";
    private const string PtzWireFieldZoom = "2";

    private static readonly Dictionary<string, int> NightVisionWire = new Dictionary<string, int>(
        StringComparer.OrdinalIgnoreCase)
    {
        [TriStateAutoTokens.Off] = 0,
        [TriStateAutoTokens.On] = 1,
        [TriStateAutoTokens.Auto] = 2,
    };

    private static void TranslateCamera(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
        => new CameraWritePlanner(command, writes, snapshot).Plan();

    private sealed class CameraWritePlanner(
        DeviceCommand command, List<ClusterWrite> writes, IReadOnlyDictionary<uint, string>? snapshot)
    {
        private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
        private const uint Ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;

        public void Plan()
        {
            AddTriState("camera.nightVision", AttrCameraNightVision);
            AddTriState("camera.nightVisionIllumination", AttrCameraNightVisionIllum);

            AddToggle(Av, "camera.livestreamPrivacy", AttrCameraSoftLivestreamPrivacy);
            AddToggle(Av, "camera.recordingPrivacy", AttrCameraSoftRecordingPrivacy);
            AddToggle(Av, "camera.microphoneMuted", AttrCameraMicrophoneMuted);
            AddToggle(Av, "camera.speakerMuted", AttrCameraSpeakerMuted);
            AddToggle(Av, "camera.recording", AttrCameraLocalVideoRecording);
            AddToggle(Av, "camera.snapshotRecording", AttrCameraLocalSnapshotRecording);
            AddToggle(Av, "camera.hdrMode", AttrCameraHdrModeEnabled);
            AddToggle(Av, "camera.imageFlipHorizontal", AttrCameraImageFlipHorizontal);
            AddToggle(Av, "camera.imageFlipVertical", AttrCameraImageFlipVertical);
            AddToggle(Av, "camera.microphoneAgc", AttrCameraMicrophoneAgcEnabled);
            AddToggle(Av, "camera.statusLight", AttrCameraStatusLightEnabled);
            AddToggle(MatterClusterMapper.ClusterChime, "camera.chimeEnabled", AttrChimeEnabled);

            AddRounded(Av, "camera.imageRotation", AttrCameraImageRotation);
            AddRounded(MatterClusterMapper.ClusterZoneManagement, "camera.motionSensitivity", AttrZoneSensitivity);

            AddVolume("camera.microphoneVolume", AttrCameraMicrophoneVolumeLevel,
                MatterClusterMapper.CameraAttrMicrophoneMaxLevel, MatterClusterMapper.CameraAttrMicrophoneMinLevel);
            AddVolume("camera.speakerVolume", AttrCameraSpeakerVolumeLevel,
                MatterClusterMapper.CameraAttrSpeakerMaxLevel, MatterClusterMapper.CameraAttrSpeakerMinLevel);

            AddPtzPreset();
            AddChimeSound();
            AddPtz();
            writes.AddRange(MatterCameraMembers.Write(command, snapshot));
        }

        private void AddPtzPreset()
        {
            if (!TryGetToken(command, "camera.ptzPreset", out var wanted)) return;
            if (TryResolveStructListId(snapshot?.GetValueOrDefault(Ptz),
                                       MatterClusterMapper.PtzAttrMptzPresets, wanted, out var presetId))
                writes.Add(new ClusterWrite(Ptz, AttrPtzMptzPresets, Int(presetId)));
        }

        private void AddChimeSound()
        {
            if (!TryGetToken(command, "camera.chimeSound", out var wanted)) return;
            var chime = MatterClusterMapper.ClusterChime;
            if (TryResolveStructListId(snapshot?.GetValueOrDefault(chime),
                                       MatterClusterMapper.ChimeAttrInstalledSounds, wanted, out var chimeId))
                writes.Add(new ClusterWrite(chime, AttrChimeSelected, Int(chimeId)));
        }

        private void AddTriState(string key, uint attributeId)
        {
            if (TryGetToken(command, key, out var token) && NightVisionWire.TryGetValue(token, out var ordinal))
                writes.Add(new ClusterWrite(Av, attributeId, Int(ordinal)));
        }

        private void AddToggle(uint clusterId, string key, uint attributeId)
        {
            if (TryGetBool(command, key, out var on)) writes.Add(new ClusterWrite(clusterId, attributeId, Bool(on)));
        }

        private void AddRounded(uint clusterId, string key, uint attributeId)
        {
            if (TryGetNumber(command, key, out var value))
                writes.Add(new ClusterWrite(clusterId, attributeId,
                    Int((int)Math.Round(value, MidpointRounding.AwayFromZero))));
        }

        private void AddVolume(string key, uint attributeId, string maxAttrKey, string minAttrKey)
        {
            if (!TryGetNumber(command, key, out var percent)) return;
            if (TryReadSnapshotNumber(snapshot, Av, maxAttrKey) is not { } max) return;
            var min = TryReadSnapshotNumber(snapshot, Av, minAttrKey) ?? 0;
            if (max <= min) return;
            var level = (int)Math.Clamp(
                Math.Round(min + percent / 100.0 * (max - min), MidpointRounding.AwayFromZero), min, max);
            writes.Add(new ClusterWrite(Av, attributeId, Int(level)));
        }

        private void AddPtz()
        {
            var fields = new List<string>(3);
            AddPtzAxis(fields, "camera.pan", PtzWireFieldPan);
            AddPtzAxis(fields, "camera.tilt", PtzWireFieldTilt);
            AddPtzZoom(fields);

            if (fields.Count > 0)
            {
                writes.Add(new ClusterWrite(Ptz, AttrPtzMptzPosition, "{" + string.Join(",", fields) + "}"));
            }
        }

        private void AddPtzAxis(List<string> fields, string key, string wireField)
        {
            if (TryGetNumber(command, key, out var degrees))
                fields.Add($"\"{wireField}\":{Int((int)Math.Round(degrees, MidpointRounding.AwayFromZero))}");
        }

        private void AddPtzZoom(List<string> fields)
        {
            if (TryGetNumber(command, "camera.zoom", out var zoomPercent) &&
                TryReadSnapshotNumber(snapshot, Ptz, MatterClusterMapper.PtzAttrZoomMax) is { } zoomMax &&
                zoomMax > 1)
            {
                var step = (int)Math.Clamp(
                    Math.Round(zoomPercent / 100.0 * (zoomMax - 1), MidpointRounding.AwayFromZero) + 1, 1, zoomMax);
                fields.Add($"\"{PtzWireFieldZoom}\":{Int(step)}");
            }
        }
    }

    private static double? TryReadSnapshotNumber(
        IReadOnlyDictionary<uint, string>? snapshot, uint clusterId, string attrKey)
    {
        if (snapshot is null || !snapshot.TryGetValue(clusterId, out var json) || string.IsNullOrEmpty(json))
            return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(attrKey, out var el)) return null;
            return el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetDouble(out var n) ? n : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static bool TryGetBool(DeviceCommand command, string key, out bool value)
    {
        foreach (var v in command.Values)
        {
            if (v.Key == key && v.Kind == CapabilityKind.Toggle && v.BoolValue is { } b)
            {
                value = b;
                return true;
            }
        }
        value = false;
        return false;
    }

    private static bool TryGetNumber(DeviceCommand command, string key, out double value)
    {
        foreach (var v in command.Values)
        {
            if (v.Key == key && v.Kind == CapabilityKind.Number && v.NumberValue is { } n)
            {
                value = n;
                return true;
            }
        }
        value = 0;
        return false;
    }

    private static bool TryResolveStructListId(string? clusterJson, string decimalAttrKey, string name, out int id)
    {
        id = 0;
        if (string.IsNullOrEmpty(clusterJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(decimalAttrKey, out var list)) return false;
            if (list.ValueKind != JsonValueKind.Array) return false;

            foreach (var entry in list.EnumerateArray())
            {
                if (TryReadNamedEntryId(entry, name, out id)) return true;
            }
        }
        catch (JsonException)
        {
        }
        id = 0;
        return false;
    }

    private static bool TryReadNamedEntryId(JsonElement entry, string name, out int id)
    {
        id = 0;
        return entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty(MatterClusterMapper.PresetFieldName, out var entryName)
            && entryName.ValueKind == JsonValueKind.String
            && string.Equals(entryName.GetString(), name, StringComparison.Ordinal)
            && entry.TryGetProperty(MatterClusterMapper.PresetFieldId, out var entryId)
            && entryId.ValueKind == JsonValueKind.Number
            && entryId.TryGetInt32(out id);
    }

    private static bool TryGetOpenEnum(DeviceCommand command, string key, out string value)
    {
        foreach (var v in command.Values)
        {
            if (v.Key == key && v.Kind == CapabilityKind.OpenEnum && (v.TextValue ?? v.TokenValue) is { } text)
            {
                value = text;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool TryGetToken(DeviceCommand command, string key, out string value)
    {
        foreach (var v in command.Values)
        {
            if (v.Key == key && v.TokenValue is { } t &&
                v.Kind is CapabilityKind.Enum or CapabilityKind.OpenEnum)
            {
                value = t;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    private static bool TryGetColor(DeviceCommand command, string key, out ColorValue value)
    {
        foreach (var v in command.Values)
        {
            if (v.Key == key && v.Kind == CapabilityKind.Color && v.ColorValue is { } c)
            {
                value = c;
                return true;
            }
        }
        value = null!;
        return false;
    }

    internal static int PercentToZclLevel(double percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        return (int)Math.Round(clamped / 100.0 * ZclLevelMax, MidpointRounding.AwayFromZero);
    }

    internal static int PercentToFanPercent(double percent)
        => (int)Math.Round(Math.Clamp(percent, 0, 100), MidpointRounding.AwayFromZero);

    internal static int CelsiusToCentiDegrees(double celsius)
        => (int)Math.Round(celsius * CentiDegreePerDegree, MidpointRounding.AwayFromZero);

    internal static int KelvinToMireds(double kelvin)
    {
        if (kelvin <= 0) return 0;
        var mireds = (int)Math.Round(1_000_000.0 / kelvin, MidpointRounding.AwayFromZero);
        return Math.Clamp(mireds, 1, 65279);
    }

    internal static (int X, int Y) RgbToMatterXy(ColorValue color)
    {
        if (color.X is { } cx && color.Y is { } cy)
        {
            return (ClampXy(cx), ClampXy(cy));
        }

        double r = Expand(color.Red / 255.0);
        double g = Expand(color.Green / 255.0);
        double b = Expand(color.Blue / 255.0);

        double bigX = r * 0.4124 + g * 0.3576 + b * 0.1805;
        double bigY = r * 0.2126 + g * 0.7152 + b * 0.0722;
        double bigZ = r * 0.0193 + g * 0.1192 + b * 0.9505;

        double sum = bigX + bigY + bigZ;
        double x = sum <= 0 ? 0 : bigX / sum;
        double y = sum <= 0 ? 0 : bigY / sum;

        return (ClampXy(x), ClampXy(y));

        static double Expand(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static int ClampXy(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 65535, MidpointRounding.AwayFromZero);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string WrapAttributeValueForWrite(uint clusterId, uint attributeId, string valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson)) return valueJson;

        return valueJson.Trim();
    }
}
