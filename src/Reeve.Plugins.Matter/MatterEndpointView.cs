using System.Globalization;
using System.Text;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;

namespace Reeve.Plugins.Matter;

public static partial class MatterEndpointView
{
    public const string ViewId = "endpoints";

    public const string Label = "Endpoints";

    private const int ShownCodePoints = 300;

    private const int ShownChars = 900;

    private const int MaxShownIssues = 500;

    private const int MaxValueRows = 3000;

    public static string Render(
        IReadOnlyList<StoredNode> nodes, VendorPackView? packs = null, MatterValueView? values = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Endpoints");
        sb.AppendLine();

        if (nodes.Count == 0)
        {
            sb.AppendLine("_No commissioned nodes yet._");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine(
                "What each node declares. An endpoint with no canonical device is listed too — a manufacturer "
                + "cluster usually sits on one.");
            sb.AppendLine();
        }

        if (values is not null) RenderValuesHeader(sb, values);

        var budget = new RowBudget(MaxShownIssues);
        var valueBudget = new RowBudget(MaxValueRows);
        if (packs is not null) RenderPackSources(sb, packs, budget);

        foreach (var node in nodes.OrderBy(n => n.NodeId))
            RenderNode(sb, node, packs, values, budget, valueBudget);

        return sb.ToString();
    }

