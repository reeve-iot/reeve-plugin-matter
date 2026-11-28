using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterNodePicker
{
    internal const string FieldDescription = "Choose the device.";

    internal const string StepDescription =
        "The commissioned devices and their names are listed in the plugin's status view.";

    internal static PluginConfigField Field(
        string fieldName, string label, IReadOnlyList<StoredNode> nodes, bool required = true) =>
        new(fieldName,
            label,
            PluginConfigFieldType.Select,
            Required: required,
            Sensitive: false,
            DefaultValue: nodes.Count == 1 ? nodes[0].NodeId.ToString() : null,
            Description: FieldDescription)
        {
            Options = nodes.Select(OptionFor).ToArray(),
        };

    private static PluginConfigFieldOption OptionFor(StoredNode node) =>
        new(node.NodeId.ToString(),
            string.IsNullOrWhiteSpace(node.Label) ? node.NodeId.ToString() : $"{node.Label!.Trim()} ({node.NodeId})");

    internal static string AnswerFor(StoredNode node) =>
        !string.IsNullOrWhiteSpace(node.Label) ? node.Label! : node.NodeId.ToString();

    internal static async Task<(ulong NodeId, string? Error)> ResolveAsync(
        MatterFabricStore store, string? answer, CancellationToken ct)
    {
        var trimmed = answer?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return (0UL, "A device is required: choose one.");
        }

        var nodes = await store.GetNodesAsync(ct);
        if (ulong.TryParse(trimmed, out var byId) && nodes.Any(n => n.NodeId == byId))
        {
            return (byId, null);
        }

        var matches = nodes
            .Where(n => string.Equals(n.Label?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
        {
            return (matches[0].NodeId, null);
        }

        if (matches.Count > 1)
        {
            var ids = string.Join(", ", matches.Select(n => n.NodeId.ToString()));
            return (0UL, $"More than one commissioned device is named \"{trimmed}\" ({ids}). "
                + "Choose it by its Node ID in the list.");
        }

        return (0UL, $"No commissioned device matches \"{trimmed}\". Choose one from the list. "
            + $"Commissioned devices: {Listing(nodes)}");
    }

    private static string Listing(IReadOnlyList<StoredNode> nodes) =>
        nodes.Count == 0 ? "(none)" : string.Join(" • ", nodes.Select(AnswerFor));
}
