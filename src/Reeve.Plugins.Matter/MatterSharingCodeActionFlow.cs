using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed class MatterSharingCodeActionFlow : IInstanceActionFlow
{
    internal const string Id = "matter-sharing-code-thread-network";
    internal const string FlowLabel = "Use a hub's Thread network (sharing code from the hub)";

    private readonly MatterSharingCodeFlowSteps _steps;

    public MatterSharingCodeActionFlow(MatterPlugin plugin) => _steps = new(plugin, replacing: false, "Use a hub's Thread network",
        "Reeve reads your hub's Thread network once, then adds Thread devices to that network by itself, with no phone.\n\n"
        + "The code is in Google Home: open the hub, then \"Share Thread network credentials\".\n\n"
        + "Each entry uses one of the code's attempts. The code is not kept.");

    public string ActionId => Id;
    public string Label => FlowLabel;
    public ConfigFlowStep StartStep => _steps.Start;

    public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context, CancellationToken cancellationToken) =>
        _steps.SubmitAsync(stepId, answers, context.FlowId, context.UserId, context.PriorStepAnswers, cancellationToken);
}
