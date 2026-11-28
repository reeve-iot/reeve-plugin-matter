using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed class MatterForgetThreadNetworkActionFlow(MatterPlugin plugin) : IInstanceActionFlow
{
    private const string Confirm = "forget-thread-confirm";

    public string ActionId => "matter-forget-thread-network";
    public string Label => "Forget the Thread network";
    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(Confirm, Label,
        "Reeve will remove the imported Thread network. You can import it again afterwards.");

    public async Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context, CancellationToken cancellationToken)
    {
        if (stepId != Confirm) return new ConfigFlowResult.Error("Unknown Thread network action step.");
        var result = await plugin.ForgetThreadNetworkAsync(context.UserId, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            "forgotten" => new ConfigFlowResult.Finish(new Dictionary<string, object?> { ["result"] = "forgotten" }),
            "source-configured" or MatterThreadOutcomeText.Stopping => new ConfigFlowResult.Error(MatterThreadOutcomeText.For(result)),
            _ => new ConfigFlowResult.Error($"The Thread network could not be forgotten ({result})."),
        };
    }
}
