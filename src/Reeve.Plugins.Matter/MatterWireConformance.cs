using System.Text.Json;
using static Reeve.Plugins.Matter.MatterCommandTranslator;

namespace Reeve.Plugins.Matter;

internal static class MatterWireConformance
{
    private const string AcceptedCommandList = "65529";
    private const string AttributeList = "65531";

    private static readonly uint[] HueAndSaturation =
        [MatterPlugin.AttrColorControlCurrentHue, MatterPlugin.AttrColorControlCurrentSaturation];

    private static readonly uint[] ColourXy = [MatterPlugin.AttrColorControlCurrentX, MatterPlugin.AttrColorControlCurrentY];

    public static IReadOnlyList<string> Refusals(
        IReadOnlyList<ClusterWrite> writes,
        IReadOnlyList<ClusterInvoke> invokes,
        bool colorIsTemperatureOnly,
        IReadOnlyDictionary<uint, string> deviceSnapshot)
    {
        var refusals = new List<string>();
        foreach (var write in writes)
        {
            if (WireOperationOf(write, colorIsTemperatureOnly) is not { } operation) continue;
            if (Refusal(operation.ClusterId, operation.IsInvoke, operation.Id, deviceSnapshot) is { } refusal)
            {
                refusals.Add(refusal);
            }
        }

        foreach (var invoke in invokes)
        {
            if (Refusal(invoke.ClusterId, true, invoke.CommandId, deviceSnapshot) is { } refusal)
            {
                refusals.Add(refusal);
            }
        }

        return refusals.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static (uint ClusterId, bool IsInvoke, uint Id)? WireOperationOf(ClusterWrite write, bool colorIsTemperatureOnly)
    {
        if (write.ClusterId == MatterClusterMapper.ClusterColorControl
            && (HueAndSaturation.Contains(write.AttributeId) || ColourXy.Contains(write.AttributeId)))
        {
            if (colorIsTemperatureOnly) return null;
            return (write.ClusterId, true, HueAndSaturation.Contains(write.AttributeId)
                ? MatterPlugin.ColorControlCommandMoveToHueAndSaturation
                : MatterPlugin.ColorControlCommandMoveToColor);
        }

        if (MatterWriteCommandMapping.TryMap(write.ClusterId, write.AttributeId, write.ValueJson, out var commandId, out _))
        {
            return (write.ClusterId, true, commandId);
        }

        return (write.ClusterId, false, write.AttributeId);
    }

    internal static bool Accepts(string clusterJson, uint commandId) =>
        ListOf(clusterJson, AcceptedCommandList) is not { } advertised || advertised.Contains(commandId);

    private static string? Refusal(uint clusterId, bool isInvoke, uint id, IReadOnlyDictionary<uint, string> deviceSnapshot)
    {
        if (!deviceSnapshot.TryGetValue(clusterId, out var clusterJson)) return null;
        var list = isInvoke ? AcceptedCommandList : AttributeList;
        if (ListOf(clusterJson, list) is not { } advertised || advertised.Contains(id)) return null;

        return isInvoke
            ? $"command 0x{id:X2} on cluster 0x{clusterId:X4}, which its AcceptedCommandList "
              + $"[{string.Join(", ", advertised.Select(c => $"0x{c:X2}"))}] does not name"
            : $"attribute 0x{id:X4} of cluster 0x{clusterId:X4}, which its AttributeList does not name";
    }

    private static HashSet<uint>? ListOf(string clusterJson, string listId)
    {
        try
        {
            using var document = JsonDocument.Parse(clusterJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(listId, out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var ids = new HashSet<uint>();
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Number || !entry.TryGetUInt32(out var id)) return null;
                ids.Add(id);
            }

            return ids;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
