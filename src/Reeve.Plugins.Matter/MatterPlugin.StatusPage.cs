using System.Text;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin : IMatterStatusPageHost
{
    private async Task<string> BuildStatusMarkdownAsync(CancellationToken ct) =>
        await new MatterStatusPage(this, _fabricStore, _kvStore, _timeProvider).RenderAsync(ct).ConfigureAwait(false);

    Task<WorkloadSessionOwnership> IMatterStatusPageHost.ResolveSessionOwnershipAsync(CancellationToken ct) =>
        ResolveSessionOwnershipAsync(ct);

    Task<MatterSessionHealthSnapshot?> IMatterStatusPageHost.ReadPublishedSessionHealthAsync(CancellationToken ct) =>
        ReadPublishedSessionHealthAsync(ct);

    MatterSessionHealthSnapshot IMatterStatusPageHost.SnapshotSessionHealth() => SnapshotSessionHealth();

    Task<MatterImportedThreadNetworkRead> IMatterStatusPageHost.ReadImportedThreadNetworkAsync(CancellationToken ct) =>
        ReadImportedThreadNetworkAsync(ct);

    Task IMatterStatusPageHost.AppendReplicationSectionAsync(StringBuilder sb, CancellationToken ct) =>
        AppendReplicationSectionAsync(sb, ct);

    Task IMatterStatusPageHost.AppendFirmwareUpdatesAsync(StringBuilder sb, TimeSpan elapsedSoFar, CancellationToken ct) =>
        AppendFirmwareUpdatesAsync(sb, elapsedSoFar, ct);

    Task<AclAdminSummary?> IMatterStatusPageHost.TryReadAclAdminSummaryAsync(ulong nodeId, CancellationToken ct) =>
        TryReadAclAdminSummaryAsync(nodeId, ct);
}
