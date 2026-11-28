using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal enum MatterWindowStatus
{
    NotOpen = 0,

    EnhancedWindowOpen = 1,

    BasicWindowOpen = 2,
}

internal sealed record MatterCommissioningWindowState(
    MatterWindowStatus Status,
    uint? AdminFabricIndex,
    ushort? AdminVendorId);

internal static class MatterCommissioningWindowStateParser
{
    public static MatterCommissioningWindowState? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (!root.TryGetProperty("0", out var statusEl) || statusEl.ValueKind != JsonValueKind.Number)
            {
                return null;
            }

            return new MatterCommissioningWindowState(
                (MatterWindowStatus)statusEl.GetUInt32(),
                Number(root, "1", el => el.GetUInt32()),
                Number(root, "2", el => el.GetUInt16()));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T? Number<T>(JsonElement root, string key, Func<JsonElement, T> read) where T : struct =>
        root.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.Number ? read(el) : null;
}
