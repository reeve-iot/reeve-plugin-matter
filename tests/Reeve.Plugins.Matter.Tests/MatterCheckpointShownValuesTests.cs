using System.Text.Json;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCheckpointShownValuesTests
{
    private const ulong NodeId = 0xB7;
    private const uint BasicInformation = 0x0028;
    private const uint GeneralDiagnostics = 0x0033;
    private const uint WiFiDiagnostics = 0x0036;
    private const uint AccessControl = 0x001F;
    private const uint OperationalCredentials = 0x003E;
    private const uint GroupKeyManagement = 0x003F;

    private static readonly WorkloadInstanceRef Instance =
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId);

    private static async Task<MatterStateHarness> RestoredFromAsync(MatterStateHarness owner)
    {
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        checkpoint.Should().NotBeNull();
        var replica = MatterStateHarness.CreateWithTime();
        await replica.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        return replica;
    }

    private static MatterStateHarness OwnerHolding(
        string source, uint cluster, string attributes, bool alsoMapped = true)
    {
        var owner = MatterStateHarness.CreateWithTime();
        if (alsoMapped)
            MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, MatterClusterMapper.ClusterOnOff, "{\"0\":true}");
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, cluster, attributes);
        return owner;
    }

    private static JsonElement? Attribute(MatterStateHarness replica, string source, uint cluster, string attribute)
    {
        var held = MatterPluginTestSeam.AccumulatorSnapshot(replica.Plugin, source);
        if (!held.TryGetValue(cluster, out var json)) return null;
        var root = JsonDocument.Parse(json).RootElement;
        return root.TryGetProperty(attribute, out var value) ? value.Clone() : null;
    }

    [Fact]
    public async Task A_restored_replica_shows_the_vendor_name_and_uptime_of_unmapped_clusters()
    {
        var source = $"{NodeId}:0";
        var owner = OwnerHolding(source, BasicInformation, "{\"1\":\"Acme\",\"3\":\"Therm\"}", alsoMapped: false);
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, GeneralDiagnostics, "{\"2\":86400}");

        var replica = await RestoredFromAsync(owner);

        Attribute(replica, source, BasicInformation, "1")!.Value.GetString().Should().Be("Acme");
        Attribute(replica, source, GeneralDiagnostics, "2")!.Value.GetInt64().Should().Be(86400);
    }

    [Fact]
    public async Task A_restored_replica_never_holds_credentials_acls_group_keys_or_raw_bytes()
    {
        var source = $"{NodeId}:0";
        var owner = OwnerHolding(source, OperationalCredentials,
            "{\"0\":[{\"1\":\"0102\",\"2\":\"0304\"}],\"2\":5,\"4\":[\"deadbeef\"],\"6\":\"cafe\"}");
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, AccessControl, "{\"0\":[{\"1\":5,\"2\":2}],\"1\":[]}");
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, GroupKeyManagement, "{\"0\":[{\"3\":\"0a0b\"}]}");
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, source, WiFiDiagnostics, "{\"0\":\"aabbccddeeff\",\"4\":-61}");

        var replica = await RestoredFromAsync(owner);
        var held = MatterPluginTestSeam.AccumulatorSnapshot(replica.Plugin, source);

        held.Should().NotContainKey(AccessControl);
        held.Should().NotContainKey(GroupKeyManagement);
        Attribute(replica, source, OperationalCredentials, "2")!.Value.GetInt32().Should().Be(5, "it is a count, on the table");
        Attribute(replica, source, OperationalCredentials, "0").Should().BeNull("these are the fabric's NOCs");
        Attribute(replica, source, OperationalCredentials, "4").Should().BeNull("these are the trusted root certificates");
        Attribute(replica, source, OperationalCredentials, "6").Should().BeNull();
        Attribute(replica, source, WiFiDiagnostics, "4")!.Value.GetInt32().Should().Be(-61);
        Attribute(replica, source, WiFiDiagnostics, "0").Should().BeNull("an octet string is never shown, so never carried");
    }

    [Fact]
    public async Task A_cluster_with_nothing_shown_is_not_carried_at_all()
    {
        var source = $"{NodeId}:1";
        var owner = OwnerHolding(source, WiFiDiagnostics, "{\"0\":\"aabbccddeeff\"}");

        var replica = await RestoredFromAsync(owner);

        MatterPluginTestSeam.AccumulatorSnapshot(replica.Plugin, source).Should().NotContainKey(WiFiDiagnostics);
        MatterPluginTestSeam.AccumulatorSnapshot(replica.Plugin, source).Should().ContainKey(MatterClusterMapper.ClusterOnOff);
    }

    [Fact]
    public async Task A_mapped_cluster_still_travels_whole_even_for_attributes_the_view_would_hide()
    {
        var source = $"{NodeId}:1";
        var owner = OwnerHolding(source, MatterClusterMapper.ClusterThermostat,
            "{\"0\":2632,\"65531\":[0,1,2],\"65532\":1}");

        var replica = await RestoredFromAsync(owner);

        Attribute(replica, source, MatterClusterMapper.ClusterThermostat, "65531")!.Value.GetArrayLength().Should().Be(3);
        Attribute(replica, source, MatterClusterMapper.ClusterThermostat, "0")!.Value.GetInt32().Should().Be(2632);
    }

    [Fact]
    public async Task A_manufacturer_cluster_still_travels_whole()
    {
        const uint vendorCluster = (0x1349u << 16) | 0xFC01u;
        var source = $"{NodeId}:1";
        var owner = OwnerHolding(source, vendorCluster, "{\"0\":true,\"7\":\"opaque\"}");

        var replica = await RestoredFromAsync(owner);

        Attribute(replica, source, vendorCluster, "7")!.Value.GetString().Should().Be("opaque");
    }
}
