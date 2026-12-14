using System.Globalization;

namespace Reeve.Plugins.Matter;

internal static class MatterWriteCommandMapping
{
    internal const string EmptyCommandPayload = "{}";

    private readonly record struct CommandForm(bool TakesNumber, Func<string, long, (uint CommandId, string CommandJson)> Build);

    private static readonly Dictionary<(uint ClusterId, uint AttributeId), CommandForm> Forms = new()
    {
        [(MatterClusterMapper.ClusterLevelControl, MatterPlugin.AttrLevelControlCurrentLevel)] = Number(level =>
            (MatterPlugin.LevelControlCommandMoveToLevelWithOnOff, $"{{\"0\":{level},\"1\":0,\"2\":0,\"3\":0}}")),
        [(MatterClusterMapper.ClusterColorControl, MatterPlugin.AttrColorControlColorTemperatureMireds)] = Number(mireds =>
            (MatterPlugin.ColorControlCommandMoveToColorTemperature,
                $"{{\"0\":{mireds},\"1\":0,\"2\":{MatterPlugin.ColorControlOptionExecuteIfOff},\"3\":{MatterPlugin.ColorControlOptionExecuteIfOff}}}")),
        [(MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, MatterCommandTranslator.AttrPtzMptzPosition)] =
            new(false, (valueJson, _) => (MatterPlugin.PtzCommandMptzSetPosition, valueJson)),
        [(MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, MatterCommandTranslator.AttrPtzMptzPresets)] =
            Number(presetId => (MatterPlugin.PtzCommandMptzMoveToPreset, $"{{\"0\":{presetId}}}")),
        [(MatterClusterMapper.ClusterDoorLock, MatterPlugin.AttrDoorLockTargetState)] = Number(lockTarget =>
            (lockTarget switch
            {
                MatterCommandTranslator.LockTargetLockDoor => MatterPlugin.DoorLockCommandLockDoor,
                MatterCommandTranslator.LockTargetUnboltDoor => MatterPlugin.DoorLockCommandUnboltDoor,
                _ => MatterPlugin.DoorLockCommandUnlockDoor,
            }, EmptyCommandPayload)),
        [(MatterClusterMapper.ClusterWindowCovering, MatterPlugin.AttrWindowCoveringMotion)] = Number(motion =>
            (motion switch
            {
                0 => MatterPlugin.WindowCoveringCommandUpOrOpen,
                1 => MatterPlugin.WindowCoveringCommandDownOrClose,
                _ => MatterPlugin.WindowCoveringCommandStopMotion,
            }, EmptyCommandPayload)),
        [(MatterClusterMapper.ClusterWindowCovering, MatterPlugin.AttrWindowCoveringTargetLiftPercent100ths)] =
            Number(lift => (MatterPlugin.WindowCoveringCommandGoToLiftPercentage, $"{{\"0\":{lift}}}")),
        [(MatterClusterMapper.ClusterWindowCovering, MatterPlugin.AttrWindowCoveringTargetTiltPercent100ths)] =
            Number(tilt => (MatterPlugin.WindowCoveringCommandGoToTiltPercentage, $"{{\"0\":{tilt}}}")),
        [(MatterClusterMapper.ClusterClosureControl, MatterPlugin.AttrClosureControlMainState)] =
            Number(_ => (MatterPlugin.ClosureControlCommandStop, EmptyCommandPayload)),
        [(MatterClusterMapper.ClusterClosureControl, MatterPlugin.AttrClosureControlOverallTargetState)] =
            Number(target => (MatterPlugin.ClosureControlCommandMoveTo, $"{{\"0\":{target}}}")),
        [(MatterClusterMapper.ClusterClosureDimension, MatterPlugin.AttrClosureDimensionTargetState)] =
            Number(position => (MatterPlugin.ClosureDimensionCommandSetTarget, $"{{\"0\":{position}}}")),
        [(MatterClusterMapper.ClusterValveConfigurationAndControl, MatterPlugin.AttrValveTargetState)] = Number(valveTarget =>
            (valveTarget == 0 ? MatterPlugin.ValveCommandClose : MatterPlugin.ValveCommandOpen, EmptyCommandPayload)),
    };

    private static CommandForm Number(Func<long, (uint CommandId, string CommandJson)> build) =>
        new(true, (_, number) => build(number));

    internal static bool TryMapOnOff(string valueJson, out uint commandId)
    {
        commandId = 0;
        if (string.IsNullOrWhiteSpace(valueJson)) return false;
        var trimmed = valueJson.Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            commandId = MatterPlugin.OnOffCommandOn;
            return true;
        }
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            commandId = MatterPlugin.OnOffCommandOff;
            return true;
        }
        return false;
    }

    internal static bool TryMap(uint clusterId, uint attributeId, string valueJson, out uint commandId, out string commandJson)
    {
        commandId = 0;
        commandJson = EmptyCommandPayload;

        if (clusterId == MatterClusterMapper.ClusterOnOff)
            return TryMapOnOff(valueJson, out commandId);

        if (!Forms.TryGetValue((clusterId, attributeId), out var form))
            return false;

        long number = 0;
        if (form.TakesNumber && !TryParseUintValue(valueJson, out number))
            return false;

        (commandId, commandJson) = form.Build(valueJson, number);
        return true;
    }

    internal static bool TryParseUintValue(string valueJson, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(valueJson)) return false;
        return long.TryParse(valueJson.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0;
    }
}
