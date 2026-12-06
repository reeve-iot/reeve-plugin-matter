using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed class MatterFabricResetActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "fabric-reset-intro";
    internal const string StepConfirm = "fabric-reset-confirm";
    internal const string StepRun = "fabric-reset-run";
    internal const string FieldConfirm = "Confirmed";

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterFabricResetActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.HostLogger;
    }

    public string ActionId => "fabric-reset";

    public string Label => "Reset fabric storage";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Reset Matter fabric storage",
        "WARNING — DESTRUCTIVE ACTION\n\n" +
        "This removes the Matter fabric from the adapter's controller (the fabric table and its operational " +
        "credentials) and forgets every commissioned node. The adapter keeps running; it is not restarted. " +
        "Afterwards:\n\n" +
        "• This hub forgets every commissioned device. The devices themselves are not contacted and keep the old " +
        "fabric, so factory-reset each one before commissioning it again.\n" +
        "• The existing device entries in the hub are NOT removed automatically — use the " +
        "\"Remove device\" action for each one after the reset.\n\n" +
        "Use this only as a last resort for recovering from a corrupt or unrecoverable fabric. " +
        "Continue to confirm that you understand and wish to proceed.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => Task.FromResult<ConfigFlowResult>(HandleIntro()),
            StepConfirm => Task.FromResult<ConfigFlowResult>(HandleConfirm()),
            StepRun => HandleRunAsync(context, cancellationToken),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private static ConfigFlowResult.NextStep HandleIntro()
    {
        var field = new PluginConfigField(
            FieldConfirm,
            "I understand this is a destructive action and all devices must be re-paired",
            PluginConfigFieldType.Boolean,
            Required: true,
            Sensitive: false,
            DefaultValue: "false",
            Description: "Tick this box to confirm you wish to reset the Matter fabric.");

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepConfirm,
                "Confirm fabric storage reset",
                new[] { field },
                description:
                "This action is IRREVERSIBLE. Tick the confirmation box and click Continue to proceed. " +
                "The adapter is not restarted."));
    }

    private static ConfigFlowResult.NextStep HandleConfirm()
    {
        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Polling(
                StepRun,
                "Resetting fabric storage",
                pollIntervalMs: 2000,
                description: "Sending the fabric reset request to the adapter. The adapter forgets its nodes and fabric, then acknowledges."));
    }

    private async Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context, CancellationToken ct)
    {
        if (!context.PriorStepAnswers.TryGetValue(StepConfirm, out var confirmAnswers) ||
            confirmAnswers is null ||
            !confirmAnswers.TryGetValue(FieldConfirm, out var confirmedRaw) ||
            !IsConfirmed(confirmedRaw))
        {
            return new ConfigFlowResult.Error(
                "You must confirm the action before proceeding. Return to the previous step and tick the confirmation box.");
        }

        try
        {
            await context.HostServices.AuditSink.WriteAsync(
                "matter.fabric.reset.started",
                "PluginInstance",
                actorUserId: context.UserId,
                metadata: new { flowId = context.FlowId },
                cancellationToken: ct);

            var response = await _plugin.SendFabricResetAsync(ct);

            if (response.Success)
            {
                var existingFabric = await _plugin.FabricStore.GetFabricAsync(ct);
                if (existingFabric is not null)
                {
                    await _plugin.FabricStore.DeleteFabricAsync(existingFabric.Id, ct);

                    await context.HostServices.AuditSink.WriteAsync(
                        "matter.fabric.record.cleared",
                        "MatterFabric",
                        existingFabric.Id,
                        actorUserId: context.UserId,
                        metadata: new { flowId = context.FlowId },
                        cancellationToken: ct);
                }

                await context.HostServices.AuditSink.WriteAsync(
                    "matter.fabric.reset.accepted",
                    "PluginInstance",
                    actorUserId: context.UserId,
                    metadata: new { flowId = context.FlowId },
                    cancellationToken: ct);

                return new ConfigFlowResult.Finish(new Dictionary<string, object?>
                {
                    ["Success"] = true,
                    ["ResetAccepted"] = true,
                });
            }
            else
            {
                await context.HostServices.AuditSink.WriteAsync(
                    "matter.fabric.reset.rejected",
                    "PluginInstance",
                    actorUserId: context.UserId,
                    metadata: new { errorMessage = response.ErrorMessage, flowId = context.FlowId },
                    cancellationToken: ct);

                return new ConfigFlowResult.Error(
                    $"The adapter rejected the fabric reset: {response.ErrorMessage ?? "unknown error"}. " +
                    "Check the adapter logs and retry.");
            }
        }
        catch (MatterAdapterNotConnectedException)
        {
            return new ConfigFlowResult.Error(
                "Cannot reach the Matter adapter. Ensure the adapter workload is running and try again.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ConfigFlowResult.Error("The fabric reset was cancelled before the adapter responded.");
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return new ConfigFlowResult.Error(
                "The adapter did not answer the fabric reset request (timeout). It may be offline, or still waiting for a " +
                "pairing to finish before it can reset. The stored fabric record was left as it was; check the adapter " +
                "logs and run this action again, which is safe if the adapter has already reset.");
        }
        catch (Exception ex)
        {
            return new ConfigFlowResult.Error(
                $"The fabric reset encountered an unexpected error: {ex.Message}");
        }
    }

    private static bool IsConfirmed(object? value)
    {
        if (value is null) return false;
        if (value is bool b) return b;
        return string.Equals(value.ToString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }
}
