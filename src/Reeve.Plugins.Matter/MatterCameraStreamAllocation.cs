using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal sealed record MatterCameraRatePoint(int Codec, int Width, int Height, long MinBitRate, bool Listed = true);

internal sealed record MatterCameraAudioOption(int Codec, int ChannelCount, int SampleRate, int BitDepth);

internal static class MatterCameraStreamAllocation
{
    internal const uint AttrAllocatedVideoStreams = 15;
    internal const uint AttrAllocatedAudioStreams = 16;

    internal const uint AttrRateDistortionPoints = 5;

    internal const uint AttrMaxEncodedPixelRate = 1;
    internal const uint AttrVideoSensorParams = 2;

    internal const uint AttrViewport = 24;
    internal const uint AttrFeatureMap = 0xFFFC;
    internal const long FeatureWatermark = 1L << 6;
    internal const long FeatureOnScreenDisplay = 1L << 7;

    internal const int StreamUsageLiveView = 3;

    internal const int KeyFrameIntervalMs = 4000;

    internal const uint AttrMicrophoneCapabilities = 7;

    internal const uint CommandAudioStreamAllocate = 0x00;

    internal const int AudioCodecOpus = 0;

    private const int AudioChannelCount = 1;

    private const int PreferredSampleRate = 48000;
    private const int PreferredBitDepth = 16;

    private static readonly int[] LegalBitDepths = [8, 16, 24, 32];

    internal const long DefaultAudioBitRate = 64000;

    internal const int PreferredMaxFrameRate = 120;
    internal const int MinFrameRate = 30;

    private const string StreamFieldId = "0";

    private const string StreamFieldUsage = "1";

    private const string AllocateResponseStreamId = "0";

