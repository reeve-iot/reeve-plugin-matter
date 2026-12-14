using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

internal static class MatterCanonicalVocabulary
{
    public static readonly IReadOnlyList<string> ClimateSystemModes =
    [
        ClimateModeTokens.SystemOff,
        ClimateModeTokens.Heat,
        ClimateModeTokens.Cool,
        ClimateModeTokens.Auto,
        ClimateModeTokens.FanOnly,
        ClimateModeTokens.Dry,
    ];

    public static readonly IReadOnlyList<string> CoverMotionStates =
    [
        CoverStateTokens.Open,
        CoverStateTokens.Close,
        CoverStateTokens.Stop,
    ];

    public static readonly IReadOnlyList<string> CoverOpenClose =
    [
        CoverStateTokens.Open,
        CoverStateTokens.Close,
    ];

    public static readonly IReadOnlyList<string> FanModes =
    [
        FanModeTokens.Stopped,
        FanModeTokens.Low,
        FanModeTokens.Medium,
        FanModeTokens.High,
        FanModeTokens.Auto,
    ];

    public static readonly IReadOnlyList<string> VacuumActivities =
    [
        VacuumActivityTokens.Cleaning,
        VacuumActivityTokens.Docked,
        VacuumActivityTokens.Idle,
        VacuumActivityTokens.Paused,
        VacuumActivityTokens.Returning,
        VacuumActivityTokens.Error,
    ];


    public static readonly IReadOnlyList<string> LockStates =
    [
        LockStateTokens.Locked,
        LockStateTokens.Unlocked,
        LockStateTokens.Unlatched,
    ];

    public static readonly IReadOnlyList<string> LockStatesWithoutUnlatching =
    [
        LockStateTokens.Locked,
        LockStateTokens.Unlocked,
    ];
}
