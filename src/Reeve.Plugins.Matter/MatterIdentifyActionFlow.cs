using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterIdentifyActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "identify-intro";
    internal const string StepForm = "identify-form";
    internal const string StepRun = "identify-run";
    internal const string FieldNodeId = "NodeId";

    internal const uint ClusterIdentify = 0x0003;
    internal const uint CommandIdentify = 0x00;
    internal const string IdentifyPayload = "{\"0\":15}";

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterIdentifyActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.HostLogger;
    }

    public string ActionId => "identify";

    public string Label => "Identify device";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Identify a Matter device",
        "This triggers the device's Identify response (blink, beep, or similar) for ~15 seconds, " +
        "helping you locate it among other devices. Continue to pick which device to identify.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => HandleIntroAsync(cancellationToken),
            StepForm => Task.FromResult<ConfigFlowResult>(HandleForm()),
            StepRun => HandleRunAsync(context, cancellationToken),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private async Task<ConfigFlowResult> HandleIntroAsync(CancellationToken ct)
    {
        var nodes = await _plugin.FabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return new ConfigFlowResult.Error("There are no commissioned Matter devices to identify.");
        }

        var field = MatterNodePicker.Field(FieldNodeId, "Device to identify", nodes);

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepForm,
                "Select the device to identify",
                new[] { field },
                description: MatterNodePicker.StepDescription));
    }

    private static ConfigFlowResult.NextStep HandleForm()
    {
        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Polling(
                StepRun,
                "Sending identify command",
                pollIntervalMs: 2000,
                description: "Invoking the Identify command on the device."));
    }

    private async Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context, CancellationToken ct)
    {
        if (!context.PriorStepAnswers.TryGetValue(StepForm, out var formAnswers) ||
            formAnswers is null ||
            !formAnswers.TryGetValue(FieldNodeId, out var raw))
        {
            return new ConfigFlowResult.Error("A device is required. Return to the previous step and pick a device.");
        }

        var (nodeId, resolutionError) = await MatterNodePicker.ResolveAsync(_plugin.FabricStore, raw?.ToString(), ct);
        if (resolutionError is not null)
        {
            return new ConfigFlowResult.Error(resolutionError);
        }

        try
        {
            LogInvokingIdentify(_logger, nodeId);

            await context.HostServices.AuditSink.WriteAsync(
                "matter.identify.invoked",
                "PluginInstance",
                actorUserId: context.UserId,
                metadata: new { nodeId, flowId = context.FlowId },
                cancellationToken: ct);

            await _plugin.InvokeCommandAsync(
                nodeId,
                MatterPlugin.DefaultApplicationEndpointId,
                ClusterIdentify,
                CommandIdentify,
                IdentifyPayload,
                ct);

            return new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["Success"] = true,
                ["NodeId"] = nodeId.ToString(),
                ["Description"] = "The device should now identify itself (blink/beep) for ~15 s.",
            });
        }
        catch (MatterAdapterNotConnectedException)
        {
            return new ConfigFlowResult.Error("Cannot reach the Matter adapter. Ensure the adapter workload is running.");
        }
        catch (MatterCommandFailedException ex)
        {
            return new ConfigFlowResult.Error($"The Identify command was rejected by the device: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ConfigFlowResult.Error("The identify command was cancelled.");
        }
        catch (OperationCanceledException)
        {
            return new ConfigFlowResult.Error(
                "The device did not respond to the Identify command (timeout). " +
                "The device may be offline or unresponsive.");
        }
        catch (Exception ex)
        {
            return new ConfigFlowResult.Error(
                $"The Identify command encountered an unexpected error: {ex.Message}");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterIdentifyFlow] Invoking Identify (cluster 0x0003 cmd 0x00) on node {NodeId}.")]
    private static partial void LogInvokingIdentify(ILogger logger, ulong nodeId);
}
