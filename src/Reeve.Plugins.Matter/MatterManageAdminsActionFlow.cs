using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterManageAdminsActionFlow : IInstanceActionFlow
{
    internal const string StepIntro = "manage-admins-intro";
    internal const string StepNodeForm = "manage-admins-node-form";
    internal const string StepList = "manage-admins-list";
    internal const string StepRemoveForm = "manage-admins-remove-form";
    internal const string StepRemoveRun = "manage-admins-remove-run";

    internal const string FieldNodeId = "NodeId";
    internal const string FieldFabricIndex = "FabricIndex";
    internal const string FieldAction = "Action";
    internal const string ActionRemove = "remove";
    internal const string ActionDone = "done";

    private const uint CommandRemoveFabric = 0x0Au;
    private const int NocStatusOk = 0;

    private static readonly Dictionary<int, string> NocStatusNames = new()
    {
        [1] = "InvalidPublicKey", [2] = "InvalidNodeOpId", [3] = "InvalidNOC", [4] = "MissingCsr",
        [5] = "TableFull", [6] = "InvalidAdminSubject", [9] = "FabricConflict", [10] = "LabelConflict",
        [11] = "InvalidFabricIndex",
    };

    private readonly MatterPlugin _plugin;
    private readonly ILogger _logger;

    public MatterManageAdminsActionFlow(MatterPlugin plugin)
    {
        _plugin = plugin;
        _logger = plugin.Logger;
    }

    public string ActionId => "manage-admins";

    public string Label => "Manage admins";

    public ConfigFlowStep StartStep => ConfigFlowStep.InfoMessage(
        StepIntro,
        "Manage Matter fabric admins",
        "This shows all fabrics (admin ecosystems) commissioned on your devices and lets you remove " +
        "a foreign admin fabric — for example, if you used 'Share device' but no longer want another " +
        "ecosystem to control the device.\n\n" +
        "⚠ **Removing a fabric is PERMANENT and cannot be undone.** The removed ecosystem " +
        "will lose access to the device immediately.\n\n" +
        "Continue to pick a device to read live fabric information from.");

    public Task<ConfigFlowResult> SubmitAsync(
        string stepId,
        IReadOnlyDictionary<string, object?> answers,
        InstanceActionContext context,
        CancellationToken cancellationToken)
    {
        return stepId switch
        {
            StepIntro => HandleIntroAsync(cancellationToken),
            StepNodeForm => HandleNodeFormAsync(answers, cancellationToken),
            StepList => HandleListAsync(context, cancellationToken),
            StepRemoveForm => HandleRemoveFormAsync(answers, context, cancellationToken),
            StepRemoveRun => HandleRemoveRunAsync(context, cancellationToken),
            _ => Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error($"Unknown action flow step '{stepId}'.")),
        };
    }

    private async Task<ConfigFlowResult> HandleIntroAsync(CancellationToken ct)
    {
        var nodes = await _plugin.FabricStore.GetNodesAsync(ct);
        if (nodes.Count == 0)
        {
            return new ConfigFlowResult.Error("There are no commissioned Matter devices. Commission a device first.");
        }

        return new ConfigFlowResult.NextStep(ConfigFlowStep.Form(
            StepNodeForm,
            "Pick a device to read live fabric info from",
            new[] { MatterNodePicker.Field(FieldNodeId, "Device", nodes) },
            description: "Pick any commissioned device — the fabric list is the same on all devices in this fabric."));
    }

    private async Task<ConfigFlowResult> HandleNodeFormAsync(
        IReadOnlyDictionary<string, object?> answers, CancellationToken ct)
    {
        answers.TryGetValue(FieldNodeId, out var raw);
        var (nodeId, resolutionError) = await MatterNodePicker.ResolveAsync(_plugin.FabricStore, raw?.ToString(), ct);
        if (resolutionError is not null)
        {
            return new ConfigFlowResult.Retry(resolutionError);
        }

        IReadOnlyList<MatterFabricEntry> fabrics;
        uint currentFabricIndex;
        try
        {
            fabrics = await _plugin.EnumerateFabricsAsync(nodeId, ct);
            currentFabricIndex = await _plugin.ReadCurrentFabricIndexAsync(nodeId, ct);
        }
        catch (MatterAdapterNotConnectedException)
        {
            return new ConfigFlowResult.Error("Cannot reach the Matter adapter. Ensure the adapter workload is running.");
        }
        catch (OperationCanceledException)
        {
            return new ConfigFlowResult.Error("Reading fabric list timed out. Please try again.");
        }

        if (fabrics.Count == 0)
        {
            return new ConfigFlowResult.Error(
                $"Could not read the fabric list from node {nodeId}. " +
                "The device may be offline or unreachable.");
        }

        var ownFabricKnown = MatterAclHelpers.IsCurrentFabricIndexKnown(currentFabricIndex);
        var lines = new System.Text.StringBuilder();
        lines.AppendLine($"Live fabrics on node {nodeId}:");
        lines.AppendLine();
        foreach (var f in fabrics)
        {
            var self = ownFabricKnown && f.FabricIndex == currentFabricIndex
                ? " ← **THIS HUB** (cannot remove)"
                : string.Empty;
            var label = string.IsNullOrWhiteSpace(f.Label) ? "(no label)" : f.Label;
            lines.AppendLine($"- **Fabric index {f.FabricIndex}**: vendor 0x{f.VendorId:X4}, " +
                             $"node {f.NodeId} (0x{f.NodeId:X}), label \"{label}\"{self}");
        }

        if (fabrics.Count == 1)
        {
            return new ConfigFlowResult.NextStep(ConfigFlowStep.InfoMessage(
                StepList,
                "Fabric list",
                lines.ToString() +
                "\nOnly one fabric is commissioned on this device — nothing to remove."));
        }

        lines.AppendLine();
        lines.AppendLine(ownFabricKnown
            ? "To remove a fabric, note its **Fabric index** and continue. " +
              "You CANNOT remove this hub's own fabric (marked above)."
            : "This hub's own fabric index could not be read from the device, so none of the fabrics above " +
              "can be told apart from it. No fabric is offered for removal until the device answers that read.");

        return new ConfigFlowResult.NextStep(ConfigFlowStep.InfoMessage(
            StepList,
            "Fabric list",
            lines.ToString()));
    }

    private async Task<ConfigFlowResult> HandleListAsync(
        InstanceActionContext context,
        CancellationToken ct)
    {
        if (!context.PriorStepAnswers.TryGetValue(StepNodeForm, out var nodeAnswers) ||
            nodeAnswers is null ||
            !nodeAnswers.TryGetValue(FieldNodeId, out var rawNodeId) ||
            rawNodeId?.ToString() is not { Length: > 0 } nodeIdText ||
            !ulong.TryParse(nodeIdText.Trim(), out var nodeId))
        {
            return new ConfigFlowResult.Error("Could not retrieve the node ID from the previous step. Please restart.");
        }

        IReadOnlyList<MatterFabricEntry> fabrics;
        uint currentFabricIndex;
        try
        {
            fabrics = await _plugin.EnumerateFabricsAsync(nodeId, ct);
            currentFabricIndex = await _plugin.ReadCurrentFabricIndexAsync(nodeId, ct);
        }
        catch (MatterAdapterNotConnectedException)
        {
            return ReadFailed(nodeId, "the Matter adapter could not be reached, so ensure the adapter workload is running");
        }
        catch (Exception ex)
        {
            return ReadFailed(nodeId, ex.Message);
        }

        if (fabrics.Count == 0)
        {
            return ReadFailed(nodeId, "the device listed no fabric at all, which no commissioned device does");
        }

        if (!MatterAclHelpers.IsCurrentFabricIndexKnown(currentFabricIndex))
        {
            return ReadFailed(
                nodeId, "this hub's own fabric index came back unreadable, so it cannot be told apart from a foreign one");
        }

        var removable = fabrics.Where(f => f.FabricIndex != currentFabricIndex).ToList();
        if (removable.Count == 0)
        {
            return new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["Message"] = "No removable fabrics found (only this hub's own fabric is present).",
                ["FabricsEnumerated"] = fabrics.Count,
            });
        }

        var description = "Enter the Fabric Index of the fabric to remove.\nRemovable fabrics:\n" +
            string.Join("\n", removable.Select(f =>
            {
                var label = string.IsNullOrWhiteSpace(f.Label) ? "(no label)" : f.Label;
                return $"• Index {f.FabricIndex}: vendor 0x{f.VendorId:X4}, label \"{label}\"";
            }));

        return new ConfigFlowResult.NextStep(ConfigFlowStep.Form(
            StepRemoveForm,
            "Remove a fabric",
            new[]
            {
                new PluginConfigField(
                    FieldFabricIndex,
                    "Fabric Index to remove",
                    PluginConfigFieldType.Text,
                    Required: true,
                    Sensitive: false,
                    DefaultValue: null,
                    Description: description),
            },
            description: "⚠ This is PERMANENT. The removed ecosystem loses access immediately."));
    }

    private static ConfigFlowResult.Retry ReadFailed(ulong nodeId, string because) =>
        new ConfigFlowResult.Retry(
            $"Could not read the fabric list from node {nodeId}: {because.TrimEnd(' ', '.')}. Nothing was " +
            "changed, and this says nothing about which admins the device carries. Continue to read it again.");

    private async Task<ConfigFlowResult> HandleRemoveFormAsync(
        IReadOnlyDictionary<string, object?> answers, InstanceActionContext context, CancellationToken ct)
    {
        if (!answers.TryGetValue(FieldFabricIndex, out var raw) ||
            raw?.ToString() is not { Length: > 0 } fabricIndexText ||
            !uint.TryParse(fabricIndexText.Trim(), out var fabricIndex) ||
            fabricIndex == 0)
        {
            return new ConfigFlowResult.Retry(
                "Enter the Fabric Index of the fabric to remove — a non-zero number from the list above.");
        }

        if (!TryReadNodeId(context, out var nodeId))
        {
            return new ConfigFlowResult.Error("Could not retrieve the node ID from the previous step. Please restart.");
        }

        IReadOnlyList<MatterFabricEntry> fabrics;
        uint currentFabricIndex;
        try
        {
            fabrics = await _plugin.EnumerateFabricsAsync(nodeId, ct);
            currentFabricIndex = await _plugin.ReadCurrentFabricIndexAsync(nodeId, ct);
        }
        catch (MatterAdapterNotConnectedException)
        {
            return ReadFailed(nodeId, "the Matter adapter could not be reached, so ensure the adapter workload is running");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ReadFailed(nodeId, ex.Message);
        }

        if (fabrics.Count == 0 || !MatterAclHelpers.IsCurrentFabricIndexKnown(currentFabricIndex))
        {
            return ReadFailed(nodeId, "the device listed no fabric, or this hub's own fabric index came back unreadable");
        }

        var removable = fabrics.Where(f => f.FabricIndex != currentFabricIndex).Select(f => f.FabricIndex).ToList();
        if (!removable.Contains(fabricIndex))
        {
            return new ConfigFlowResult.Retry(
                $"Fabric index {fabricIndex} is not one the device can remove for this hub. Enter one of: " +
                $"{(removable.Count == 0 ? "(none)" : string.Join(", ", removable))}.");
        }

        return new ConfigFlowResult.NextStep(ConfigFlowStep.Polling(
            StepRemoveRun,
            "Removing fabric",
            pollIntervalMs: 2000,
            description: "Invoking RemoveFabric on the device."));
    }

    private static bool TryReadNodeId(InstanceActionContext context, out ulong nodeId)
    {
        nodeId = 0;
        return context.PriorStepAnswers.TryGetValue(StepNodeForm, out var nodeAnswers) &&
            nodeAnswers is not null &&
            nodeAnswers.TryGetValue(FieldNodeId, out var rawNodeId) &&
            rawNodeId?.ToString() is { Length: > 0 } nodeIdText &&
            ulong.TryParse(nodeIdText.Trim(), out nodeId);
    }

    private static bool TryReadFabricIndex(InstanceActionContext context, out uint fabricIndex)
    {
        fabricIndex = 0;
        return context.PriorStepAnswers.TryGetValue(StepRemoveForm, out var removeAnswers) &&
            removeAnswers is not null &&
            removeAnswers.TryGetValue(FieldFabricIndex, out var rawFabricIndex) &&
            rawFabricIndex?.ToString() is { Length: > 0 } fabricIndexText &&
            uint.TryParse(fabricIndexText.Trim(), out fabricIndex) &&
            fabricIndex != 0;
    }

    private async Task<ConfigFlowResult> HandleRemoveRunAsync(
        InstanceActionContext context, CancellationToken ct)
    {
        if (!TryReadNodeId(context, out var nodeId))
        {
            return new ConfigFlowResult.Error("Could not retrieve the node ID. Please restart.");
        }

        if (!TryReadFabricIndex(context, out var fabricIndex))
        {
            return new ConfigFlowResult.Error("A valid non-zero Fabric Index is required.");
        }

        try
        {
            return await RemoveFabricAsync(context, nodeId, fabricIndex, ct);
        }
        catch (MatterAdapterNotConnectedException)
        {
            return new ConfigFlowResult.Error("Cannot reach the Matter adapter. Ensure the adapter workload is running.");
        }
        catch (OperationCanceledException)
        {
            return new ConfigFlowResult.Error("RemoveFabric timed out. The device may be offline.");
        }
        catch (Exception ex)
        {
            return new ConfigFlowResult.Error($"Failed to remove fabric: {ex.Message}");
        }
    }

    private async Task<ConfigFlowResult> RemoveFabricAsync(
        InstanceActionContext context, ulong nodeId, uint fabricIndex, CancellationToken ct)
    {
        var currentFabricIndex = await _plugin.ReadCurrentFabricIndexAsync(nodeId, ct);
        if (!MatterAclHelpers.IsCurrentFabricIndexKnown(currentFabricIndex))
        {
            return new ConfigFlowResult.Error(
                "Could not read CurrentFabricIndex from the device — refusing removal as a safety measure. " +
                "Ensure the device is online and try again.");
        }

        if (MatterAclHelpers.IsOwnFabricIndex(fabricIndex, currentFabricIndex))
        {
            return new ConfigFlowResult.Error(
                $"Fabric index {fabricIndex} is THIS HUB's own fabric (CurrentFabricIndex={currentFabricIndex}). " +
                "Removing own fabric is forbidden — it would lock this hub out of the device permanently.");
        }

        await context.HostServices.AuditSink.WriteAsync(
            "matter.manage-admins.remove-fabric.started",
            "PluginInstance",
            actorUserId: context.UserId,
            metadata: new { nodeId, fabricIndex, currentFabricIndex, flowId = context.FlowId },
            cancellationToken: ct);

        LogInvokingRemoveFabric(_logger, nodeId, fabricIndex, currentFabricIndex);

        var commandPayload = $"{{\"0\":{fabricIndex}}}";
        var responseJson = await _plugin.InvokeCommandForResponseAsync(
            nodeId, (ushort)0,
            MatterClusterMapper.ClusterOperationalCredentials,
            CommandRemoveFabric,
            commandPayload,
            ct).ConfigureAwait(false);
        var status = ReadNocResponseStatus(responseJson);

        var updatedFabrics = await TryEnumerateFabricsAsync(nodeId, ct);
        var remaining = DescribeFabrics(updatedFabrics);
        var stillListed = updatedFabrics?.Any(f => f.FabricIndex == fabricIndex);

        var refusal = status switch
        {
            not null and not NocStatusOk => $"the device refused it with {NocStatusName(status.Value)}",
            _ when stillListed == true => "the device still lists that fabric",
            null when stillListed is null => "the device's answer carried no status and the fabric list could not be read again",
            _ => null,
        };

        if (refusal is not null)
        {
            await context.HostServices.AuditSink.WriteAsync(
                "matter.manage-admins.remove-fabric.failed",
                "PluginInstance",
                actorUserId: context.UserId,
                metadata: new { nodeId, fabricIndex, nocStatus = status, stillListed, flowId = context.FlowId },
                cancellationToken: ct);

            return new ConfigFlowResult.Error(
                $"Fabric index {fabricIndex} was not confirmed removed: {refusal}. The other ecosystem may still " +
                $"control the device. Fabrics now: {remaining}.");
        }

        await context.HostServices.AuditSink.WriteAsync(
            "matter.manage-admins.remove-fabric.completed",
            "PluginInstance",
            actorUserId: context.UserId,
            metadata: new { nodeId, fabricIndex, remainingFabricsCount = updatedFabrics?.Count, flowId = context.FlowId },
            cancellationToken: ct);

        return new ConfigFlowResult.Finish(new Dictionary<string, object?>
        {
            ["RemovedFabricIndex"] = fabricIndex.ToString(),
            ["RemainingFabrics"] = remaining,
            ["Message"] = $"Fabric index {fabricIndex} was removed. Remaining fabrics: {remaining}.",
        });
    }

    private async Task<IReadOnlyList<MatterFabricEntry>?> TryEnumerateFabricsAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var fabrics = await _plugin.EnumerateFabricsAsync(nodeId, ct);
            return fabrics.Count == 0 ? null : fabrics;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string DescribeFabrics(IReadOnlyList<MatterFabricEntry>? fabrics) =>
        fabrics is null
            ? "(could not re-read fabric list)"
            : string.Join(", ", fabrics.Select(f =>
            {
                var label = string.IsNullOrWhiteSpace(f.Label) ? "(no label)" : f.Label;
                return $"index {f.FabricIndex} ({label})";
            }));

    internal static int? ReadNocResponseStatus(string? responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(responseJson);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                document.RootElement.TryGetProperty("0", out var code) &&
                code.ValueKind == System.Text.Json.JsonValueKind.Number &&
                code.TryGetInt32(out var value)
                    ? value
                    : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string NocStatusName(int status) =>
        NocStatusNames.TryGetValue(status, out var name) ? name : $"status {status}";

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterManageAdmins] Invoking RemoveFabric command on node {NodeId}, fabricIndex={FabricIndex} (currentFabricIndex={CurrentFabricIndex}).")]
    private static partial void LogInvokingRemoveFabric(ILogger logger, ulong nodeId, uint fabricIndex, uint currentFabricIndex);
}
