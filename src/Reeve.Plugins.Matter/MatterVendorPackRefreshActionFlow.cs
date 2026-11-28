using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.Plugins.Matter.VendorPacks;

namespace Reeve.Plugins.Matter;

public sealed class MatterVendorPackRefreshActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "vendor-packs-intro";
    internal const string StepRun = "vendor-packs-run";

    private readonly MatterPlugin _plugin;

    public MatterVendorPackRefreshActionFlow(MatterPlugin plugin) => _plugin = plugin;

    public string ActionId => "vendor-packs-refresh";

    public string Label => "Refresh vendor packs";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Refresh vendor packs",
        "Asks every configured pack source for its manifest now instead of at the next daily check. The request "
        + "is still conditional, so a source whose pack has not changed answers 304 and nothing is rebuilt. Only "
        + "the replica holding the vendor pack fetch lease fetches; on any other replica the action fetches nothing "
        + "and says so.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken) => stepId switch
    {
        StepIntro => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.NextStep(ConfigFlowStep.Polling(
            StepRun, "Refreshing vendor packs", pollIntervalMs: 2000,
            description: "Asking every pack source for its manifest."))),
        StepRun => RunAsync(cancellationToken),
        _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
    };

    private async Task<ConfigFlowResult> RunAsync(CancellationToken ct)
    {
        var report = await _plugin.RefreshVendorPacksNowAsync(ct).ConfigureAwait(false);
        if (!report.Stored)
            return new ConfigFlowResult.Error(
                "Vendor packs could not be refreshed: the plugin has no object storage to keep them in.");
        if (report.LeaseElsewhere)
            return new ConfigFlowResult.Error(
                "This replica does not hold the vendor pack fetch lease, so it fetched nothing. The replica that "
                + "holds it checks every source daily and the others reload what it publishes. Run the action "
                + "again to try once more; it fetches when it reaches the lease holder.");

        var packs = _plugin.VendorPacks.Accepted
            .Select(p => $"{ManifestJson.Show(p.Name, quoted: false)} {ManifestJson.Show(p.Version, quoted: false)}")
            .Order(System.StringComparer.Ordinal)
            .ToList();
        var inForce = packs.Count == 0 ? "none" : string.Join(", ", packs);
        var sources = report.Sources.Count == 0 ? "no source is configured" : string.Join("; ", report.Sources);
        var answered = report.EverySourceAnswered;
        var headline = report.Sources.Count == 0 ? "No vendor pack source is configured, so nothing was asked."
            : !answered ? "Not every source answered."
            : report.Changed ? "Every source answered and the packs in force changed."
            : "Every source answered and nothing changed.";

        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["Success"] = answered,
            ["Changed"] = report.Changed,
            ["Packs"] = inForce,
            ["Sources"] = sources,
            ["Description"] = $"{headline} Sources: {sources}. In force: {inForce}.",
        });
    }
}
