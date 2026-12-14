using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterIdentityDedupTests
{
    private const uint BasicInformation = 0x0028;

    [Fact]
    public void ParseBasicInformation_NumericValues_ReadsVendorProductUniqueId()
    {
        var ok = MatterPlugin.TryParseBasicInformation(
            """{"2":4660,"4":22136,"18":"UID-abc-123"}""",
            out var vendor, out var product, out var uniqueId);

        ok.Should().BeTrue();
        vendor.Should().Be(0x1234);
        product.Should().Be(0x5678);
        uniqueId.Should().Be("UID-abc-123");
    }

    [Fact]
    public void ParseBasicInformation_HexStringValues_AlsoAccepted()
    {
        var ok = MatterPlugin.TryParseBasicInformation(
            """{"2":"0x1234","4":"0x5678","18":"X"}""",
            out var vendor, out var product, out var uniqueId);

        ok.Should().BeTrue();
        vendor.Should().Be(0x1234);
        product.Should().Be(0x5678);
        uniqueId.Should().Be("X");
    }

    [Fact]
    public void ParseBasicInformation_MissingUniqueId_StillReturnsTrue_WithVendorProduct()
    {
        var ok = MatterPlugin.TryParseBasicInformation(
            """{"2":4660,"4":22136}""",
            out var vendor, out var product, out var uniqueId);

        ok.Should().BeTrue();
        vendor.Should().Be(0x1234);
        product.Should().Be(0x5678);
        uniqueId.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{}")]
    public void ParseBasicInformation_EmptyOrGarbage_ReturnsFalse(string? json)
    {
        var ok = MatterPlugin.TryParseBasicInformation(json, out var vendor, out var product, out var uniqueId);

        ok.Should().BeFalse();
        vendor.Should().Be(0);
        product.Should().Be(0);
        uniqueId.Should().BeNull();
    }

    [Fact]
    public async Task ResolveIdentity_ReadsBasicInformation_EnrichesVendorProductUniqueId()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"UID-1"}""");

        var node = new StoredNode(Guid.NewGuid(), 42UL, 0, 0, 0u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(node, CancellationToken.None);

        resolved.VendorId.Should().Be(0x1234);
        resolved.ProductId.Should().Be(0x5678);
        resolved.UniqueId.Should().Be("UID-1");
        harness.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == BasicInformation && r.EndpointId == 0,
            "identity is read from BasicInformation on the root endpoint (0)");
    }

    [Fact]
    public async Task ResolveIdentity_ReadFails_LeavesRecordUnchanged_NoThrow()
    {
        var harness = MatterStateHarness.Create();
        var node = new StoredNode(Guid.NewGuid(), 42UL, 0x0AAA, 0x0BBB, 0u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow, UniqueId: "orig");

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(node, CancellationToken.None);

        resolved.VendorId.Should().Be(0x0AAA, "a failed identity read must not clobber existing values");
        resolved.ProductId.Should().Be(0x0BBB);
        resolved.UniqueId.Should().Be("orig");
    }

    [Fact]
    public async Task ResolveIdentity_DedupesByUniqueId_RemovesStaleNode_CarriesLogicalId()
    {
        var harness = MatterStateHarness.Create();
        var oldLogicalId = Guid.NewGuid();

        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            oldLogicalId, DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);

        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");

        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        resolved.UniqueId.Should().Be("SAME");
        resolved.LogicalDeviceId.Should().Be(oldLogicalId, "the re-paired device keeps its logical identity");

        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None))
            .Should().BeNull("the stale duplicate node must be removed from the store");
        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(1UL, 1),
            "the stale device must be dropped from reeve so no duplicate lingers");
    }

    [Fact]
    public async Task ResolveIdentity_DedupesMultiEndpointStale_RemovesAllEndpointSources()
    {
        var harness = MatterStateHarness.Create();
        var oldLogicalId = Guid.NewGuid();

        var stale = new StoredNode(Guid.NewGuid(), 7UL, 0x1234, 0x5678, 0x0100u,
            oldLogicalId, DateTimeOffset.UtcNow.AddDays(-1),
            UniqueId: "MULTI", Endpoints: new ushort[] { 1, 2, 3 });
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);

        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"MULTI"}""");

        var fresh = new StoredNode(Guid.NewGuid(), 8UL, 0, 0, 0u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        resolved.LogicalDeviceId.Should().Be(oldLogicalId, "the re-paired device keeps its logical identity");
        (await harness.Plugin.FabricStore.GetNodeAsync(7UL, CancellationToken.None))
            .Should().BeNull("the stale multi-endpoint node must be removed from the store");

        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(7UL, 1),
            "stale endpoint-1 source must be removed");
        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(7UL, 2),
            "stale endpoint-2 source must be removed (not just endpoint 1)");
        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(7UL, 3),
            "stale endpoint-3 source must be removed (all endpoints, not just endpoint 1)");
    }

    [Fact]
    public async Task ResolveIdentity_NoExistingDuplicate_RemovesNothing()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"BRAND-NEW"}""");

        var node = new StoredNode(Guid.NewGuid(), 5UL, 0, 0, 0u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(node, CancellationToken.None);

        resolved.UniqueId.Should().Be("BRAND-NEW");
        harness.Sink.Removed.Should().BeEmpty("nothing shares this UniqueID");
    }

    [Fact]
    public async Task ResolveIdentity_RePairedDeviceWhoseOldNodeIsStillAlive_EvictsItAndCarriesTheLogicalId()
    {
        var harness = MatterStateHarness.Create();
        var oldLogicalId = Guid.NewGuid();
        var existing = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            oldLogicalId, DateTimeOffset.UtcNow.AddMinutes(-2), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(existing, CancellationToken.None);
        await DeliverReachabilityAsync(harness, existing.NodeId, addressCount: 2);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        resolved.LogicalDeviceId.Should().Be(oldLogicalId);
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().BeNull();
        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(1UL, 1));
    }

    [Fact]
    public async Task ResolveIdentity_EvictionForgetsTheOldNodeAndNeverRemovesTheFabricFromTheDevice()
    {
        var harness = MatterStateHarness.Create();
        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        harness.Adapter.ForgetRequests.Select(r => r.NodeId).Should().Equal([1UL]);
        harness.Adapter.DecommissionRequests.Should().BeEmpty("RemoveFabric must not be sent to the old node");
    }

    [Fact]
    public async Task ResolveIdentity_AdapterThatDoesNotKnowTheOldNode_CountsItAsReleased()
    {
        var harness = MatterStateHarness.Create();
        var oldLogicalId = Guid.NewGuid();
        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            oldLogicalId, DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        harness.Adapter.ForgetSucceeds = false;
        harness.Adapter.ForgetErrorCode = "unknown_node";
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        resolved.LogicalDeviceId.Should().Be(oldLogicalId);
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().BeNull();
        harness.Sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(1UL, 1));
    }

    [Fact]
    public async Task ResolveIdentity_NoAdapterSessionToForgetThroughOldNode_StaysAndNothingThrows()
    {
        var harness = MatterStateHarness.Create();
        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        harness.Adapter.NoSessionForForget = true;
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().NotBeNull();
        resolved.LogicalDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task ResolveIdentity_UniqueIdsThatDifferOnlyInCase_AreTwoDevicesAndNothingIsEvicted()
    {
        var harness = MatterStateHarness.Create();
        var existing = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "same");
        await harness.Plugin.FabricStore.SaveNodeAsync(existing, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        harness.Adapter.ForgetRequests.Should().BeEmpty();
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().NotBeNull();
        resolved.LogicalDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task BackfillOfAnOlderRecord_ForgetsAndDropsThatOlderRecord_AndTheNewerNodeInheritsTheLogicalId()
    {
        var harness = MatterStateHarness.Create();
        var olderLogicalId = Guid.NewGuid();
        var older = new StoredNode(Guid.NewGuid(), 1UL, 0, 0, 0u,
            olderLogicalId, DateTimeOffset.UtcNow.AddDays(-1));
        var newer = new StoredNode(Guid.NewGuid(), 2UL, 0x1234, 0x5678, 0x0100u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow, UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(older, CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(newer, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(older, CancellationToken.None);

        harness.Adapter.ForgetRequests.Select(r => r.NodeId).Should().Equal([1UL]);
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().BeNull();
        var kept = await harness.Plugin.FabricStore.GetNodeAsync(2UL, CancellationToken.None);
        kept.Should().NotBeNull();
        kept!.LogicalDeviceId.Should().Be(olderLogicalId);
        harness.Sink.Removed.Should().NotContain(MatterPlugin.DeviceSourceId(2UL, 1));
    }

    [Fact]
    public async Task ResolveIdentity_RePairOfADeviceThatNeverInheritedAnId_KeepsItsEffectiveDeviceId()
    {
        var harness = MatterStateHarness.Create();
        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        resolved.LogicalDeviceId.Should().Be(MatterPlugin.DeterministicDeviceId(1UL));
    }

    [Fact]
    public async Task BackfillOfAnOlderRecord_LeavesTheNewerNodeItsOwnLogicalId()
    {
        var harness = MatterStateHarness.Create();
        var newerLogicalId = Guid.NewGuid();
        var older = new StoredNode(Guid.NewGuid(), 1UL, 0, 0, 0u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1));
        var newer = new StoredNode(Guid.NewGuid(), 2UL, 0x1234, 0x5678, 0x0100u,
            newerLogicalId, DateTimeOffset.UtcNow, UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(older, CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(newer, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");

        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(older, CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(2UL, CancellationToken.None))!
            .LogicalDeviceId.Should().Be(newerLogicalId);
    }

    [Fact]
    public async Task ResolveIdentity_NodesCommissionedAtTheSameInstant_NothingIsEvicted()
    {
        var harness = MatterStateHarness.Create();
        var at = DateTimeOffset.UtcNow;
        var existing = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), at, UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(existing, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, at);

        await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None);

        harness.Adapter.ForgetRequests.Should().BeEmpty();
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().NotBeNull();
    }

    [Fact]
    public async Task ResolveIdentity_FreshNodeWhileAStoredNodeLooksCommissionedLater_EvictsNothing()
    {
        var harness = MatterStateHarness.Create();
        var existing = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(existing, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        harness.Adapter.ForgetRequests.Should().BeEmpty();
        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().NotBeNull();
        resolved.NodeId.Should().Be(2UL);
        resolved.LogicalDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task ResolveIdentity_OldNodeTheAdapterCannotRelease_StaysAndTheNewNodeKeepsNoLogicalId()
    {
        var harness = MatterStateHarness.Create();
        var stale = new StoredNode(Guid.NewGuid(), 1UL, 0x1234, 0x5678, 0x0100u,
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1), UniqueId: "SAME");
        await harness.Plugin.FabricStore.SaveNodeAsync(stale, CancellationToken.None);
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660,"4":22136,"18":"SAME"}""");
        harness.Adapter.ForgetSucceeds = false;
        var fresh = new StoredNode(Guid.NewGuid(), 2UL, 0, 0, 0u, LogicalDeviceId: null, DateTimeOffset.UtcNow);

        var resolved = await harness.Plugin.ResolveIdentityAndDedupeAsync(fresh, CancellationToken.None, isFreshlyCommissioned: true);

        (await harness.Plugin.FabricStore.GetNodeAsync(1UL, CancellationToken.None)).Should().NotBeNull();
        harness.Sink.Removed.Should().NotContain(MatterPlugin.DeviceSourceId(1UL, 1));
        resolved.LogicalDeviceId.Should().BeNull();
        harness.Adapter.DecommissionRequests.Should().BeEmpty();
    }

    private static Task DeliverReachabilityAsync(MatterStateHarness harness, ulong nodeId, int addressCount)
    {
        var evt = new MatterNodeReachabilityEvent(
            [new MatterNodeReachability(nodeId, addressCount, IsReachable: addressCount > 0, IsResolving: false, TimeOfflineMs: 0)],
            Timestamp: DateTimeOffset.UtcNow);
        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }
}
