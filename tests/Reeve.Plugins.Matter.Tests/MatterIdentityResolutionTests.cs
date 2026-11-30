using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterIdentityResolutionTests
{
    private const uint BasicInformation = 0x0028;

    private static StoredNode UnresolvedNode(ulong nodeId, Guid? logicalDeviceId = null) =>
        new(Guid.NewGuid(), nodeId, 0, 0, 0u,
            logicalDeviceId, DateTimeOffset.UtcNow);

    [Fact]
    public void IdentityRead_IsNotBoundedTighterThanAnyOtherClusterRead()
    {
        MatterPlugin.IdentityReadAttemptBudget.Should().Be(MatterPlugin.ClusterReadAwaitTimeout,
            "an identity-only cap tighter than the normal cluster-read bound throws away reads the adapter "
            + "completes — the 8 s cap was below the adapter's own 10 s ClusterReadTimeoutSeconds");
    }

    [Fact]
    public async Task ResolveIdentity_TransientReadFailures_RetriesAndResolves()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterFailFirstNReads(BasicInformation, 2);
        harness.Adapter.SetCluster(BasicInformation, """{"2":65521,"4":1,"18":"AABBCCDDEEFF0011"}""");

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(
            UnresolvedNode(281474976710657UL), CancellationToken.None);

        resolved.VendorId.Should().Be(0xFFF1, "a test vendor (65521) — resolved on the retry, not abandoned");
        resolved.ProductId.Should().Be(1);
        resolved.UniqueId.Should().Be("AABBCCDDEEFF0011");
        harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation).Should().Be(3,
            "a single read attempt is not enough for a sleepy Thread ICD");
    }

    [Fact]
    public async Task ResolveIdentity_EveryAttemptFails_StopsAtTheAttemptCap()
    {
        var harness = MatterStateHarness.Create();

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(
            UnresolvedNode(42UL), CancellationToken.None);

        resolved.VendorId.Should().Be(0, "a permanently unreadable device leaves identity unresolved");
        harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation)
            .Should().Be(MatterPlugin.IdentityReadAttempts,
                "the retry must be bounded — a dead device cannot stall the commission flow forever");
    }

    [Fact]
    public async Task ResolveIdentity_ReadReturnsNoData_LogsWarningNamingTheNode()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));

        await harness.Plugin.ResolveIdentityAndDedupeAsync(UnresolvedNode(281474976710657UL), CancellationToken.None);

        messages.Should().Contain(m => m.Contains("281474976710657") && m.Contains("identity"),
            "a null read must be logged, so the logs can tell a timeout from a parse failure");
    }

    [Fact]
    public async Task ResolveIdentity_ReadSucceedsButCarriesNoIdentityFields_LogsWarning()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        harness.Adapter.SetCluster(BasicInformation, "{}");

        await harness.Plugin.ResolveIdentityAndDedupeAsync(UnresolvedNode(77UL), CancellationToken.None);

        messages.Should().Contain(m => m.Contains("77") && m.Contains("identity"),
            "an empty-but-successful read is a distinct failure from a timeout and must say so");
    }

    [Fact]
    public async Task Backfill_NodeWithUnresolvedIdentity_ResolvesAndPersists()
    {
        var harness = MatterStateHarness.Create();
        var logicalId = Guid.NewGuid();
        var node = UnresolvedNode(281474976710657UL, logicalId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":65521,"4":1,"18":"AABBCCDDEEFF0011"}""");

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(node.NodeId, CancellationToken.None);
        stored!.VendorId.Should().Be(0xFFF1, "the repaired identity must be PERSISTED, not just returned");
        stored.ProductId.Should().Be(1);
        stored.UniqueId.Should().Be("AABBCCDDEEFF0011",
            "UniqueID is the re-pair dedupe key — without it a re-paired device is not recognised");
        stored.LogicalDeviceId.Should().Be(logicalId, "a backfill must never re-home an existing device");
    }

    [Fact]
    public async Task Backfill_NodeWithResolvedIdentity_IssuesNoRead()
    {
        var harness = MatterStateHarness.Create();
        var node = new StoredNode(Guid.NewGuid(), 9UL, 0xFFF1, 1, 0x0301u, Guid.NewGuid(), DateTimeOffset.UtcNow, UniqueId: "ALREADY-RESOLVED");
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":1,"4":2,"18":"OTHER"}""");

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == BasicInformation,
            "an already-resolved node must cost nothing on the Matter network");
    }

    [Fact]
    public async Task Backfill_SecondCallWithinTheRetryInterval_IsThrottled()
    {
        var harness = MatterStateHarness.Create();
        var node = UnresolvedNode(55UL);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);
        var readsAfterFirst = harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation);
        readsAfterFirst.Should().BeGreaterThan(0);

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation).Should().Be(readsAfterFirst,
            "an unreadable node must not be re-probed on every sweep tick");
    }

    [Fact]
    public async Task Backfill_PartialResolution_StaysThrottled_NoHotLoop()
    {
        var harness = MatterStateHarness.Create();
        var node = UnresolvedNode(66UL, Guid.NewGuid());
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":65521,"4":1}""");

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);
        var stored = await harness.Plugin.FabricStore.GetNodeAsync(node.NodeId, CancellationToken.None);
        stored!.VendorId.Should().Be(0xFFF1, "the partial repair is still worth persisting");
        stored.UniqueId.Should().BeNull();

        var readsAfterFirst = harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation);
        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(stored, CancellationToken.None);

        harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation).Should().Be(readsAfterFirst,
            "a PARTIAL repair must keep backing off — clearing the throttle on any change re-probes a device "
            + "that simply has no UniqueID on every single sweep tick, forever");
    }

    [Fact]
    public async Task Sweep_BackfillsAtMostOneNodePerTick()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(UnresolvedNode(101UL), CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(UnresolvedNode(102UL), CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Count(r => r.ClusterId == BasicInformation)
            .Should().Be(MatterPlugin.IdentityReadAttempts,
                "one unreachable node costs ~30 s of retries; letting every unresolved node backfill on the "
                + "same tick would stall the whole state sweep for minutes");
    }

    [Fact]
    public async Task Sweep_GivesEveryUnresolvedNodeATurn_NoStarvation()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(UnresolvedNode(201UL), CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(UnresolvedNode(202UL), CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        var probed = harness.Adapter.ReadRequests
            .Where(r => r.ClusterId == BasicInformation)
            .Select(r => r.NodeId)
            .Distinct()
            .ToList();
        probed.Should().BeEquivalentTo(new[] { 201UL, 202UL },
            "picking the first unresolved node every tick starves every node behind it — the throttled one "
            + "must be skipped so the next gets its turn");
    }

    [Fact]
    public async Task Sweep_RepairsStoredNodeWithUnresolvedIdentity()
    {
        var harness = MatterStateHarness.Create();
        var node = UnresolvedNode(281474976710657UL, Guid.NewGuid());
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        harness.Adapter.SetCluster(BasicInformation, """{"2":65521,"4":1,"18":"AABBCCDDEEFF0011"}""");

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(node.NodeId, CancellationToken.None);
        stored!.UniqueId.Should().Be("AABBCCDDEEFF0011",
            "the periodic sweep fills the identity of devices paired without one");
        stored.VendorId.Should().Be(0xFFF1);
    }
}
