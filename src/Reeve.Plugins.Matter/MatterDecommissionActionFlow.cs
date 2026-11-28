using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed class MatterDecommissionActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "decommission-intro";
    internal const string StepForm = "decommission-form";
    internal const string StepRun = "decommission-run";
    internal const string FieldNodeId = "NodeId";
    internal const string FieldUnlistedNodeId = "UnlistedNodeId";

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterDecommissionActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.HostLogger;
    }

    public string ActionId => "decommission";

    public string Label => "Remove device";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Remove a Matter device",
        "This decommissions a device from this hub: it is removed from the fabric and cleared from the " +
        "device list. If the device is ONLINE, its fabric credentials are removed on-device (a clean removal). " +
        "If the device is OFFLINE, it is still removed from this hub, but it will KEEP this hub's fabric " +
        "credentials until it is factory-reset — factory-reset it before pairing it to another ecosystem. " +
        "Continue to pick which device to remove.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => HandleIntroAsync(cancellationToken),
            StepForm => HandleFormAsync(answers, cancellationToken),
            StepRun => HandleRunAsync(context, cancellationToken),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private async Task<ConfigFlowResult> HandleIntroAsync(CancellationToken ct)
    {
        var nodes = await _plugin.FabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return new ConfigFlowResult.Error("There are no commissioned Matter devices to remove.");
        }

        var field = MatterNodePicker.Field(FieldNodeId, "Device to remove", nodes, required: false);
        var unlisted = new PluginConfigField(
            FieldUnlistedNodeId,
            "Node ID not listed",
            PluginConfigFieldType.Text,
            Required: false,
            Sensitive: false,
            DefaultValue: null,
            Description: "Only for a device the list does not show but the Matter adapter still holds. "
                + "Used instead of the selection above.");

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepForm,
                "Select the device to remove",
                new[] { field, unlisted },
                description: MatterNodePicker.StepDescription));
    }

    private async Task<ConfigFlowResult> HandleFormAsync(
        IReadOnlyDictionary<string, object?> answers, CancellationToken ct)
    {
        var (_, resolutionError) = await ResolveTargetAsync(answers, ct);
        if (resolutionError is not null)
        {
            return new ConfigFlowResult.Retry(resolutionError);
        }

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Polling(
                StepRun,
                "Removing device",
                pollIntervalMs: 2000,
                description: "Decommissioning the device and clearing it from the hub."));
    }

    private async Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context, CancellationToken ct)
    {
        if (!context.PriorStepAnswers.TryGetValue(StepForm, out var formAnswers) ||
            formAnswers is null)
        {
            return new ConfigFlowResult.Error("A device is required. Start the action again and pick a device.");
        }

        var (nodeId, resolutionError) = await ResolveTargetAsync(formAnswers, ct);
        if (resolutionError is not null)
        {
            return new ConfigFlowResult.Error(resolutionError);
        }

        try
        {
            var listed = await _plugin.FabricStore.GetCurrentNodeAsync(nodeId, ct) is not null;
            if (listed) await AuditStartedAsync(context, nodeId, ct);

            var outcome = await _plugin.RemoveDeviceAsync(nodeId, ct);
            if (outcome.Refusal is { } refusal)
            {
                return new ConfigFlowResult.Error(refusal);
            }

            if (!listed) await AuditStartedAsync(context, nodeId, ct);

            var message = outcome switch
            {
                { AdapterReachable: false } =>
                    "The device was removed from this hub, but this hub could not reach the Matter adapter, so " +
                    "the device was never asked to drop its fabric credentials. Check that the adapter workload " +
                    "is running. The device still holds this hub's credentials — factory-reset it before " +
                    "pairing it to another ecosystem.",
                { RemovedOnDevice: true } =>
                    "The device was removed from this hub and its fabric credentials were removed on-device.",
                _ =>
                    "The device was removed from this hub, but it did not confirm the removal of its fabric " +
                    "credentials — it did not answer, or it refused. It may still be holding this hub's " +
                    "credentials, so factory-reset it before pairing it to another ecosystem.",
            };

            return new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["RemovedNodeId"] = nodeId.ToString(),
                ["RemovedOnDevice"] = outcome.RemovedOnDevice,
                ["AdapterReachable"] = outcome.AdapterReachable,
                ["Confirmed"] = outcome.Confirmed,
                ["Message"] = message,
            });
        }
        catch (OperationCanceledException)
        {
            return new ConfigFlowResult.Error("Removing the device timed out. Start the action again.");
        }
        catch (Exception ex)
        {
            return new ConfigFlowResult.Error($"Failed to remove the device: {ex.Message}");
        }
    }

    private static Task AuditStartedAsync(InstanceActionContext context, ulong nodeId, CancellationToken ct) =>
        context.HostServices.AuditSink.WriteAsync(
            "matter.decommission.started",
            "PluginInstance",
            actorUserId: context.UserId,
            metadata: new { nodeId, flowId = context.FlowId },
            cancellationToken: ct);

    private async Task<(ulong NodeId, string? Error)> ResolveTargetAsync(
        IReadOnlyDictionary<string, object?> answers, CancellationToken ct)
    {
        answers.TryGetValue(FieldUnlistedNodeId, out var typed);
        if (typed?.ToString()?.Trim() is { Length: > 0 } typedId)
        {
            return ulong.TryParse(typedId, NumberStyles.None, CultureInfo.InvariantCulture, out var nodeId) && nodeId != 0
                ? (nodeId, null)
                : (0UL, $"\"{typedId}\" is not a Node ID: enter its decimal number, or leave the field empty and choose a device.");
        }

        answers.TryGetValue(FieldNodeId, out var selected);
        return await MatterNodePicker.ResolveAsync(_plugin.FabricStore, selected?.ToString(), ct);
    }
}
