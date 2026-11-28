using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

public sealed record MatterFabricEntry(
    uint FabricIndex,
    ushort VendorId,
    ulong FabricId,
    ulong NodeId,
    string Label);

public sealed record MatterAclEntry(
    uint FabricIndex,
    byte Privilege,
    byte AuthMode,
    IReadOnlyList<ulong>? Subjects);

internal static class MatterAclHelpers
{
    internal const byte PrivilegeAdminister = 5;
    internal const byte AuthModeCASE = 2;

    internal const ulong ControllerNodeId = 112233UL;

    internal const int AclJsonSizeWarnThreshold = 1800;

    public static IReadOnlyList<MatterFabricEntry> ParseFabrics(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<MatterFabricEntry>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("1", out var fabricsEl) ||
                fabricsEl.ValueKind != JsonValueKind.Array)
                return Array.Empty<MatterFabricEntry>();

            var list = new List<MatterFabricEntry>();
            foreach (var entry in fabricsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;

                uint fabricIndex = entry.TryGetProperty("254", out var fiEl) ? fiEl.GetUInt32() : 0;
                ushort vendorId = entry.TryGetProperty("2", out var vidEl) ? vidEl.GetUInt16() : (ushort)0;
                ulong fabricId = entry.TryGetProperty("3", out var fidEl) ? fidEl.GetUInt64() : 0;
                ulong nodeId = entry.TryGetProperty("4", out var nidEl) ? nidEl.GetUInt64() : 0;
                string label = entry.TryGetProperty("5", out var lblEl) && lblEl.ValueKind == JsonValueKind.String
                    ? lblEl.GetString() ?? string.Empty : string.Empty;

                list.Add(new MatterFabricEntry(fabricIndex, vendorId, fabricId, nodeId, label));
            }
            return list;
        }
        catch
        {
            return Array.Empty<MatterFabricEntry>();
        }
    }

    private static bool TryField(JsonElement entry, string name, string numericTag, out JsonElement value)
        => entry.TryGetProperty(name, out value) || entry.TryGetProperty(numericTag, out value);

    public static IReadOnlyList<MatterAclEntry> ParseAcl(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<MatterAclEntry>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement aclEl;
            if (root.ValueKind == JsonValueKind.Array)
            {
                aclEl = root;
            }
            else if (!root.TryGetProperty("0", out aclEl) || aclEl.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<MatterAclEntry>();
            }

            var list = new List<MatterAclEntry>();
            foreach (var entry in aclEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;

                byte privilege = TryField(entry, "privilege", "1", out var privEl) ? privEl.GetByte() : (byte)0;
                byte authMode = TryField(entry, "authMode", "2", out var amEl) ? amEl.GetByte() : (byte)0;
                uint fabricIndex = TryField(entry, "fabricIndex", "254", out var fiEl) ? fiEl.GetUInt32() : 0;

                IReadOnlyList<ulong>? subjects = null;
                if (TryField(entry, "subjects", "3", out var subjectsEl))
                {
                    if (subjectsEl.ValueKind == JsonValueKind.Array)
                    {
                        var subList = new List<ulong>();
                        foreach (var s in subjectsEl.EnumerateArray())
                        {
                            if (s.ValueKind == JsonValueKind.Number)
                                subList.Add(s.GetUInt64());
                        }
                        subjects = subList;
                    }
                }

                list.Add(new MatterAclEntry(fabricIndex, privilege, authMode, subjects));
            }
            return list;
        }
        catch
        {
            return Array.Empty<MatterAclEntry>();
        }
    }

    public static string BuildAclTlvJson(IReadOnlyList<MatterAclEntry> entries)
    {
        var sb = new StringBuilder();
        sb.Append('[');
        bool firstEntry = true;
        foreach (var e in entries)
        {
            if (!firstEntry) sb.Append(',');
            firstEntry = false;

            sb.Append("{\"1\":");
            sb.Append(e.Privilege);
            sb.Append(",\"2\":");
            sb.Append(e.AuthMode);

            if (e.Subjects is { Count: > 0 } subs)
            {
                sb.Append(",\"3\":[");
                bool firstSub = true;
                foreach (var s in subs)
                {
                    if (!firstSub) sb.Append(',');
                    firstSub = false;
                    sb.Append(s);
                }
                sb.Append(']');
            }
            else
            {
                sb.Append(",\"3\":null");
            }

            sb.Append(",\"4\":null");

            sb.Append('}');
        }
        sb.Append(']');
        return sb.ToString();
    }

    public static bool HasControllerAdminEntry(
        IReadOnlyList<MatterAclEntry> entries,
        ulong controllerNodeId = ControllerNodeId)
    {
        foreach (var entry in entries)
        {
            if (entry.Privilege == PrivilegeAdminister &&
                entry.AuthMode == AuthModeCASE &&
                entry.Subjects is not null)
            {
                foreach (var subject in entry.Subjects)
                {
                    if (subject == controllerNodeId)
                        return true;
                }
            }
        }
        return false;
    }

    public static bool IsOwnFabricIndex(uint fabricIndex, uint currentFabricIndex)
        => currentFabricIndex != 0 && fabricIndex == currentFabricIndex;

    public static bool IsCurrentFabricIndexKnown(uint currentFabricIndex)
        => currentFabricIndex != 0;

    public static uint ParseCurrentFabricIndex(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("5", out var el) &&
                el.ValueKind == JsonValueKind.Number)
                return el.GetUInt32();
            return 0;
        }
        catch { return 0; }
    }

    public static uint ParseCommissionedFabricsCount(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("3", out var el) &&
                el.ValueKind == JsonValueKind.Number)
                return el.GetUInt32();
            return 0;
        }
        catch { return 0; }
    }
}
