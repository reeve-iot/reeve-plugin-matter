using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFabricStoreScopingTests
{
    private static readonly Guid InstanceA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid InstanceB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid FabricOfA = Guid.Parse("aaaaaaaa-0000-4000-8000-00000000000a");
    private static readonly Guid FabricOfB = Guid.Parse("bbbbbbbb-0000-4000-8000-00000000000b");

    private static StoredFabric Fabric(Guid id, string label) =>
        new(id, label, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static readonly Guid LogicalDevice = Guid.Parse("dddddddd-0000-4000-8000-00000000000d");

    private static StoredNode Node(ulong nodeId) =>
        new(Id: Guid.NewGuid(), NodeId: nodeId, VendorId: 0x117C, ProductId: 0x1234, DeviceTypeId: 0x010A,
            LogicalDeviceId: LogicalDevice,
            CommissionedAtUtc: DateTimeOffset.UnixEpoch);

    private static MatterFabricStore StoreOver(IObjectStorage storage, Guid instanceId) =>
        new(instanceId, new FakePluginHostServices(storage), NullLogger.Instance);

    [Fact]
    public async Task Two_instances_do_not_see_each_others_fabric()
    {
        var storage = new FakeObjectStorage();

        await StoreOver(storage, InstanceA).SaveFabricAsync(Fabric(FabricOfA, "home-of-A"));

        var loadedByB = await StoreOver(storage, InstanceB).GetFabricAsync();
        loadedByB.Should().BeNull(
            "a second plugin instance is a second fabric, not a copy of the first — handing B the root CA A "
            + "commissioned every device against puts two controllers on one identity");

        await StoreOver(storage, InstanceB).SaveFabricAsync(Fabric(FabricOfB, "home-of-B"));

        var loadedByA = await StoreOver(storage, InstanceA).GetFabricAsync();
        loadedByA.Should().NotBeNull();
        loadedByA!.Id.Should().Be(FabricOfA);
        loadedByA.FabricLabel.Should().Be("home-of-A");
    }

    [Fact]
    public async Task Two_instances_do_not_see_each_others_nodes()
    {
        var storage = new FakeObjectStorage();

        await StoreOver(storage, InstanceA).SaveNodeAsync(Node(0x1163));

        var storeB = StoreOver(storage, InstanceB);
        (await storeB.GetNodesAsync()).Should().BeEmpty("B commissioned nothing yet");
        (await storeB.GetNodeAsync(0x1163)).Should().BeNull();

        await storeB.SaveNodeAsync(Node(0x2266));
        var nodesOfA = await StoreOver(storage, InstanceA).GetNodesAsync();
        nodesOfA.Should().HaveCount(1);
        nodesOfA[0].NodeId.Should().Be(0x1163);
    }

    [Fact]
    public async Task A_delete_on_one_instance_does_not_remove_the_others_records()
    {
        var storage = new FakeObjectStorage();
        var storeA = StoreOver(storage, InstanceA);
        var storeB = StoreOver(storage, InstanceB);

        await storeA.SaveFabricAsync(Fabric(FabricOfA, "home-of-A"));
        await storeA.SaveNodeAsync(Node(0x1163));

        await storeB.RemoveNodeAsync(0x1163);
        await storeB.DeleteFabricAsync(FabricOfA);

        (await storeA.GetNodeAsync(0x1163)).Should().NotBeNull("B has no business deleting A's node record");
        (await storeA.GetFabricAsync()).Should().NotBeNull("nor A's fabric");
    }
}
