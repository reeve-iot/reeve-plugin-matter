using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal enum DialDirection { Clockwise, CounterClockwise }

internal abstract record SwitchEndpointTag
{
    private SwitchEndpointTag() { }

    public sealed record Rotary(string Layer, DialDirection Direction) : SwitchEndpointTag;

    public sealed record Push(string Layer) : SwitchEndpointTag;

    public sealed record Unrelated : SwitchEndpointTag;
}

internal sealed record DialRotation(int ButtonIndex, DialDirection Direction)
{
    public int Signed(int steps) => Direction == DialDirection.Clockwise ? steps : -steps;
}

internal static class MatterDials
{
    public const int SwitchEndpointsPerDial = 3;

    private const int NumberNamespace = 0x08;
    private const int SwitchNamespace = 0x43;
    private const int UpTag = 0x03;
    private const int DownTag = 0x04;
    private const int RotaryTag = 0x08;
    private const string RotaryLabel = "rotary";

    private static readonly SwitchEndpointTag Unrelated = new SwitchEndpointTag.Unrelated();

    public static SwitchEndpointTag ReadTag(string? descriptorJson)
    {
        var tags = SemanticTags(descriptorJson);
        var layer = tags.FirstOrDefault(t => t.Namespace == NumberNamespace).Label;
        if (string.IsNullOrWhiteSpace(layer)) return Unrelated;

        var switchTags = tags.Where(t => t.Namespace == SwitchNamespace).ToList();
        if (!switchTags.Any(t => t.Tag == RotaryTag && t.Label == RotaryLabel))
            return new SwitchEndpointTag.Push(layer);

        return (switchTags.Any(t => t.Tag == UpTag), switchTags.Any(t => t.Tag == DownTag)) switch
        {
            (true, false) => new SwitchEndpointTag.Rotary(layer, DialDirection.Clockwise),
            (false, true) => new SwitchEndpointTag.Rotary(layer, DialDirection.CounterClockwise),
            _ => Unrelated,
        };
    }

    public static StoredDial[] Recognise(IReadOnlyDictionary<ushort, SwitchEndpointTag> endpoints) =>
        endpoints
            .Select(e => (Endpoint: e.Key, Layer: LayerOf(e.Value), e.Value))
            .Where(e => e.Layer is not null)
            .GroupBy(e => e.Layer, StringComparer.Ordinal)
            .Select(layer => DialOf(layer.Select(e => (e.Endpoint, e.Value)).ToList()))
            .OfType<StoredDial>()
            .OrderBy(d => d.Push)
            .ToArray();

    public static DialRotation? RotationAt(StoredDial[]? dials, IReadOnlyList<ushort>? ordinals, ushort endpointId)
    {
        if (dials?.FirstOrDefault(d => d.Clockwise == endpointId || d.CounterClockwise == endpointId) is not { } dial
            || ordinals is null)
            return null;

        for (var index = 0; index < ordinals.Count; index++)
            if (ordinals[index] == dial.Push)
                return new DialRotation(
                    index, dial.Clockwise == endpointId ? DialDirection.Clockwise : DialDirection.CounterClockwise);

        return null;
    }

    public static int? PositionOf(StoredDial[] dials, ushort push)
    {
        var position = Array.FindIndex(dials.OrderBy(d => d.Push).ToArray(), d => d.Push == push);
        return position < 0 ? null : position + 1;
    }

    public static ushort? PushOfDialAt(StoredDial[] dials, ushort endpointId) =>
        dials.FirstOrDefault(d => d.Push == endpointId || d.Clockwise == endpointId || d.CounterClockwise == endpointId)?.Push;

    private static StoredDial? DialOf(IReadOnlyList<(ushort Endpoint, SwitchEndpointTag Tag)> layer)
    {
        var clockwise = EndpointsWhere(layer, t => t is SwitchEndpointTag.Rotary { Direction: DialDirection.Clockwise });
        var counterClockwise = EndpointsWhere(
            layer, t => t is SwitchEndpointTag.Rotary { Direction: DialDirection.CounterClockwise });
        var push = EndpointsWhere(layer, t => t is SwitchEndpointTag.Push);
        return (clockwise, counterClockwise, push) is ([var up], [var down], [var pressed])
            ? new StoredDial(pressed, up, down)
            : null;
    }

    private static ushort[] EndpointsWhere(
        IReadOnlyList<(ushort Endpoint, SwitchEndpointTag Tag)> layer, Func<SwitchEndpointTag, bool> matches) =>
        layer.Where(e => matches(e.Tag)).Select(e => e.Endpoint).ToArray();

    private static string? LayerOf(SwitchEndpointTag tag) => tag switch
    {
        SwitchEndpointTag.Rotary rotary => rotary.Layer,
        SwitchEndpointTag.Push push => push.Layer,
        _ => null,
    };

    private static List<(int Namespace, int Tag, string? Label)> SemanticTags(string? descriptorJson)
    {
        var root = MatterJson.Root(descriptorJson);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("4", out var list)
            || list.ValueKind != JsonValueKind.Array)
            return [];

        var tags = new List<(int, int, string?)>();
        foreach (var entry in list.EnumerateArray())
            if (ReadSemanticTag(entry) is { } tag) tags.Add(tag);
        return tags;
    }

    private static (int Namespace, int Tag, string? Label)? ReadSemanticTag(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;
        if (entry.TryGetProperty("0", out var vendor) && vendor.ValueKind != JsonValueKind.Null) return null;
        if (Number(entry, "1") is not { } space || Number(entry, "2") is not { } tag) return null;
        return (space, tag, Label(entry));
    }

    private static int? Number(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : null;

    private static string? Label(JsonElement entry)
    {
        var label = entry.TryGetProperty("3", out var byId) ? byId
            : entry.TryGetProperty("label", out var byName) ? byName : default;
        return label.ValueKind == JsonValueKind.String ? label.GetString()!.Trim() : null;
    }
}
