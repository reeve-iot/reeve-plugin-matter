using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal static class MatterThreadAcceptDecision
{
    public static string? ConfiguredSourceOf(MatterThreadStatusEvent? status) =>
        status is null ? null
        : status.Source == MatterThreadSources.Imported ? MatterThreadSources.None : status.Source;

    public static bool SourceIsConfigured(MatterThreadStatusEvent? status) => SourceNameIsConfigured(ConfiguredSourceOf(status));

    private static bool SourceNameIsConfigured(string? source) =>
        !string.IsNullOrWhiteSpace(source) && !string.Equals(source, MatterThreadSources.None, StringComparison.OrdinalIgnoreCase);

    public static string Decide(string? configuredSource, bool hasImportedNetwork, bool hasRecentStatus,
        bool canBrowse, bool meshIsSeen)
    {
        if (SourceNameIsConfigured(configuredSource)) return "source-configured";
        if (hasImportedNetwork) return "network-present";
        if (!hasRecentStatus || !canBrowse) return "cannot-verify";
        return meshIsSeen ? "accepted" : "mesh-not-seen";
    }
}

internal static class MatterThreadStaleness
{
    public static readonly TimeSpan Threshold = TimeSpan.FromMinutes(30);

    internal enum Action { None, Raise, Clear }

    internal sealed record Decision(DateTimeOffset? AbsentSince, Action Action,
        bool HubMayHaveFormedNewNetwork);

    public static Decision Decide(DateTimeOffset? absentSince, MatterThreadStatusEvent status,
        MatterImportedThreadNetwork imported, DateTimeOffset now, bool? issueIsRaised)
    {
        if (status.BorderRouters is null) return new(absentSince, Action.None, false);
        var seen = status.BorderRouters.Any(router => PanIdsEqual(router.ExtendedPanId,
            imported.ExtendedPanId));
        if (seen) return new(null, issueIsRaised == false ? Action.None : Action.Clear, false);

        var since = absentSince ?? now;
        var stale = now - since >= Threshold;
        if (!stale) return new(since, Action.None, false);
        var newNetwork = status.BorderRouters.Any(router =>
            string.Equals(router.NetworkName, imported.NetworkName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(router.ExtendedPanId, imported.ExtendedPanId, StringComparison.OrdinalIgnoreCase));
        return new(since, issueIsRaised == true ? Action.None : Action.Raise, newNetwork);
    }

    private static bool PanIdsEqual(string left, string right) =>
        string.Equals(NormalizePanId(left), NormalizePanId(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizePanId(string value) =>
        value.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Trim();
}
