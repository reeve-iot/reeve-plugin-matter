using Microsoft.Extensions.Logging;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterCommissionActionFlow : IInstanceActionFlow
{

    internal const string StepIntro = "commission-intro";
    internal const string StepForm = "commission-form";
    internal const string StepRun = "commission-run";

    private const int PollIntervalMs = 3000;

    internal const string FieldSetupPayload = "SetupPayload";
    internal const string FieldNodeLabel = "NodeLabel";
    internal const string FieldWifiSsid = "WifiSsid";
    internal const string FieldWifiPassphrase = "WifiPassphrase";

    internal static readonly TimeSpan AbandonedAfter = TimeSpan.FromSeconds(150);

    internal const string StopSuperseded = "superseded";
    internal const string StopAbandoned = "abandoned";
    internal const string StopAborted = "aborted";

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterCommissionActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.Logger;
    }

    public string ActionId => "commission";

    public string Label => "Pair device";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Pair a Matter device",
        "Put the device into pairing mode (usually indicated by a blinking LED) and have its Matter " +
        "setup code ready (the 'MT:…' QR-code URI or the 11-digit manual code). " +
        "Then continue to enter the code.");

    public ValueTask OnFlowEndedAsync(string flowId, ConfigFlowEndReason reason, CancellationToken cancellationToken) =>
        _plugin.StopCommissioningOfEndedFlowAsync(flowId, cancellationToken);

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => Task.FromResult<ConfigFlowResult>(HandleIntro()),
            StepForm => Task.FromResult(HandleForm(answers)),
            StepRun => HandleRunAsync(context),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private static ConfigFlowResult.NextStep HandleIntro()
    {
        var fields = new[]
        {
            new PluginConfigField(
                FieldNodeLabel,
                "Device name",
                PluginConfigFieldType.Text,
                Required: false,
                Sensitive: false,
                DefaultValue: null,
                Description: "Optional human-readable name for this device (e.g. 'Living Room Thermostat')."),

            new PluginConfigField(
                FieldSetupPayload,
                "Matter setup code (MT:… or 11-digit)",
                PluginConfigFieldType.Text,
                Required: true,
                Sensitive: true,
                DefaultValue: null,
                Description: "The QR-code URI (starts with 'MT:') or the 11-digit numeric code printed on the " +
                             "device or its packaging. This value is masked and never logged."),

            new PluginConfigField(
                FieldWifiSsid,
                "Wi-Fi network name (SSID)",
                PluginConfigFieldType.Text,
                Required: false,
                Sensitive: false,
                DefaultValue: null,
                Description: "Optional. For Wi-Fi-only devices, enter the name of the Wi-Fi network to join. " +
                             "Leave blank for Thread or Ethernet devices."),

            new PluginConfigField(
                FieldWifiPassphrase,
                "Wi-Fi passphrase",
                PluginConfigFieldType.Text,
                Required: false,
                Sensitive: true,
                DefaultValue: null,
                Description: "Optional. The passphrase for the Wi-Fi network. This value is masked and never logged. " +
                             "Required if Wi-Fi SSID is provided."),
        };

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Form(
                StepForm,
                "Enter the Matter setup code",
                fields,
                description: "Locate the setup code on your device or its packaging and enter it below. " +
                             "For Wi-Fi devices, also enter your network credentials."));
    }

    private static ConfigFlowResult HandleForm(IReadOnlyDictionary<string, object?> answers)
    {
        if (!answers.TryGetValue(FieldSetupPayload, out var payloadObj) ||
            payloadObj?.ToString() is not { Length: > 0 } setupPayload)
        {
            return new ConfigFlowResult.Retry(
                "Enter the Matter setup code printed on the device or its packaging.");
        }

        if (!MatterSetupCodeHelpers.IsValidSetupPayload(setupPayload))
        {
            return new ConfigFlowResult.Retry(
                "That setup code doesn't look valid. Enter the 11- or 21-digit numeric code printed on the " +
                "device, or scan/paste the QR code starting with \"MT:\".");
        }

        return new ConfigFlowResult.NextStep(
            ConfigFlowStep.Polling(
                StepRun,
                "Commissioning device",
                pollIntervalMs: PollIntervalMs,
                description: "Pairing with the device. This can take a couple of minutes on a device that " +
                             "has to join a network first. Do not power off the device."));
    }

    private Task<ConfigFlowResult> HandleRunAsync(InstanceActionContext context)
    {
        var validation = ValidateRunInputs(context, out var inputs);
        if (validation is not null) return Task.FromResult<ConfigFlowResult>(validation);

        _plugin.CommissioningRuns.NotePolled(context.FlowId);

        Task<ConfigFlowResult>? work = _plugin.CommissioningRuns.Find(context.FlowId);
        if (work is null)
        {
            if (_plugin.CommissioningRuns.WasFlowEnded(context.FlowId))
                return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error(StoppedText(StopAborted)));

            if (!_plugin.TryCaptureLifetimeToken(out var lifetime))
            {
                return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error(
                    "The Matter plugin is shutting down. Start the action again once it is running."));
            }

            _plugin.CommissioningRuns.RequestStopOthers(context.FlowId, context.UserId, StopSuperseded);

            work = _plugin.CommissioningRuns.GetOrStart(
                context.FlowId,
                context.UserId,
                stop => Task.Run(() => RunCommissioningAsync(context, inputs, lifetime, stop)));
        }

        if (!work.IsCompleted) return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Poll(StepRun, PollIntervalMs));
        if (work.IsCompletedSuccessfully) return work;

        return Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error(
            "Commissioning stopped unexpectedly. Start the action again."));
    }

    private sealed record RunInputs(
        string SetupPayload, string? NodeLabel, string? WifiSsid, string? WifiPassphrase)
    {
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append("SetupPayload = ***REDACTED***, NodeLabel = ").Append(NodeLabel);
            builder.Append(", WifiSsid = ").Append(WifiSsid);
            builder.Append(", WifiPassphrase = ").Append(WifiPassphrase is null ? "null" : "***REDACTED***");
            return true;
        }
    }

    private static ConfigFlowResult.Error? ValidateRunInputs(InstanceActionContext context, out RunInputs inputs)
    {
        inputs = null!;
        if (!context.PriorStepAnswers.TryGetValue(StepForm, out var formAnswers))
        {
            return new ConfigFlowResult.Error(
                "Commissioning code was not provided. Start the action again and enter the code.");
        }

        if (formAnswers is null ||
            !formAnswers.TryGetValue(FieldSetupPayload, out var payloadObj) ||
            payloadObj?.ToString() is not { Length: > 0 } setupPayload)
        {
            return new ConfigFlowResult.Error(
                "Commissioning code is required. Start the action again and enter the code.");
        }

        if (!MatterSetupCodeHelpers.IsValidSetupPayload(setupPayload))
        {
            return new ConfigFlowResult.Error(
                "That setup code doesn't look valid. Start the action again and enter the 11- or 21-digit " +
                "numeric code printed on the device, or scan/paste the QR code starting with \"MT:\".");
        }

        inputs = new RunInputs(
            setupPayload,
            formAnswers.TryGetValue(FieldNodeLabel, out var labelObj) ? labelObj?.ToString() : null,
            formAnswers.TryGetValue(FieldWifiSsid, out var ssidObj) ? ssidObj?.ToString() : null,
            formAnswers.TryGetValue(FieldWifiPassphrase, out var passObj) ? passObj?.ToString() : null);
        return null;
    }

    private async Task<ConfigFlowResult> RunCommissioningAsync(
        InstanceActionContext context, RunInputs inputs, CancellationToken ct, CancellationToken stop)
    {
        var (setupPayload, nodeLabel, wifiSsid, wifiPassphrase) = inputs;
        using var watch = new CancellationTokenSource();
        _ = WatchForAbandonmentAsync(context.FlowId, watch.Token);

        var paired = false;

        try
        {
            await context.HostServices.AuditSink.WriteAsync(
                "matter.commissioning.started",
                "PluginInstance",
                actorUserId: context.UserId,
                metadata: new { nodeLabel, hasWifi = !string.IsNullOrEmpty(wifiSsid), flowId = context.FlowId },
                cancellationToken: ct);

            var response = await _plugin.CommissionAsync(setupPayload, nodeLabel, ct,
                wifiSsid: wifiSsid, wifiPassphrase: wifiPassphrase, abort: stop, flowId: context.FlowId);
            _plugin.RecordCommission(response.Success);
            paired = response.Success;

            if (!response.Success) return await FailCommissionAsync(context, nodeLabel, response, ct);

            return await FinishCommissionAsync(context, nodeLabel, response, ct);
        }
        catch (OperationCanceledException) when (!paired && _plugin.CommissioningRuns.StopReasonOf(context.FlowId) is not null)
        {
            return await FailedAsync(context, nodeLabel, "stopped", StoppedMessage(context.FlowId));
        }
        catch (OperationCanceledException)
        {
            return await FailedAsync(context, nodeLabel, paired, "cancelled",
                "Commissioning timed out. The device may have exited pairing mode. " +
                "Reset the device and start the action again.");
        }
        catch (MatterAdapterNotConnectedException)
        {
            return await FailedAsync(context, nodeLabel, paired, "adapter-unreachable",
                "Cannot reach the Matter adapter. Ensure the adapter workload is running, then start the " +
                "action again.");
        }
        catch (Exception ex)
        {
            return await FailedAsync(context, nodeLabel, paired, ex.GetType().Name,
                $"Commissioning encountered an unexpected error: {ex.Message}");
        }
    }

    private Task<ConfigFlowResult> FailedAsync(
        InstanceActionContext context, string? nodeLabel, bool paired, string reason, string message) =>
        paired
            ? FailedAsync(context, nodeLabel, reason + "-after-pairing", PairedButIncomplete)
            : FailedAsync(context, nodeLabel, reason, message);

    private async Task<ConfigFlowResult> FailCommissionAsync(
        InstanceActionContext context, string? nodeLabel, MatterCommissionResponse response, CancellationToken ct)
    {
        await context.HostServices.AuditSink.WriteAsync(
            "matter.commissioning.failed",
            "PluginInstance",
            metadata: new
            {
                nodeLabel,
                errorCode = response.ErrorCode,
                errorMessage = response.ErrorMessage,
                flowId = context.FlowId
            },
            cancellationToken: ct);

        return new ConfigFlowResult.Error(CommissionFailureMessage(context.FlowId, response));
    }

    private string CommissionFailureMessage(string flowId, MatterCommissionResponse response)
    {
        if (response.ErrorCode == MatterCommissionErrorCodes.Canceled) return StoppedMessage(flowId);

        if (response.ErrorCode == MatterCommissionErrorCodes.Busy)
            return "Another pairing is still running on this Matter controller. Start the action again once it has finished.";

        if (response.ErrorCode == MatterCommissionErrorCodes.SessionLost)
            return "The connection to the Matter adapter dropped before the pairing started. Start the action again.";

        if (response.ErrorCode is MatterCommissionErrorCodes.ThreadDatasetUnavailable
                or MatterCommissionErrorCodes.BleRadioNotPowered
            && !string.IsNullOrWhiteSpace(response.ErrorMessage))
        {
            return response.ErrorMessage;
        }

        return MatterCommissionFailureText.For(response.ErrorCode, response.ErrorMessage)
            ?? $"Commissioning failed: {response.ErrorMessage ?? response.ErrorCode ?? "unknown error"}. " +
            "Ensure the device is still in pairing mode and start the action again.";
    }

    private async Task<ConfigFlowResult> FinishCommissionAsync(
        InstanceActionContext context, string? nodeLabel, MatterCommissionResponse response, CancellationToken ct)
    {
        var fabricId = await EnsureFabricAsync(context, ct);

        var nodeRecord = new StoredNode(
            Guid.NewGuid(),
            response.NodeId,
            response.VendorId,
            response.ProductId,
            response.DeviceTypeId,
            null,
            DateTimeOffset.UtcNow,
            UniqueId: null,
            Label: string.IsNullOrWhiteSpace(nodeLabel) ? null : nodeLabel);

        nodeRecord = await _plugin.ResolveIdentityAndDedupeAsync(nodeRecord, ct, isFreshlyCommissioned: true);
        await _plugin.FabricStore.SaveNodeAsync(nodeRecord, ct);
        if (!string.IsNullOrWhiteSpace(nodeLabel))
            await _plugin.ApplyNodeLabelAsync(response.NodeId, nodeLabel, ct);

        await context.HostServices.AuditSink.WriteAsync(
            "matter.commissioning.succeeded",
            "MatterNode",
            nodeRecord.Id,
            actorUserId: context.UserId,
            metadata: new
            {
                nodeId = response.NodeId,
                vendorId = nodeRecord.VendorId,
                productId = nodeRecord.ProductId,
                deviceTypeId = nodeRecord.DeviceTypeId,
                nodeLabel,
                flowId = context.FlowId
            },
            cancellationToken: ct);

        await _plugin.EmitDiscoveryAfterCommissionAsync(nodeRecord, nodeLabel, ct);

        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["CommissionedNodeId"] = response.NodeId.ToString(),
            ["FabricId"] = fabricId.ToString(),
        });
    }

    private async Task<Guid> EnsureFabricAsync(InstanceActionContext context, CancellationToken ct)
    {
        var existingFabric = await _plugin.FabricStore.GetFabricAsync(ct);
        if (existingFabric is not null)
        {
            LogRefreshingFabricRecord(_logger, existingFabric.Id);
            var updatedFabric = existingFabric with
            {
                FabricLabel = MatterFabricLabels.Reeve,
                LastUsedAtUtc = DateTimeOffset.UtcNow,
            };
            await _plugin.FabricStore.SaveFabricAsync(updatedFabric, ct);
            return existingFabric.Id;
        }

        var fabricId = Guid.NewGuid();
        var fabric = new StoredFabric(
            fabricId,
            MatterFabricLabels.Reeve,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        await _plugin.FabricStore.SaveFabricAsync(fabric, ct);

        await context.HostServices.AuditSink.WriteAsync(
            "matter.fabric.created",
            "MatterFabric",
            fabricId,
            actorUserId: context.UserId,
            metadata: new { fabricLabel = MatterFabricLabels.Reeve },
            cancellationToken: ct);
        return fabricId;
    }

    private string StoppedMessage(string flowId) => StoppedText(_plugin.CommissioningRuns.StopReasonOf(flowId));

    private static string StoppedText(string? reason) => reason switch
    {
        StopSuperseded => "This pairing was stopped because a newer one was started.",
        StopAbandoned => "This pairing was stopped because nothing was checking on it any more. Start the action again.",
        StopAborted => "This pairing was stopped because the action was ended.",
        _ => "Pairing was canceled.",
    };

    private async Task WatchForAbandonmentAsync(string flowId, CancellationToken done)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(PollIntervalMs), _plugin.Clock);
            while (await timer.WaitForNextTickAsync(done).ConfigureAwait(false))
            {
                if (_plugin.CommissioningRuns.IdleFor(flowId) is not { } idle) return;
                if (idle < AbandonedAfter) continue;

                LogAbandonedFlowStopping(_logger, flowId, idle.TotalSeconds);
                _plugin.CommissioningRuns.RequestStop(flowId, StopAbandoned);
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<ConfigFlowResult> FailedAsync(
        InstanceActionContext context, string? nodeLabel, string reason, string message)
    {
        try
        {
            await context.HostServices.AuditSink.WriteAsync(
                "matter.commissioning.failed",
                "PluginInstance",
                actorUserId: context.UserId,
                metadata: new { nodeLabel, errorCode = reason, errorMessage = message, flowId = context.FlowId },
                cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterCommissionActionFlow] Could not record the failed commissioning.");
        }

        return new ConfigFlowResult.Error(message);
    }

    private const string PairedButIncomplete =
        "The device was paired, but recording it did not finish. Do not reset the device — check the " +
        "instance's devices, and start the action again only if it is missing.";

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCommissionActionFlow] Refreshing the stored fabric record on re-commission (fabricId={FabricId}).")]
    private static partial void LogRefreshingFabricRecord(ILogger logger, Guid fabricId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCommissionActionFlow] Nothing has polled flow {FlowId} for {IdleSeconds:0} s; stopping its pairing.")]
    private static partial void LogAbandonedFlowStopping(ILogger logger, string flowId, double idleSeconds);
}
