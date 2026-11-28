using System.Globalization;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

public interface IMatterCameraFacts
{
    Task<IReadOnlyList<uint>?> ServerListAsync(ulong nodeId, ushort endpointId, CancellationToken cancellationToken);

    Task<string?> AllocatedStreamsJsonAsync(ulong nodeId, ushort endpointId, CancellationToken cancellationToken);
}

public sealed class MatterCameraLookup(IMatterCameraFacts facts)
{
    private const uint WebRtcTransportProvider = 0x0553;

    private const string AllocatedVideoStreams = "15";

    private const string AllocatedAudioStreams = "16";
    private const string StreamFieldId = "0";

    private const string StreamFieldUsage = "1";
    private const int StreamUsageLiveView = 3;

    public async Task<bool> NegotiatesAsync(string deviceSourceId, CancellationToken cancellationToken)
    {
        if (!TryRead(deviceSourceId, out var nodeId, out var endpointId))
        {
            return false;
        }

        var clusters = await facts.ServerListAsync(nodeId, endpointId, cancellationToken).ConfigureAwait(false);
        return clusters is not null && clusters.Contains(WebRtcTransportProvider);
    }

    public async Task<MatterCameraTarget?> ResolveAsync(string deviceSourceId, CancellationToken cancellationToken)
    {
        if (!TryRead(deviceSourceId, out var nodeId, out var endpointId))
        {
            return null;
        }

        var clusters = await facts.ServerListAsync(nodeId, endpointId, cancellationToken).ConfigureAwait(false);
        if (clusters is null || !clusters.Contains(WebRtcTransportProvider))
        {
            return null;
        }

        var streams = await facts.AllocatedStreamsJsonAsync(nodeId, endpointId, cancellationToken).ConfigureAwait(false);
        return new MatterCameraTarget(
            nodeId,
            endpointId,
            FirstAllocated(streams, AllocatedVideoStreams),
            FirstAllocated(streams, AllocatedAudioStreams));
    }

    internal static bool TryRead(string deviceSourceId, out ulong nodeId, out ushort endpointId)
    {
        nodeId = 0;
        endpointId = 0;
        if (string.IsNullOrEmpty(deviceSourceId))
        {
            return false;
        }

        var parts = deviceSourceId.Split(':');
        return parts.Length == 2
            && ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out nodeId)
            && ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out endpointId);
    }

    private static int? FirstAllocated(string? attributeValuesJson, string attribute)
    {
        if (string.IsNullOrWhiteSpace(attributeValuesJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(attributeValuesJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty(attribute, out var list)) return null;
            if (list.ValueKind != JsonValueKind.Array) return null;

            int? first = null;
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty(StreamFieldId, out var id)) continue;
                if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var value)) continue;
                if (UsageOf(entry) == StreamUsageLiveView) return value;
                first ??= value;
            }
            return first;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? UsageOf(JsonElement entry) =>
        entry.TryGetProperty(StreamFieldUsage, out var usage)
        && usage.ValueKind == JsonValueKind.Number
        && usage.TryGetInt32(out var value) ? value : null;
}
