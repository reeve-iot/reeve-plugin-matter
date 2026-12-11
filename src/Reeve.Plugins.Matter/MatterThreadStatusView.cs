using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal enum MatterThreadSourceKind { NotConfigured, Dataset, Imported, ExternalBorderRouter, Unrecognised }

internal static class MatterThreadStatusView
{
    private const string UnknownSource = "unknown";

    private static readonly string RemediesLine =
        $"- Import your hub's Thread network first: choose **{MatterSharingCodeActionFlow.FlowLabel}** on this instance's actions. "
        + "Or choose a **threadSource** on the Matter adapter and fill in **threadBorderRouterUrl** (your Thread border "
        + "router) or **threadDataset** (a pasted active dataset) to commission Thread devices over Bluetooth, or "
        + "commission the device in your hub's own app and share it to Reeve.";

    public static MatterThreadSourceKind Classify(MatterThreadStatusEvent status) => status.Source switch
    {
        MatterThreadSources.None => MatterThreadSourceKind.NotConfigured,
        MatterThreadSources.Dataset => MatterThreadSourceKind.Dataset,
        MatterThreadSources.Imported => MatterThreadSourceKind.Imported,
        MatterThreadSources.BorderRouter => MatterThreadSourceKind.ExternalBorderRouter,
        _ => MatterThreadSourceKind.Unrecognised,
    };

    public static string SourceName(MatterThreadStatusEvent status) => status.Source ?? UnknownSource;

    public static string? DegradedMessage(MatterThreadStatusEvent status) => Classify(status) switch
    {
        MatterThreadSourceKind.Dataset when !status.IsOnline => $"Thread: {status.Error ?? "dataset invalid"}.",
        MatterThreadSourceKind.ExternalBorderRouter when !status.IsOnline =>
            $"Thread: {status.Error ?? "border router offline"}.",
        _ => null,
    };

    public static bool AuditsBorderRouterTransitions(MatterThreadSourceKind kind) =>
        kind is MatterThreadSourceKind.ExternalBorderRouter;

    public static string BorderRouterStatus(MatterThreadStatusEvent? status) =>
        status is null ? UnknownSource
        : AuditsBorderRouterTransitions(Classify(status)) ? (status.IsOnline ? "online" : "offline")
        : "none";

    public static IReadOnlyList<string> MarkdownLines(MatterThreadStatusEvent? status)
        => MarkdownLines(status, null, false);

    public static IReadOnlyList<string> MarkdownLines(MatterThreadStatusEvent? status,
        MatterImportedThreadNetwork? imported, bool shadowed)
    {
        if (status is null && imported is null) return ["_Thread: status not received yet._"];

        var lines = new List<string>();
        AddSourceLines(lines, status);
        if (status?.RouteDiagnostic is { } diagnostic) AddRouteDiagnosticLines(lines, diagnostic);
        if (status is not null) lines.Add($"- **Last update:** {status.Timestamp:yyyy-MM-dd HH:mm} UTC");
        if (imported is not null) AddImportedLines(lines, imported, shadowed);
        return lines;
    }

    private static void AddSourceLines(List<string> lines, MatterThreadStatusEvent? status)
    {
        if (status is null)
        {
            lines.Add("- **Thread:** status not received yet");
            return;
        }

        switch (Classify(status))
        {
            case MatterThreadSourceKind.NotConfigured:
                lines.Add("- **Thread:** not configured");
                lines.Add(RemediesLine);
                break;
            case MatterThreadSourceKind.Dataset:
                AddDatasetLines(lines, status);
                break;
            case MatterThreadSourceKind.Imported:
                lines.Add("- **Thread:** imported network");
                AddIfPresent(lines, "Network", status.NetworkName);
                AddIfPresent(lines, "Extended PAN id", status.ConfiguredExtendedPanId?.ToLowerInvariant());
                break;
            case MatterThreadSourceKind.ExternalBorderRouter:
                AddExternalBorderRouterLines(lines, status);
                break;
            default:
                lines.Add($"- **Thread:** source '{status.Source}' is not known to this plugin version; "
                    + $"{(status.IsOnline ? "online" : "offline")}");
                AddIfPresent(lines, "Error", status.Error);
                break;
        }
    }

    private static void AddDatasetLines(List<string> lines, MatterThreadStatusEvent status)
    {
        lines.Add(status.IsOnline
            ? "- **Thread:** dataset configured"
            : $"- **Thread:** {status.Error ?? "dataset invalid"}");
        AddIfPresent(lines, "Network", status.NetworkName);
    }

