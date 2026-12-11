using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

public enum MatterValueSource
{
    HoldsSession,

    CopyOfTheOwner,

    LastReceived,

    OnTheOwner,
}

public sealed record MatterValueView(
    MatterValueSource Source,
    bool Complete,
    bool OwnerPaused,
    DateTimeOffset NowUtc,
    IReadOnlyDictionary<ulong, DateTimeOffset> LastReportUtc,
    IReadOnlyDictionary<ulong, string> BatteryHolder,
    IReadOnlyDictionary<ulong, ushort> BatterySourceEndpoint,
    Func<string, IReadOnlyDictionary<uint, string>> Snapshot);

public static partial class MatterEndpointView
{
    private const uint RootEndpointId = 0;
    private const uint PowerSourceCluster = 0x002F;

    private const uint FirstGlobalListAttribute = 0xFFF8;
    private const uint LastGlobalListAttribute = 0xFFFB;

    internal static bool HoldsValues(MatterValueSource source) =>
        source != MatterValueSource.OnTheOwner;

    private static void RenderValuesHeader(StringBuilder sb, MatterValueView values)
    {
        switch (values.Source)
        {
            case MatterValueSource.OnTheOwner:
                sb.AppendLine("Values are shown by the owner replica.");
                break;
            case MatterValueSource.HoldsSession:
                sb.AppendLine("Values: this replica holds the adapter session.");
                break;
            case MatterValueSource.CopyOfTheOwner:
                sb.AppendLine("Values: a copy from the replica that holds the adapter session.");
                break;
            default:
                sb.AppendLine("Values: what this replica last received.");
                break;
        }

        if (HoldsValues(values.Source))
        {
            sb.AppendLine(values.Complete ? "Complete: yes." : "Complete: no — some frames never arrived.");
            if (values.OwnerPaused) sb.AppendLine("The owner stopped publishing; these values will not advance.");
        }
        sb.AppendLine();
    }

    private static void RenderLastReport(StringBuilder sb, StoredNode node, MatterValueView values)
    {
        if (!HoldsValues(values.Source)) return;

        if (!values.LastReportUtc.TryGetValue(node.NodeId, out var at))
        {
            sb.AppendLine("- Last report: none received by this replica");
            return;
        }

        var age = values.NowUtc - at;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"- Last report: {at.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC ({(int)age.TotalSeconds}s ago)");
    }

    private static int RenderValues(
        StringBuilder sb, StoredNode node, StoredEndpointStructure endpoint, MatterValueView values, RowBudget budget)
    {
        var sourceId = $"{node.NodeId.ToString(CultureInfo.InvariantCulture)}:{endpoint.EndpointId.ToString(CultureInfo.InvariantCulture)}";
        var held = values.Snapshot(sourceId);
        var unlisted = 0;

        foreach (var clusterId in endpoint.ServerList.OrderBy(c => c))
        {
            if (clusterId > ushort.MaxValue) continue;

            var attributes = ClusterAttributes(held, clusterId, node, endpoint, values);
            if (attributes is null) continue;

            var (rows, hidden) = Decode(clusterId, attributes);
            if (rows.Count == 0) continue;

            var listed = budget.Take(rows.Count);
            unlisted += rows.Count - listed;
            if (listed == 0) continue;

            RenderClusterTable(sb, clusterId, rows.Take(listed), hidden);
        }

        return unlisted;
    }

    private static string? ClusterAttributes(
        IReadOnlyDictionary<uint, string> held, uint clusterId, StoredNode node, StoredEndpointStructure endpoint,
        MatterValueView values)
    {
        var attributes = held.GetValueOrDefault(clusterId);
        if (attributes is null && clusterId == PowerSourceCluster
            && endpoint.EndpointId == values.BatterySourceEndpoint.GetValueOrDefault(node.NodeId, (ushort)RootEndpointId)
            && values.BatteryHolder.TryGetValue(node.NodeId, out var holder))
            attributes = values.Snapshot(holder).GetValueOrDefault(clusterId);
        return attributes;
    }

    private static void RenderClusterTable(
        StringBuilder sb, uint clusterId, IEnumerable<MatterDisplayRow> rows, int hidden)
    {
        var name = MatterValueDecoder.ClusterDisplayName(clusterId) ?? "Cluster";
        sb.AppendLine(CultureInfo.InvariantCulture, $"**{Cell(Shown(name))}** (0x{clusterId:X4})");
        sb.AppendLine();
        sb.AppendLine("| Attribute | Raw | Readable |");
        sb.AppendLine("|---|---|---|");
        foreach (var row in rows)
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {Cell(Shown(row.Name))} | {Cell(row.DeviceText ? Code(row.Raw) : Shown(row.Raw))} "
                + $"| {ReadableCell(row)} |");
        sb.AppendLine();

        if (hidden > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"Not shown: {hidden} {(hidden == 1 ? "attribute" : "attributes")} (lists, records, raw bytes or restricted)");
            sb.AppendLine();
        }
    }

    private static string ReadableCell(MatterDisplayRow row) =>
        string.Equals(row.Value, row.Raw, StringComparison.Ordinal)
            ? string.Empty
            : Cell(row.DeviceText ? Code(row.Value) : Shown(row.Value));

    private static (List<MatterDisplayRow> Rows, int Hidden) Decode(uint clusterId, string clusterJson)
    {
        var rows = new List<MatterDisplayRow>();
        var hidden = 0;
        try
        {
            using var document = JsonDocument.Parse(clusterJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return (rows, 0);

            var attributes = document.RootElement.EnumerateObject()
                .Select(p => (Ok: uint.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id), Id: id, p.Value))
                .Where(a => a.Ok)
                .OrderBy(a => a.Id);
            foreach (var (_, id, value) in attributes)
            {
                if (MatterValueDecoder.Decode(clusterId, id, value.GetRawText()) is { } row) rows.Add(row);
                else if (id is < FirstGlobalListAttribute or > LastGlobalListAttribute) hidden++;
            }
        }
        catch (JsonException)
        {
            return ([], 0);
        }

        return (rows, hidden);
    }
}
