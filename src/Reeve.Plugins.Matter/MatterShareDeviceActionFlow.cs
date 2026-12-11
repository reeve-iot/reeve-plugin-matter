using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed class MatterShareDeviceActionFlow : IInstanceActionFlow
{
    private const string AuditEntityType = "PluginInstance";

    internal const string StepIntro = "share-device-intro";
    internal const string StepForm = "share-device-form";
    internal const string StepRun = "share-device-run";
    internal const string StepConfirmClose = "share-device-confirm-close";
    internal const string FieldNodeId = "NodeId";
    internal const string FieldConfirmClose = "ConfirmClose";

    private const int PollIntervalMs = 2000;

    private const string RefusalBusy = "BUSY";

    private const string RefusalWindowNotOpen = "WINDOW_NOT_OPEN";

    private static readonly TimeSpan FailSafeSettleDelay = TimeSpan.FromSeconds(1);

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterShareDeviceActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.Logger;
    }

    public string ActionId => "share-device";

    public string Label => "Share device (multi-admin)";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Share a Matter device (multi-admin)",
        "This opens an Enhanced Commissioning Method (ECM) window on a commissioned device so another " +
        "ecosystem (e.g. Google Home, Apple Home) can also pair with it. The pairing codes are shown " +
        "ONCE — copy them immediately. Continue to pick which device to share.");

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
            StepConfirmClose => Task.FromResult(HandleConfirmClose(answers)),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private async Task<ConfigFlowResult> HandleIntroAsync(CancellationToken ct)
    {
        var nodes = await _plugin.FabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return new ConfigFlowResult.Error("There are no commissioned Matter devices to share.");
        }

        var field = MatterNodePicker.Field(FieldNodeId, "Device to share", nodes);

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepForm,
                "Select the device to share",
                new[] { field },
                description: MatterNodePicker.StepDescription));
    }

    private static ConfigFlowResult.NextStep HandleForm() => new ConfigFlowResult.NextStep(RunStep());

    private static ConfigFlowStep RunStep() =>
        ConfigFlowStep.Polling(
            StepRun,
            "Opening commissioning window",
            pollIntervalMs: PollIntervalMs,
            description: "Requesting an Enhanced Commissioning Method window from the device. This may take up to 90 seconds.");

    private static ConfigFlowResult HandleConfirmClose(IReadOnlyDictionary<string, object?> answers)
    {
        if (!IsTrue(answers, FieldConfirmClose))
        {
            return new ConfigFlowResult.Retry(
                "The commissioning window was left alone. Tick the box to close it and open a new one, or "
                + "cancel this action.");
        }

        return new ConfigFlowResult.NextStep(RunStep());
    }

    private Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context, CancellationToken ct)
    {
        var closingForeignWindowAllowed =
            context.PriorStepAnswers.TryGetValue(StepConfirmClose, out var confirmAnswers) &&
            confirmAnswers is not null &&
            IsTrue(confirmAnswers, FieldConfirmClose);

        if (!context.PriorStepAnswers.TryGetValue(StepForm, out var formAnswers) ||
            formAnswers is null ||
            !formAnswers.TryGetValue(FieldNodeId, out var raw) ||
            raw?.ToString()?.Trim() is not { Length: > 0 } answer)
        {
            return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error(
                "A device is required: choose one, then continue."));
        }

        return RunShareAsync(
            answer, closingForeignWindowAllowed, context.HostServices.AuditSink, context.UserId, context.FlowId, ct);
    }

    private async Task<ConfigFlowResult> RunShareAsync(
        string answer,
        bool closingForeignWindowAllowed,
        IPluginAuditSink audit,
        Guid? userId,
        string flowId,
        CancellationToken ct)
    {
        var (nodeId, resolutionError) = await ResolveNodeAsync(answer, ct);
        if (resolutionError is not null)
        {
            return new ConfigFlowResult.Error(resolutionError);
        }

        var run = new ShareRun();
        try
        {
            return await OpenShareWindowAsync(nodeId, closingForeignWindowAllowed, audit, userId, flowId, run, ct);
        }
        catch (Exception ex)
        {
            return ShareFailure(ex, run.Closure, ct);
        }
    }

    private async Task<ConfigFlowResult> OpenShareWindowAsync(
        ulong nodeId,
        bool closingForeignWindowAllowed,
        IPluginAuditSink audit,
        Guid? userId,
        string flowId,
        ShareRun run,
        CancellationToken ct)
    {
        await audit.WriteAsync(
            "matter.share.started", AuditEntityType, actorUserId: userId,
            metadata: new { nodeId, flowId }, cancellationToken: ct);

        var response = await _plugin.SendOpenCommissioningWindowAsync(nodeId, ct);

        if (!response.Success && IsRefusal(response.Refusal, RefusalBusy))
        {
            var decision = await DecideOnOpenWindowAsync(nodeId, closingForeignWindowAllowed, ct);
            if (decision.Confirm is not null)
            {
                return decision.Confirm;
            }

            if (decision.MayClose)
            {
                response = await CloseAndReopenAsync(nodeId, audit, userId, flowId, run, ct);
            }
        }

        return await ReportShareOutcomeAsync(nodeId, response, run.Closure, audit, userId, flowId, ct);
    }

    private async Task<MatterOpenCommissioningWindowResponse> CloseAndReopenAsync(
        ulong nodeId, IPluginAuditSink audit, Guid? userId, string flowId, ShareRun run, CancellationToken ct)
    {
        run.Closure = await CloseWindowAsync(nodeId, audit, userId, flowId, ct);

        await Task.Delay(FailSafeSettleDelay, ct);

        var response = await _plugin.SendOpenCommissioningWindowAsync(nodeId, ct);

        if (response.Success) run.Closure = Closure.Closed;
        return response;
    }

    private static async Task<ConfigFlowResult> ReportShareOutcomeAsync(
        ulong nodeId,
        MatterOpenCommissioningWindowResponse response,
        Closure closure,
        IPluginAuditSink audit,
        Guid? userId,
        string flowId,
        CancellationToken ct)
    {
        if (response.Success)
        {
            await audit.WriteAsync(
                "matter.share.window-opened", AuditEntityType, actorUserId: userId,
                metadata: new { nodeId, discriminator = response.Discriminator, flowId },
                cancellationToken: ct);

            return new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["Success"] = true,
                ["NodeId"] = nodeId.ToString(),
                ["Discriminator"] = response.Discriminator?.ToString(),
                ["ManualCode"] = response.ManualCode,
                ["QrCode"] = response.QrCode,
                ["Description"] = SuccessDescription(response, closure),
            });
        }

        await audit.WriteAsync(
            "matter.share.window-failed", AuditEntityType, actorUserId: userId,
            metadata: new { nodeId, errorMessage = response.ErrorMessage, flowId },
            cancellationToken: ct);

        return new ConfigFlowResult.Error(
            $"The device rejected the commissioning window request: {response.ErrorMessage ?? "unknown error"}. "
            + ClosureNotice(closure)
            + "Ensure the device is online and reachable, then retry.");
    }

    private static ConfigFlowResult.Error ShareFailure(Exception ex, Closure closure, CancellationToken ct) =>
        ex switch
        {
            MatterAdapterNotConnectedException => new ConfigFlowResult.Error(
                "Cannot reach the Matter adapter. Ensure the adapter workload is running. " + ClosureNotice(closure)),
            OperationCanceledException when ct.IsCancellationRequested => new ConfigFlowResult.Error(
                "Opening the commissioning window was cancelled before the adapter responded. " + ClosureNotice(closure)),
            OperationCanceledException or TimeoutException => new ConfigFlowResult.Error(
                "The adapter did not respond to the commissioning window request (timeout). "
                + "The device may be offline or unresponsive. " + ClosureNotice(closure)
                + "Check the adapter logs and retry."),
            _ => new ConfigFlowResult.Error(
                $"Opening the commissioning window encountered an unexpected error: {ex.Message} " + ClosureNotice(closure)),
        };

    private sealed class ShareRun
    {
        public Closure Closure { get; set; }
    }

    private enum Closure
    {
        None,
        Closed,

        Unknown,
    }

    private readonly record struct WindowDecision(ConfigFlowResult? Confirm, bool MayClose);

    private async Task<WindowDecision> DecideOnOpenWindowAsync(
        ulong nodeId, bool closingForeignWindowAllowed, CancellationToken ct)
    {
        var state = await _plugin.ReadCommissioningWindowStateAsync(nodeId, ct);

        if (state is { Status: MatterWindowStatus.NotOpen })
        {
            return new WindowDecision(
                new ConfigFlowResult.Error(
                    "The device is busy with another commissioning that is already under way, and no "
                    + "commissioning window is open. Wait for it to finish or time out, then retry."),
                MayClose: false);
        }

        if (state is { Status: MatterWindowStatus.EnhancedWindowOpen })
        {
            var ourFabricIndex = await _plugin.ReadCurrentFabricIndexAsync(nodeId, ct);
            if (MatterAclHelpers.IsCurrentFabricIndexKnown(ourFabricIndex) &&
                state.AdminFabricIndex == ourFabricIndex)
            {
                return new WindowDecision(null, MayClose: true);
            }
        }

        if (closingForeignWindowAllowed)
        {
            return new WindowDecision(null, MayClose: true);
        }

        var situation = state switch
        {
            null => "The device is refusing to open a commissioning window because one is already open, and it "
                + "did not say who opened it.",
            { Status: MatterWindowStatus.BasicWindowOpen } =>
                "A commissioning window is already open on the device because someone put it into pairing "
                + "mode at the device itself.",
            { Status: MatterWindowStatus.EnhancedWindowOpen, AdminVendorId: { } vendor } =>
                $"The commissioning window already open on this device was opened by another administrator "
                + $"(vendor 0x{vendor:X4}).",
            { Status: MatterWindowStatus.EnhancedWindowOpen } =>
                "The commissioning window already open on this device was opened by another administrator.",
            _ => $"The device reports a commissioning window in a state this plugin does not recognise "
                + $"({(int)state.Status}).",
        };
        return new WindowDecision(ConfirmStep(situation), MayClose: false);
    }

    private static ConfigFlowResult.NextStep ConfirmStep(string situation) =>
        new ConfigFlowResult.NextStep(ConfigFlowStep.Form(
            StepConfirmClose,
            "Close the commissioning window that is already open?",
            new[]
            {
                new PluginConfigField(
                    FieldConfirmClose,
                    "Close the existing window and open a new one",
                    PluginConfigFieldType.Boolean,
                    Required: false,
                    Sensitive: false,
                    DefaultValue: null,
                    Description: "Leave this unticked to change nothing."),
            },
            description: situation
                + "\n\n⚠ Closing it cancels whatever is using it. If someone is pairing the device right now, "
                + "their attempt will fail and any pairing codes they were given stop working. A device can "
                + "only hold one commissioning window at a time, so the alternative is to wait for that "
                + "window to close on its own."));

    private async Task<Closure> CloseWindowAsync(
        ulong nodeId, IPluginAuditSink audit, Guid? userId, string flowId, CancellationToken ct)
    {
        MatterRevokeCommissioningWindowResponse revoked;
        try
        {
            revoked = await _plugin.SendRevokeCommissioningWindowAsync(nodeId, ct);
        }
        catch (Exception ex)
        {
            await audit.WriteAsync(
                "matter.share.stale-window-close-unknown", AuditEntityType, actorUserId: userId,
                metadata: new { nodeId, error = ex.GetType().Name, flowId },
                cancellationToken: CancellationToken.None);
            if (ex is OperationCanceledException) throw;

            _logger.LogWarning(
                ex,
                "[MatterShareDevice] No answer to closing the commissioning window on node {NodeId}; opening again "
                + "anyway so the device's own answer is what the operator sees.",
                nodeId);
            return Closure.Unknown;
        }

        var gone = revoked.Success || IsRefusal(revoked.Refusal, RefusalWindowNotOpen);
        await audit.WriteAsync(
            gone ? "matter.share.stale-window-closed" : "matter.share.stale-window-close-failed",
            AuditEntityType,
            actorUserId: userId,
            metadata: new { nodeId, errorMessage = revoked.ErrorMessage, refusal = revoked.Refusal, flowId },
            cancellationToken: CancellationToken.None);

        return gone ? Closure.Closed : Closure.None;
    }

    private static string ClosureNotice(Closure closure) => closure switch
    {
        Closure.Closed => "The commissioning window that was already open has been closed, so the device is no "
            + "longer in pairing mode and any codes from that window no longer work. ",
        Closure.Unknown => "The commissioning window that was already open may have been closed — the device did "
            + "not answer — in which case any codes from that window no longer work. ",
        _ => string.Empty,
    };

    private static string SuccessDescription(MatterOpenCommissioningWindowResponse response, Closure closure)
    {
        if (response.ManualCode is null && response.QrCode is null)
        {
            return "Commissioning window opened successfully. " + ClosureNotice(closure);
        }

        var lines = new System.Text.StringBuilder();
        lines.Append("Commissioning window is open");
        if (response.Discriminator.HasValue)
            lines.Append($" (discriminator {response.Discriminator.Value})");
        lines.AppendLine(".");
        if (closure != Closure.None)
            lines.AppendLine(ClosureNotice(closure).TrimEnd());
        if (response.ManualCode is not null)
            lines.AppendLine($"Manual pairing code: {response.ManualCode}");
        if (response.QrCode is not null)
            lines.AppendLine($"QR payload: {response.QrCode}");
        lines.Append("Copy these codes now — they are shown only once.");
        return lines.ToString();
    }

    private static bool IsRefusal(string? refusal, string token) =>
        refusal is not null && string.Equals(refusal, token, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrue(IReadOnlyDictionary<string, object?> answers, string field) =>
        answers.TryGetValue(field, out var raw) && raw switch
        {
            bool b => b,
            string s => bool.TryParse(s, out var parsed) && parsed,
            _ => false,
        };

    private Task<(ulong NodeId, string? Error)> ResolveNodeAsync(string answer, CancellationToken ct) =>
        MatterNodePicker.ResolveAsync(_plugin.FabricStore, answer, ct);
}
