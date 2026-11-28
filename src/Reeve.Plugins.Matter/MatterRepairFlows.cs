using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;

namespace Reeve.Plugins.Matter;

public sealed class MatterRepairFlows : IRepairFlowFactory
{
    private readonly MatterPlugin _plugin;

    public MatterRepairFlows(MatterPlugin plugin)
    {
        _plugin = plugin;
    }

    public IReadOnlyCollection<IRepairFlow> RepairFlows =>
    [
        new ImportThreadNetworkRepairFlow(_plugin),
        new RestartAdapterFlow(),
    ];

    private sealed class ImportThreadNetworkRepairFlow : IRepairFlow
    {
        private readonly MatterSharingCodeFlowSteps _steps;

        public ImportThreadNetworkRepairFlow(MatterPlugin plugin) => _steps = new(plugin, replacing: true,
            "Import the Thread network again",
            "Reeve reads your hub's Thread network again, then adds Thread devices to that network by itself, with no phone. "
            + "The stored network is replaced only after the new one is accepted.\n\n"
            + "The code is in Google Home: open the hub, then \"Share Thread network credentials\".\n\n"
            + "Each entry uses one of the code's attempts. The code is not kept.");

        public string RepairFlowId => MatterPlugin.ThreadRepairFlowId;
        public ConfigFlowStep StartStep => _steps.Start;

        public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> answers,
            RepairFlowContext context, CancellationToken cancellationToken) =>
            _steps.SubmitAsync(stepId, answers, context.FlowId, context.UserId, context.PriorStepAnswers, cancellationToken);
    }

    private sealed class RestartAdapterFlow : IRepairFlow
    {
        private const string StepConfirmRestart = "confirm-restart";

        public string RepairFlowId => "matter_restart_adapter";

        public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
            StepConfirmRestart,
            "Restart Matter Adapter",
            "This flow does not restart anything and does not wait for a restart. " +
            "Restart the adapter workload yourself, for example with docker compose or your orchestrator. " +
            "Fabric state is preserved: once the adapter is back, the plugin verifies that it still holds the fabric, " +
            "so commissioned devices remain controllable without re-commissioning.\n\n" +
            "Click Continue to record in the audit log that a restart was requested, then restart the adapter.");

        public async Task<ConfigFlowResult> SubmitAsync(
            string stepId,
            IReadOnlyDictionary<string, object?> answers,
            RepairFlowContext context,
            CancellationToken cancellationToken)
        {
            if (stepId != StepConfirmRestart)
            {
                return new ConfigFlowResult.Error($"Unknown repair flow step '{stepId}'.");
            }

            await context.HostServices.AuditSink.WriteAsync(
                "matter.adapter.restart_requested",
                "PluginInstance",
                context.PluginInstanceId,
                actorUserId: context.UserId,
                metadata: new { repairFlow = RepairFlowId, note = "operator_asked_to_restart_adapter_manually" },
                cancellationToken: cancellationToken);

            return new ConfigFlowResult.Finish(new Dictionary<string, object?>());
        }
    }
}