    internal static JsonElement? Root(string attributeValuesJson)
    {
        try
        {
            using var document = JsonDocument.Parse(attributeValuesJson);
            var root = document.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object ? root : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static double? ReadNumber(JsonElement root, uint attributeId)
    {
        if (!root.TryGetProperty(attributeId.ToString(), out var value)) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? n : null;
    }

    internal static IReadOnlyList<MatterCameraRatePoint> AllocatableOptions(string attributeValuesJson)
    {
        var points = PointsOf(attributeValuesJson);
        if (points.Count == 0) return points;
        if (Root(attributeValuesJson) is not { } root || SensorSize(root) is not { } sensor) return points;

        var width = (int)sensor.Width;
        var height = (int)sensor.Height;
        var options = new List<MatterCameraRatePoint>(points);
        foreach (var codec in points.Select(p => p.Codec).Distinct())
        {
            if (options.Any(p => p.Codec == codec && p.Width == width && p.Height == height)) continue;
            var floor = points.Where(p => p.Codec == codec).Min(p => p.MinBitRate);
            options.Add(new MatterCameraRatePoint(codec, width, height, floor, Listed: false));
        }
        return options;
    }

    internal static IReadOnlyList<MatterCameraRatePoint> PointsOf(string attributeValuesJson)
    {
        var points = new List<MatterCameraRatePoint>();
        if (Root(attributeValuesJson) is not { } root) return points;
        if (!root.TryGetProperty(AttrRateDistortionPoints.ToString(), out var list)) return points;
        if (list.ValueKind != JsonValueKind.Array) return points;

        foreach (var entry in list.EnumerateArray())
        {
            if (ReadPoint(entry) is { } point) points.Add(point);
        }
        return points;
    }

    private static MatterCameraRatePoint? ReadPoint(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;
        if (!TryReadInt32(entry, "0", out var codec)) return null;
        if (!entry.TryGetProperty("1", out var resolution) || resolution.ValueKind != JsonValueKind.Object) return null;
        if (!TryReadInt32(resolution, "0", out var width)) return null;
        if (!TryReadInt32(resolution, "1", out var height)) return null;
        var rate = entry.TryGetProperty("2", out var bitRate) && bitRate.TryGetInt64(out var min) ? min : 0;
        return new MatterCameraRatePoint(codec, width, height, rate);
    }

    private static bool TryReadInt32(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) && property.TryGetInt32(out value);
    }

    internal static (int Width, int Height) SmallestListed(
        IReadOnlyList<MatterCameraRatePoint> options, MatterCameraRatePoint chosen)
    {
        var smallest = options
            .Where(o => o.Listed && o.Width <= chosen.Width && o.Height <= chosen.Height)
            .OrderBy(o => (long)o.Width * o.Height)
            .FirstOrDefault();
        return smallest is null ? (chosen.Width, chosen.Height) : (smallest.Width, smallest.Height);
    }

    internal static string AllocateJson(MatterCameraRatePoint point, (int Width, int Height) floor, string snapshot)
    {
        var root = Root(snapshot);
        var pixels = (long)point.Width * point.Height;
        var budget = root is { } r ? ReadNumber(r, AttrMaxEncodedPixelRate) : null;
        var frameCeiling = budget is { } px && pixels > 0
            ? Math.Max(1, (int)Math.Min(PreferredMaxFrameRate, px / pixels))
            : PreferredMaxFrameRate;

        var minFrames = Math.Min(MinFrameRate, frameCeiling);

        var smallest = $"{{\"0\":{floor.Width},\"1\":{floor.Height}}}";
        var largest = $"{{\"0\":{point.Width},\"1\":{point.Height}}}";
        var features = root is { } f && ReadNumber(f, AttrFeatureMap) is { } map ? (long)map : 0;
        var watermark = (features & FeatureWatermark) != 0 ? ",\"9\":false" : "";
        var onScreenDisplay = (features & FeatureOnScreenDisplay) != 0 ? ",\"10\":false" : "";
        return $"{{\"0\":{StreamUsageLiveView},\"1\":{point.Codec},\"2\":{minFrames},\"3\":{frameCeiling},"
            + $"\"4\":{smallest},\"5\":{largest},"
            + $"\"6\":{point.MinBitRate},\"7\":{point.MinBitRate},\"8\":{KeyFrameIntervalMs}{watermark}{onScreenDisplay}}}";
    }

    internal static int? AllocatedStreamIdOf(string? responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(responseJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty(AllocateResponseStreamId, out var id)) return null;
            return id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool ListsStreams(string attributeValuesJson, uint attribute) =>
        Root(attributeValuesJson) is { } root
        && root.TryGetProperty(attribute.ToString(), out var list)
        && list.ValueKind == JsonValueKind.Array;

    internal static int? FirstAllocatedStream(string attributeValuesJson, uint attribute)
    {
        try
        {
            using var document = JsonDocument.Parse(attributeValuesJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty(attribute.ToString(), out var list)) return null;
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

    internal static bool IsEmptyViewport(JsonElement root)
    {
        if (!root.TryGetProperty(AttrViewport.ToString(), out var viewport)) return false;
        if (viewport.ValueKind is not JsonValueKind.Object) return false;

        var x1 = ReadNumber(viewport, 0);
        var y1 = ReadNumber(viewport, 1);
        var x2 = ReadNumber(viewport, 2);
        var y2 = ReadNumber(viewport, 3);
        if (x1 is null || y1 is null || x2 is null || y2 is null) return false;
        return x2 - x1 <= 0 || y2 - y1 <= 0;
    }

    internal static (long Width, long Height)? SensorSize(JsonElement root)
    {
        if (!root.TryGetProperty(AttrVideoSensorParams.ToString(), out var sensor)) return null;
        if (sensor.ValueKind is not JsonValueKind.Object) return null;
        if (ReadNumber(sensor, 0) is not { } width || ReadNumber(sensor, 1) is not { } height) return null;
        return width > 0 && height > 0 ? ((long)width, (long)height) : null;
    }

    internal static IReadOnlyList<MatterCameraAudioOption> AudioOptionsOf(string attributeValuesJson)
    {
        var options = new List<MatterCameraAudioOption>();
        if (MatterCameraStreamAllocation.Root(attributeValuesJson) is not { } root) return options;
        if (!root.TryGetProperty(AttrMicrophoneCapabilities.ToString(), out var mic)) return options;
        if (mic.ValueKind != JsonValueKind.Object) return options;

        var codecs = NumbersIn(mic, "1");
        var rates = NumbersIn(mic, "2").Where(rate => rate >= 1).ToList();
        var depths = NumbersIn(mic, "3").Where(LegalBitDepths.Contains).ToList();
        if (codecs.Count == 0 || rates.Count == 0 || depths.Count == 0) return options;

        var maxChannels = mic.TryGetProperty("0", out var c) && c.ValueKind == JsonValueKind.Number
            && c.TryGetInt32(out var published) ? published : AudioChannelCount;
        var channels = Math.Max(1, Math.Min(AudioChannelCount, maxChannels));
        var rate = Published(rates, PreferredSampleRate);
        var depth = Published(depths, PreferredBitDepth);

        options.AddRange(codecs.Select(codec => new MatterCameraAudioOption(codec, channels, rate, depth)));
        return options;
    }

    private static int Published(IReadOnlyList<int> values, int preferred)
    {
        var below = values.Where(v => v <= preferred).ToList();
        return below.Count > 0 ? below.Max() : values.Min();
    }

    private static List<int> NumbersIn(JsonElement element, string field)
    {
        var numbers = new List<int>();
        if (!element.TryGetProperty(field, out var list) || list.ValueKind != JsonValueKind.Array) return numbers;
        numbers.AddRange(list.EnumerateArray()
            .Where(entry => entry.ValueKind == JsonValueKind.Number)
            .Select(entry => entry.TryGetInt32(out var value) ? value : (int?)null)
            .OfType<int>());
        return numbers;
    }

    internal static string AudioAllocateJson(MatterCameraAudioOption option) =>
        $"{{\"0\":{StreamUsageLiveView},\"1\":{option.Codec},\"2\":{option.ChannelCount},"
        + $"\"3\":{option.SampleRate},\"4\":{DefaultAudioBitRate},\"5\":{option.BitDepth}}}";
}