    private static void AddExternalBorderRouterLines(List<string> lines, MatterThreadStatusEvent status)
    {
        var state = status.IsOnline ? "online" : $"offline — {status.Error ?? "no reason given"}";
        lines.Add($"- **Thread:** external border router via {status.Transport ?? "unknown transport"}, {state}");
        AddIfPresent(lines, "Network", status.NetworkName);
        AddMesh(lines, status);
    }

    private static void AddRouteDiagnosticLines(List<string> lines, MatterRouteDiagnostic diagnostic)
    {
        var meshes = diagnostic.Meshes ?? [];
        foreach (var mesh in meshes.Where(mesh => mesh is not null)) lines.Add(RouteLine(mesh));

        if (!meshes.Any(mesh => mesh is not null && mesh.Routed == false)) return;

        AddInterfaceSettingLines(lines, diagnostic);
        lines.Add("- The adapter needs a route to the prefix through the border router. It normally learns it from the "
            + "router's Route Information Option in a Router Advertisement on an interface on the same link.");
    }

    private static string RouteLine(MatterMeshRoute mesh)
    {
        var name = MatterBorderRouterView.PlainText(mesh.NetworkName);
        var prefix = RoutePrefix(mesh.Prefix);
        var meshName = name.Length == 0 ? MatterBorderRouterView.PlainText(mesh.ExtendedPanId) : name;
        return mesh.Routed switch
        {
            true => $"- **Thread route to {meshName}:** routed (prefix {prefix})",
            false => $"- **Thread route to {meshName}:** no route (prefix {prefix})",
            null => $"- **Thread route to {meshName}:** unknown ({MatterBorderRouterView.PlainText(mesh.Reason)}; reachability cannot be confirmed)",
        };
    }

    private static void AddInterfaceSettingLines(List<string> lines, MatterRouteDiagnostic diagnostic)
    {
        var interfaces = (diagnostic.Interfaces ?? []).Where(item => item is not null).ToArray();
        var listed = 0;
        foreach (var item in interfaces)
        {
            var values = InterfaceSettings(item);
            if (values.Count == 0 || string.IsNullOrWhiteSpace(item.Name)) continue;
            lines.Add($"- **{MatterBorderRouterView.PlainText(item.Name)}:** {string.Join(", ", values)}");
            listed++;
        }

        if (interfaces.Length > 0 && listed == 0) lines.Add("- No interface settings could be read.");
    }

    private static List<string> InterfaceSettings(MatterRouteInterface item)
    {
        var values = new List<string>();
        if (item.AcceptRa is { } acceptRa) values.Add($"accept_ra={acceptRa}");
        if (item.AcceptRaRtInfoMaxPlen is { } maxPlen) values.Add($"accept_ra_rt_info_max_plen={maxPlen}");
        if (item.AcceptRaRtrPref is { } rtrPref) values.Add($"accept_ra_rtr_pref={rtrPref}");
        if (item.Forwarding is { } forwarding) values.Add($"forwarding={forwarding}");
        return values;
    }

    private static void AddImportedLines(List<string> lines, MatterImportedThreadNetwork imported, bool shadowed)
    {
        var origin = imported.Origin == "phone" ? "from the phone" : "imported from a sharing code";
        lines.Add($"- **Thread:** {origin} on {imported.ImportedAtUtc:yyyy-MM-dd}");
        AddIfPresent(lines, "Imported network", imported.NetworkName);
        AddIfPresent(lines, "Imported extended PAN id", imported.ExtendedPanId.ToLowerInvariant());
        if (shadowed) lines.Add("- **Imported network:** shadowed by the configured Thread source");
    }

    internal static string RoutePrefix(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix == UnknownSource) return UnknownSource;
        var parts = prefix.Split('/', 2);
        if (parts.Length == 2 && System.Net.IPAddress.TryParse(parts[0], out var address)
            && int.TryParse(parts[1], out var length))
            return $"{address.ToString().ToLowerInvariant()}/{length}";
        return MatterBorderRouterView.PlainText(prefix);
    }

    private static void AddMesh(List<string> lines, MatterThreadStatusEvent status)
    {
        AddIfPresent(lines, "Role", status.Role);
        if (status.RouterCount is { } routers) lines.Add($"- **Routers:** {routers} _(including this border router)_");
        if (status.ChildCount is { } children)
            lines.Add($"- **Children:** {children} _(attached directly to this border router)_");
    }

    private static void AddIfPresent(List<string> lines, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) lines.Add($"- **{label}:** {value}");
    }
}
