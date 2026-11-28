using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed class MatterPhoneThreadNetworkActionFlow(MatterPlugin plugin) : IInstanceActionFlow
{
    internal const string Id = "matter-phone-thread-network";
    internal const string FlowLabel = "Use this phone's Thread network";
    internal const string StepValue = "phone-thread-dataset";
    internal const string Capability = MatterPlugin.PhoneThreadDatasetKind;

    public string ActionId => Id;
    public string Label => FlowLabel;
    public string? RequiredClientCapability => Capability;

    public ConfigFlowStep StartStep => ConfigFlowStep.ClientValue(StepValue, "Use this phone's Thread network",
        MatterPlugin.PhoneThreadDatasetKind, plugin.PhoneThreadHints(),
        "Reeve takes the Thread network this phone knows, then adds Thread devices to that network by itself, with no phone. "
        + "Only a network Reeve can see on your network is offered.");

    public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context, CancellationToken cancellationToken)
    {
        if (stepId != StepValue)
            return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error("Unknown Thread network step."));
        answers.TryGetValue("value", out var value);
        return plugin.ImportPhoneThreadNetworkAsync(value?.ToString(), context.UserId, cancellationToken);
    }
}
