using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBridgedDeviceNameTests
{
    private const uint Bridged = MatterClusterMapper.ClusterBridgedDeviceBasicInformation;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const string NodeName = "Reeve";

    private const int VendorName = 1;
    private const int ProductName = 3;
    private const int NodeLabel = 5;
    private const int ProductLabel = 14;

    [Fact]
    public async Task EachBridgedDevice_IsNamedByItsOwnLabel_NotByTheVendorEveryDeviceShares()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 4611686018427387905UL;
        ConfigureBridge(harness,
            (2, CapturedRead()),
            (3, CapturedRead((NodeLabel, "Acme Camera"), (ProductName, "Acme Camera"), (ProductLabel, "Acme Camera"))));

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        NamesBySource(harness).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{nodeId}:2"] = CapturedString(NodeLabel),
            [$"{nodeId}:3"] = "Acme Camera",
        });
    }

    [Fact]
    public async Task ABridgedDeviceWithoutANodeLabel_IsNamedByItsProduct()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 301UL;
        ConfigureBridge(harness, (2, CapturedRead((NodeLabel, ""), (ProductName, "Hue white lamp"))));

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        NamesBySource(harness)[$"{nodeId}:2"].Should().Be("Hue white lamp");
    }

    [Fact]
    public async Task ABridgedDeviceWithNeitherLabelNorProduct_TakesTheNodeName_NotItsVendor()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 302UL;
        ConfigureBridge(harness,
            (2, CapturedRead((VendorName, "Acme"), (NodeLabel, ""), (ProductName, ""), (ProductLabel, ""))));

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: "Hall bridge"), "Hall bridge", CancellationToken.None);

        NamesBySource(harness)[$"{nodeId}:2"].Should().Be("Hall bridge");
    }

    [Fact]
    public async Task AReconnectFromTheStoredInterview_KeepsEachBridgedDevicesName()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 303UL;
        ConfigureBridge(harness,
            (2, CapturedRead()),
            (3, CapturedRead((NodeLabel, "Acme Camera"))));
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        harness.Adapter.SetClusterForEndpoint(2, Bridged, "{}");
        harness.Adapter.SetClusterForEndpoint(3, Bridged, "{}");
        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == Bridged,
            "a warm reconnect re-emits from the stored interview, without probing the node again");
        NamesBySource(harness).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{nodeId}:2"] = CapturedString(NodeLabel),
            [$"{nodeId}:3"] = "Acme Camera",
        });
    }

    [Fact]
    public async Task AReplicaRestoredFromTheOwnersCheckpoint_ReEmitsEachBridgedDeviceUnderItsName()
    {
        var owner = MatterStateHarness.Create();
        const ulong nodeId = 307UL;
        ConfigureBridge(owner, (2, CapturedRead()), (3, CapturedRead((NodeLabel, "Acme Camera"))));
        await owner.Plugin.EmitDiscoveryForNodeAsync(owner.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var successorSink = new CapturingDeviceEventSink();
        var successor = MatterStateHarness.RestartOver(owner, successorSink);
        await successor.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        successor.Adapter.ReadRequests.Clear();
        await successor.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        successor.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == Bridged,
            "the restored checkpoint is what the re-emit runs from, not a fresh interview");
        NamesBySource(successorSink).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{nodeId}:2"] = CapturedString(NodeLabel),
            [$"{nodeId}:3"] = "Acme Camera",
        });
    }

    [Fact]
    public async Task AfterAnUpgrade_ARecordThatNeverNamedItsBridgedDevices_IsReadAgain_NotTrustedFromMemory()
    {
        var owner = MatterStateHarness.Create();
        const ulong nodeId = 309UL;
        ConfigureBridge(owner, (2, CapturedRead()));
        await owner.Plugin.EmitDiscoveryForNodeAsync(owner.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        var store = owner.FabricStore();
        var node = (await store.GetNodeAsync(nodeId, CancellationToken.None))!;
        await store.SaveNodeAsync(node with
        {
            EndpointInterviews = node.EndpointInterviews!.Select(iv => iv with { BridgedName = null }).ToArray(),
        }, CancellationToken.None);
        var checkpoint = JsonNode.Parse((await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Json)!;
        var names = checkpoint.AsObject().Single(p => p.Key.Equals("friendlyNames", StringComparison.OrdinalIgnoreCase)).Value!.AsObject();
        foreach (var key in names.Select(p => p.Key).ToList()) names[key] = NodeName;

        var successorSink = new CapturingDeviceEventSink();
        var successor = MatterStateHarness.RestartOver(owner, successorSink);
        await successor.Plugin.RestoreCheckpointAsync(Instance, checkpoint.ToJsonString(), CancellationToken.None);
        await successor.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        NamesBySource(successorSink)[$"{nodeId}:2"].Should().Be(CapturedString(NodeLabel));
    }

    [Fact]
    public async Task ARewalkWhoseBridgedReadComesBackEmpty_KeepsTheNameItHad()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 308UL;
        ConfigureBridge(harness, (2, CapturedRead()));
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        harness.Adapter.SetClusterForEndpoint(2, Bridged, "{}");
        harness.Sink.Discovered.Clear();
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, NodeName, CancellationToken.None);

        NamesBySource(harness)[$"{nodeId}:2"].Should().Be(CapturedString(NodeLabel));
    }

    [Fact]
    public async Task ADeviceAddedToTheBridgeLater_DoesNotInheritAnotherDevicesLabel()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 304UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40],"3":[1]}""");
        ConfigureBridgedPlug(harness, 1, CapturedRead((NodeLabel, "Office Lamp")));
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: "Hall bridge"), "Hall bridge", CancellationToken.None);

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40],"3":[1,2]}""");
        ConfigureBridgedPlug(harness, 2, CapturedRead((NodeLabel, ""), (ProductName, ""), (ProductLabel, "")));
        harness.Sink.Discovered.Clear();

        await harness.Plugin.HandlePartsListChangeAsync(nodeId, "[1,2]", CancellationToken.None);

        NamesBySource(harness).Should().Contain($"{nodeId}:2", "Hall bridge");
    }

    [Fact]
    public async Task ABridgedEndpointReachedWithoutAPartsList_IsStillNamedByItsLabel()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 305UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40]}""");
        ConfigureBridgedPlug(harness, 1, CapturedRead());

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId, label: NodeName), NodeName, CancellationToken.None);

        NamesBySource(harness)[$"{nodeId}:1"].Should().Be(CapturedString(NodeLabel));
    }

    private static WorkloadInstanceRef Instance =>
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId);

    private static void ConfigureBridge(MatterStateHarness harness, params (ushort Endpoint, string BridgedRead)[] devices)
    {
        var endpoints = string.Join(",", new[] { (ushort)1 }.Concat(devices.Select(d => d.Endpoint)));
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, $$"""{"0":[{"0":22,"1":1}],"1":[29,40],"3":[{{endpoints}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":14,"1":2}],"1":[29],"3":[{{string.Join(",", devices.Select(d => d.Endpoint))}}]}""");
        foreach (var (endpoint, read) in devices)
            ConfigureBridgedPlug(harness, endpoint, read);
    }

    private static void ConfigureBridgedPlug(MatterStateHarness harness, ushort endpoint, string bridgedRead)
    {
        harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor, """{"0":[{"0":266,"1":4}],"1":[3,4,6,29,57,98]}""");
        harness.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        harness.Adapter.SetClusterForEndpoint(endpoint, Bridged, bridgedRead);
    }

    private static Dictionary<string, string> NamesBySource(MatterStateHarness harness) => NamesBySource(harness.Sink);

    private static Dictionary<string, string> NamesBySource(CapturingDeviceEventSink sink) =>
        sink.Discovered
            .GroupBy(d => d.SourceId)
            .ToDictionary(g => g.Key, g => string.Join(" | ", g.Select(d => d.FriendlyName).Distinct().Order()));

    private static readonly IReadOnlyList<(int AttributeId, string Normalised)> Capture = LoadCapture();

    private static IReadOnlyList<(int, string)> LoadCapture()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "bridgedDeviceBasicInformation.json")));
        return doc.RootElement.GetProperty("fixtures").EnumerateArray()
            .Select(f => (f.GetProperty("attributeId").GetInt32(), f.GetProperty("normalised").GetString()!))
            .ToList();
    }

    private static string CapturedString(int attributeId) =>
        JsonSerializer.Deserialize<string>(Capture.Single(f => f.AttributeId == attributeId).Normalised)!;

    private static string CapturedRead(params (int AttributeId, string Value)[] overrides)
    {
        var replaced = overrides.ToDictionary(o => o.AttributeId, o => JsonSerializer.Serialize(o.Value));
        return "{" + string.Join(",", Capture.Select(f =>
            $"\"{f.AttributeId}\":{replaced.GetValueOrDefault(f.AttributeId, f.Normalised)}")) + "}";
    }
}
