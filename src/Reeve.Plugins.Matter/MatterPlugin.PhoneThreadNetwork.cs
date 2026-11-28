using System.Text.RegularExpressions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal const string PhoneOrigin = "phone";
    internal const string PhoneThreadDatasetKind = "thread.active-operational-dataset";

    internal bool PhoneThreadFlowListed => MatterSharingCodeAvailability.IsListed(
        _hasImportedThreadNetworkRecord, _lastThreadStatus, reportPending: false);

    internal IReadOnlyDictionary<string, string> PhoneThreadHints()
    {
        var ids = new List<string>();
        var names = new List<string>();
        foreach (var router in _lastThreadStatus?.BorderRouters ?? [])
        {
            var id = NormalizePanId(router.ExtendedPanId ?? string.Empty);
            if (!HexPanId().IsMatch(id) || ids.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            ids.Add(id);
            names.Add((router.NetworkName ?? string.Empty).Replace(',', ' ').Trim());
        }
        return new Dictionary<string, string>
        {
            ["extendedPanIds"] = string.Join(',', ids),
            ["networkNames"] = string.Join(',', names),
        };
    }

    internal async Task<ConfigFlowResult> ImportPhoneThreadNetworkAsync(string? value, Guid? actorUserId, CancellationToken ct)
    {
        var tlv = value?.Trim();
        if (string.IsNullOrEmpty(tlv))
            return new ConfigFlowResult.Error("The phone sent no Thread network. Start the action again.");

        if (await PreflightThreadNetworkAsync(replacing: false, ct).ConfigureAwait(false)
            is var precedence and ("network-present" or "source-configured"))
            return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(precedence));

        var accepted = await AcceptThreadNetworkAsync(tlv, PhoneOrigin, actorUserId, replacing: false, ct).ConfigureAwait(false);
        if (accepted.Outcome != "accepted")
            return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(accepted.Outcome, accepted.SeenMeshes));

        var identity = MatterThreadDatasetTlv.ValidateAndReadIdentity(tlv);
        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["networkName"] = identity?.NetworkName,
            ["extendedPanId"] = identity?.ExtendedPanId,
            ["origin"] = PhoneOrigin,
        });
    }

    [GeneratedRegex("^[0-9A-Fa-f]{16}$")]
    private static partial Regex HexPanId();
}
