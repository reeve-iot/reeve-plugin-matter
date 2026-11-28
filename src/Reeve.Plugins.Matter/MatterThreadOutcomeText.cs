using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal static class MatterThreadOutcomeText
{
    internal const string HubNotChosen = "hub-not-chosen";
    internal const string ReadNotStarted = "read-not-started";
    internal const string Stopping = "stopping";
    internal const string Interrupted = "interrupted";
    internal const string SourceConfigured =
        "A Thread source is configured on this instance; switch it to None / External hub to import or forget a hub's network. "
        + "Nothing was changed.";
    private const string UsedUp = " The sharing code was used up: generate a new one on the hub to try again.";

    public static string For(string outcome, IReadOnlyList<string>? seenMeshes = null, bool codeSpent = false) => outcome switch
    {
        MatterSharedDatasetErrorCodes.Malformed =>
            "The sharing code must be 9 digits. Check it against the hub's screen and start the action again.",
        MatterSharedDatasetErrorCodes.NotOffered =>
            "No hub is offering a sharing code to the Matter adapter. Open Share Thread network credentials on the hub, "
            + "keep that screen open, and start the action again. The hub must be on the adapter's network. Nothing was read.",
        MatterSharedDatasetErrorCodes.Rejected =>
            "The sharing code was wrong, and an attempt was used. Check the digits and try again.",
        MatterSharedDatasetErrorCodes.Consumed =>
            "The sharing code is used up. Generate a new one on the hub and try again.",
        MatterSharedDatasetErrorCodes.NoAnswer =>
            "The sharing code was wrong, the hub did not answer, or the code was already used. Check the code on the hub's screen "
            + "against what you typed; a code lives 3 minutes, so if it ran out or may be used, generate a new one on the hub. Then try again.",
        MatterSharedDatasetErrorCodes.Timeout =>
            "The hub did not answer in time. The session may have started, so the sharing code may be used up. "
            + "Generate a new one on the hub and try again.",
        "network-present" => "A Thread network is already set; forget it first." + SpentNote(codeSpent),
        "source-configured" => SourceConfigured + SpentNote(codeSpent),
        HubNotChosen =>
            "More than one hub is offering a sharing code, and the adapter was not told which one to read. Nothing was read. "
            + "Start the action again and pick the hub whose code you entered.",
        ReadNotStarted =>
            "The Matter adapter could not start the read, so the hub's address was probably not usable. "
            + "Check that the hub is reachable from the adapter, then start the action again.",
        Stopping => "The Matter plugin is stopping, so nothing was changed. Start the action again once it is running." + SpentNote(codeSpent),
        Interrupted =>
            "The read was interrupted before its result was seen, so the sharing code may be used up. "
            + "Generate a new one on the hub and start the action again.",
        "invalid-dataset" => "The Thread network the hub sent is not valid, so it was not used." + SpentNote(codeSpent),
        "mesh-not-seen" => "That Thread network is not visible on this network, so it was not used."
            + (seenMeshes is { Count: > 0 } ? $" Seen: {string.Join(", ", seenMeshes)}." : "") + SpentNote(codeSpent),
        "cannot-verify" =>
            "Reeve has no recent Thread status from the Matter adapter, so it cannot check the network. Try again in a minute."
            + SpentNote(codeSpent),
        "adapter-not-connected" => "Cannot reach the Matter adapter. Make sure it is running, then start the action again." + SpentNote(codeSpent),
        "storage-unavailable" or "storage-failed" =>
            "The Thread network could not be stored." + SpentNote(codeSpent),
        _ => $"The Thread network could not be set ({outcome})." + SpentNote(codeSpent),
    };

    private static string SpentNote(bool codeSpent) => codeSpent ? UsedUp : string.Empty;
}

internal static class MatterSharingCodeAvailability
{
    public static readonly TimeSpan ReportGrace = MatterCommissioningRuns.Retention;

    public static bool IsListed(bool? importedRecordPresent, MatterThreadStatusEvent? status,
        bool reportPending)
    {
        if (MatterThreadAcceptDecision.SourceIsConfigured(status)) return false;
        if (reportPending) return true;
        return importedRecordPresent != true;
    }
}

internal static class MatterForgetAvailability
{
    public static bool IsListed(bool? importedRecordPresent, MatterThreadStatusEvent? status) =>
        importedRecordPresent == true && !MatterThreadAcceptDecision.SourceIsConfigured(status);
}
