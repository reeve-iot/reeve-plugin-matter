using System.Text.RegularExpressions;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal static partial class MatterBorderRouterView
{
    [GeneratedRegex(@"[^\p{L}\p{N}\p{M} ._,'+/()&#-]")]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"^http://(\d{1,3}(\.\d{1,3}){3}|\[[0-9a-fA-F:]+\]):8081$")]
    private static partial Regex RestUrlShape();

    [GeneratedRegex(@"^[0-9a-fA-F:.]{2,45}$")]
    private static partial Regex AddressShape();

    private const int MaxAddressesShown = 8;

    public static IReadOnlyList<string> MarkdownLines(MatterThreadStatusEvent? status)
    {
        if (status?.BorderRouters is not { } listed) return [];

        var routers = listed.Where(r => r is not null).ToList();

        var lines = new List<string> { "## Thread border routers on the LAN", "" };
        var configuredMesh = status.ConfiguredExtendedPanId;
        var configuredAgent = status.ConfiguredBorderAgentId;

        if (routers.Count == 0) lines.Add("_No Thread border router has been seen on the LAN._");
        if (configuredMesh is not null && !routers.Any(r => Same(r.ExtendedPanId ?? "", configuredMesh)))
            lines.Add($"- No border router on the LAN serves the configured mesh ({Code(configuredMesh)}).");
        if (lines.Count > 2) lines.Add("");

        var groups = routers
            .GroupBy(r => (r.ExtendedPanId ?? "").ToLowerInvariant())
            .OrderByDescending(g => configuredMesh is not null && Same(g.Key, configuredMesh))
            .ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in groups) AddGroup(lines, group.OrderBy(r => r.ExtendedAddress ?? "", StringComparer.Ordinal).ToList(), configuredMesh, configuredAgent);

        while (lines.Count > 0 && lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static bool IsUnattached(string? role) =>
        string.Equals(role, "detached", StringComparison.OrdinalIgnoreCase) || string.Equals(role, "disabled", StringComparison.OrdinalIgnoreCase);

    private static void AddGroup(List<string> lines, List<MatterBorderRouter> routers, string? configuredMesh, string? configuredAgent)
    {
        var mesh = routers[0].ExtendedPanId ?? "";
        var name = routers.Select(r => r.NetworkName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        lines.Add($"### {(name is null ? "Thread mesh" : PlainText(name))} ({Code(mesh)})");
        lines.Add("");

        var notes = GroupNotes(routers, mesh, configuredMesh, configuredAgent);
        if (notes.Count > 0)
        {
            lines.AddRange(notes);
            lines.Add("");
        }

        lines.Add("| Router | Vendor / model | Role | Active timestamp | Addresses | REST |");
        lines.Add("| --- | --- | --- | --- | --- | --- |");
        foreach (var router in routers) lines.Add(RouterRow(router));

        if (routers.Any(r => r.RestUrl is { } url && RestUrlShape().IsMatch(url)))
        {
            lines.Add("");
            lines.Add("_A REST address is shown only when the router answered with its own border agent id. Copy it into the "
                + "adapter's **threadBorderRouterUrl** to use that router; Reeve never writes it for you._");
        }

        lines.Add("");
    }

    private static List<string> GroupNotes(
        List<MatterBorderRouter> routers, string mesh, string? configuredMesh, string? configuredAgent)
    {
        var notes = new List<string>();
        if (configuredMesh is not null && Same(mesh, configuredMesh))
            notes.Add("- This is the configured Thread source's mesh.");

        var partitions = routers.Where(r => !IsUnattached(r.Role)).Select(r => r.PartitionId?.ToLowerInvariant()).Where(p => p is not null).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (partitions.Count >= 2)
            notes.Add($"- **Partitioned:** {partitions.Count} partition ids ({string.Join(", ", partitions.Select(p => Code(p!)))}); "
                + "the routers of this mesh do not agree which partition they are in.");

        if (configuredAgent is not null && routers.FirstOrDefault(r => r.BorderAgentId is not null && Same(r.BorderAgentId, configuredAgent)) is { } configured)
            notes.Add($"- **Configured border router:** {Named(configured.InstanceName)} ({Code(configured.ExtendedAddress)}), matched by border agent id.");

        return notes;
    }

    private static string RouterRow(MatterBorderRouter router)
    {
        var vendor = string.Join(' ', new[] { router.VendorName, router.ModelName }.OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v)).Select(PlainText));
        var addresses = (router.Addresses ?? []).Where(a => a is not null).Where(a => AddressShape().IsMatch(a)).Take(MaxAddressesShown).Select(Literal);
        var timestamp = ThreadActiveTimestamp.FromHex(router.ActiveTimestamp) is { } at ? $"`{at}`" : "—";
        var rest = router.RestUrl is { } url && RestUrlShape().IsMatch(url) ? Literal(url) : "—";
        return $"| {Named(router.InstanceName)} ({Code(router.ExtendedAddress)}) | {Blank(vendor)} "
            + $"| {Blank(router.Role is null ? "" : PlainText(router.Role))} "
            + $"| {timestamp} | {Blank(string.Join(", ", addresses))} | {rest} |";
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Blank(string value) => value.Length == 0 ? "—" : value;

    private static string Code(string? value) => PlainText(value) is { Length: > 0 } text ? $"`{text}`" : "`unknown`";

    private static string Named(string? value) => PlainText(value) is { Length: > 0 } text ? text : "unnamed";

    private static string Literal(string value) => $"`{value}`";

    internal static string PlainText(string? value) => Unsafe().Replace((value ?? "").ReplaceLineEndings(" "), "?").Trim();
}