    private static void RenderNode(
        StringBuilder sb, StoredNode node, VendorPackView? packs, MatterValueView? values, RowBudget budget,
        RowBudget valueBudget)
    {
        var name = string.IsNullOrWhiteSpace(node.Label) ? $"Node {node.NodeId}" : node.Label;
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"## {name} — node `{node.NodeId}` (`0x{node.NodeId:X}`)");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"- Vendor `0x{node.VendorId:X4}`, product `0x{node.ProductId:X4}`, device type `0x{node.DeviceTypeId:X4}`");
        if (values is not null) RenderLastReport(sb, node, values);
        sb.AppendLine();

        if (packs?.Plans.GetValueOrDefault(node.NodeId) is { Issues.Count: > 0 } plan)
            RenderIssues(sb, "Vendor pack issues:", plan.Issues, budget);
        if (packs?.DescriptorIssues.GetValueOrDefault(node.NodeId) is { Count: > 0 } refused)
            RenderIssues(sb, "Planned fields the descriptor refused:", refused, budget);

        if (node.EndpointsPastWalkCeiling is > 0 and var pastCeiling)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"**{pastCeiling} more endpoint(s) in this node's PartsList were not read.** Discovery reads at most "
                + $"{MatterPlugin.MaxWalkedEndpoints} per node, so they are not listed below and have no device.");
            sb.AppendLine();
        }

        var structure = node.EndpointStructure;
        if (structure is null || structure.Length == 0)
        {
            sb.AppendLine(
                "_No endpoint structure recorded for this node yet — it is written by the next discovery pass._");
            sb.AppendLine();
            return;
        }

        var unlisted = 0;
        foreach (var endpoint in structure.OrderBy(e => e.EndpointId))
            unlisted += RenderEndpoint(sb, node, endpoint, packs, values, valueBudget);

        if (unlisted > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"and {unlisted} more values of this node are not listed");
            sb.AppendLine();
        }
    }

    private static void RenderIssues(
        StringBuilder sb, string heading, IReadOnlyList<VendorPackIssue> issues, RowBudget budget)
    {
        sb.AppendLine(heading);
        var listed = budget.Take(issues.Count);
        for (var i = 0; i < listed; i++)
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {issues[i].Locator}: {issues[i].Message}");
        if (listed < issues.Count)
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {Unlisted(issues.Count - listed)}");
        sb.AppendLine();
    }

    private sealed class RowBudget(int rows)
    {
        private int _left = rows;

        public int Take(int wanted)
        {
            var taken = Math.Min(wanted, _left);
            _left -= taken;
            return taken;
        }
    }

    private static string Unlisted(int count) => $"and {count} more issues are not listed";

    private static int RenderEndpoint(
        StringBuilder sb, StoredNode node, StoredEndpointStructure endpoint, VendorPackView? packs,
        MatterValueView? values, RowBudget valueBudget)
    {
        var deviceTypes = endpoint.DeviceTypes.Length > 0
            ? string.Join(", ", endpoint.DeviceTypes.Select(t => $"`0x{t:X4}`"))
            : "_none advertised_";

        sb.AppendLine(CultureInfo.InvariantCulture,
            $"### ep{endpoint.EndpointId} — {deviceTypes} — {DescribeOutcome(endpoint)}");
        sb.AppendLine();

        var typeNames = endpoint.DeviceTypes.Select(MatterValueDecoder.DeviceTypeDisplayName).Where(n => n is not null).ToArray();
        if (typeNames.Length > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Device {(typeNames.Length == 1 ? "type" : "types")}: {string.Join(", ", typeNames)}");
            sb.AppendLine();
        }

        if (endpoint.ServerList.Length == 0)
        {
            sb.AppendLine("_No clusters recorded._");
            sb.AppendLine();
            return 0;
        }

        sb.AppendLine("| Cluster | Name | Class | Owner |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var clusterId in endpoint.ServerList.OrderBy(c => c))
        {
            var classified = MatterClusterClassification.Classify(clusterId);
            var owner = classified.OwnerVendorId is { } vendor
                ? $"`0x{vendor:X4}`{(vendor == node.VendorId ? string.Empty : " — **not this device's vendor**")}"
                : "—";
            var name = MatterValueDecoder.ClusterDisplayName(clusterId) is { } known ? Cell(known) : "—";
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| `{FormatClusterId(clusterId)}` | {name} | {DescribeClass(classified.Class)} | {owner} |");
        }
        sb.AppendLine();

        var unlisted = values is not null && HoldsValues(values.Source)
            ? RenderValues(sb, node, endpoint, values, valueBudget)
            : 0;
        RenderManufacturerDetail(sb, node, endpoint, packs);
        return unlisted;
    }

    private static void RenderManufacturerDetail(
        StringBuilder sb, StoredNode node, StoredEndpointStructure endpoint, VendorPackView? packs)
    {
        var clusters = endpoint.ManufacturerClusters;
        if (clusters is null || clusters.Length == 0) return;

        var plan = packs?.Plans.GetValueOrDefault(node.NodeId);
        var unmatched = new List<StoredManufacturerCluster>();
        foreach (var cluster in clusters.OrderBy(c => c.ClusterId))
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"**`{FormatClusterId(cluster.ClusterId)}`** — nothing in Matter names these elements; the ids are all the protocol will ever say.");
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Attributes: {FormatIds(cluster.AttributeIds)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Accepted commands: {FormatIds(cluster.AcceptedCommandIds)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Generated commands: {FormatIds(cluster.GeneratedCommandIds)}");
            if (!string.IsNullOrWhiteSpace(cluster.AttributeValuesJson))
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- Values: {Code(cluster.AttributeValuesJson, int.MaxValue, chars: null)}");

            var match = plan?.Matches.FirstOrDefault(
                m => m.EndpointId == endpoint.EndpointId && m.ClusterId == cluster.ClusterId);
            if (match is null) unmatched.Add(cluster);
            else RenderMatch(sb, packs!, plan!, endpoint.EndpointId, cluster.ClusterId, match);
            sb.AppendLine();
        }

        if (unmatched.Count > 0) RenderUnmapped(sb, unmatched);
    }

    private static void RenderMatch(
        StringBuilder sb, VendorPackView packs, VendorNodePlan plan, ushort endpointId, uint clusterId,
        VendorClusterMatch match)
    {
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"- Pack: **{Shown(match.Pack)} {Shown(match.Version)}** ({Code(match.Hash[..Math.Min(12, match.Hash.Length)])})"
            + $", profile: {(match.Profile is { } profile ? Shown(profile) : "_none_")}");
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"- Planned: {(match.PlannedFields.Count == 0
                ? "_no field from this pack_"
                : string.Join(", ", match.PlannedFields.Select(f => $"`{f}`")))}");
        foreach (var field in plan.Fields.Where(
            f => f.VendorEndpointId == endpointId && f.Binding.ClusterId == clusterId))
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"- `{field.Binding.Canonical}` on {field.TargetSourceId} — {StateOf(packs, field)}{ClearOf(field)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Adapter: {AdapterStatus(packs, clusterId)}");
    }

    private static string ClearOf(PlannedField field) =>
        field.Clear is { } clear ? $", cleared with {Code(clear.CommandName)}" : string.Empty;

    private static string StateOf(VendorPackView packs, PlannedField field) =>
        field.Binding.StateAttributeId is null
            ? "no state attribute, so it carries commands only"
            : packs.Reported.Contains((field.TargetSourceId, field.Binding.Canonical))
                ? "reported by the device"
                : packs.ReceivesReports
                    ? "not reported yet"
                    : "not reported to this replica, which receives none of the adapter's frames";

    private static string AdapterStatus(VendorPackView packs, uint clusterId)
    {
        if (packs.AdapterStatus is not { } status) return "_no load has been answered on this replica_";
        if (!status.Success)
            return $"**the adapter refused the whole schema** — {Shown(status.ErrorMessage ?? "no reason given")}";
        return status.Clusters.FirstOrDefault(c => c.Id == clusterId) switch
        {
            null => "_the adapter's answer does not name this cluster_",
            { Status: VendorSchemaStatuses.Loaded } => "loaded",
            var failed => $"**{Shown(failed.Status)}** — {Shown(failed.Message ?? "no reason given")}",
        };
    }

    private static void RenderPackSources(StringBuilder sb, VendorPackView packs, RowBudget budget)
    {
        sb.AppendLine("## Vendor pack sources");
        sb.AppendLine();
        if (packs.Sources.Count == 0)
        {
            sb.AppendLine("_Sources are configured for this replica, but none has been read yet._");
            sb.AppendLine();
        }
        else
        {
            RenderSourceTable(sb, packs, budget);
        }

        sb.AppendLine("A pack's state field stays blank until the device reports it: nothing reads a manufacturer "
            + "cluster after commissioning, so _not reported yet_ is where every field starts, not a fault.");
        sb.AppendLine();
        if (packs.RuntimeIssues > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"{packs.RuntimeIssues} device value(s) did not map back through a pack table since this replica started.");
            sb.AppendLine();
        }
    }

    private static void RenderSourceTable(StringBuilder sb, VendorPackView packs, RowBudget budget)
    {
        sb.AppendLine("| Source | Pack | Last fetch | Problems |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var source in packs.Sources)
        {
            var pack = source.Pack is { } p ? $"{Shown(p.Name)} {Shown(p.Version)}" : "_none in force_";
            var fetched = source.Pointer?.FetchedAtUtc is { } at
                ? at.ToString("u", CultureInfo.InvariantCulture)
                : "_never_";
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {Cell(Code(source.Url))} | {Cell(pack)} | {fetched} | {Cell(SourceProblems(source, budget))} |");
        }
        sb.AppendLine();
    }

    private static string SourceProblems(VendorPackSourceState source, RowBudget budget)
    {
        var listed = budget.Take(source.Issues.Count);
        var told = source.Issues.Take(listed).Select(i => $"{i.Locator}: {i.Message}");
        if (listed < source.Issues.Count) told = told.Append(Unlisted(source.Issues.Count - listed));
        return source.Issues.Count == 0 ? "—" : string.Join(" · ", told);
    }

    private static void RenderUnmapped(StringBuilder sb, List<StoredManufacturerCluster> clusters)
    {
        var ids = string.Join(", ", clusters.Select(c => $"`{FormatClusterId(c.ClusterId)}`"));
        sb.AppendLine(CultureInfo.InvariantCulture, $"No vendor pack maps {ids}");
        sb.AppendLine();
    }

    private static string Shown(string text) =>
        ManifestJson.Show(text, ShownCodePoints, quoted: false, chars: ShownChars);

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static string Code(string text, int limit = ShownCodePoints, int? chars = ShownChars)
    {
        var shown = ManifestJson.Show(text, limit, quoted: false, chars, markup: false);
        if (shown.Length == 0) return "_empty_";

        int longest = 0, run = 0;
        foreach (var c in shown)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var fence = new string('`', longest + 1);
        var pad = shown[0] is '`' or ' ' || shown[^1] is '`' or ' ' ? " " : string.Empty;
        return $"{fence}{pad}{shown}{pad}{fence}";
    }

    private static string FormatIds(uint[] ids) =>
        ids.Length == 0 ? "_none reported_" : string.Join(", ", ids.Select(id => $"`0x{id:X8}`"));

    private static string FormatClusterId(uint clusterId) =>
        clusterId > 0xFFFF ? $"0x{clusterId:X8}" : $"0x{clusterId:X4}";

    private static string DescribeClass(MatterClusterClass value) => value switch
    {
        MatterClusterClass.StandardMapped => "standard, mapped",
        MatterClusterClass.StandardUnmapped => "standard, not mapped",
        _ => "manufacturer",
    };

    private static string DescribeOutcome(StoredEndpointStructure endpoint) => endpoint.Outcome switch
    {
        MatterEndpointOutcomes.Root => $"**{MatterEndpointOutcomes.Root}** _(the node itself, not a device endpoint)_",
        MatterEndpointOutcomes.Device => $"**{MatterEndpointOutcomes.Device}**",
        MatterEndpointOutcomes.Utility =>
            $"**{MatterEndpointOutcomes.Utility}** _(read fine; carries no cluster this plugin maps)_",
        MatterEndpointOutcomes.Folded =>
            $"**{MatterEndpointOutcomes.Folded}** _(a button, folded into this node's aggregate)_",
        MatterEndpointOutcomes.Channel =>
            $"**{MatterEndpointOutcomes.Channel}** _(a channel of this node's switch device)_",
        MatterEndpointOutcomes.Component =>
            $"**{MatterEndpointOutcomes.Component}** _(its readings are shown on other devices of this node)_",
        MatterEndpointOutcomes.PowerSource =>
            $"**{MatterEndpointOutcomes.PowerSource}** _(a power source of this node's devices)_",
        MatterEndpointOutcomes.NotRead =>
            $"**{MatterEndpointOutcomes.NotRead}** _(never read: the node stopped answering before the walk reached it)_",
        _ => $"**{MatterEndpointOutcomes.Unreadable}** _(its Descriptor did not answer)_",
    };
}
