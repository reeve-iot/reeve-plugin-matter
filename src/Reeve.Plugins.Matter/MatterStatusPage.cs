using System.Globalization;
using System.Text;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal interface IMatterStatusPageHost
{
    Task<WorkloadSessionOwnership> ResolveSessionOwnershipAsync(CancellationToken ct);

    Task<MatterSessionHealthSnapshot?> ReadPublishedSessionHealthAsync(CancellationToken ct);

    MatterSessionHealthSnapshot SnapshotSessionHealth();

    Task<MatterImportedThreadNetworkRead> ReadImportedThreadNetworkAsync(CancellationToken ct);

    Task AppendReplicationSectionAsync(StringBuilder sb, CancellationToken ct);

    Task AppendFirmwareUpdatesAsync(StringBuilder sb, TimeSpan elapsedSoFar, CancellationToken ct);

    Task<MatterPlugin.AclAdminSummary?> TryReadAclAdminSummaryAsync(ulong nodeId, CancellationToken ct);
}

internal sealed class MatterStatusPage(
    IMatterStatusPageHost host, MatterFabricStore fabricStore, MatterKvStore kvStore, TimeProvider timeProvider)
{
    private readonly StringBuilder _sb = new();
    private DateTimeOffset _renderedAtUtc;
    private bool _peerHoldsSession;
    private MatterSessionHealthSnapshot? _published;
    private MatterSessionHealthSnapshot? _health;
    private StoredFabric? _fabric;
    private IReadOnlyList<StoredNode> _nodes = [];

    private bool Blind => _health is null;

    public async Task<string> RenderAsync(CancellationToken ct)
    {
        var startedAt = timeProvider.GetUtcNow();
        _sb.AppendLine("# Matter");
        _sb.AppendLine();

        await ResolveHealthAsync(ct).ConfigureAwait(false);
        await AppendFabricAsync(ct).ConfigureAwait(false);
        await host.AppendReplicationSectionAsync(_sb, ct).ConfigureAwait(false);
        await AppendThreadAsync(ct).ConfigureAwait(false);
        await host.AppendFirmwareUpdatesAsync(_sb, timeProvider.GetUtcNow() - startedAt, ct)
            .ConfigureAwait(false);
        AppendReachability();

        _nodes = await fabricStore.GetNodesAsync(ct).ConfigureAwait(false);
        AppendAddressless();
        AppendUnlisted();
        await AppendAdapterStoreAsync(ct).ConfigureAwait(false);
        AppendCommissionedDevices();
        await AppendFabricAdminAsync(ct).ConfigureAwait(false);

        return _sb.ToString();
    }

    private async Task ResolveHealthAsync(CancellationToken ct)
    {
        _peerHoldsSession =
            await host.ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote;

        _renderedAtUtc = timeProvider.GetUtcNow();
        _published = _peerHoldsSession
            ? await host.ReadPublishedSessionHealthAsync(ct).ConfigureAwait(false)
            : null;

        var publishedSpeaksForTheNodes =
            _published is not null && _renderedAtUtc - _published.ObservedAtUtc <= MatterPlugin.SessionHealthStaleAfter;

        _health = _peerHoldsSession
            ? (publishedSpeaksForTheNodes ? _published : null)
            : host.SnapshotSessionHealth();
    }

    private void AppendLines(IEnumerable<string> lines)
    {
        foreach (var line in lines) _sb.AppendLine(line);
    }

    private async Task AppendFabricAsync(CancellationToken ct)
    {
        _sb.AppendLine("## Fabric");
        _sb.AppendLine();
        _fabric = await fabricStore.GetFabricAsync(ct).ConfigureAwait(false);
        if (_fabric is null)
        {
            _sb.AppendLine("_No fabric yet — commission a device to create the Matter fabric._");
        }
        else
        {
            _sb.AppendLine($"- **Label:** {MatterFabricLabels.Reeve}");
            _sb.AppendLine($"- **Created:** {_fabric.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC");
        }
        _sb.AppendLine();
    }

    private async Task AppendThreadAsync(CancellationToken ct)
    {
        _sb.AppendLine("## Thread");
        _sb.AppendLine();
        var thread = _health?.ThreadStatus;
        var imported = (await host.ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false)).Network;
        if (Blind)
        {
            _sb.AppendLine(PeerHoldsSessionNote("Thread status"));
            AppendLines(MatterThreadStatusView.MarkdownLines(null, imported, false));
        }
        else
        {
            var shadowed = imported is not null && thread is not null
                && thread.Source is not (MatterThreadSources.None or MatterThreadSources.Imported);
            AppendLines(MatterThreadStatusView.MarkdownLines(thread, imported, shadowed));
        }
        _sb.AppendLine();

        if (Blind) return;

        var routerLines = MatterBorderRouterView.MarkdownLines(thread);
        AppendLines(routerLines);
        if (routerLines.Count > 0) _sb.AppendLine();
    }

    private void AppendReachability()
    {
        _sb.AppendLine("## Reachability");
        _sb.AppendLine();
        var backoffs = HealthNodes(_health)
            .Where(n => n.Health.Failures is not null)
            .Select(n => (n.NodeId, Failures: n.Health.Failures!.Value, NextAttemptAtUtc: n.Health.NextAttemptAtUtc ?? default))
            .OrderBy(x => x.NodeId)
            .ToList();

        if (Blind)
        {
            _sb.AppendLine(PeerHoldsSessionNote("reachability"));
        }
        else if (backoffs.Count == 0)
        {
            _sb.AppendLine("_All commissioned devices are answering._");
        }
        else
        {
            _sb.AppendLine("| Node ID | Failed polls | Next attempt |");
            _sb.AppendLine("| --- | --- | --- |");
            foreach (var (nodeId, failures, nextAttempt) in backoffs)
                _sb.AppendLine($"| `{nodeId}` (`0x{nodeId:X}`) | {failures} | {nextAttempt:yyyy-MM-dd HH:mm} UTC |");
        }
        _sb.AppendLine();
    }

    private void AppendAddressless()
    {
        var addressless = HealthNodes(_health)
            .Where(n => n.Health.HasNoKnownAddress)
            .OrderBy(n => n.NodeId)
            .ToList();
        if (addressless.Count == 0) return;

        var unresolvedSince = _nodes
            .Where(n => n.FirstUnresolvedAtUtc is not null)
            .ToDictionary(n => n.NodeId, n => n.FirstUnresolvedAtUtc!.Value);

        _sb.AppendLine("### No operational address");
        _sb.AppendLine();
        _sb.AppendLine(
            "_The adapter's cache holds no address for these — they are unreachable, not asleep. The Cause column "
            + "says whether the route to the node's Thread mesh is known to be missing._");
        _sb.AppendLine();
        _sb.AppendLine(
            "_\"Offline for\" is the adapter's own measure and resets when the adapter does. \"Unresolved for\" "
            + "is measured from the first moment this plugin saw the node lose its address and is persisted, so it "
            + "survives a restart of either — which is the only way to tell a device unplugged for an hour from "
            + "one that has been gone for weeks._");
        _sb.AppendLine();
        _sb.AppendLine("| Node ID | Offline for | Unresolved for | Resolving | Cause |");
        _sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var (nodeId, node) in addressless)
            _sb.AppendLine(AddresslessRow(nodeId, node, unresolvedSince));
        _sb.AppendLine();
    }

    private void AppendUnlisted()
    {
        if (_health is not { UnlistedNodes.Count: > 0 } health) return;

        _sb.AppendLine("### Held by the adapter, not listed in Reeve");
        _sb.AppendLine();
        _sb.AppendLine(
            "_The Matter adapter holds these nodes but Reeve has no device for them, so their reachability is not "
            + "followed. Remove device with the node entered under \"Node ID not listed\" decommissions them._");
        _sb.AppendLine();
        _sb.AppendLine("| Node ID |");
        _sb.AppendLine("| --- |");
        var ids = health.UnlistedNodes
            .Select(id => ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : (ulong?)null)
            .OfType<ulong>()
            .Order();
        foreach (var id in ids)
            _sb.AppendLine($"| `{id}` (`0x{id:x}`) |");
        _sb.AppendLine();
    }

    private string AddresslessRow(
        ulong nodeId, MatterNodeHealth node, Dictionary<ulong, DateTimeOffset> unresolvedSince)
    {
        var offline = TimeSpan.FromMilliseconds(node.TimeOfflineMs ?? 0);
        var unresolved = unresolvedSince.TryGetValue(nodeId, out var since)
            ? MatterPlugin.DescribeUnresolvedSpan(_renderedAtUtc - since)
            : "—";
        return
            $"| `{nodeId}` (`0x{nodeId:x}`) | {(offline == TimeSpan.Zero ? "—" : $"{offline.TotalMinutes:F0} min")} "
            + $"| {unresolved} | {(node.IsResolving == true ? "yes" : "no")} "
            + $"| {(node.NoRoutePrefix is { } noRoute ? $"no route to its Thread mesh (prefix {noRoute})" : "address unknown")} |";
    }

    private async Task AppendAdapterStoreAsync(CancellationToken ct)
    {
        _sb.AppendLine("## Adapter store");
        _sb.AppendLine();
        MatterKvStoreStatus? kvStatus = null;
        string? kvError = null;
        try
        {
            kvStatus = await kvStore.ReadStatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            kvError = ex.Message;
        }

        if (kvError is not null)
        {
            _sb.AppendLine($"⚠ The persisted store could not be read: {kvError}");
        }
        else if (kvStatus is null)
        {
            _sb.AppendLine("_Nothing persisted yet — a fresh install, or the 'storage' capability is not granted._");
        }
        else
        {
            _sb.AppendLine($"**Generation:** {kvStatus.Generation}");
            _sb.AppendLine($"**Last writer:** `{kvStatus.WriterId}`");
            _sb.AppendLine($"**Updated:** {kvStatus.UpdatedUtc:yyyy-MM-dd HH:mm:ss} UTC");
            _sb.AppendLine($"**Size:** {kvStatus.StoreBytes:N0} bytes");
            _sb.AppendLine();
            _sb.AppendLine(
                "_Generation counts successful saves. A restore that lands on generation 1 has built a NEW "
                + "fabric rather than recovered the old one._");
        }
        _sb.AppendLine();
    }

    private void AppendCommissionedDevices()
    {
        _sb.AppendLine("## Commissioned devices");
        _sb.AppendLine();
        if (_nodes.Count == 0)
        {
            _sb.AppendLine("_No devices commissioned yet._");
        }
        else
        {
            var nowUtc = timeProvider.GetUtcNow();
            _sb.AppendLine("| Device | Node ID | Vendor | Product | Device type | ICD | Subscription | Commissioned |");
            _sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (var node in _nodes)
                _sb.AppendLine(DeviceRow(node, nowUtc));

            AppendObservationNote();
        }
        _sb.AppendLine();
    }

    private string DeviceRow(StoredNode node, DateTimeOffset nowUtc)
    {
        var subscription = Blind ? "—" : SubscriptionCell(_health!, node.NodeId, nowUtc);

        return
            $"| {MatterPlugin.MarkdownCell(MatterPlugin.FriendlyNameFor(node))} " +
            $"| `{node.NodeId}` (`0x{node.NodeId:X}`) " +
            $"| `0x{node.VendorId:X4}` " +
            $"| `0x{node.ProductId:X4}` " +
            $"| `0x{node.DeviceTypeId:X4}` " +
            $"| {(node.IsIcd ? MatterPlugin.IcdKind(node) : "no")} " +
            $"| {subscription} " +
            $"| {node.CommissionedAtUtc:yyyy-MM-dd HH:mm} UTC |";
    }

    private void AppendObservationNote()
    {
        if (Blind)
        {
            _sb.AppendLine();
            _sb.AppendLine(PeerHoldsSessionNote("subscription health"));

            if (_published is null) return;

            var silentFor = _renderedAtUtc - _published.ObservedAtUtc;
            _sb.AppendLine();
            _sb.AppendLine(
                $"⚠ The last observation, from `{_published.ObservedBy}`, is "
                + $"{(int)Math.Max(0, silentFor.TotalMinutes)} min old — the replica holding the "
                + "adapter session has stopped publishing. That is a fault in THIS hub, not in the devices.");
        }
        else if (_peerHoldsSession)
        {
            var observedAgo = _renderedAtUtc - _health!.ObservedAtUtc;
            _sb.AppendLine();
            _sb.AppendLine(
                $"_Observed by `{_health.ObservedBy}`, the replica holding the adapter session, "
                + $"{(int)Math.Max(0, observedAgo.TotalSeconds)}s ago._");
        }
    }

    private async Task AppendFabricAdminAsync(CancellationToken ct)
    {
        _sb.AppendLine("## Fabric admin");
        _sb.AppendLine();
        if (_fabric is null || _nodes.Count == 0)
        {
            _sb.AppendLine("_No fabric yet — commission a device to create the Matter fabric._");
            return;
        }

        var firstNodeId = _nodes[0].NodeId;
        _sb.AppendLine($"- **Nodes commissioned:** {_nodes.Count}");
        _sb.AppendLine("- Use **\"Manage admins\"** to enumerate live fabrics and remove foreign admin fabrics.");

        var aclSummary = await host.TryReadAclAdminSummaryAsync(firstNodeId, ct).ConfigureAwait(false);
        if (aclSummary is not { } acl)
        {
            _sb.AppendLine("- _AccessControl entry not read (node offline or ACL unavailable)._");
            return;
        }

        _sb.AppendLine(
            $"- **AccessControl (node `{firstNodeId}` / `0x{firstNodeId:X}`):** " +
            $"controller admin entry present: {(acl.HasControllerAdminEntry ? "yes" : "**no** ⚠")} " +
            $"(ACL entries: {acl.EntryCount})");
        if (!acl.HasControllerAdminEntry)
        {
            _sb.AppendLine("  - ⚠ The controller's own Administer entry was NOT found in this node's ACL — " +
                           "this hub may have lost admin access to the device.");
        }
    }

    private static string PeerHoldsSessionNote(string subject) =>
        "_This replica does not hold the adapter session, so it receives none of the adapter's frames — "
        + $"{subject} is reported by the replica that holds it._";

    private static IEnumerable<(ulong NodeId, MatterNodeHealth Health)> HealthNodes(MatterSessionHealthSnapshot? health)
    {
        if (health is null) yield break;
        foreach (var (key, node) in health.Nodes)
            if (ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var nodeId))
                yield return (nodeId, node);
    }

    private static string SubscriptionCell(MatterSessionHealthSnapshot health, ulong nodeId, DateTimeOffset nowUtc)
    {
        if (!health.Nodes.TryGetValue(nodeId.ToString(CultureInfo.InvariantCulture), out var node)
            || node.LastPushUtc is not { } lastPush)
        {
            return "**no traffic yet**";
        }

        var age = nowUtc - lastPush;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        return age < MatterPlugin.FreshnessWindowFromGrant(node.GrantedMaxIntervalSeconds)
            ? $"ok ({(int)age.TotalSeconds}s ago)"
            : $"**STALE ({(int)age.TotalMinutes}m ago)** — events are being lost";
    }
}
