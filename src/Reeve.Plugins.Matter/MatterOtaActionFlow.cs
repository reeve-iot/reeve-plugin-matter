using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed class MatterOtaActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "ota-intro";
    internal const string StepForm = "ota-form";
    internal const string StepConfirm = "ota-confirm";
    internal const string StepRun = "ota-run";

    internal const string FieldNodeId = "NodeId";
    internal const string FieldAction = "Action";
    internal const string FieldTargetVersion = "TargetSoftwareVersion";
    internal const string FieldFromVersion = "CurrentSoftwareVersion";

    internal const string ActionContinue = "continue";
    internal const string ActionCheck = "check";
    internal const string ActionCancel = "cancel";

    internal const int RunPollIntervalMs = 4000;

    private static readonly TimeSpan HostFormBudget = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ConfirmReserve = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan OfferCheckBudget = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan StartWaitBudget = HostFormBudget - ConfirmReserve - OfferCheckBudget;

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterOtaActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.HostLogger;
    }

    public string ActionId => "ota-update";

    public string Label => "Update device firmware";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Update Matter device firmware",
        "The device downloads the firmware from this controller and verifies the vendor's signature itself, "
        + "then reboots into the new image and briefly goes offline. Transfers over Thread can take many "
        + "minutes. Closing this window neither cancels the update nor loses track of it — re-open the action "
        + "to watch it again, or to cancel it.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => GuardedAsync(() => RenderFormAsync(null, cancellationToken)),
            StepForm => GuardedAsync(() => HandleFormAsync(answers, context, cancellationToken)),
            StepConfirm => GuardedAsync(() => HandleConfirmAsync(answers, context, cancellationToken)),
            StepRun => GuardedAsync(() => HandleRunAsync(context, cancellationToken)),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };

        async Task<ConfigFlowResult> GuardedAsync(Func<Task<ConfigFlowResult>> body)
        {
            try
            {
                return await body();
            }
            catch (MatterAdapterNotConnectedException)
            {
                return new ConfigFlowResult.Error(
                    "Cannot reach the Matter adapter. Ensure the adapter workload is running, then try again.");
            }
            catch (TimeoutException ex)
            {
                return new ConfigFlowResult.Error(
                    $"The Matter adapter did not answer in time: {ex.Message}");
            }
            catch (MatterCommandFailedException ex)
            {
                return new ConfigFlowResult.Error($"The Matter adapter rejected the request: {ex.Message}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ConfigFlowResult.Error("The firmware update step was cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[MatterOtaFlow] Step {StepId} failed unexpectedly.", stepId);
                return new ConfigFlowResult.Error($"The firmware update step failed unexpectedly: {ex.Message}");
            }
        }
    }

    private async Task<ConfigFlowResult> RenderFormAsync(string? notice, CancellationToken ct)
    {
        var nodes = await _plugin.FabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return new ConfigFlowResult.Error("There are no commissioned Matter devices to update.");
        }

        var nodeField = new PluginConfigField(
            FieldNodeId,
            "Node ID",
            PluginConfigFieldType.Text,
            Required: true,
            Sensitive: false,
            DefaultValue: nodes.Count == 1 ? nodes[0].NodeId.ToString() : null,
            Description: "Enter the decimal Node ID of the device.");

        var actionField = new PluginConfigField(
            FieldAction,
            "Action",
            PluginConfigFieldType.Text,
            Required: false,
            Sensitive: false,
            DefaultValue: ActionContinue,
            Description:
            $"'{ActionContinue}' to go on with the update, '{ActionCheck}' to ask the ledger about this device "
            + $"now and come back here, or '{ActionCancel}' to withdraw an update already under way.");

        var description =
            "The commissioned devices, and the firmware known for each, are listed in the plugin's status "
            + $"view. Use '{ActionCheck}' to ask the ledger about one device now.";
        if (!string.IsNullOrWhiteSpace(notice))
        {
            description = notice + "\n\n" + description;
        }

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(StepForm, "Select the device to update", [nodeField, actionField], description));
    }

    private async Task<ConfigFlowResult> HandleFormAsync(
        IReadOnlyDictionary<string, object?> answers, InstanceActionContext context, CancellationToken ct)
    {
        if (!TryReadNodeId(answers, context, out var nodeId))
        {
            return await RenderFormAsync("A valid decimal Node ID is required.", ct);
        }

        var action = (Answer(answers, context, StepForm, FieldAction) ?? ActionContinue).Trim().ToLowerInvariant();
        return action switch
        {
            ActionCheck => await HandleCheckAsync(nodeId, ct),
            ActionCancel => await HandleCancelAsync(nodeId, context, ct),
            ActionContinue => await ContinueAsync(nodeId, ct),
            _ => await RenderFormAsync(
                $"'{action}' is not one of the actions this flow understands.", ct),
        };
    }

    private async Task<ConfigFlowResult> HandleCheckAsync(ulong nodeId, CancellationToken ct)
    {
        var check = await _plugin.OtaCheckAsync(nodeId, ct);
        if (!check.Success)
        {
            return await RenderFormAsync(DescribeCheckFailure(nodeId, check), ct);
        }

        var notice = check.UpdateAvailable && check.Update is { } update
            ? $"Node {nodeId}: version {VersionOf(update.AvailableSoftwareVersion, update.AvailableSoftwareVersionString)} "
              + "is available."
            : $"Node {nodeId}: the ledger answered and had nothing newer for this device.";
        return await RenderFormAsync(notice, ct);
    }

    private async Task<ConfigFlowResult> HandleCancelAsync(
        ulong nodeId, InstanceActionContext context, CancellationToken ct)
    {
        var cancel = await _plugin.OtaCancelAsync(nodeId, ct);
        if (!cancel.Success)
        {
            return new ConfigFlowResult.Error(
                $"The update for node {nodeId} could not be cancelled: {cancel.ErrorMessage ?? cancel.ErrorCode}");
        }

        await context.HostServices.AuditSink.WriteAsync(
            "matter.ota.cancelled",
            "PluginInstance",
            actorUserId: context.UserId,
            metadata: new { nodeId, result = cancel.Result, flowId = context.FlowId },
            cancellationToken: ct);

        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["Success"] = true,
            ["NodeId"] = nodeId.ToString(),
            ["Result"] = cancel.Result,
            ["Description"] = cancel.Result switch
            {
                MatterOtaCancelResults.TooLate =>
                    "The device had already started writing the image; it will flash and reboot anyway.",
                MatterOtaCancelResults.NothingToCancel =>
                    "Nothing was queued or running for this device.",
                _ => "The update was cancelled and the device keeps its current firmware.",
            },
        });
    }

    private async Task<ConfigFlowResult> ContinueAsync(ulong nodeId, CancellationToken ct)
    {
        var status = await _plugin.OtaStatusAsync(nodeId, ct);
        if (!status.Success)
        {
            return await RenderFormAsync(
                $"Node {nodeId}: the adapter could not say what is running. {Reason(status.ErrorCode, status.ErrorMessage)} "
                + "That is not the same as this device having no update.", ct);
        }

        if (status.Nodes.Any(node => node.NodeId == nodeId))
        {
            return Polling(DescribeRunning(status.Nodes.First(node => node.NodeId == nodeId)));
        }

        var available = await _plugin.OtaAvailableAsync(nodeId, ct);
        if (!available.Success)
        {
            return await RenderFormAsync(
                $"Node {nodeId}: the adapter could not say what is available. {Reason(available.ErrorCode, available.ErrorMessage)} "
                + "That is not the same as this device being current.", ct);
        }

        var update = available.Updates.FirstOrDefault(entry => entry.NodeId == nodeId);
        if (update is null)
        {
            return await RenderFormAsync(
                $"No update is known for node {nodeId}. Five states read the same way here: it is current; the "
                + "vendor has published nothing; nobody has asked yet; the version the device is running could "
                + "not be read, so any offer for it is held back; or the image already held for it is no longer "
                + $"newer than what the device runs. Use '{ActionCheck}' to ask the ledger now.", ct);
        }

        var versionField = new PluginConfigField(
            FieldTargetVersion,
            "Version to install",
            PluginConfigFieldType.Text,
            Required: true,
            Sensitive: false,
            DefaultValue: update.AvailableSoftwareVersion.ToString(CultureInfo.InvariantCulture),
            Description: "The version you are confirming. Only the version this device is offered can be "
                + "confirmed: a higher number would consent to every later release as well.");

        var fromField = new PluginConfigField(
            FieldFromVersion,
            "Version currently running",
            PluginConfigFieldType.Text,
            Required: false,
            Sensitive: false,
            DefaultValue: update.CurrentSoftwareVersion.ToString(CultureInfo.InvariantCulture),
            Description: "What the device reports running now. Carried through to the audit record.");

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepConfirm, "Confirm the firmware update", [versionField, fromField], DescribeUpdate(update)));
    }

    private async Task<ConfigFlowResult> HandleConfirmAsync(
        IReadOnlyDictionary<string, object?> answers, InstanceActionContext context, CancellationToken ct)
    {
        if (!TryReadNodeId(answers, context, out var nodeId))
        {
            return await RenderFormAsync("A valid decimal Node ID is required.", ct);
        }

        var targetText = Answer(answers, context, StepConfirm, FieldTargetVersion);
        if (!uint.TryParse(targetText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var target))
        {
            return new ConfigFlowResult.Retry(
                "A firmware version is a whole number. Confirm the version this device is offered.");
        }

        var offer = await MatterPlugin.WaitAtMostAsync(
            _plugin.OtaAvailableAsync(nodeId, ct), OfferCheckBudget, ct).ConfigureAwait(false);
        if (offer is null || !offer.Success)
        {
            return new ConfigFlowResult.Error(
                $"The update on offer for node {nodeId} could not be confirmed, so nothing was started. "
                + (offer is null
                    ? "The adapter did not answer in time."
                    : Reason(offer.ErrorCode, offer.ErrorMessage)));
        }

        var offered = offer.Updates.FirstOrDefault(entry => entry.NodeId == nodeId);
        if (offered is null)
        {
            return new ConfigFlowResult.Error(
                $"No update is on offer for node {nodeId} any more, so nothing was started. Start the action "
                + $"again and use '{ActionCheck}' to ask the ledger.");
        }

        if (target != offered.AvailableSoftwareVersion)
        {
            return new ConfigFlowResult.Retry(
                $"Node {nodeId} is offered version "
                + $"{VersionOf(offered.AvailableSoftwareVersion, offered.AvailableSoftwareVersionString)} "
                + $"({offered.AvailableSoftwareVersion}), and only that version can be confirmed. Enter it to "
                + "install it.");
        }

        uint.TryParse(
            Answer(answers, context, StepConfirm, FieldFromVersion)?.Trim(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var fromVersion);

        var start = await MatterPlugin.WaitAtMostAsync(
            _plugin.OtaStartAsync(nodeId, target, ct), StartWaitBudget, ct).ConfigureAwait(false);

        await context.HostServices.AuditSink.WriteAsync(
            "matter.ota.started",
            "PluginInstance",
            actorUserId: context.UserId,
            metadata: new
            {
                nodeId,
                fromVersion = fromVersion == 0 ? (uint?)null : fromVersion,
                toVersion = target,
                flowId = context.FlowId,
                result = start is null ? "pending" : start.Success ? "accepted" : start.ErrorCode,
            },
            cancellationToken: ct);

        if (start is null)
        {
            return Polling($"The update for node {nodeId} was requested; waiting for the adapter to answer.");
        }

        if (start.Success)
        {
            return Polling($"The update for node {nodeId} has been accepted; waiting for the device to answer.");
        }

        if (string.Equals(start.ErrorCode, MatterOtaErrorCodes.AlreadyInProgress, StringComparison.Ordinal))
        {
            return Polling($"Node {nodeId} was already being updated; watching that transfer.");
        }

        return new ConfigFlowResult.Error(DescribeStartFailure(nodeId, start));
    }

    private async Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context, CancellationToken ct)
    {
        if (!TryReadNodeId(EmptyAnswers, context, out var nodeId))
        {
            return new ConfigFlowResult.Error(
                "This update no longer knows which device it belongs to. Start the action again.");
        }

        var status = await _plugin.OtaStatusAsync(nodeId, ct);
        if (!status.Success)
        {
            return new ConfigFlowResult.Error(
                $"The adapter could not say how node {nodeId}'s update is going. {Reason(status.ErrorCode, status.ErrorMessage)} "
                + "Check the device's version before starting the update again.");
        }

        var running = status.Nodes.FirstOrDefault(node => node.NodeId == nodeId);
        if (running is not null)
        {
            return Polling(DescribeRunning(running));
        }

        var outcome = status.Outcomes.FirstOrDefault(entry => entry.NodeId == nodeId);
        if (outcome is not null)
        {
            return DescribeOutcome(nodeId, outcome);
        }

        return new ConfigFlowResult.Error(
            $"The adapter restarted and node {nodeId}'s update did not complete. Check the device's version "
            + "and start the update again.");
    }

    private static ConfigFlowResult DescribeOutcome(ulong nodeId, MatterOtaLastOutcome outcome)
    {
        if (string.Equals(outcome.Outcome, "failed", StringComparison.Ordinal))
        {
            return new ConfigFlowResult.Error(
                $"The update of node {nodeId} failed after {DescribePhase(outcome.LastPhase)} "
                + $"({DescribeBytes(outcome.LastTransferredBytes, outcome.LastTotalBytes)}). "
                + "The device keeps its current firmware.");
        }

        var description = string.Equals(outcome.Outcome, "cancelled", StringComparison.Ordinal)
            ? "The update was cancelled and the device keeps its current firmware."
            : "The device reported the new firmware as running.";

        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["Success"] = true,
            ["NodeId"] = nodeId.ToString(),
            ["Outcome"] = outcome.Outcome,
            ["Description"] = description,
        });
    }

    private static ConfigFlowResult.NextStep Polling(string description) =>
        new ConfigFlowResult.NextStep(
            ConfigFlowStep.Polling(StepRun, "Updating the device", RunPollIntervalMs, description));

    private static string DescribeRunning(MatterOtaNodeStatus node)
    {
        var progress = $"{DescribePhase(node.Phase)}, {DescribeBytes(node.TransferredBytes, node.TotalBytes)}";
        if (!string.Equals(node.Status, "stalled", StringComparison.Ordinal))
        {
            return $"Node {node.NodeId}: {progress}.";
        }

        var since = node.LastProgressUtc is { } last
            ? $" since {last.UtcDateTime:HH:mm:ss} UTC"
            : string.Empty;
        return $"Node {node.NodeId}: the transfer has stalled{since} ({progress}). The stack retries by itself.";
    }

    private static string DescribeUpdate(MatterOtaAvailableUpdate update)
    {
        var size = update.ImageSizeBytes is { } bytes
            ? $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes"
            : "unknown";
        var notes = string.IsNullOrWhiteSpace(update.ReleaseNotesUrl)
            ? string.Empty
            : $"\nRelease notes: {update.ReleaseNotesUrl}";

        return $"Node {update.NodeId} is running "
            + $"{VersionOf(update.CurrentSoftwareVersion, update.CurrentSoftwareVersionString)} and "
            + $"{VersionOf(update.AvailableSoftwareVersion, update.AvailableSoftwareVersionString)} is available."
            + $"\nDownload size: {size}."
            + notes
            + "\n\nSubmitting this step starts the transfer. The device reboots into the new firmware when it "
            + "finishes and is briefly unreachable.";
    }

    private static string DescribeCheckFailure(ulong nodeId, MatterOtaCheckResponse check) => check.ErrorCode switch
    {
        MatterOtaErrorCodes.DclUnreachable =>
            $"Node {nodeId}: the compliance ledger could not be reached, so nothing is known about updates for "
            + "this device. This is not the same as the device being current.",
        MatterOtaErrorCodes.StorageFull =>
            $"Node {nodeId}: there is no room on the firmware image volume for the download. {check.ErrorMessage}",
        MatterOtaErrorCodes.Timeout =>
            $"Node {nodeId}: the ledger query is taking longer than this step waits. It continues in the "
            + $"background — come back and use '{ActionCheck}' again shortly.",
        MatterOtaErrorCodes.NotApplicable =>
            DescribeNotApplicable(nodeId),
        _ => $"Node {nodeId}: the update check failed. {check.ErrorMessage ?? check.ErrorCode}",
    };

    private static string DescribeStartFailure(ulong nodeId, MatterOtaStartResponse start) => start.ErrorCode switch
    {
        MatterOtaErrorCodes.NotApplicable =>
            DescribeNotApplicable(nodeId),
        MatterOtaErrorCodes.StorageFull =>
            $"There is no room on the firmware image volume for node {nodeId}'s image. {start.ErrorMessage}",
        _ => $"The update of node {nodeId} could not be started: {start.ErrorMessage ?? start.ErrorCode}",
    };

    private static string DescribeNotApplicable(ulong nodeId) =>
        $"Node {nodeId} cannot take an update right now: it either carries no OTA Requestor at all, or it "
        + "has no live subscription to hear the announcement on. A sleepy or freshly rebooted device is the "
        + "usual cause — try again when it is awake.";

    private static string Reason(string? errorCode, string? errorMessage) =>
        (string.IsNullOrWhiteSpace(errorMessage) ? errorCode : errorMessage) is { Length: > 0 } said
            ? $"The adapter said: {said}."
            : "The adapter gave no reason.";

    private static string DescribePhase(string? phase) =>
        string.IsNullOrWhiteSpace(phase) || string.Equals(phase, "Unknown", StringComparison.Ordinal)
            ? "retrying"
            : phase;

    private static string DescribeBytes(long? transferred, long? total)
    {
        if (transferred is null)
        {
            return "no bytes transferred yet";
        }

        var moved = transferred.Value.ToString("N0", CultureInfo.InvariantCulture);
        return total is { } size
            ? $"{moved} of {size.ToString("N0", CultureInfo.InvariantCulture)} bytes"
            : $"{moved} bytes";
    }

    private static string VersionOf(uint version, string? versionString) =>
        string.IsNullOrWhiteSpace(versionString)
            ? version.ToString(CultureInfo.InvariantCulture)
            : versionString;

    private static readonly IReadOnlyDictionary<string, object?> EmptyAnswers = new Dictionary<string, object?>();

    private static bool TryReadNodeId(
        IReadOnlyDictionary<string, object?> answers, InstanceActionContext context, out ulong nodeId)
    {
        var text = Answer(answers, context, StepForm, FieldNodeId);
        return ulong.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out nodeId);
    }

    private static string? Answer(
        IReadOnlyDictionary<string, object?> answers, InstanceActionContext context, string stepId, string field)
    {
        if (answers.TryGetValue(field, out var direct) && direct?.ToString() is { Length: > 0 } value)
        {
            return value;
        }

        if (context.PriorStepAnswers.TryGetValue(stepId, out var prior) && prior is not null
            && prior.TryGetValue(field, out var stored) && stored?.ToString() is { Length: > 0 } persisted)
        {
            return persisted;
        }

        return null;
    }
}
