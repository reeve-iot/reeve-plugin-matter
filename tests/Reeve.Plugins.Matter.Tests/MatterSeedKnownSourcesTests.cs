using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSeedKnownSourcesTests
{
    private static StoredEndpointInterview ClimateInterview(ushort endpointId = 1) => new(
        EndpointId: endpointId,
        DeviceTypes: new uint[] { 769 },
        ServerList: new[] { MatterClusterMapper.ClusterThermostat, MatterClusterMapper.ClusterDescriptor });

    private static StoredEndpointInterview UtilityOnlyInterview(ushort endpointId = 1) => new(
        EndpointId: endpointId,
        DeviceTypes: Array.Empty<uint>(),
        ServerList: new[] { MatterClusterMapper.ClusterDescriptor, MatterClusterMapper.ClusterPowerSource });

    [Fact]
    public async Task ReEmitOnStartup_KnownClimateInterview_AllProbesTimeOut_KeepsClimate_SeedsGuard()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0xC1;

        var node = harness.MakeNode(nodeId) with
        {
            IsIcd = true,
            EndpointInterviews = new[] { ClimateInterview(endpointId: 1) },
        };
        await harness.Plugin.FabricStore.SaveNodeAsync(node);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d is DiscoveredUnknownDevice,
            "a startup re-emit of a KNOWN Climate ICD whose probes all timed out must NOT downgrade it to Unknown");

        MatterPluginTestSeam.IsKnownClassifiedSource(harness.Plugin, $"{nodeId}:1").Should().BeTrue(
            "the known Climate EP1 source must be seeded into the guard set before the re-emit loop runs");
    }

    [Fact]
    public async Task ReEmitOnStartup_UtilityOnlyInterview_IsNotSeeded()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0xC2;

        var node = harness.MakeNode(nodeId) with
        {
            EndpointInterviews = new[] { UtilityOnlyInterview(endpointId: 1) },
        };
        await harness.Plugin.FabricStore.SaveNodeAsync(node);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.IsKnownClassifiedSource(harness.Plugin, $"{nodeId}:1").Should().BeFalse(
            "a utility/PowerSource-only endpoint classifies to Unknown and must NOT be seeded into the guard set");
    }

    [Fact]
    public async Task ReEmitOnStartup_NoStoredInterview_IsNotSeeded()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0xC3;

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.IsKnownClassifiedSource(harness.Plugin, $"{nodeId}:1").Should().BeFalse(
            "a node with no stored interview was never classified — it must NOT be seeded");
    }

    [Fact]
    public void InterviewClassifiesAsKnownDevice_ThermostatServerList_IsTrue()
    {
        MatterPlugin.InterviewClassifiesAsKnownDevice(ClimateInterview()).Should().BeTrue(
            "a ServerList with a PRIMARY mapped cluster (Thermostat 0x0201) classifies as a known device");
    }

    [Fact]
    public void InterviewClassifiesAsKnownDevice_DescriptorAndPowerSourceOnly_IsFalse()
    {
        MatterPlugin.InterviewClassifiesAsKnownDevice(UtilityOnlyInterview()).Should().BeFalse(
            "a ServerList of ONLY the Descriptor + PowerSource meta clusters classifies to Unknown");
    }

    [Fact]
    public void InterviewClassifiesAsKnownDevice_EmptyServerList_IsFalse()
    {
        var empty = new StoredEndpointInterview(1, Array.Empty<uint>(), Array.Empty<uint>());
        MatterPlugin.InterviewClassifiesAsKnownDevice(empty).Should().BeFalse(
            "an empty ServerList advertises no clusters and cannot classify as a known device");
    }
}
