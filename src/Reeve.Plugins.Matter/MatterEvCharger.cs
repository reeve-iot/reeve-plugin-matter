using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterEvCharger
{
    public const string ChargingEnabledKey = "evcharger.chargingEnabled";
    public const string MaximumChargeCurrentKey = "evcharger.maximumChargeCurrent";
    public const string ModeKey = "evcharger.mode";

    public const uint CommandDisable = 0x01;
    public const uint CommandEnableCharging = 0x02;
    public const uint AttrUserMaximumChargeCurrent = 9;

    private const string AttrState = "0";
    private const string AttrSupplyState = "1";
    private const string AttrFaultState = "2";
    private const string AttrCircuitCapacity = "5";
    private const string AttrMinimumChargeCurrent = "6";
    private const string AttrUserMaximum = "9";
    private const string AttrStateOfCharge = "48";
    private const string AttrSessionDuration = "65";
    private const string AttrSessionEnergyCharged = "66";
    private const int SupplyDisabled = 0;
    private const int SupplyChargingEnabled = 1;
    private const int SupplyDisabledError = 3;
    private const int SupplyDisabledDiagnostics = 4;
    private const int SupplyEnabled = 5;
    private const double Milli = 1000.0;

    private static readonly IReadOnlyList<string> States =
    [
        EvChargerStateTokens.NotPluggedIn, EvChargerStateTokens.PluggedInNoDemand, EvChargerStateTokens.PluggedInDemand,
        EvChargerStateTokens.PluggedInCharging, EvChargerStateTokens.PluggedInDischarging, EvChargerStateTokens.SessionEnding,
        EvChargerStateTokens.Fault,
    ];

    private static readonly IReadOnlyDictionary<int, string> Faults = new Dictionary<int, string>
    {
        [1] = "MeterFailure", [2] = "OverVoltage", [3] = "UnderVoltage", [4] = "OverCurrent", [5] = "ContactWetFailure",
        [6] = "ContactDryFailure", [7] = "GroundFault", [8] = "PowerLoss", [9] = "PowerQuality", [10] = "PilotShortCircuit",
        [11] = "EmergencyStop", [12] = "EvDisconnected", [13] = "WrongPowerSupply", [14] = "LiveNeutralSwap",
        [15] = "OverTemperature", [255] = "Other",
    };

    public static bool Publishes(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterEnergyEvse);

    public static DiscoveredEnumFeature? DeclareState(string? evse) =>
        MatterClusterMapper.ClusterExposesAttribute(evse, AttrState)
            ? new DiscoveredEnumFeature("state", "State", false, States)
            : null;

    public static DiscoveredToggleFeature? DeclareChargingEnabled(string? evse) =>
        MatterClusterMapper.ClusterExposesAttribute(evse, AttrSupplyState)
            ? new DiscoveredToggleFeature("supply_state", "Charging enabled",
                MatterClusterMapper.ClusterAcceptsCommand(evse, CommandEnableCharging)
                && MatterClusterMapper.ClusterAcceptsCommand(evse, CommandDisable))
            : null;

    public static DiscoveredNumericFeature? DeclareMaximumChargeCurrent(string? evse)
    {
        if (!MatterClusterMapper.ClusterExposesAttribute(evse, AttrUserMaximum)) return null;
        var (min, max) = CurrentRange(evse);
        return new DiscoveredNumericFeature("user_maximum_charge_current", "Maximum charge current", true, min, max, null, "A");
    }

    public static DiscoveredNumericFeature? Numeric(string? evse, string attribute, string key, string label, string unit) =>
        MatterClusterMapper.ClusterExposesAttribute(evse, attribute)
            ? new DiscoveredNumericFeature(key, label, false, null, null, null, unit)
            : null;

    public static DiscoveredNumericFeature? DeclareCircuitCapacity(string? evse) =>
        Numeric(evse, AttrCircuitCapacity, "circuit_capacity", "Circuit capacity", "A");

    public static DiscoveredNumericFeature? DeclareSessionEnergy(string? evse) =>
        Numeric(evse, AttrSessionEnergyCharged, "session_energy_charged", "Session energy", "Wh");

    public static DiscoveredNumericFeature? DeclareSessionDuration(string? evse) =>
        Numeric(evse, AttrSessionDuration, "session_duration", "Session duration", "s");

    public static DiscoveredNumericFeature? DeclareStateOfCharge(string? evse) =>
        MatterClusterMapper.ClusterExposesAttribute(evse, AttrStateOfCharge)
            ? new DiscoveredNumericFeature("state_of_charge", "State of charge", false, 0, 100, 1, "%")
            : null;

    public static DiscoveredTextFeature? DeclareFault(string? evse) =>
        MatterClusterMapper.ClusterExposesAttribute(evse, AttrFaultState) ? new DiscoveredTextFeature("fault_state", "Fault", false) : null;

    public static string? ReadState(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrState) is { } state && state >= 0 && state < States.Count && state == Math.Floor(state)
            ? States[(int)state]
            : null;

    public static bool? ReadChargingEnabled(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrSupplyState) switch
        {
            SupplyChargingEnabled or SupplyEnabled => true,
            SupplyDisabled or SupplyDisabledError or SupplyDisabledDiagnostics => false,
            _ => null,
        };

    public static string? ReadFault(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrFaultState) is { } fault && Faults.TryGetValue((int)fault, out var name) ? name : null;

    public static double? ReadMaximumChargeCurrent(IReadOnlyDictionary<uint, string> snapshot) => Scaled(snapshot, AttrUserMaximum, Milli);

    public static double? ReadCircuitCapacity(IReadOnlyDictionary<uint, string> snapshot) => Scaled(snapshot, AttrCircuitCapacity, Milli);

    public static double? ReadSessionEnergy(IReadOnlyDictionary<uint, string> snapshot) => Scaled(snapshot, AttrSessionEnergyCharged, Milli);

    public static int? ReadSessionDuration(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrSessionDuration) is { } seconds && seconds >= 0 && seconds <= int.MaxValue ? (int)seconds : null;

    public static double? ReadStateOfCharge(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrStateOfCharge) is { } percent && percent is >= 0 and <= 100 ? percent : null;

    public static IReadOnlyList<MatterCommandTranslator.ClusterWrite> Writes(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var writes = new List<MatterCommandTranslator.ClusterWrite>();
        foreach (var value in command.Values.Where(v => v.Key == MaximumChargeCurrentKey))
        {
            var evse = snapshot?.GetValueOrDefault(MatterClusterMapper.ClusterEnergyEvse);
            if (value.NumberValue is not { } amperes || !MatterClusterMapper.ClusterExposesAttribute(evse, AttrUserMaximum))
                throw new MatterCommandNotTranslatableException("This charger has no maximum charge current to set; nothing was sent.");
            var (min, max) = CurrentRange(evse);
            if (amperes < (min ?? 0) || amperes > (max ?? double.MaxValue))
                throw new MatterCommandNotTranslatableException(
                    $"{amperes} A is outside the range {min} to {max} A of this charger; nothing was sent.");
            writes.Add(new MatterCommandTranslator.ClusterWrite(
                MatterClusterMapper.ClusterEnergyEvse, AttrUserMaximumChargeCurrent,
                Math.Round(amperes * Milli).ToString(CultureInfo.InvariantCulture)));
        }

        return writes;
    }

    public static MatterCommandTranslator.ClusterInvoke? PlanSupply(DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var value = command.Values.FirstOrDefault(v => v.Key == ChargingEnabledKey);
        if (value?.BoolValue is not { } on || snapshot is null || !snapshot.TryGetValue(MatterClusterMapper.ClusterEnergyEvse, out var evse))
            return null;
        if (!on)
            return new MatterCommandTranslator.ClusterInvoke(
                MatterClusterMapper.ClusterEnergyEvse, CommandDisable, MatterWriteCommandMapping.EmptyCommandPayload);

        var minimum = Scaled(snapshot, AttrMinimumChargeCurrent, 1.0);
        var circuit = Scaled(snapshot, AttrCircuitCapacity, 1.0);
        if (minimum is not { } min || circuit is not { } max)
            throw new MatterCommandNotTranslatableException(
                "Enabling charging needs the minimum charge current and the circuit capacity, and this charger does not report them; nothing was sent.");
        _ = evse;
        return new MatterCommandTranslator.ClusterInvoke(
            MatterClusterMapper.ClusterEnergyEvse, CommandEnableCharging,
            $"{{\"0\":null,\"1\":{min.ToString("0", CultureInfo.InvariantCulture)},\"2\":{max.ToString("0", CultureInfo.InvariantCulture)}}}");
    }

    private static (double? Min, double? Max) CurrentRange(string? evse)
    {
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterEnergyEvse] = evse ?? "{}" };
        return (Scaled(snapshot, AttrMinimumChargeCurrent, Milli), Scaled(snapshot, AttrCircuitCapacity, Milli));
    }

    private static double? Scaled(IReadOnlyDictionary<uint, string> snapshot, string attribute, double divisor) =>
        Number(snapshot, attribute) is { } value ? value / divisor : null;

    private static double? Number(IReadOnlyDictionary<uint, string> snapshot, string attribute)
    {
        var root = MatterJson.Root(snapshot.GetValueOrDefault(MatterClusterMapper.ClusterEnergyEvse));
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(attribute, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                ? number
                : null;
    }
}
